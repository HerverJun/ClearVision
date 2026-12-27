// RoiManagerCore.cs
// ROI 裁剪与掩膜算子纯托管核心引擎（零 OpenCV P/Invoke 依赖）：
// 1. Shape × Operation 严格参数解析与非活跃形状参数物理隔离（InvariantCulture，关闭 AllowThousands，拒绝 bool / 小数浮点 / 越界值）
// 2. PolygonPoints 严格 JSON 解析：精准保留未配置/空白字符串/空数组 "[]" 整图回退兼容语义，拦截语法损坏、非数组根、<3 顶点、畸形元素、大小写重名坐标键、非有限值与超域坐标
// 3. 局部锚点平移 + Math.ILogB/Math.ScaleB 二进制指数无损缩放 + Neumaier 补偿求和鞋带面积校验，精确拦截共线或零面积退化多边形
// 4. 纯托管双精度 Sutherland-Hodgman 多边形-矩形精确裁剪与大坐标/大半径圆及多边形防 OpenCV 16 位定点溢出扫描线掩膜光栅化
// 5. SpatialContextV1 上游解析、Crop 局部平移复合（RoiLocal -> Parent）与 Mask 原坐标系透传
// 6. RoiManagerImageContractProvider 28 个精确变体（CV_8U/CV_16U/CV_32F × C1/C3/C4 原生保位深保通道，32F 非有限值门禁）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum RoiManagerShape
{
    Rectangle = 0,
    Circle = 1,
    Polygon = 2
}

internal enum RoiManagerOperation
{
    Crop = 0,
    Mask = 1
}

internal readonly record struct RoiManagerPoint2D(double X, double Y);

internal readonly record struct RoiManagerIntPoint(int X, int Y);

internal readonly record struct RoiManagerRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

internal readonly record struct RoiManagerParameters(
    RoiManagerShape Shape,
    RoiManagerOperation Operation,
    string CanonicalShape,
    string CanonicalOperation,
    int X,
    int Y,
    int Width,
    int Height,
    int CenterX,
    int CenterY,
    int Radius,
    bool PolygonUseFullImageFallback,
    IReadOnlyList<RoiManagerPoint2D> PolygonVertices);

internal readonly record struct RoiManagerExecutionPlan(
    RoiManagerShape Shape,
    RoiManagerOperation Operation,
    RoiManagerRect RegionBounds,
    RoiManagerRect OutputBounds,
    bool PolygonUseFullImageFallback,
    IReadOnlyList<RoiManagerPoint2D> ClippedPolygon,
    IReadOnlyList<RoiManagerIntPoint> RasterPolygonPoints);

internal static class RoiManagerCore
{
    public const string DefaultShapeName = "Rectangle";
    public const string DefaultOperationName = "Crop";

    public const int DefaultX = 0;
    public const int DefaultY = 0;
    public const int DefaultWidth = 200;
    public const int DefaultHeight = 200;

    public const int DefaultCenterX = 100;
    public const int DefaultCenterY = 100;
    public const int DefaultRadius = 50;

    public const string DefaultPolygonPointsJson = "[[10,10],[200,10],[200,200],[10,200]]";

    public const string RectangleParamRuleReasonCode = "ROI_RECTANGLE_PARAMS_ONLY_WHEN_RECTANGLE";
    public const string CircleParamRuleReasonCode = "ROI_CIRCLE_PARAMS_ONLY_WHEN_CIRCLE";
    public const string PolygonParamRuleReasonCode = "ROI_POLYGON_POINTS_ONLY_WHEN_POLYGON";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const string OutOfBoundsErrorMessage = "ROI区域超出图像边界";

    public const int SafeCircleOpenCvCoordLimit = 16_000;
    public const int SafePolygonOpenCvCanvasLimit = 16_384;

    // 保证二维差值与面积计算在 IEEE-754 双精度有限域内不发生上溢的安全坐标上界
    public const double MaxSafePolygonCoordinate = 1e150;
    public const double MinClippedPolygonArea = 1e-6;
    private const double NearIntegerSnapEpsilon = 1e-12;
    private static readonly double DoubleMachineEpsilon = Math.ScaleB(1.0, -52);

