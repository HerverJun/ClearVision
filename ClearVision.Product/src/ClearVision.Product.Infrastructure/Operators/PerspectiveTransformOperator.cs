// PerspectiveTransformOperator.cs
// 透视变换算子 - 四边形透视校正
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 透视变换算子 - 四边形透视校正
/// </summary>
[OperatorMeta(
    DisplayName = "透视变换",
    Description = "通过四对非退化源控制点与目标点求解单应性矩阵执行四边形透视校正。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "perspective",
    Keywords = new[] { "透视", "变换", "矫正", "仿射", "四边形", "Perspective", "Warp", "Transform" }
)]
[AlgorithmInfo(
    Name = "四点单应性平面透视投影校正",
    CoreApi = "Cv2.GetPerspectiveTransform / Cv2.Determinant / Cv2.WarpPerspective",
    ImplementationStrategy = "按优先级解析源与目标四点坐标（输入端口 PointList > JSON 字符串参数 > 传统 16 个独立坐标参数），校验四点无重复且非共线退化后求解 3×3 透视变换矩阵（验证有限性与行列式非奇异），最后调用 Cv2.WarpPerspective 以双线性插值和黑色常量边界重采样至指定输出尺寸。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "3×3 矩阵求解开销极小，主要耗时为输出画布双线性透视重采样，百万像素级输出通常在 1~4 毫秒内",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "相机倾斜拍摄导致的铭牌、屏幕、文档、托盘或方形工件的梯形透视畸变正视图展平校正", "基于四个定位靶标角点将斜视视野映射至标准矩形像素测量坐标系" },
    UnsuitableUseCases = new[] { "鱼眼或广角镜头的非线性桶形/枕形径向畸变校正（直线已弯曲，单应性透视矩阵无法将曲线拉直）", "被测表面为圆柱面、球面或高低起伏三维非平面物体的几何展开" },
    KnownLimitations = new[] { "SrcPoints 与 DstPoints（或对应的 JSON 参数）必须成对同时提供；若点集超过 4 个点，仅截取前 4 个点且顺序必须严格一一对应", "重采样固定使用双线性插值（InterpolationFlags.Linear）与纯黑常量边界（Scalar.Black），输出宽高上限为 8192×8192" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待执行四边形透视投影校正的源图像，支持单通道灰度或多通道彩色图像。")]
[InputPort("SrcPoints", "源点集合", PortDataType.PointList, IsRequired = false, Description = "可选的动态源四边形顶点集合（支持 Position/Point/Point2f 列表或 JSON，至少 4 点），提供时须同步提供目标点集合且优先级最高。")]
[InputPort("DstPoints", "目标点集合", PortDataType.PointList, IsRequired = false, Description = "可选的动态目标四边形顶点集合（与源点集合按顶点顺序一一对应，至少 4 点），提供时优先级高于静态参数。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "经 3×3 透视矩阵投影校正后的正视图输出图像，分辨率为 OutputWidth×OutputHeight，保持输入通道数与位深。")]
[OperatorParam("SrcPointsJson", "源点集合(JSON)", "string", Description = "源图像 4 个四边形控制点的 JSON 数组（如 [[x1,y1],[x2,y2],[x3,y3],[x4,y4]]，单位 px）；非空时须与目标点 JSON 成对提供。", DefaultValue = "")]
[OperatorParam("DstPointsJson", "目标点集合(JSON)", "string", Description = "目标画布 4 个对应顶点的 JSON 数组（单位 px）；非空时优先于下方独立点坐标参数（但低于动态输入端口）。", DefaultValue = "")]
[OperatorParam("SrcX1", "源点1 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcY1", "源点1 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcX2", "源点2 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）水平 X 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcY2", "源点2 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcX3", "源点3 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）水平 X 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcY3", "源点3 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）垂直 Y 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcX4", "源点4 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcY4", "源点4 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）垂直 Y 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("DstX1", "目标点1 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstY1", "目标点1 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstX2", "目标点2 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）水平 X 坐标（单位 px）。", DefaultValue = 640.0)]
[OperatorParam("DstY2", "目标点2 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstX3", "目标点3 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）水平 X 坐标（单位 px）。", DefaultValue = 640.0)]
[OperatorParam("DstY3", "目标点3 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 480.0)]
[OperatorParam("DstX4", "目标点4 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstY4", "目标点4 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 480.0)]
[OperatorParam("OutputWidth", "输出宽度", "int", Description = "透视校正后输出目标画布的像素宽度（单位 px，范围 1~8192）。", DefaultValue = 640, Min = 1, Max = 8192)]
[OperatorParam("OutputHeight", "输出高度", "int", Description = "透视校正后输出目标画布的像素高度（单位 px，范围 1~8192）。", DefaultValue = 480, Min = 1, Max = 8192)]
public class PerspectiveTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PerspectiveTransform;

    public PerspectiveTransformOperator(ILogger<PerspectiveTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var outputWidth = GetIntParam(@operator, "OutputWidth", 640, min: 1, max: 8192);
        var outputHeight = GetIntParam(@operator, "OutputHeight", 480, min: 1, max: 8192);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var parsedSrcPoints = Array.Empty<Point2f>();
        var parsedDstPoints = Array.Empty<Point2f>();
        var hasSrcPointSet = HasExplicitPointSetInput(inputs, @operator, "SrcPoints", "SrcPointsJson");
        var hasDstPointSet = HasExplicitPointSetInput(inputs, @operator, "DstPoints", "DstPointsJson");
        if (hasSrcPointSet ^ hasDstPointSet)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("SrcPoints 与 DstPoints 需要同时提供。"));
        }

        var hasPointSetInput = false;
        if (hasSrcPointSet && hasDstPointSet)
        {
            if (!TryResolvePointSet(inputs, @operator, "SrcPoints", "SrcPointsJson", out parsedSrcPoints, out var srcError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"SrcPoints 解析失败: {srcError}"));
            }

            if (!TryResolvePointSet(inputs, @operator, "DstPoints", "DstPointsJson", out parsedDstPoints, out var dstError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"DstPoints 解析失败: {dstError}"));
            }

            hasPointSetInput = parsedSrcPoints.Length >= 4 && parsedDstPoints.Length >= 4;
        }

        var srcPoints = hasPointSetInput
            ? parsedSrcPoints.Take(4).ToArray()
            : GetLegacyPoints(@operator, isSource: true);

        var dstPoints = hasPointSetInput
            ? parsedDstPoints.Take(4).ToArray()
            : GetLegacyPoints(@operator, isSource: false);

        if (!TryEnsureNonDegenerateQuadrilateral(srcPoints, "SrcPoints", out var srcDegenerateError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(srcDegenerateError ?? "SrcPoints are degenerate."));
        }

        if (!TryEnsureNonDegenerateQuadrilateral(dstPoints, "DstPoints", out var dstDegenerateError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(dstDegenerateError ?? "DstPoints are degenerate."));
        }

        using var perspectiveMatrix = Cv2.GetPerspectiveTransform(srcPoints, dstPoints);
        if (!TryValidatePerspectiveMatrix(perspectiveMatrix, out var matrixError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(matrixError));
        }

        var dst = new Mat();
        Cv2.WarpPerspective(
            src,
            dst,
            perspectiveMatrix,
            new Size(outputWidth, outputHeight),
            InterpolationFlags.Linear,
            BorderTypes.Constant,
            Scalar.Black);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "PointSetMode", hasPointSetInput ? "PointSetJsonOrInput" : "Legacy16Params" },
            { "PointCount", 4 }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var outputWidth = GetIntParam(@operator, "OutputWidth", 640);
        var outputHeight = GetIntParam(@operator, "OutputHeight", 480);

        if (outputWidth < 1 || outputWidth > 8192)
        {
            return ValidationResult.Invalid("输出宽度必须在 1-8192 之间");
        }

        if (outputHeight < 1 || outputHeight > 8192)
        {
            return ValidationResult.Invalid("输出高度必须在 1-8192 之间");
        }

        var srcPointsJson = GetStringParam(@operator, "SrcPointsJson", string.Empty);
        var dstPointsJson = GetStringParam(@operator, "DstPointsJson", string.Empty);
        var hasSrcJson = !string.IsNullOrWhiteSpace(srcPointsJson);
        var hasDstJson = !string.IsNullOrWhiteSpace(dstPointsJson);
        if (hasSrcJson ^ hasDstJson)
        {
            return ValidationResult.Invalid("SrcPointsJson 与 DstPointsJson 需要同时提供");
        }

        if (hasSrcJson && hasDstJson)
        {
            if (!TryParsePointArray(srcPointsJson, out var srcPoints, out var srcError) || srcPoints.Length < 4)
            {
                return ValidationResult.Invalid($"SrcPointsJson 至少需要 4 个点。{srcError}");
            }

            if (!TryParsePointArray(dstPointsJson, out var dstPoints, out var dstError) || dstPoints.Length < 4)
            {
                return ValidationResult.Invalid($"DstPointsJson 至少需要 4 个点。{dstError}");
            }
        }

        return ValidationResult.Valid();
    }

    private Point2f[] GetLegacyPoints(Operator @operator, bool isSource)
    {
        if (isSource)
        {
            return new[]
            {
                new Point2f((float)GetDoubleParam(@operator, "SrcX1", 0.0), (float)GetDoubleParam(@operator, "SrcY1", 0.0)),
                new Point2f((float)GetDoubleParam(@operator, "SrcX2", 100.0), (float)GetDoubleParam(@operator, "SrcY2", 0.0)),
                new Point2f((float)GetDoubleParam(@operator, "SrcX3", 100.0), (float)GetDoubleParam(@operator, "SrcY3", 100.0)),
                new Point2f((float)GetDoubleParam(@operator, "SrcX4", 0.0), (float)GetDoubleParam(@operator, "SrcY4", 100.0))
            };
        }

        return new[]
        {
            new Point2f((float)GetDoubleParam(@operator, "DstX1", 0.0), (float)GetDoubleParam(@operator, "DstY1", 0.0)),
            new Point2f((float)GetDoubleParam(@operator, "DstX2", 640.0), (float)GetDoubleParam(@operator, "DstY2", 0.0)),
            new Point2f((float)GetDoubleParam(@operator, "DstX3", 640.0), (float)GetDoubleParam(@operator, "DstY3", 480.0)),
            new Point2f((float)GetDoubleParam(@operator, "DstX4", 0.0), (float)GetDoubleParam(@operator, "DstY4", 480.0))
        };
    }

    private bool HasExplicitPointSetInput(
        Dictionary<string, object>? inputs,
        Operator @operator,
        string inputPort,
        string jsonParamName)
    {
        if (inputs != null &&
            inputs.TryGetValue(inputPort, out var rawInput) &&
            rawInput != null)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(GetStringParam(@operator, jsonParamName, string.Empty));
    }

    private bool TryResolvePointSet(
        Dictionary<string, object>? inputs,
        Operator @operator,
        string inputPort,
        string jsonParamName,
        out Point2f[] points,
        out string error)
    {
        points = Array.Empty<Point2f>();
        error = string.Empty;

        if (inputs != null &&
            inputs.TryGetValue(inputPort, out var rawInput) &&
            rawInput != null)
        {
            if (!TryParsePointCollection(rawInput, out points, out error))
            {
                return false;
            }

            if (points.Length < 4)
            {
                error = "需要至少 4 个点。";
                return false;
            }

            return true;
        }

        var json = GetStringParam(@operator, jsonParamName, string.Empty);
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "未提供点集。";
            return false;
        }

        if (!TryParsePointArray(json, out points, out error))
        {
            return false;
        }

        if (points.Length < 4)
        {
            error = "需要至少 4 个点。";
            return false;
        }

        return true;
    }

    private static bool TryParsePointCollection(object? raw, out Point2f[] points, out string error)
    {
        points = Array.Empty<Point2f>();
        error = string.Empty;
        if (raw == null)
        {
            error = "点集为空。";
            return false;
        }

        if (raw is string json && !string.IsNullOrWhiteSpace(json))
        {
            return TryParsePointArray(json, out points, out error);
        }

        if (raw is IEnumerable<Position> positions)
        {
            points = positions.Select(p => new Point2f((float)p.X, (float)p.Y)).ToArray();
            if (points.Length == 0)
            {
                error = "点集为空。";
                return false;
            }

            return true;
        }

        if (raw is IEnumerable<Point> cvPoints)
        {
            points = cvPoints.Select(p => new Point2f(p.X, p.Y)).ToArray();
            if (points.Length == 0)
            {
                error = "点集为空。";
                return false;
            }

            return true;
        }

        if (raw is IEnumerable<Point2f> point2Fs)
        {
            points = point2Fs.ToArray();
            if (points.Length == 0)
            {
                error = "点集为空。";
                return false;
            }

            return true;
        }

        if (raw is IEnumerable<object> objectList)
        {
            var parsed = new List<Point2f>();
            var index = 0;
            foreach (var item in objectList)
            {
                if (!TryParsePoint(item, out var point, out var parseError))
                {
                    error = $"点集第 {index} 个元素无效: {parseError}";
                    return false;
                }

                parsed.Add(point);
                index++;
            }

            points = parsed.ToArray();
            if (points.Length == 0)
            {
                error = "点集为空。";
                return false;
            }

            return true;
        }

        error = $"不支持的点集类型: {raw.GetType().Name}";
        return false;
    }

    private static bool TryParsePointArray(string json, out Point2f[] points, out string error)
    {
        points = Array.Empty<Point2f>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "JSON 为空。";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                error = "JSON 根节点必须是数组。";
                return false;
            }

            var parsed = new List<Point2f>();
            var index = 0;
            foreach (var element in doc.RootElement.EnumerateArray())
            {
                if (!TryParsePoint(element, out var point, out var parseError))
                {
                    error = $"点集第 {index} 个元素无效: {parseError}";
                    return false;
                }

                parsed.Add(point);
                index++;
            }

            points = parsed.ToArray();
            if (points.Length == 0)
            {
                error = "点集为空。";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = $"JSON 解析失败: {ex.Message}";
            return false;
        }
    }

    private static bool TryParsePoint(object? raw, out Point2f point, out string error)
    {
        point = default;
        error = string.Empty;
        switch (raw)
        {
            case null:
                error = "点不能为空。";
                return false;

            case Point2f p2f:
                point = p2f;
                return true;

            case Point p:
                point = new Point2f(p.X, p.Y);
                return true;

            case Position position:
                point = new Point2f((float)position.X, (float)position.Y);
                return true;

            case IDictionary<string, object> dict:
                if (TryGetFloat(dict, "X", out var x) && TryGetFloat(dict, "Y", out var y))
                {
                    point = new Point2f(x, y);
                    return true;
                }

                error = "对象点缺少 X 或 Y 字段。";
                return false;

            case JsonElement element:
                return TryParsePoint(element, out point, out error);

            default:
                error = $"不支持的点类型: {raw.GetType().Name}";
                return false;
        }
    }

    private static bool TryParsePoint(JsonElement element, out Point2f point, out string error)
    {
        point = default;
        error = string.Empty;
        if (element.ValueKind == JsonValueKind.Array && element.GetArrayLength() >= 2)
        {
            if (!TryParseElementAsFloat(element[0], out var x, out var xError))
            {
                error = $"X {xError}";
                return false;
            }

            if (!TryParseElementAsFloat(element[1], out var y, out var yError))
            {
                error = $"Y {yError}";
                return false;
            }

            point = new Point2f(x, y);
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (!TryGetPropertyAsFloat(element, out var x, out var xError, "x", "X"))
            {
                error = $"X {xError}";
                return false;
            }

            if (!TryGetPropertyAsFloat(element, out var y, out var yError, "y", "Y"))
            {
                error = $"Y {yError}";
                return false;
            }

            point = new Point2f(x, y);
            return true;
        }

        error = "必须是 [x,y] 数组或 {x,y} 对象。";
        return false;
    }

    private static bool TryParseElementAsFloat(JsonElement element, out float value, out string error)
    {
        value = 0f;
        error = string.Empty;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                var parsed = element.GetSingle();
                if (!float.IsFinite(parsed))
                {
                    error = "必须是有限数值。";
                    return false;
                }

                value = parsed;
                return true;
            case JsonValueKind.String:
                if (float.TryParse(element.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var fromString) &&
                    float.IsFinite(fromString))
                {
                    value = fromString;
                    return true;
                }

                error = "必须是有效数字。";
                return false;
            default:
                error = "必须是数字或数字字符串。";
                return false;
        }
    }

    private static bool TryGetPropertyAsFloat(JsonElement obj, out float value, out string error, params string[] names)
    {
        value = 0f;
        error = "字段缺失。";
        foreach (var name in names)
        {
            if (!obj.TryGetProperty(name, out var propertyValue))
            {
                continue;
            }

            return TryParseElementAsFloat(propertyValue, out value, out error);
        }

        return false;
    }

    private static bool TryEnsureNonDegenerateQuadrilateral(Point2f[] points, string label, out string? error)
    {
        error = null;
        if (points.Length < 4)
        {
            error = $"{label} 至少需要 4 个点。";
            return false;
        }

        var uniqueCount = points
            .Select(p => $"{p.X:F6},{p.Y:F6}")
            .Distinct(StringComparer.Ordinal)
            .Count();
        if (uniqueCount < 4)
        {
            error = $"{label} 包含重复点，无法构建透视变换。";
            return false;
        }

        var sample = points.Take(4).ToArray();
        var maxTriangleArea = ComputeMaxTriangleArea(sample);
        if (maxTriangleArea <= 1e-6)
        {
            error = $"{label} 几何退化（点集共线或面积近零）。";
            return false;
        }

        return true;
    }

    private static double ComputeMaxTriangleArea(IReadOnlyList<Point2f> points)
    {
        var maxArea = 0.0;
        for (var i = 0; i < points.Count - 2; i++)
        {
            for (var j = i + 1; j < points.Count - 1; j++)
            {
                for (var k = j + 1; k < points.Count; k++)
                {
                    var area = Math.Abs(ComputeTriangleTwiceArea(points[i], points[j], points[k])) * 0.5;
                    if (area > maxArea)
                    {
                        maxArea = area;
                    }
                }
            }
        }

        return maxArea;
    }

    private static double ComputeTriangleTwiceArea(Point2f a, Point2f b, Point2f c)
    {
        return (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
    }

    private static bool TryValidatePerspectiveMatrix(Mat matrix, out string error)
    {
        error = string.Empty;
        if (matrix.Empty() || matrix.Rows != 3 || matrix.Cols != 3)
        {
            error = "Perspective matrix is invalid.";
            return false;
        }

        for (var row = 0; row < 3; row++)
        {
            for (var col = 0; col < 3; col++)
            {
                var value = matrix.At<double>(row, col);
                if (!double.IsFinite(value))
                {
                    error = "Perspective matrix contains non-finite values.";
                    return false;
                }
            }
        }

        var determinant = Cv2.Determinant(matrix);
        if (!double.IsFinite(determinant) || Math.Abs(determinant) <= 1e-12)
        {
            error = "Perspective matrix is singular or near-singular.";
            return false;
        }

        return true;
    }

    private static bool TryGetFloat(IDictionary<string, object> dict, string key, out float value)
    {
        value = 0f;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            float f => (value = f) == f,
            double d => (value = (float)d) == (float)d,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => float.TryParse(raw.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
        };
    }
}
