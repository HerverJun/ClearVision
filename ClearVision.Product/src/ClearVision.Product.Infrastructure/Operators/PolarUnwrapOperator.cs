// PolarUnwrapOperator.cs
// 极坐标展开算子
// 将圆环区域转换为极坐标展开图像
// 作者：蘅芜君
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "极坐标展开",
    Description = "将环形图像区域展开为矩形视图。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "polar",
    Keywords = new[] { "polar", "unwrap", "ring", "annular" }
)]
[AlgorithmInfo(
    Name = "圆环区域线性极坐标矩形展开",
    CoreApi = "Cv2.WarpPolar / Cv2.Transpose / Cv2.Resize / Cv2.Remap",
    ImplementationStrategy = "优先解析动态圆心端口或静态圆心参数，自动按外径圆弧周长推导缺省展开宽度；默认调用 Cv2.WarpPolar 生成极坐标图后按角度区间跨零度环绕切片、截取内外径列并转置重采样（若异常则自动回退构建三角函数坐标表调用 Cv2.Remap）。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "WarpPolar 路径在常规百像素级环宽下约 1~4 毫秒；回退至托管循环构建映射表的 Remap 路径耗时随展开面积增加",
    SpaceComplexity = "O(OuterRadius×max(W_out,360)×C)",
    SuitableUseCases = new[] { "瓶盖、轴承端面、O 型圈、表盘或圆形法兰盘上的环形排布字符（OCR）与条码拉直展开识别", "圆形密封圈、镜头镜片边缘或圆孔内壁周向划痕、缺口与毛刺的一维水平条带化检测" },
    UnsuitableUseCases = new[] { "相机斜视拍摄导致目标在图像中呈现明显椭圆而非正圆的未透视纠偏图像（直接按定半径展开会产生径向波浪摆动）", "圆心定位偏差较大且环带极窄的场景（偏心会导致环形目标在展开图中呈正弦曲线扭曲甚至脱出内外径窗口）" },
    KnownLimitations = new[] { "运行时会将 InnerRadius 与 OuterRadius 的最大上限钳位至输入图像短边的一半 min(Width, Height)/2，超出的外径部分会被自动收缩", "未连接 Center 端口时直接读取 CenterX/CenterY 参数（默认值为 0, 0 即图像左上角），需由上游圆定位算子传入 Center 或手动填写圆心像素坐标" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "包含待展开圆形或圆环区域的源图像，支持单通道灰度或多通道彩色图像。")]
[InputPort("Center", "圆心坐标", PortDataType.Point, IsRequired = false, Description = "可选的动态极坐标圆心输入（支持 Position、Point/Point2f/Point2d 或含 X/Y 的字典），提供时优先于 CenterX/CenterY 参数。")]
[OutputPort("Image", "展开图像", PortDataType.Image, Description = "展开后的矩形条带图像：水平 X 轴从左到右对应 StartAngle 至 EndAngle 角度方向，垂直 Y 轴从上到下对应 InnerRadius 至 OuterRadius 径向，高度为 OuterRadius-InnerRadius。")]
[OperatorParam("CenterX", "Center X", "int", Description = "未提供动态 Center 端口时使用的圆环中心水平 X 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。", DefaultValue = 0)]
[OperatorParam("CenterY", "Center Y", "int", Description = "未提供动态 Center 端口时使用的圆环中心垂直 Y 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。", DefaultValue = 0)]
[OperatorParam("InnerRadius", "Inner Radius", "int", Description = "展开圆环的内圆起始半径（单位 px，范围 >=0 且须小于外半径，执行时上限钳位至图像短边一半）。", DefaultValue = 0, Min = 0, Max = 100000)]
[OperatorParam("OuterRadius", "Outer Radius", "int", Description = "展开圆环的外圆终止半径（单位 px，须大于内半径，执行时上限钳位至图像短边一半）。", DefaultValue = 100, Min = 1, Max = 100000)]
[OperatorParam("StartAngle", "Start Angle", "double", Description = "圆环展开的起始极角（单位 °，0° 指向水平正右方，顺时针递增，不可与终止角度相等）。", DefaultValue = 0.0, Min = -3600.0, Max = 3600.0)]
[OperatorParam("EndAngle", "End Angle", "double", Description = "圆环展开的终止极角（单位 °，小于起始角时自动加 360° 按正向跨度计算）。", DefaultValue = 360.0, Min = -3600.0, Max = 3600.0)]
[OperatorParam("OutputWidth", "Output Width", "int", Description = "展开后矩形图像的水平像素宽度（单位 px）；设为 0 时按外径圆弧周长 round(2π×OuterRadius×角度跨度/360) 自动计算。", DefaultValue = 0, Min = 0, Max = 20000)]
[OperatorParam("UseWarpPolar", "Use WarpPolar", "bool", Description = "是否优先使用 OpenCV 原生 Cv2.WarpPolar 加速展开（true 优先调用并在异常时回退 Remap，false 直接使用三角函数 Remap 映射）。", DefaultValue = true)]
public class PolarUnwrapOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PolarUnwrap;

    public PolarUnwrapOperator(ILogger<PolarUnwrapOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var center = ResolveCenter(@operator, inputs, src.Width, src.Height);
        var innerRadius = GetIntParam(@operator, "InnerRadius", 0, 0, Math.Max(0, Math.Min(src.Width, src.Height) / 2));
        var outerRadius = GetIntParam(@operator, "OuterRadius", 100, 1, Math.Min(src.Width, src.Height) / 2);
        var startAngle = GetDoubleParam(@operator, "StartAngle", 0.0, -3600.0, 3600.0);
        var endAngle = GetDoubleParam(@operator, "EndAngle", 360.0, -3600.0, 3600.0);
        var outputWidth = GetIntParam(@operator, "OutputWidth", 0, 0, 20000);
        var useWarpPolar = GetBoolParam(@operator, "UseWarpPolar", true);

        if (outerRadius <= innerRadius)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("OuterRadius must be greater than InnerRadius"));
        }

        var angleSpan = endAngle - startAngle;
        if (Math.Abs(angleSpan) < 1e-6)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("StartAngle and EndAngle cannot be equal"));
        }

        if (angleSpan < 0)
        {
            angleSpan += 360.0;
        }

        var width = outputWidth > 0
            ? outputWidth
            : Math.Max(1, (int)Math.Round((2 * Math.PI * outerRadius) * (Math.Abs(angleSpan) / 360.0)));
        var height = Math.Max(1, outerRadius - innerRadius);

        Mat unwrapped;
        var method = "Remap";
        var fallbackReason = string.Empty;
        if (useWarpPolar && TryUnwrapByWarpPolar(src, center, innerRadius, outerRadius, startAngle, angleSpan, width, height, out unwrapped, out fallbackReason))
        {
            method = "WarpPolar";
        }
        else
        {
            unwrapped = UnwrapByRemap(src, center, innerRadius, angleSpan, startAngle, width, height);
            if (useWarpPolar && !string.IsNullOrWhiteSpace(fallbackReason))
            {
                Logger.LogDebug("[PolarUnwrap] Fallback to Remap: {Reason}", fallbackReason);
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(unwrapped, new Dictionary<string, object>
        {
            { "Method", method },
            { "UseWarpPolar", useWarpPolar }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var inner = GetIntParam(@operator, "InnerRadius", 0);
        var outer = GetIntParam(@operator, "OuterRadius", 100);
        if (inner < 0)
        {
            return ValidationResult.Invalid("InnerRadius must be >= 0");
        }

        if (outer <= inner)
        {
            return ValidationResult.Invalid("OuterRadius must be greater than InnerRadius");
        }

        return ValidationResult.Valid();
    }

    private static bool TryUnwrapByWarpPolar(
        Mat src,
        Position center,
        int innerRadius,
        int outerRadius,
        double startAngle,
        double angleSpan,
        int outputWidth,
        int outputHeight,
        out Mat unwrapped,
        out string reason)
    {
        unwrapped = new Mat();
        reason = string.Empty;

        try
        {
            var fullAngleRows = Math.Max(outputWidth, 360);
            using var polar = new Mat();
            Cv2.WarpPolar(
                src,
                polar,
                new Size(outerRadius, fullAngleRows),
                new Point2f((float)center.X, (float)center.Y),
                outerRadius,
                InterpolationFlags.Linear,
                WarpPolarMode.Linear);

            if (polar.Empty())
            {
                reason = "WarpPolar returned empty image.";
                return false;
            }

            var normalizedStart = NormalizeAngle(startAngle);
            var rowsForSpan = Math.Clamp((int)Math.Round((angleSpan / 360.0) * fullAngleRows), 1, fullAngleRows);
            var startRow = (int)Math.Round((normalizedStart / 360.0) * fullAngleRows) % fullAngleRows;

            using var angleSlice = SliceRowsWithWrap(polar, startRow, rowsForSpan);
            if (angleSlice.Empty())
            {
                reason = "Failed to slice angle rows.";
                return false;
            }

            var inner = Math.Clamp(innerRadius, 0, outerRadius - 1);
            var span = Math.Max(1, outerRadius - inner);
            using var radialSliceExpr = angleSlice.ColRange(inner, inner + span);
            using var radialSlice = radialSliceExpr.Clone();
            using var transposed = new Mat();
            Cv2.Transpose(radialSlice, transposed);

            if (transposed.Empty())
            {
                reason = "WarpPolar transpose result is empty.";
                return false;
            }

            if (transposed.Width != outputWidth || transposed.Height != outputHeight)
            {
                Cv2.Resize(transposed, unwrapped, new Size(outputWidth, outputHeight), 0, 0, InterpolationFlags.Linear);
            }
            else
            {
                unwrapped = transposed.Clone();
            }

            return !unwrapped.Empty();
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            unwrapped.Dispose();
            unwrapped = new Mat();
            return false;
        }
    }

    private static Mat SliceRowsWithWrap(Mat src, int startRow, int rowCount)
    {
        if (rowCount >= src.Rows)
        {
            return src.Clone();
        }

        if (startRow + rowCount <= src.Rows)
        {
            using var slice = src.RowRange(startRow, startRow + rowCount);
            return slice.Clone();
        }

        var firstPartRows = src.Rows - startRow;
        var secondPartRows = rowCount - firstPartRows;

        using var firstPart = src.RowRange(startRow, src.Rows);
        using var secondPart = src.RowRange(0, secondPartRows);
        using var firstClone = firstPart.Clone();
        using var secondClone = secondPart.Clone();

        var merged = new Mat();
        Cv2.VConcat(new[] { firstClone, secondClone }, merged);
        return merged;
    }

    private static Mat UnwrapByRemap(
        Mat src,
        Position center,
        int innerRadius,
        double angleSpan,
        double startAngle,
        int width,
        int height)
    {
        using var mapX = new Mat(height, width, MatType.CV_32FC1);
        using var mapY = new Mat(height, width, MatType.CV_32FC1);

        for (var y = 0; y < height; y++)
        {
            var radius = innerRadius + y;
            for (var x = 0; x < width; x++)
            {
                var angle = startAngle + angleSpan * x / Math.Max(1, width - 1);
                var rad = angle * Math.PI / 180.0;
                var srcX = (float)(center.X + radius * Math.Cos(rad));
                var srcY = (float)(center.Y + radius * Math.Sin(rad));
                mapX.Set(y, x, srcX);
                mapY.Set(y, x, srcY);
            }
        }

        var unwrapped = new Mat();
        Cv2.Remap(src, unwrapped, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
        return unwrapped;
    }

    private static double NormalizeAngle(double angle)
    {
        var normalized = angle % 360.0;
        if (normalized < 0)
        {
            normalized += 360.0;
        }

        return normalized;
    }

    private Position ResolveCenter(Operator @operator, Dictionary<string, object>? inputs, int width, int height)
    {
        if (inputs != null && inputs.TryGetValue("Center", out var centerObj) && TryParsePoint(centerObj, out var centerFromInput))
        {
            return centerFromInput;
        }

        var x = GetDoubleParam(@operator, "CenterX", width / 2.0);
        var y = GetDoubleParam(@operator, "CenterY", height / 2.0);
        return new Position(x, y);
    }

    private static bool TryParsePoint(object? obj, out Position point)
    {
        point = new Position(0, 0);
        if (obj == null)
        {
            return false;
        }

        switch (obj)
        {
            case Position p:
                point = p;
                return true;
            case Point p:
                point = new Position(p.X, p.Y);
                return true;
            case Point2f p:
                point = new Position(p.X, p.Y);
                return true;
            case Point2d p:
                point = new Position(p.X, p.Y);
                return true;
        }

        if (obj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            point = new Position(x, y);
            return true;
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParsePoint(normalized, out point);
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }
}