    private static readonly JsonSerializerOptions SpatialJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] ValidObjectXKeys =
        ["x", "X", "imageX", "ImageX", "pixelX", "PixelX"];

    private static readonly string[] ValidObjectYKeys =
        ["y", "Y", "imageY", "ImageY", "pixelY", "PixelY"];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out RoiManagerParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;
        error = string.Empty;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryResolveShape(@operator, out var shape, out var canonicalShape, out error))
        {
            return false;
        }

        if (!TryResolveOperation(@operator, out var operation, out var canonicalOperation, out error))
        {
            return false;
        }

        var x = DefaultX;
        var y = DefaultY;
        var width = DefaultWidth;
        var height = DefaultHeight;
        var centerX = DefaultCenterX;
        var centerY = DefaultCenterY;
        var radius = DefaultRadius;
        var useFullImageFallback = false;
        IReadOnlyList<RoiManagerPoint2D> polygonVertices = Array.Empty<RoiManagerPoint2D>();

        switch (shape)
        {
            case RoiManagerShape.Rectangle:
                if (!TryReadStrictIntParam(@operator, "X", DefaultX, out x) || x < 0)
                {
                    return Fail("矩形左上角坐标 X 必须为大于或等于 0 的精确整数。", out error);
                }

                if (!TryReadStrictIntParam(@operator, "Y", DefaultY, out y) || y < 0)
                {
                    return Fail("矩形左上角坐标 Y 必须为大于或等于 0 的精确整数。", out error);
                }

                if (!TryReadStrictIntParam(@operator, "Width", DefaultWidth, out width) || width < 1)
                {
                    return Fail("宽度必须大于0", out error);
                }

                if (!TryReadStrictIntParam(@operator, "Height", DefaultHeight, out height) || height < 1)
                {
                    return Fail("高度必须大于0", out error);
                }

                break;

            case RoiManagerShape.Circle:
                if (!TryReadStrictIntParam(@operator, "CenterX", DefaultCenterX, out centerX))
                {
                    return Fail("圆心坐标 CenterX 必须为有效的精确 32 位整数。", out error);
                }

                if (!TryReadStrictIntParam(@operator, "CenterY", DefaultCenterY, out centerY))
                {
                    return Fail("圆心坐标 CenterY 必须为有效的精确 32 位整数。", out error);
                }

                if (!TryReadStrictIntParam(@operator, "Radius", DefaultRadius, out radius) || radius < 1)
                {
                    return Fail("半径必须大于0", out error);
                }

                break;

            case RoiManagerShape.Polygon:
                if (!TryResolvePolygonParameter(@operator, out useFullImageFallback, out polygonVertices, out error))
                {
                    return false;
                }

                break;

            default:
                return Fail("形状必须是: Rectangle, Circle, Polygon", out error);
        }

        parameters = new RoiManagerParameters(
            shape,
            operation,
            canonicalShape,
            canonicalOperation,
            x,
            y,
            width,
            height,
            centerX,
            centerY,
            radius,
            useFullImageFallback,
            polygonVertices);
        return true;
    }

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        bool hasNonFiniteFloat,
        out string failureCode,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: RoiManager requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA images, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: RoiManager supports CV_8U, CV_16U, and finite CV_32F image depths, but received '{depthName}'.";
            return false;
        }

        if (depthName == DepthCv32F && hasNonFiniteFloat)
        {
            failureCode = FailureCodeNonFiniteInput;
            error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains non-finite values (NaN or Infinity).";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryGetInputEntryCaseInsensitive(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out string matchedKey,
        out bool hasValue,
        out object? value,
        out string error)
    {
        matchedKey = portName;
        hasValue = false;
        value = null;
        error = string.Empty;

        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var pair in inputs)
        {
            if (pair.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                if (matchCount > 1)
                {
                    return Fail($"输入字典中存在多个与端口 '{portName}' 大小写冲突的键。", out error);
                }

                matchedKey = pair.Key;
                value = pair.Value;
                hasValue = pair.Value is not null;
            }
        }

        return true;
    }

    public static bool TryBuildExecutionPlan(
        in RoiManagerParameters parameters,
        int imageWidth,
        int imageHeight,
        out RoiManagerExecutionPlan plan,
        out string error)
    {
        plan = default;
        error = string.Empty;

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return Fail("无法解码输入图像", out error);
        }

        RoiManagerRect regionBounds;
        var clippedPolygon = Array.Empty<RoiManagerPoint2D>();
        var rasterPoints = Array.Empty<RoiManagerIntPoint>();

        switch (parameters.Shape)
        {
            case RoiManagerShape.Rectangle:
                if (!TryCreateRectangleBounds(
                        imageWidth,
                        imageHeight,
                        parameters.X,
                        parameters.Y,
                        parameters.Width,
                        parameters.Height,
                        out regionBounds))
                {
                    return Fail(OutOfBoundsErrorMessage, out error);
                }

                break;

            case RoiManagerShape.Circle:
                if (!TryCreateCircleBounds(
                        imageWidth,
                        imageHeight,
                        parameters.CenterX,
                        parameters.CenterY,
                        parameters.Radius,
                        out regionBounds))
                {
                    return Fail(OutOfBoundsErrorMessage, out error);
                }

                break;

            case RoiManagerShape.Polygon:
                if (parameters.PolygonUseFullImageFallback)
                {
                    regionBounds = new RoiManagerRect(0, 0, imageWidth, imageHeight);
                    clippedPolygon = CreateFullImagePolygon(imageWidth, imageHeight);
                    rasterPoints =
                    [
                        new RoiManagerIntPoint(0, 0),
                        new RoiManagerIntPoint(imageWidth, 0),
                        new RoiManagerIntPoint(imageWidth, imageHeight),
                        new RoiManagerIntPoint(0, imageHeight)
                    ];
                }
                else
                {
                    var clippedList = ClipPolygonToRect(parameters.PolygonVertices, 0.0, 0.0, imageWidth, imageHeight);
                    if (clippedList.Count < 3 ||
                        !TryComputePolygonArea(clippedList, out var clippedArea, out _) ||
                        clippedArea <= MinClippedPolygonArea ||
                        !TryCreateClippedPolygonBounds(clippedList, imageWidth, imageHeight, out regionBounds))
                    {
                        return Fail(OutOfBoundsErrorMessage, out error);
                    }

                    clippedPolygon = clippedList.ToArray();
                    rasterPoints = new RoiManagerIntPoint[clippedPolygon.Length];
                    var hasAnyInCanvasX = false;
                    var hasAnyInCanvasY = false;
                    for (var i = 0; i < clippedPolygon.Length; i++)
                    {
                        var rx = Math.Clamp((int)Math.Round(clippedPolygon[i].X, MidpointRounding.AwayFromZero), 0, imageWidth);
                        var ry = Math.Clamp((int)Math.Round(clippedPolygon[i].Y, MidpointRounding.AwayFromZero), 0, imageHeight);
                        rasterPoints[i] = new RoiManagerIntPoint(rx, ry);
                        if (rx < imageWidth)
                        {
                            hasAnyInCanvasX = true;
                        }

                        if (ry < imageHeight)
                        {
                            hasAnyInCanvasY = true;
                        }
                    }

                    // 防止边缘 [W-0.5, W] / [H-0.5, H] 交集或亚像素三角形经四舍五入后与光栅化错位，在有效输出边界内无任何像素命中产出全黑图
                    var targetBounds = parameters.Operation == RoiManagerOperation.Crop
                        ? regionBounds
                        : new RoiManagerRect(0, 0, imageWidth, imageHeight);
                    if (!hasAnyInCanvasX ||
                        !hasAnyInCanvasY ||
                        !HasAnyRasterizedPolygonPixelInBounds(imageWidth, imageHeight, rasterPoints, targetBounds))
                    {
                        return Fail(OutOfBoundsErrorMessage, out error);
                    }
                }

                break;

            default:
                return Fail("形状必须是: Rectangle, Circle, Polygon", out error);
        }

        var outputBounds = parameters.Operation == RoiManagerOperation.Crop
            ? regionBounds
            : new RoiManagerRect(0, 0, imageWidth, imageHeight);

        plan = new RoiManagerExecutionPlan(
            parameters.Shape,
            parameters.Operation,
            regionBounds,
            outputBounds,
            parameters.PolygonUseFullImageFallback,
            clippedPolygon,
            rasterPoints);
        return true;
    }

    public static bool TryCreateRectangleBounds(
        int imageWidth,
        int imageHeight,
        int x,
        int y,
        int width,
        int height,
        out RoiManagerRect bounds)
    {
        bounds = default;
        if (imageWidth <= 0 || imageHeight <= 0 || x < 0 || y < 0 || width < 1 || height < 1)
        {
            return false;
        }

        var left = (long)Math.Max(0, x);
        var top = (long)Math.Max(0, y);
        var right = Math.Min((long)imageWidth, (long)x + width);
        var bottom = Math.Min((long)imageHeight, (long)y + height);
        if (right <= left || bottom <= top)
        {
            return false;
        }

        bounds = new RoiManagerRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        return true;
    }

    public static bool TryCreateCircleBounds(
        int imageWidth,
        int imageHeight,
        int centerX,
        int centerY,
        int radius,
        out RoiManagerRect bounds)
    {
        bounds = default;
        if (imageWidth <= 0 || imageHeight <= 0 || radius < 1)
        {
            return false;
        }

        var left = Math.Max(0L, (long)centerX - radius);
        var top = Math.Max(0L, (long)centerY - radius);
        var right = Math.Min((long)imageWidth, (long)centerX + radius);
        var bottom = Math.Min((long)imageHeight, (long)centerY + radius);
        if (right <= left || bottom <= top)
        {
            return false;
        }

        // 双精度无平方上溢校验圆心到连续图像画布 [0, W] × [0, H] 的欧氏距离 d < R
        var dxRect = Math.Max(0.0, Math.Max(-(double)centerX, (double)centerX - imageWidth));
        var dyRect = Math.Max(0.0, Math.Max(-(double)centerY, (double)centerY - imageHeight));
        var distToCanvas = SafeHypot(dxRect, dyRect);
        if (!(distToCanvas < radius))
        {
            return false;
        }

        // 与光栅化 TryGetCircleRowSpan 同源使用 Int128 精确平方和，确认至少一个离散像素格点 [0, W-1] × [0, H-1] 落在实心圆内，
        // 避免大半径（如 1e8）下双精度 SafeHypot 舍入假阳性导致越界圆放行产出全零掩膜
        var nearestPixelX = Math.Clamp(centerX, 0, imageWidth - 1);
        var nearestPixelY = Math.Clamp(centerY, 0, imageHeight - 1);
        var dxNearest = (Int128)nearestPixelX - centerX;
        var dyNearest = (Int128)nearestPixelY - centerY;
        var radius128 = (Int128)radius;
        if ((dxNearest * dxNearest) + (dyNearest * dyNearest) > (radius128 * radius128))
        {
            return false;
        }

        bounds = new RoiManagerRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        return true;
    }

    public static bool RequiresManagedCircleRasterization(
        int centerX,
        int centerY,
        int radius,
        int imageWidth,
        int imageHeight) =>
        Math.Abs((long)centerX) > SafeCircleOpenCvCoordLimit ||
        Math.Abs((long)centerY) > SafeCircleOpenCvCoordLimit ||
        radius > SafeCircleOpenCvCoordLimit ||
        imageWidth > SafeCircleOpenCvCoordLimit ||
        imageHeight > SafeCircleOpenCvCoordLimit;

    public static bool RequiresManagedPolygonRasterization(int imageWidth, int imageHeight) =>
        imageWidth > SafePolygonOpenCvCanvasLimit ||
        imageHeight > SafePolygonOpenCvCanvasLimit;

    /// <summary>
    /// 计算实心圆在画布 [0, imageHeight - 1] 内的精确包含式行区间 [yTopInclusive, yBottomInclusive]（与 OpenCV Cv2.Circle 含底边极点 centerY + radius 语义严格一致）。
    /// </summary>
    public static bool TryGetCircleInclusiveYRange(
        int imageHeight,
        int centerY,
        int radius,
        out int yTopInclusive,
        out int yBottomInclusive)
    {
        yTopInclusive = 0;
        yBottomInclusive = -1;

        if (imageHeight <= 0 || radius < 1)
        {
            return false;
        }

        var rawTop = (long)centerY - radius;
        var rawBottom = (long)centerY + radius;
        if (rawBottom < 0L || rawTop >= imageHeight)
        {
            return false;
        }

        yTopInclusive = (int)Math.Max(0L, rawTop);
        yBottomInclusive = (int)Math.Min((long)imageHeight - 1L, rawBottom);
        return yTopInclusive <= yBottomInclusive;
    }

    /// <summary>
    /// 采用 Int128 精确整数不等式 dx^2 + dy^2 <= R^2（与 OpenCV icvDrawCircle 中点圆填充算法代数等价）计算圆在第 y 行的有效像素列闭区间 [xLeft, xRight]。
    /// </summary>
    public static bool TryGetCircleRowSpan(
        int y,
        int imageWidth,
        int centerX,
        int centerY,
        int radius,
        out int xLeft,
        out int xRight)
    {
        xLeft = 0;
        xRight = -1;

        if (imageWidth <= 0 || radius < 1)
        {
            return false;
        }

        var rLong = (long)radius;
        var absDy = Math.Abs((long)y - centerY);
        if (absDy > rLong)
        {
            return false;
        }

        var remSq = ((Int128)(rLong - absDy)) * ((Int128)(rLong + absDy));
        var halfChord = (long)Math.Floor(Math.Sqrt((double)remSq));
        while (((Int128)(halfChord + 1L) * (halfChord + 1L)) <= remSq)
        {
            halfChord++;
        }

        while (halfChord > 0L && ((Int128)halfChord * halfChord) > remSq)
        {
            halfChord--;
        }

        var minX = (long)centerX - halfChord;
        var maxX = (long)centerX + halfChord;
        if (maxX < 0L || minX >= imageWidth)
        {
            return false;
        }

        xLeft = (int)Math.Max(0L, minX);
        xRight = (int)Math.Min((long)imageWidth - 1L, maxX);
        return xLeft <= xRight;
    }

    public static void RasterizeCircleRow(
        Span<byte> maskRow,
        int y,
        int centerX,
        int centerY,
        int radius)
    {
        if (TryGetCircleRowSpan(y, maskRow.Length, centerX, centerY, radius, out var xLeft, out var xRight))
        {
            maskRow.Slice(xLeft, xRight - xLeft + 1).Fill(255);
        }
    }

    public static void RasterizeCircleMask(
        byte[] maskBuffer,
        int imageWidth,
        int imageHeight,
        int stride,
        int centerX,
        int centerY,
        int radius)
    {
        ArgumentNullException.ThrowIfNull(maskBuffer);
        if (imageWidth <= 0 || imageHeight <= 0 || stride < imageWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Invalid mask dimensions or stride.");
        }

        if (maskBuffer.Length < (long)(imageHeight - 1) * stride + imageWidth)
        {
            throw new ArgumentException("Mask buffer is smaller than required stride * height.", nameof(maskBuffer));
        }

        if (!TryCreateCircleBounds(imageWidth, imageHeight, centerX, centerY, radius, out _) ||
            !TryGetCircleInclusiveYRange(imageHeight, centerY, radius, out var yTop, out var yBottom))
        {
            return;
        }

        for (var y = yTop; y <= yBottom; y++)
        {
            var rowSpan = maskBuffer.AsSpan(y * stride, imageWidth);
            RasterizeCircleRow(rowSpan, y, centerX, centerY, radius);
        }
    }

    private const int PolyFixedShift = 16;
    private const long PolyFixedOne = 1L << PolyFixedShift;

    private struct ManagedPolyEdge
    {
        public int Y0;
        public int Y1;
        public long XFixed;
        public long DxFixed;
    }

    /// <summary>
    /// 采用 64 位定点（XY_SHIFT=16 in Int64）复刻 OpenCV Cv2.FillPoly(LINE_8, shift=0) 的完整填充约定：
    /// 同时包含 8 邻域 Bresenham 整数边界线与活动边表（AET）扫描线内部跨度，确保超 16384 像素大画布回退路径与原生 FillPoly 像素级一致。
    /// </summary>
    public static void RasterizePolygonSpans<TState>(
        int imageWidth,
        int imageHeight,
        IReadOnlyList<RoiManagerIntPoint> rasterPolygonPoints,
        TState state,
        Action<TState, int, int, int> fillRowSpan)
    {
        ArgumentNullException.ThrowIfNull(rasterPolygonPoints);
        ArgumentNullException.ThrowIfNull(fillRowSpan);

        var count = rasterPolygonPoints.Count;
        if (imageWidth <= 0 || imageHeight <= 0 || count < 3)
        {
            return;
        }

        var edges = new List<ManagedPolyEdge>(count);
        var minY = int.MaxValue;
        var maxY = int.MinValue;

        var prev = rasterPolygonPoints[count - 1];
        for (var i = 0; i < count; i++)
        {
            var curr = rasterPolygonPoints[i];
            RasterizeBoundaryLine8(prev.X, prev.Y, curr.X, curr.Y, imageWidth, imageHeight, state, fillRowSpan);

            if (prev.Y != curr.Y)
            {
                int yTop, yBot, xTop, xBot;
                if (prev.Y < curr.Y)
                {
                    xTop = prev.X;
                    yTop = prev.Y;
                    xBot = curr.X;
                    yBot = curr.Y;
                }
                else
                {
                    xTop = curr.X;
                    yTop = curr.Y;
                    xBot = prev.X;
                    yBot = prev.Y;
                }

                if (yBot > 0 && yTop < imageHeight)
                {
                    var dy = (long)yBot - yTop;
                    var dxFixed = (((long)xBot - xTop) << PolyFixedShift) / dy;
                    var xFixed = (long)xTop << PolyFixedShift;
                    if (yTop < 0)
                    {
                        xFixed += (-(long)yTop) * dxFixed;
                        yTop = 0;
                    }

                    var clampedYBot = Math.Min(yBot, imageHeight);
                    if (yTop < clampedYBot)
                    {
                        edges.Add(new ManagedPolyEdge
                        {
                            Y0 = yTop,
                            Y1 = clampedYBot,
                            XFixed = xFixed,
                            DxFixed = dxFixed
                        });
                        if (yTop < minY) minY = yTop;
                        if (clampedYBot > maxY) maxY = clampedYBot;
                    }
                }
            }

            prev = curr;
        }

        if (edges.Count < 2 || minY >= maxY)
        {
            return;
        }

        edges.Sort(static (a, b) =>
        {
            var cmpY = a.Y0.CompareTo(b.Y0);
            if (cmpY != 0) return cmpY;
            var cmpX = a.XFixed.CompareTo(b.XFixed);
            return cmpX != 0 ? cmpX : a.DxFixed.CompareTo(b.DxFixed);
        });

        var active = new List<ManagedPolyEdge>(edges.Count);
        var nextEdgeIdx = 0;
        var scanEndY = Math.Min(imageHeight, maxY);

        for (var y = Math.Max(0, minY); y < scanEndY; y++)
        {
            for (var i = active.Count - 1; i >= 0; i--)
            {
                if (active[i].Y1 <= y)
                {
                    active.RemoveAt(i);
                }
            }

            while (nextEdgeIdx < edges.Count && edges[nextEdgeIdx].Y0 == y)
            {
                active.Add(edges[nextEdgeIdx++]);
            }

            if (active.Count >= 2)
            {
                active.Sort(static (a, b) =>
                {
                    var cmp = a.XFixed.CompareTo(b.XFixed);
                    return cmp != 0 ? cmp : a.DxFixed.CompareTo(b.DxFixed);
                });

                for (var k = 0; k + 1 < active.Count; k += 2)
                {
                    var rawLeft = (active[k].XFixed + (PolyFixedOne - 1L)) >> PolyFixedShift;
                    var rawRight = active[k + 1].XFixed >> PolyFixedShift;
                    if (rawRight < 0L || rawLeft >= imageWidth)
                    {
                        continue;
                    }

                    var xLeft = (int)Math.Max(0L, rawLeft);
                    var xRight = (int)Math.Min((long)imageWidth - 1L, rawRight);
                    if (xLeft <= xRight)
                    {
                        fillRowSpan(state, y, xLeft, xRight);
                    }
                }
            }

            for (var i = 0; i < active.Count; i++)
            {
                var edge = active[i];
                edge.XFixed += edge.DxFixed;
                active[i] = edge;
            }
        }
    }

    private static bool HasAnyRasterizedPolygonPixelInBounds(
        int imageWidth,
        int imageHeight,
        IReadOnlyList<RoiManagerIntPoint> rasterPolygonPoints,
        RoiManagerRect bounds)
    {
        if (rasterPolygonPoints.Count < 3 || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        var hit = new bool[1];
        RasterizePolygonSpans(
            imageWidth,
            imageHeight,
            rasterPolygonPoints,
            (hit, bounds),
            static (ctx, y, xLeft, xRight) =>
            {
                if (ctx.hit[0])
                {
                    return;
                }

                if (y >= ctx.bounds.Y &&
                    y < ctx.bounds.Bottom &&
                    xRight >= ctx.bounds.X &&
                    xLeft < ctx.bounds.Right)
                {
                    ctx.hit[0] = true;
                }
            });

        return hit[0];
    }

    public static void RasterizePolygonMask(
        byte[] maskBuffer,
        int imageWidth,
        int imageHeight,
        int stride,
        IReadOnlyList<RoiManagerIntPoint> rasterPolygonPoints)
    {
        ArgumentNullException.ThrowIfNull(maskBuffer);
        ArgumentNullException.ThrowIfNull(rasterPolygonPoints);

        if (imageWidth <= 0 || imageHeight <= 0 || stride < imageWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Invalid mask dimensions or stride.");
        }

        if (maskBuffer.Length < (long)(imageHeight - 1) * stride + imageWidth)
        {
            throw new ArgumentException("Mask buffer is smaller than required stride * height.", nameof(maskBuffer));
        }

        if (rasterPolygonPoints.Count < 3)
        {
            return;
        }

        RasterizePolygonSpans(
            imageWidth,
            imageHeight,
            rasterPolygonPoints,
            (maskBuffer, stride),
            static (ctx, y, xLeft, xRight) =>
            {
                ctx.maskBuffer.AsSpan((y * ctx.stride) + xLeft, xRight - xLeft + 1).Fill(255);
            });
    }

    public static void RasterizePolygonMask(
        byte[] maskBuffer,
        int imageWidth,
        int imageHeight,
        int stride,
        IReadOnlyList<RoiManagerPoint2D> clippedPolygon)
    {
        ArgumentNullException.ThrowIfNull(maskBuffer);
        ArgumentNullException.ThrowIfNull(clippedPolygon);

        if (imageWidth <= 0 || imageHeight <= 0 || stride < imageWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), "Invalid mask dimensions or stride.");
        }

        if (maskBuffer.Length < (long)(imageHeight - 1) * stride + imageWidth)
        {
            throw new ArgumentException("Mask buffer is smaller than required stride * height.", nameof(maskBuffer));
        }

        if (clippedPolygon.Count < 3)
        {
            return;
        }

        var rasterPoints = new RoiManagerIntPoint[clippedPolygon.Count];
        for (var i = 0; i < clippedPolygon.Count; i++)
        {
            var rx = Math.Clamp((int)Math.Round(clippedPolygon[i].X, MidpointRounding.AwayFromZero), 0, imageWidth);
            var ry = Math.Clamp((int)Math.Round(clippedPolygon[i].Y, MidpointRounding.AwayFromZero), 0, imageHeight);
            rasterPoints[i] = new RoiManagerIntPoint(rx, ry);
        }

        RasterizePolygonMask(maskBuffer, imageWidth, imageHeight, stride, rasterPoints);
    }

    private static void RasterizeBoundaryLine8<TState>(
        int x0,
        int y0,
        int x1,
        int y1,
        int imageWidth,
        int imageHeight,
        TState state,
        Action<TState, int, int, int> fillRowSpan)
    {
        if (y0 == y1)
        {
            if ((uint)y0 < (uint)imageHeight)
            {
                var xL = Math.Max(0, Math.Min(x0, x1));
                var xR = Math.Min(imageWidth - 1, Math.Max(x0, x1));
                if (xL <= xR)
                {
                    fillRowSpan(state, y0, xL, xR);
                }
            }

            return;
        }

        if (x0 == x1)
        {
            if ((uint)x0 < (uint)imageWidth)
            {
                var yT = Math.Max(0, Math.Min(y0, y1));
                var yB = Math.Min(imageHeight - 1, Math.Max(y0, y1));
                for (var y = yT; y <= yB; y++)
                {
                    fillRowSpan(state, y, x0, x0);
                }
            }

            return;
        }

        long cx0 = x0;
        long cy0 = y0;
        long cx1 = x1;
        long cy1 = y1;
        // 与 OpenCV LineIterator(LINE_8, leftToRight=true) 保持一致：先按从左到右归一化端点，
        // 避免从右向左绘制非 45° 斜边时因 Bresenham 半步破平局方向不同而漏点，并保证顶点正/逆序结果完全一致
        if (cx0 > cx1)
        {
            (cx0, cx1) = (cx1, cx0);
            (cy0, cy1) = (cy1, cy0);
        }

        if (!TryClipLineToViewport(ref cx0, ref cy0, ref cx1, ref cy1, imageWidth - 1L, imageHeight - 1L))
        {
            return;
        }

        if (cx0 > cx1)
        {
            (cx0, cx1) = (cx1, cx0);
            (cy0, cy1) = (cy1, cy0);
        }

        var dx = Math.Abs(cx1 - cx0);
        var dy = Math.Abs(cy1 - cy0);
        var sx = cx0 < cx1 ? 1L : -1L;
        var sy = cy0 < cy1 ? 1L : -1L;

        if (dx >= dy)
        {
            var err = dx - (2L * dy);
            var plusDelta = 2L * dx;
            var minusDelta = -2L * dy;
            var x = cx0;
            var y = cy0;
            for (long step = 0; step <= dx; step++)
            {
                if ((ulong)x < (ulong)imageWidth && (ulong)y < (ulong)imageHeight)
                {
                    fillRowSpan(state, (int)y, (int)x, (int)x);
                }

                var takeMinor = err < 0;
                err += minusDelta;
                x += sx;
                if (takeMinor)
                {
                    y += sy;
                    err += plusDelta;
                }
            }
        }
        else
        {
            var err = dy - (2L * dx);
            var plusDelta = 2L * dy;
            var minusDelta = -2L * dx;
            var x = cx0;
            var y = cy0;
            for (long step = 0; step <= dy; step++)
            {
                if ((ulong)x < (ulong)imageWidth && (ulong)y < (ulong)imageHeight)
                {
                    fillRowSpan(state, (int)y, (int)x, (int)x);
                }

                var takeMinor = err < 0;
                err += minusDelta;
                y += sy;
                if (takeMinor)
                {
                    x += sx;
                    err += plusDelta;
                }
            }
        }
    }

    private static bool TryClipLineToViewport(
        ref long x0,
        ref long y0,
        ref long x1,
        ref long y1,
        long maxX,
        long maxY)
    {
        if (maxX < 0 || maxY < 0)
        {
            return false;
        }

        static int ComputeOutCode(long x, long y, long mx, long my)
        {
            var code = 0;
            if (x < 0) code |= 1;
            else if (x > mx) code |= 2;
            if (y < 0) code |= 4;
            else if (y > my) code |= 8;
            return code;
        }

        var c0 = ComputeOutCode(x0, y0, maxX, maxY);
        var c1 = ComputeOutCode(x1, y1, maxX, maxY);
        if ((c0 | c1) == 0)
        {
            return true;
        }

        if ((c0 & c1) != 0)
        {
            return false;
        }

        double fx0 = x0, fy0 = y0, fx1 = x1, fy1 = y1;
        double t0 = 0.0, t1 = 1.0;
        var dx = fx1 - fx0;
        var dy = fy1 - fy0;

        static bool ClipTest(double p, double q, ref double u0, ref double u1)
        {
            if (p == 0.0)
            {
                return q >= 0.0;
            }

            var r = q / p;
            if (p < 0.0)
            {
                if (r > u1) return false;
                if (r > u0) u0 = r;
            }
            else
            {
                if (r < u0) return false;
                if (r < u1) u1 = r;
            }

            return true;
        }

        if (!ClipTest(-dx, fx0, ref t0, ref t1) ||
            !ClipTest(dx, maxX - fx0, ref t0, ref t1) ||
            !ClipTest(-dy, fy0, ref t0, ref t1) ||
            !ClipTest(dy, maxY - fy0, ref t0, ref t1))
        {
            return false;
        }

        var nx0 = (long)Math.Clamp(Math.Round(fx0 + (t0 * dx), MidpointRounding.AwayFromZero), 0.0, maxX);
        var ny0 = (long)Math.Clamp(Math.Round(fy0 + (t0 * dy), MidpointRounding.AwayFromZero), 0.0, maxY);
        var nx1 = (long)Math.Clamp(Math.Round(fx1 - ((1.0 - t1) * dx), MidpointRounding.AwayFromZero), 0.0, maxX);
        var ny1 = (long)Math.Clamp(Math.Round(fy1 - ((1.0 - t1) * dy), MidpointRounding.AwayFromZero), 0.0, maxY);
        x0 = nx0;
        y0 = ny0;
        x1 = nx1;
        y1 = ny1;
        return true;
    }

    /// <summary>
    /// 纯托管双精度 Sutherland-Hodgman 多边形-轴对齐矩形裁剪，精确将输入多边形裁剪至 [minX, maxX] × [minY, maxY]。
    /// </summary>
    public static List<RoiManagerPoint2D> ClipPolygonToRect(
        IReadOnlyList<RoiManagerPoint2D> subjectPolygon,
        double minX,
        double minY,
        double maxX,
        double maxY)
    {
        ArgumentNullException.ThrowIfNull(subjectPolygon);

        if (subjectPolygon.Count < 3 || !(maxX > minX) || !(maxY > minY))
        {
            return [];
        }

        var current = new List<RoiManagerPoint2D>(subjectPolygon.Count + 4);
        for (var i = 0; i < subjectPolygon.Count; i++)
        {
            AppendUniquePoint(current, subjectPolygon[i]);
        }

        CloseDeduplicateRing(current);
        if (current.Count < 3)
        {
            return [];
        }

        current = ClipAgainstVerticalBoundary(current, minX, keepGreaterOrEqual: true);
        if (current.Count < 3)
        {
            return [];
        }

        current = ClipAgainstVerticalBoundary(current, maxX, keepGreaterOrEqual: false);
        if (current.Count < 3)
        {
            return [];
        }

        current = ClipAgainstHorizontalBoundary(current, minY, keepGreaterOrEqual: true);
        if (current.Count < 3)
        {
            return [];
        }

        current = ClipAgainstHorizontalBoundary(current, maxY, keepGreaterOrEqual: false);
        if (current.Count < 3)
        {
            return [];
        }

        for (var i = 0; i < current.Count; i++)
        {
            var clampedX = Math.Clamp(SnapNearBoundary(current[i].X, minX, maxX), minX, maxX);
            var clampedY = Math.Clamp(SnapNearBoundary(current[i].Y, minY, maxY), minY, maxY);
            current[i] = new RoiManagerPoint2D(clampedX, clampedY);
        }

        CloseDeduplicateRing(current);
        return current.Count >= 3 ? current : [];
    }

    /// <summary>
    /// 局部锚点平移 + Math.ILogB/Math.ScaleB 二进制指数无损缩放 + Neumaier 补偿求和计算多边形面积 |A|，
    /// 同时返回按输入坐标尺度自适应的共线退化面积容差。
    /// </summary>
    public static bool TryComputePolygonArea(
        IReadOnlyList<RoiManagerPoint2D> polygon,
        out double area,
        out double collinearAreaTolerance)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        area = 0.0;
        collinearAreaTolerance = NearIntegerSnapEpsilon;

        if (polygon.Count < 3)
        {
            return false;
        }

        var anchorX = polygon[0].X;
        var anchorY = polygon[0].Y;
        if (!double.IsFinite(anchorX) || !double.IsFinite(anchorY))
        {
            return false;
        }

        var globalMaxAbs = Math.Max(Math.Abs(anchorX), Math.Abs(anchorY));
        var maxDelta = 0.0;

        for (var i = 1; i < polygon.Count; i++)
        {
            var px = polygon[i].X;
            var py = polygon[i].Y;
            if (!double.IsFinite(px) || !double.IsFinite(py))
            {
                return false;
            }

            globalMaxAbs = Math.Max(globalMaxAbs, Math.Max(Math.Abs(px), Math.Abs(py)));
            var dx = Math.Abs(px - anchorX);
            var dy = Math.Abs(py - anchorY);
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
            {
                return false;
            }

            maxDelta = Math.Max(maxDelta, Math.Max(dx, dy));
        }

        collinearAreaTolerance = Math.Max(
            1e-9,
            32.0 * DoubleMachineEpsilon * Math.Max(1.0, globalMaxAbs) * Math.Max(1.0, maxDelta) * polygon.Count);

        if (maxDelta == 0.0)
        {
            area = 0.0;
            return true;
        }

        var exp = Math.ILogB(maxDelta);
        var sumTwoArea = 0.0;
        var compTwoArea = 0.0;

        for (var i = 1; i < polygon.Count - 1; i++)
        {
            var dx1 = Math.ScaleB(polygon[i].X - anchorX, -exp);
            var dy1 = Math.ScaleB(polygon[i].Y - anchorY, -exp);
            var dx2 = Math.ScaleB(polygon[i + 1].X - anchorX, -exp);
            var dy2 = Math.ScaleB(polygon[i + 1].Y - anchorY, -exp);

            var cross = (dx1 * dy2) - (dy1 * dx2);
            if (!double.IsFinite(cross))
            {
                return false;
            }

            NeumaierAdd(ref sumTwoArea, ref compTwoArea, cross);
        }

        var scaledArea = 0.5 * Math.Abs(sumTwoArea + compTwoArea);
        var computedArea = scaledArea == 0.0 ? 0.0 : Math.ScaleB(scaledArea, 2 * exp);
        if (!double.IsFinite(computedArea))
        {
            return false;
        }

        area = computedArea == 0.0 ? 0.0 : computedArea;
        return true;
    }

    public static bool TryParsePolygonPointsJson(
        string? polygonPointsJson,
        out bool useFullImageFallback,
        out IReadOnlyList<RoiManagerPoint2D> vertices,
        out string error)
    {
        useFullImageFallback = false;
        vertices = Array.Empty<RoiManagerPoint2D>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(polygonPointsJson))
        {
            useFullImageFallback = true;
            return true;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(polygonPointsJson);
        }
        catch (JsonException)
        {
            return Fail("PolygonPoints 必须是合法的多边形顶点 JSON 数组。", out error);
        }

        using (document)
        {
            return TryParsePolygonPointsElement(
                document.RootElement,
                out useFullImageFallback,
                out vertices,
                out error);
        }
    }

    public static SpatialContextV1 ResolveInputSpatialContext(IReadOnlyDictionary<string, object>? inputs)
    {
        if (inputs is not null &&
            TryGetDictionaryValueCaseInsensitive(inputs, RoiManagerOperator.ImageSpatialContextInputKey, out var imageScopedContext) &&
            TryReadSpatialContext(imageScopedContext, out var scopedContext))
        {
            return scopedContext;
        }

        if (inputs is not null &&
            TryGetDictionaryValueCaseInsensitive(inputs, RoiManagerOperator.SpatialContextOutputKey, out var rawContext) &&
            TryReadSpatialContext(rawContext, out var context))
        {
            return context;
        }

        return SpatialContextV1.DefaultImageFull();
    }

    public static bool TryReadSpatialContext(object? raw, out SpatialContextV1 context)
    {
        context = SpatialContextV1.DefaultImageFull();
        switch (raw)
        {
            case SpatialContextV1 typed:
                if (typed.Transforms.Any(t => t is null))
                {
                    return false;
                }

                context = typed;
                return true;

            case JsonElement element:
                try
                {
                    var parsed = element.Deserialize<SpatialContextV1>(SpatialJsonOptions);
                    if (parsed is not null && parsed.Transforms.All(t => t is not null))
                    {
                        context = parsed;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return false;
                }

                return false;

            case string text when !string.IsNullOrWhiteSpace(text):
                try
                {
                    var parsed = JsonSerializer.Deserialize<SpatialContextV1>(text, SpatialJsonOptions);
                    if (parsed is not null && parsed.Transforms.All(t => t is not null))
                    {
                        context = parsed;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return false;
                }

                return false;

            default:
                return false;
        }
    }

    public static SpatialContextV1 BuildImageSpatialContext(
        SpatialContextV1 inputContext,
        Operator @operator,
        RoiManagerOperation operation,
        RoiManagerRect outputBounds)
    {
        ArgumentNullException.ThrowIfNull(inputContext);
        ArgumentNullException.ThrowIfNull(@operator);

        if (operation != RoiManagerOperation.Crop)
        {
            return BuildPassThroughSpatialContext(inputContext, @operator, "Image");
        }

        var localUnit = inputContext.CurrentFrame.Unit == SpatialUnitV1.Unitless
            ? SpatialUnitV1.Unitless
            : SpatialUnitV1.Pixel;

        var currentFrame = new FrameRefV1(
            $"roi.local.{@operator.Id:N}.image",
            SpatialFrameKindV1.RoiLocal,
            localUnit,
            inputContext.CurrentFrame.FrameId);

        var localToParent = new SpatialTransform2DV1(
            currentFrame,
            inputContext.CurrentFrame,
            [
                [1.0, 0.0, outputBounds.X],
                [0.0, 1.0, outputBounds.Y],
                [0.0, 0.0, 1.0]
            ]);

        var transforms = inputContext.Transforms.ToList();
        transforms.Add(localToParent);

        return new SpatialContextV1(
            currentFrame,
            transforms,
            CreateSpatialBinding(@operator, "Image"));
    }

    public static SpatialContextV1 BuildPassThroughSpatialContext(
        SpatialContextV1 inputContext,
        Operator @operator,
        string outputName)
    {
        ArgumentNullException.ThrowIfNull(inputContext);
        ArgumentNullException.ThrowIfNull(@operator);

        return new SpatialContextV1(
            inputContext.CurrentFrame,
            inputContext.Transforms,
            CreateSpatialBinding(@operator, outputName));
    }

    public static SpatialContextBindingV1 CreateSpatialBinding(Operator @operator, string outputName)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        var rawPortId = @operator.OutputPorts
            .FirstOrDefault(port => port.Name.Equals(outputName, StringComparison.OrdinalIgnoreCase))
            ?.Id;
        var outputPortId = rawPortId == Guid.Empty ? null : rawPortId;

        return new SpatialContextBindingV1
        {
            SourceOperatorId = @operator.Id,
            OutputPortId = outputPortId,
            OutputName = outputName
        };
    }

    public static double SafeHypot(double a, double b)
    {
        var absA = Math.Abs(a);
        var absB = Math.Abs(b);
        var max = Math.Max(absA, absB);
        var min = Math.Min(absA, absB);
        if (max == 0.0)
        {
            return 0.0;
        }

        var ratio = min / max;
        return max * Math.Sqrt(1.0 + (ratio * ratio));
    }

    private static bool TryResolveShape(
        Operator @operator,
        out RoiManagerShape shape,
        out string canonicalShape,
        out string error)
    {
        shape = RoiManagerShape.Rectangle;
        canonicalShape = DefaultShapeName;
        error = string.Empty;

        var param = FindParameter(@operator, "Shape");
        if (param is null || IsNullParameterValue(param.Value))
        {
            return true;
        }

        if (!TryExtractEnumToken(param.Value, out var token))
        {
            return Fail("形状必须是: Rectangle, Circle, Polygon", out error);
        }

        if (token.Equals("Rectangle", StringComparison.OrdinalIgnoreCase))
        {
            shape = RoiManagerShape.Rectangle;
            canonicalShape = "Rectangle";
            return true;
        }

        if (token.Equals("Circle", StringComparison.OrdinalIgnoreCase))
        {
            shape = RoiManagerShape.Circle;
            canonicalShape = "Circle";
            return true;
        }

        if (token.Equals("Polygon", StringComparison.OrdinalIgnoreCase))
        {
            shape = RoiManagerShape.Polygon;
            canonicalShape = "Polygon";
            return true;
        }

        return Fail("形状必须是: Rectangle, Circle, Polygon", out error);
    }

    private static bool TryResolveOperation(
        Operator @operator,
        out RoiManagerOperation operation,
        out string canonicalOperation,
        out string error)
    {
        operation = RoiManagerOperation.Crop;
        canonicalOperation = DefaultOperationName;
        error = string.Empty;

        var param = FindParameter(@operator, "Operation");
        if (param is null || IsNullParameterValue(param.Value))
        {
            return true;
        }

        if (!TryExtractEnumToken(param.Value, out var token))
        {
            return Fail("操作必须是: Crop, Mask", out error);
        }

        if (token.Equals("Crop", StringComparison.OrdinalIgnoreCase))
        {
            operation = RoiManagerOperation.Crop;
            canonicalOperation = "Crop";
            return true;
        }

        if (token.Equals("Mask", StringComparison.OrdinalIgnoreCase))
        {
            operation = RoiManagerOperation.Mask;
            canonicalOperation = "Mask";
            return true;
        }

        return Fail("操作必须是: Crop, Mask", out error);
    }

    private static bool TryResolvePolygonParameter(
        Operator @operator,
        out bool useFullImageFallback,
        out IReadOnlyList<RoiManagerPoint2D> vertices,
        out string error)
    {
        useFullImageFallback = false;
        vertices = Array.Empty<RoiManagerPoint2D>();
        error = string.Empty;

        var param = FindParameter(@operator, "PolygonPoints");
        if (param is null || IsNullParameterValue(param.Value))
        {
            useFullImageFallback = true;
            return true;
        }

        switch (param.Value)
        {
            case string rawJson:
                return TryParsePolygonPointsJson(rawJson, out useFullImageFallback, out vertices, out error);

            case JsonElement jsonElement when jsonElement.ValueKind == JsonValueKind.String:
                return TryParsePolygonPointsJson(jsonElement.GetString(), out useFullImageFallback, out vertices, out error);

            case JsonElement jsonElement when jsonElement.ValueKind == JsonValueKind.Array:
                return TryParsePolygonPointsElement(jsonElement, out useFullImageFallback, out vertices, out error);

            default:
                return Fail("PolygonPoints 必须是多边形顶点 JSON 数组字符串。", out error);
        }
    }

    private static bool TryParsePolygonPointsElement(
        JsonElement rootElement,
        out bool useFullImageFallback,
        out IReadOnlyList<RoiManagerPoint2D> vertices,
        out string error)
    {
        useFullImageFallback = false;
        vertices = Array.Empty<RoiManagerPoint2D>();
        error = string.Empty;

        if (rootElement.ValueKind != JsonValueKind.Array)
        {
            return Fail("PolygonPoints 根节点必须是 JSON 数组。", out error);
        }

        var count = rootElement.GetArrayLength();
        if (count == 0)
        {
            // 精准兼容既有单测：显式空 JSON 数组 "[]" 回退至整幅图像范围
            useFullImageFallback = true;
            return true;
        }

        if (count < 3)
        {
            return Fail($"PolygonPoints 非空多边形至少需要 3 个顶点，当前仅有 {count} 个顶点。", out error);
        }

        var parsed = new RoiManagerPoint2D[count];
        var index = 0;
        foreach (var item in rootElement.EnumerateArray())
        {
            if (!TryReadStrictPolygonVertex(item, index, out var point, out error))
            {
                return false;
            }

            parsed[index++] = point;
        }

        if (!TryComputePolygonArea(parsed, out var area, out var collinearTolerance) ||
            area <= collinearTolerance)
        {
            return Fail("PolygonPoints 多边形顶点共线或退化为零面积。", out error);
        }

        vertices = parsed;
        return true;
    }

    private static bool TryReadStrictPolygonVertex(
        JsonElement item,
        int index,
        out RoiManagerPoint2D point,
        out string error)
    {
        point = default;
        error = string.Empty;

        if (item.ValueKind == JsonValueKind.Array)
        {
            if (item.GetArrayLength() != 2)
            {
                return Fail($"PolygonPoints 第 {index} 个数组顶点必须严格包含 [x, y] 两个坐标元素。", out error);
            }

            var enumerator = item.EnumerateArray();
            enumerator.MoveNext();
            var rawX = enumerator.Current;
            enumerator.MoveNext();
            var rawY = enumerator.Current;

            if (!TryReadStrictCoordinate(rawX, out var x) ||
                !TryReadStrictCoordinate(rawY, out var y))
            {
                return Fail($"PolygonPoints 第 {index} 个顶点包含非法、非有限或超域坐标值。", out error);
            }

            point = new RoiManagerPoint2D(x, y);
            return true;
        }

        if (item.ValueKind == JsonValueKind.Object)
        {
            if (!TryReadUniqueObjectCoordinate(item, ValidObjectXKeys, "X", index, out var objX, out error) ||
                !TryReadUniqueObjectCoordinate(item, ValidObjectYKeys, "Y", index, out var objY, out error))
            {
                return false;
            }

            point = new RoiManagerPoint2D(objX, objY);
            return true;
        }

        return Fail($"PolygonPoints 第 {index} 个元素必须是 [x, y] 数组或含 x/y 坐标的 JSON 对象。", out error);
    }

    private static bool TryReadUniqueObjectCoordinate(
        JsonElement obj,
        string[] validKeys,
        string axisLabel,
        int vertexIndex,
        out double coordinate,
        out string error)
    {
        coordinate = 0.0;
        error = string.Empty;

        JsonElement matchedValue = default;
        var matchCount = 0;

        foreach (var prop in obj.EnumerateObject())
        {
            if (IsMatchingCoordinatePropertyName(prop.Name, validKeys, out var exactCasingAllowed))
            {
                if (!exactCasingAllowed)
                {
                    return Fail($"PolygonPoints 第 {vertexIndex} 个对象顶点包含不受支持的 {axisLabel} 坐标键名 '{prop.Name}'。", out error);
                }

                matchCount++;
                if (matchCount > 1)
                {
                    return Fail($"PolygonPoints 第 {vertexIndex} 个对象顶点存在重复或大小写冲突的 {axisLabel} 坐标键。", out error);
                }

                matchedValue = prop.Value;
            }
        }

        if (matchCount == 0)
        {
            return Fail($"PolygonPoints 第 {vertexIndex} 个对象顶点缺少 {axisLabel} 坐标属性。", out error);
        }

        if (!TryReadStrictCoordinate(matchedValue, out coordinate))
        {
            return Fail($"PolygonPoints 第 {vertexIndex} 个对象顶点的 {axisLabel} 坐标非法、非有限或超出安全范围。", out error);
        }

        return true;
    }

    private static bool IsMatchingCoordinatePropertyName(
        string propertyName,
        string[] validKeys,
        out bool exactCasingAllowed)
    {
        exactCasingAllowed = false;
        for (var i = 0; i < validKeys.Length; i++)
        {
            if (propertyName.Equals(validKeys[i], StringComparison.Ordinal))
            {
                exactCasingAllowed = true;
                return true;
            }
        }

        for (var i = 0; i < validKeys.Length; i++)
        {
            if (propertyName.Equals(validKeys[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadStrictCoordinate(JsonElement element, out double value)
    {
        value = 0.0;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                if (!element.TryGetDouble(out value))
                {
                    return false;
                }

                break;

            case JsonValueKind.String:
                var text = element.GetString();
                if (string.IsNullOrWhiteSpace(text) ||
                    !double.TryParse(
                        text.Trim(),
                        NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                        CultureInfo.InvariantCulture,
                        out value))
                {
                    return false;
                }

                break;

            default:
                return false;
        }

        if (!double.IsFinite(value) || Math.Abs(value) > MaxSafePolygonCoordinate)
        {
            value = 0.0;
            return false;
        }

        if (value == 0.0)
        {
            value = 0.0;
        }

        return true;
    }

    private static bool TryCreateClippedPolygonBounds(
        IReadOnlyList<RoiManagerPoint2D> clippedPolygon,
        int imageWidth,
        int imageHeight,
        out RoiManagerRect bounds)
    {
        bounds = default;
        if (imageWidth <= 0 || imageHeight <= 0 || clippedPolygon.Count < 3)
        {
            return false;
        }

        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < clippedPolygon.Count; i++)
        {
            var pt = clippedPolygon[i];
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        var left = Math.Clamp((int)Math.Floor(SnapNearInteger(minX)), 0, imageWidth);
        var top = Math.Clamp((int)Math.Floor(SnapNearInteger(minY)), 0, imageHeight);
        var right = Math.Clamp((int)Math.Ceiling(SnapNearInteger(maxX)), 0, imageWidth);
        var bottom = Math.Clamp((int)Math.Ceiling(SnapNearInteger(maxY)), 0, imageHeight);

        if (right <= left || bottom <= top)
        {
            return false;
        }

        bounds = new RoiManagerRect(left, top, right - left, bottom - top);
        return true;
    }

    private static RoiManagerPoint2D[] CreateFullImagePolygon(int imageWidth, int imageHeight) =>
    [
        new RoiManagerPoint2D(0.0, 0.0),
        new RoiManagerPoint2D(imageWidth, 0.0),
        new RoiManagerPoint2D(imageWidth, imageHeight),
        new RoiManagerPoint2D(0.0, imageHeight)
    ];

    private static List<RoiManagerPoint2D> ClipAgainstVerticalBoundary(
        List<RoiManagerPoint2D> input,
        double boundaryX,
        bool keepGreaterOrEqual)
    {
        var output = new List<RoiManagerPoint2D>(input.Count + 2);
        if (input.Count == 0)
        {
            return output;
        }

        var s = input[input.Count - 1];
        var sInside = keepGreaterOrEqual ? s.X >= boundaryX : s.X <= boundaryX;

        for (var i = 0; i < input.Count; i++)
        {
            var e = input[i];
            var eInside = keepGreaterOrEqual ? e.X >= boundaryX : e.X <= boundaryX;

            if (sInside != eInside)
            {
                var intersection = IntersectVerticalBoundary(s, e, boundaryX);
                AppendUniquePoint(output, intersection);
            }

            if (eInside)
            {
                AppendUniquePoint(output, e);
            }

            s = e;
            sInside = eInside;
        }

        CloseDeduplicateRing(output);
        return output;
    }

    private static List<RoiManagerPoint2D> ClipAgainstHorizontalBoundary(
        List<RoiManagerPoint2D> input,
        double boundaryY,
        bool keepGreaterOrEqual)
    {
        var output = new List<RoiManagerPoint2D>(input.Count + 2);
        if (input.Count == 0)
        {
            return output;
        }

        var s = input[input.Count - 1];
        var sInside = keepGreaterOrEqual ? s.Y >= boundaryY : s.Y <= boundaryY;

        for (var i = 0; i < input.Count; i++)
        {
            var e = input[i];
            var eInside = keepGreaterOrEqual ? e.Y >= boundaryY : e.Y <= boundaryY;

            if (sInside != eInside)
            {
                var intersection = IntersectHorizontalBoundary(s, e, boundaryY);
                AppendUniquePoint(output, intersection);
            }

            if (eInside)
            {
                AppendUniquePoint(output, e);
            }

            s = e;
            sInside = eInside;
        }

        CloseDeduplicateRing(output);
        return output;
    }

    private static RoiManagerPoint2D IntersectVerticalBoundary(
        RoiManagerPoint2D a,
        RoiManagerPoint2D b,
        double boundaryX)
    {
        var pLow = a;
        var pHigh = b;
        if (pLow.X > pHigh.X)
        {
            (pLow, pHigh) = (pHigh, pLow);
        }

        var spanX = pHigh.X - pLow.X;
        var t = spanX <= 0.0
            ? 0.5
            : Math.Clamp((boundaryX - pLow.X) / spanX, 0.0, 1.0);
        var y = ((1.0 - t) * pLow.Y) + (t * pHigh.Y);
        return new RoiManagerPoint2D(boundaryX, y);
    }

    private static RoiManagerPoint2D IntersectHorizontalBoundary(
        RoiManagerPoint2D a,
        RoiManagerPoint2D b,
        double boundaryY)
    {
        var pLow = a;
        var pHigh = b;
        if (pLow.Y > pHigh.Y)
        {
            (pLow, pHigh) = (pHigh, pLow);
        }

        var spanY = pHigh.Y - pLow.Y;
        var t = spanY <= 0.0
            ? 0.5
            : Math.Clamp((boundaryY - pLow.Y) / spanY, 0.0, 1.0);
        var x = ((1.0 - t) * pLow.X) + (t * pHigh.X);
        return new RoiManagerPoint2D(x, boundaryY);
    }

    private static void AppendUniquePoint(List<RoiManagerPoint2D> list, RoiManagerPoint2D candidate)
    {
        if (list.Count > 0 && PointsNearlyEqual(list[list.Count - 1], candidate))
        {
            return;
        }

        list.Add(candidate);
    }

    private static void CloseDeduplicateRing(List<RoiManagerPoint2D> list)
    {
        while (list.Count > 1 && PointsNearlyEqual(list[0], list[list.Count - 1]))
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    private static bool PointsNearlyEqual(RoiManagerPoint2D a, RoiManagerPoint2D b) =>
        Math.Abs(a.X - b.X) <= NearIntegerSnapEpsilon &&
        Math.Abs(a.Y - b.Y) <= NearIntegerSnapEpsilon;

    private static double SnapNearInteger(double value)
    {
        var rounded = Math.Round(value);
        return Math.Abs(value - rounded) <= NearIntegerSnapEpsilon ? rounded : value;
    }

    private static double SnapNearBoundary(double value, double minBound, double maxBound)
    {
        if (Math.Abs(value - minBound) <= NearIntegerSnapEpsilon)
        {
            return minBound;
        }

        if (Math.Abs(value - maxBound) <= NearIntegerSnapEpsilon)
        {
            return maxBound;
        }

        return value;
    }

    private static void NeumaierAdd(ref double sum, ref double compensation, double term)
    {
        var t = sum + term;
        if (Math.Abs(sum) >= Math.Abs(term))
        {
            compensation += (sum - t) + term;
        }
        else
        {
            compensation += (term - t) + sum;
        }

        sum = t;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        if (@operator.Parameters is null || @operator.Parameters.Count <= 1)
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (param is null || string.IsNullOrWhiteSpace(param.Name))
            {
                return Fail("算子包含空名称参数项。", out error);
            }

            var trimmed = param.Name.Trim();
            if (!seen.Add(trimmed))
            {
                return Fail($"算子包含大小写重复冲突的参数 '{trimmed}'。", out error);
            }
        }

        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool IsNullParameterValue(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool TryExtractEnumToken(object? raw, out string token)
    {
        token = string.Empty;
        string? text = raw switch
        {
            string str => str,
            JsonElement { ValueKind: JsonValueKind.String } elem => elem.GetString(),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        if (pipeIndex >= 0)
        {
            if (pipeIndex == 0 || trimmed.IndexOf('|', pipeIndex + 1) >= 0)
            {
                return false;
            }

            var label = trimmed[(pipeIndex + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(label))
            {
                return false;
            }

            trimmed = trimmed[..pipeIndex].Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        token = trimmed;
        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        value = defaultValue;
        var param = FindParameter(@operator, paramName);
        if (param is null || IsNullParameterValue(param.Value))
        {
            return true;
        }

        return TryParseStrictInt(param.Value!, out value);
    }

    public static bool TryParseStrictInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case bool:
                return false;

            case int i:
                value = i;
                return true;

            case short s:
                value = s;
                return true;

            case sbyte sb:
                value = sb;
                return true;

            case byte b:
                value = b;
                return true;

            case ushort us:
                value = us;
                return true;

            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;

            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;

            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;

            case double d when double.IsFinite(d) &&
                               d >= int.MinValue &&
                               d <= int.MaxValue &&
                               Math.Truncate(d) == d:
                value = (int)d;
                return true;

            case float f when float.IsFinite(f) &&
                              (double)f >= int.MinValue &&
                              (double)f <= int.MaxValue &&
                              Math.Truncate((double)f) == (double)f:
                value = (int)(double)f;
                return true;

            case decimal m when m >= int.MinValue &&
                                m <= int.MaxValue &&
                                decimal.Truncate(m) == m:
                value = (int)m;
                return true;

            case string str when !string.IsNullOrWhiteSpace(str):
                return int.TryParse(
                    str.Trim(),
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out value);

            case JsonElement elem:
                return elem.ValueKind switch
                {
                    JsonValueKind.Number => elem.TryGetInt32(out value) ||
                                            (elem.TryGetDouble(out var number) &&
                                             double.IsFinite(number) &&
                                             number >= int.MinValue &&
                                             number <= int.MaxValue &&
                                             Math.Truncate(number) == number &&
                                             AssignInt((int)number, out value)),
                    JsonValueKind.String => !string.IsNullOrWhiteSpace(elem.GetString()) &&
                                            int.TryParse(
                                                elem.GetString()!.Trim(),
                                                NumberStyles.AllowLeadingSign,
                                                CultureInfo.InvariantCulture,
                                                out value),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool AssignInt(int source, out int target)
    {
        target = source;
        return true;
    }

    private static bool TryGetDictionaryValueCaseInsensitive(
        IReadOnlyDictionary<string, object> dictionary,
        string key,
        out object? value)
    {
        foreach (var pair in dictionary)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class RoiManagerImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [RoiManagerCore.DepthCv8U, RoiManagerCore.DepthCv16U, RoiManagerCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isFloat = depth == RoiManagerCore.DepthCv32F;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Rectangle, Circle, and Polygon Crop/Mask ROI operations.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None; ROI crop and binary masking preserve native source bit depth and channel count directly without implicit bit-depth scaling.",
                    "Output Image preserves the admitted source bit depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4); output Mask is always a full-frame CV_8UC1 binary mask (0 or 255).",
                    "Preserves exact source numeric values inside the active ROI without rescaling; masked-out pixels are filled with exact zero in the source domain.",
                    isFloat
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloat
                        ? RoiManagerCore.FailureCodeNonFiniteInput
                        : RoiManagerCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; RoiManager requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                RoiManagerCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel image layout; RoiManager requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA."
                        : "Signed integer (CV_8S/CV_16S/CV_32S) and 64-bit floating-point (CV_64F) depths are not admitted; RoiManager supports CV_8U, CV_16U, and finite CV_32F.",
                    channels == 2
                        ? RoiManagerCore.FailureCodeChannelsUnsupported
                        : RoiManagerCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "None; RoiManager copies and masks pixels directly at native bit depth without implicit depth conversion or dynamic-range rescaling.",
            "Output Image preserves admitted input bit depth (CV_8U, CV_16U, or CV_32F) and channel count (1, 3, or 4) in an independent owned buffer; output Mask is always a full-frame CV_8UC1 binary mask.",
            "Exact source numeric domain is preserved inside the active ROI while masked-out pixels receive exact zero.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            RoiManagerCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "None",
            "None",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
