using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "N点标定",
    Description = "基于全部点对鲁棒估计仿射或单应性标定模型。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "n-point",
    Keywords = new[] { "n-point", "affine", "homography", "calibration", "ransac" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于 RANSAC 与全内点重拟合的二维 N 点仿射/透视标定",
    CoreApi = "NPointCalibrationSolver.Solve (Cv2.EstimateAffine2D / Cv2.FindHomography + RANSAC)",
    ImplementationStrategy = "解析 JSON 或集合形式的图像-世界坐标点对（支持 Enabled 开关过滤），校验源点与目标点非共线几何退化；在 Affine（至少 3 对点，6 自由度）或 Perspective（至少 4 对点，8 自由度单应性）模式下利用 RANSAC 剔除误匹配点对并基于内点集精确重求解，结合最大允许重投影误差、最小内点数及内点率门禁输出 PlanarTransform2D 类型的 CalibrationBundleV2。",
    TimeComplexity = "O(I * N)（I 为 RANSAC 实际迭代次数，N 为输入标定点对数量）",
    TypicalLatency = "< 2 ms（常规 9 点、12 点或数十点标定求解）",
    SpaceComplexity = "O(N)（无输入图像时）或 O(W*H + N)（传入图像叠加绘制标定点时）",
    SuitableUseCases = new[] { "经典九点标定、十二点标定等二维平面相机与机械手/XY 平台之间的像素到物理坐标映射标定。", "相机存在明显倾斜安装角度需采用 Perspective 透视单应矩阵补偿平面透视形变的引导场景。" },
    UnsuitableUseCases = new[] { "标定点呈近似共线排列或集中于极小局部区域的退化点集。", "待测目标不在同一标定工作平面（存在显著高度 Z 变化）的三维场景。" },
    KnownLimitations = new[] { "Affine 模式至少需要 3 对非共线有效点，Perspective 模式至少需要 4 对非共线有效点。", "本身不拟合镜头非线性径向畸变，广角或大畸变镜头需先经过 Undistort 去畸变后再提取标定点。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选参考图像；连入时将在克隆图像上叠加绘制所有参与标定的图像坐标点位置与序号。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "PlanarTransform2D 类型（Affine 或 Homography 模型）的 CalibrationBundleV2 JSON 字符串。")]
[OutputPort("ReprojectionError", "重投影误差", PortDataType.Float, Description = "主重投影误差指标（等同于内点平均重投影误差，单位由 CalibrationUnit 指定，默认 mm）。")]
[OutputPort("MeanReprojectionError", "平均重投影误差", PortDataType.Float, Description = "当前统计口径（默认 Inlier 内点集）下的平均物理重投影误差。")]
[OutputPort("MaxReprojectionError", "最大重投影误差", PortDataType.Float, Description = "当前统计口径（默认 Inlier 内点集）下的最大单点物理重投影误差。")]
[OutputPort("InlierMeanReprojectionError", "内点平均误差", PortDataType.Float, Description = "经 RANSAC 筛选保留的所有内点样本在目标物理坐标系下的平均重投影残差。")]
[OutputPort("InlierMaxReprojectionError", "内点最大误差", PortDataType.Float, Description = "经 RANSAC 筛选保留的所有内点样本在目标物理坐标系下的最大单点重投影残差。")]
[OutputPort("AllSampleMeanReprojectionError", "全样本平均误差", PortDataType.Float, Description = "包含被剔除离群点在内的全部输入有效点对的平均物理重投影误差。")]
[OutputPort("AllSampleMaxReprojectionError", "全样本最大误差", PortDataType.Float, Description = "包含被剔除离群点在内的全部输入有效点对的最大单点物理重投影误差。")]
[OutputPort("ReprojectionErrorScope", "误差统计范围", PortDataType.String, Description = "主重投影误差端口所采用的样本统计范围标识（固定输出 Inlier）。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的二维平面标定资产标识符，用于工程级标定资产归档。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否配置了资产 ID 且标定内容有效，可注册为候选标定资产。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 哈希摘要。")]
[OperatorParam("CalibrationMode", "Calibration Mode", "enum", DefaultValue = "Affine", Options = new[] { "Affine|仿射变换", "Perspective|透视单应变换" }, Description = "二维变换模型：Affine 求解 6 自由度仿射矩阵（需>=3点，适合相机正视平面）；Perspective 求解 8 自由度单应矩阵（需>=4点，适合倾斜视角）。")]
[OperatorParam("PointPairs", "Point Pairs", "string", DefaultValue = "", Description = "图像像素与物理世界坐标点对集合（JSON 数组，支持 ImageX/ImageY/WorldX/WorldY 或 PixelX/PixelY/PhysicalX/PhysicalY 字段及 Enabled 开关）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", Description = "可选的标定资产唯一标识字符串，用于输出候选资产标记与内容哈希。")]
[OperatorParam("RansacReprojectionThreshold", "RANSAC Reprojection Threshold", "double", DefaultValue = 3.0, Min = 0.000001, Max = 100000.0, Description = "RANSAC 内点判定的最大重投影残差阈值（单位与 CalibrationUnit 一致，默认 3.0 mm），超出该阈值的点对视为离群点。")]
[OperatorParam("RansacMaxIterations", "RANSAC Max Iterations", "int", DefaultValue = 3000, Min = 1, Max = 100000, Description = "RANSAC 随机采样一致性搜索的最大迭代次数上限（1~100000，默认 3000）。")]
[OperatorParam("RansacConfidence", "RANSAC Confidence", "double", DefaultValue = 0.995, Min = 0.001, Max = 0.999999, Description = "RANSAC 期望采样到全内点子集的置信度概率（0.001~0.999999，默认 0.995）。")]
[OperatorParam("MaxAcceptedReprojectionError", "Max Accepted Reprojection Error", "double", DefaultValue = 3.0, Min = 0.0, Max = 100000.0, Description = "标定质量验收门禁允许的最大内点重投影误差上限（单位同 CalibrationUnit，默认 3.0）；超过则 Accepted 置为 false。")]
[OperatorParam("MinInlierCount", "Minimum Inlier Count", "int", DefaultValue = 0, Min = 0, Max = 1000000, Description = "质量验收要求的最少内点数量；设为 0 时自动采用当前模型的最小几何点数（仿射 3 点，透视 4 点）。")]
[OperatorParam("MinInlierRatio", "Minimum Inlier Ratio", "double", DefaultValue = 0.5, Min = 0.0, Max = 1.0, Description = "质量验收要求的最小内点占总有效点对比例（0.0~1.0，默认 0.5）；低于该比例时拒绝通过门禁。")]
[OperatorParam("CalibrationUnit", "Calibration Unit", "string", DefaultValue = "mm", Description = "目标世界坐标系的物理长度单位符号（默认 mm），写入 CalibrationBundleV2 供下游坐标转换统一量纲契约。")]
public class NPointCalibrationOperator : OperatorBase
{
    private const double DefaultRansacReprojectionThreshold = 3.0;
    private const int DefaultRansacMaxIterations = 3000;
    private const double DefaultRansacConfidence = 0.995;
    private const double DefaultMaxAcceptedReprojectionError = 3.0;
    private const double DefaultMinInlierRatio = 0.5;
    private readonly NPointCalibrationSolver _solver = new();

    public override OperatorType OperatorType => OperatorType.NPointCalibration;

    public NPointCalibrationOperator(ILogger<NPointCalibrationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var mode = GetStringParam(@operator, "CalibrationMode", "Affine");
        var pointPairsRaw = ResolvePointPairsRaw(@operator, inputs);

        if (!TryParsePointPairs(pointPairsRaw, out var pointPairs) || pointPairs.Count == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PointPairs is required and must be valid JSON or list data."));
        }

        if (!TryResolveMode(mode, out var calibrationMode))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("CalibrationMode must be Affine or Perspective."));
        }

        var requiredCount = GetRequiredPointCount(calibrationMode);
        if (pointPairs.Count < requiredCount)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"{mode} mode requires at least {requiredCount} point pairs."));
        }

        var options = ResolveCalibrationOptions(@operator, requiredCount);
        var result = _solver.Solve(new NPointCalibrationRequest(calibrationMode, pointPairs, options));
        if (!result.Success)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(result.ErrorMessage));
        }

        return Task.FromResult(BuildSuccessOutput(@operator, inputs, pointPairs, result, options));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "CalibrationMode", "Affine");
        if (!mode.Equals("Affine", StringComparison.OrdinalIgnoreCase) &&
            !mode.Equals("Perspective", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("CalibrationMode must be Affine or Perspective.");
        }

        var pointPairsRaw = ResolvePointPairsRaw(@operator, null);
        if (IsPointPairsRawEmpty(pointPairsRaw))
        {
            return ValidationResult.Valid();
        }

        if (!TryParsePointPairs(pointPairsRaw, out var pointPairs))
        {
            return ValidationResult.Invalid("PointPairs is not valid JSON/list format.");
        }

        if (!TryResolveMode(mode, out var calibrationMode))
        {
            return ValidationResult.Invalid("CalibrationMode must be Affine or Perspective.");
        }

        var requiredCount = GetRequiredPointCount(calibrationMode);
        if (pointPairs.Count < requiredCount)
        {
            return ValidationResult.Invalid($"{mode} mode requires at least {requiredCount} point pairs.");
        }

        var srcPoints = pointPairs.Select(p => new Point2d(p.ImagePoint.X, p.ImagePoint.Y)).ToArray();
        if (!NPointCalibrationSolver.TryValidatePointSet(srcPoints, requiredCount, "ImagePoint", out var sourceValidationError))
        {
            return ValidationResult.Invalid(sourceValidationError ?? "ImagePoint set is invalid.");
        }

        var dstPoints = pointPairs.Select(p => new Point2d(p.WorldPoint.X, p.WorldPoint.Y)).ToArray();
        if (!NPointCalibrationSolver.TryValidatePointSet(dstPoints, requiredCount, "WorldPoint", out var targetValidationError))
        {
            return ValidationResult.Invalid(targetValidationError ?? "WorldPoint set is invalid.");
        }

        var config = ResolveCalibrationOptions(@operator, requiredCount);
        if (config.RansacReprojectionThreshold <= 0 || !double.IsFinite(config.RansacReprojectionThreshold))
        {
            return ValidationResult.Invalid("RansacReprojectionThreshold must be a positive finite number.");
        }

        if (config.RansacMaxIterations < 1)
        {
            return ValidationResult.Invalid("RansacMaxIterations must be at least 1.");
        }

        if (config.RansacConfidence <= 0 || config.RansacConfidence >= 1 || !double.IsFinite(config.RansacConfidence))
        {
            return ValidationResult.Invalid("RansacConfidence must be greater than 0 and less than 1.");
        }

        if (config.MaxAcceptedReprojectionError < 0 || !double.IsFinite(config.MaxAcceptedReprojectionError))
        {
            return ValidationResult.Invalid("MaxAcceptedReprojectionError must be a non-negative finite number.");
        }

        if (config.MinInlierRatio < 0 || config.MinInlierRatio > 1 || !double.IsFinite(config.MinInlierRatio))
        {
            return ValidationResult.Invalid("MinInlierRatio must be between 0 and 1.");
        }

        if (string.IsNullOrWhiteSpace(config.CalibrationUnit))
        {
            return ValidationResult.Invalid("CalibrationUnit must not be empty.");
        }

        return ValidationResult.Valid();
    }

    private OperatorExecutionOutput BuildSuccessOutput(
        Operator @operator,
        Dictionary<string, object>? inputs,
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        NPointCalibrationResult result,
        NPointCalibrationOptions options)
    {
        var bundle = result.Bundle;
        var errorStats = result.ErrorStats;
        var calibrationJson = CalibrationBundleV2Json.Serialize(bundle);

        var resultData = new Dictionary<string, object>
        {
            ["CalibrationData"] = calibrationJson,
            ["CalibrationBundle"] = bundle,
            ["ReprojectionError"] = errorStats.MeanError,
            ["MaxReprojectionError"] = errorStats.MaxError,
            ["MeanReprojectionError"] = errorStats.MeanError,
            ["InlierMeanReprojectionError"] = errorStats.InlierMeanError,
            ["InlierMaxReprojectionError"] = errorStats.InlierMaxError,
            ["AllSampleMeanReprojectionError"] = errorStats.AllSampleMeanError,
            ["AllSampleMaxReprojectionError"] = errorStats.AllSampleMaxError,
            ["ReprojectionErrorScope"] = "Inlier",
            ["InlierCount"] = errorStats.InlierCount,
            ["TotalSampleCount"] = pointPairs.Count,
            ["InlierRatio"] = errorStats.InlierRatio,
            ["Accepted"] = bundle.Quality.Accepted,
            ["RansacReprojectionThreshold"] = options.RansacReprojectionThreshold,
            ["RansacMaxIterations"] = options.RansacMaxIterations,
            ["RansacConfidence"] = options.RansacConfidence,
            ["MaxAcceptedReprojectionError"] = options.MaxAcceptedReprojectionError,
            ["MinInlierCount"] = options.MinInlierCount,
            ["MinInlierRatio"] = options.MinInlierRatio,
            ["ReprojectionErrorUnit"] = options.CalibrationUnit,
            ["CalibrationUnit"] = options.CalibrationUnit
        };
        CalibrationAssetCandidateOutput.AddTo(
            resultData,
            GetStringParam(@operator, "CalibrationAssetId", string.Empty),
            calibrationJson);


        if (TryGetInputImage(inputs, out var imageWrapper) && imageWrapper != null)
        {
            var src = imageWrapper.GetMat();
            if (!src.Empty())
            {
                var resultImage = src.Clone();
                DrawCalibrationPoints(resultImage, pointPairs);
                return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, resultData));
            }
        }

        return OperatorExecutionOutput.Success(resultData);
    }

    private NPointCalibrationOptions ResolveCalibrationOptions(Operator @operator, int requiredPointCount)
    {
        var configuredMinInlierCount = GetIntParam(@operator, "MinInlierCount", 0, 0, 1000000);
        var minInlierCount = configuredMinInlierCount <= 0
            ? requiredPointCount
            : configuredMinInlierCount;

        return new NPointCalibrationOptions(
            GetDoubleParam(@operator, "RansacReprojectionThreshold", DefaultRansacReprojectionThreshold, 0.000001, 100000.0),
            GetIntParam(@operator, "RansacMaxIterations", DefaultRansacMaxIterations, 1, 100000),
            GetDoubleParam(@operator, "RansacConfidence", DefaultRansacConfidence, 0.001, 0.999999),
            GetDoubleParam(@operator, "MaxAcceptedReprojectionError", DefaultMaxAcceptedReprojectionError, 0.0, 100000.0),
            minInlierCount,
            GetDoubleParam(@operator, "MinInlierRatio", DefaultMinInlierRatio, 0.0, 1.0),
            NormalizeCalibrationUnit(GetStringParam(@operator, "CalibrationUnit", "mm")),
            nameof(NPointCalibrationOperator));
    }

    private static bool TryResolveMode(string mode, out NPointCalibrationMode calibrationMode)
    {
        if (mode.Equals("Perspective", StringComparison.OrdinalIgnoreCase))
        {
            calibrationMode = NPointCalibrationMode.Perspective;
            return true;
        }

        if (mode.Equals("Affine", StringComparison.OrdinalIgnoreCase))
        {
            calibrationMode = NPointCalibrationMode.Affine;
            return true;
        }

        calibrationMode = NPointCalibrationMode.Affine;
        return false;
    }

    private static int GetRequiredPointCount(NPointCalibrationMode mode)
    {
        return mode == NPointCalibrationMode.Perspective ? 4 : 3;
    }

    private static string NormalizeCalibrationUnit(string rawUnit)
    {
        return string.IsNullOrWhiteSpace(rawUnit)
            ? "mm"
            : rawUnit.Trim();
    }

    private static object? ResolvePointPairsRaw(Operator @operator, Dictionary<string, object>? inputs)
    {
        if (inputs != null && inputs.TryGetValue("PointPairs", out var pairObj) && pairObj != null)
        {
            return pairObj;
        }

        return @operator.Parameters.FirstOrDefault(p =>
                   p.Name.Equals("PointPairs", StringComparison.OrdinalIgnoreCase))
               ?.Value;
    }

    private static bool IsPointPairsRawEmpty(object? raw)
    {
        return raw == null || raw is string text && string.IsNullOrWhiteSpace(text);
    }

    private static bool TryParsePointPairs(object? raw, out List<NPointCalibrationPointPair> pointPairs)
    {
        pointPairs = new List<NPointCalibrationPointPair>();
        if (raw == null)
        {
            return false;
        }

        if (raw is string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return false;
                }

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (TryParsePointPair(item, out var pair))
                    {
                        pointPairs.Add(pair);
                    }
                }

                return pointPairs.Count > 0;
            }
            catch
            {
                return false;
            }
        }

        if (raw is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (TryParsePointPair(item, out var pair))
                {
                    pointPairs.Add(pair);
                }
            }

            return pointPairs.Count > 0;
        }

        return false;
    }

    private static bool TryParsePointPair(object? raw, out NPointCalibrationPointPair pair)
    {
        pair = default;
        if (raw == null)
        {
            return false;
        }

        if (raw is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (IsPointPairDisabled(element))
            {
                return false;
            }

            if (TryGetNumberProperty(element, "ImageX", out var imageX) &&
                TryGetNumberProperty(element, "ImageY", out var imageY) &&
                TryGetNumberProperty(element, "WorldX", out var worldX) &&
                TryGetNumberProperty(element, "WorldY", out var worldY))
            {
                pair = new NPointCalibrationPointPair(new Position(imageX, imageY), new Position(worldX, worldY));
                return true;
            }

            if (TryGetNestedPoint(element, "ImagePoint", out var imagePoint) &&
                TryGetNestedPoint(element, "WorldPoint", out var worldPoint))
            {
                pair = new NPointCalibrationPointPair(imagePoint, worldPoint);
                return true;
            }

            if (TryGetNumberProperty(element, "PixelX", out imageX) &&
                TryGetNumberProperty(element, "PixelY", out imageY) &&
                TryGetNumberProperty(element, "PhysicalX", out worldX) &&
                TryGetNumberProperty(element, "PhysicalY", out worldY))
            {
                pair = new NPointCalibrationPointPair(new Position(imageX, imageY), new Position(worldX, worldY));
                return true;
            }

            return false;
        }

        if (raw is IDictionary<string, object> dict)
        {
            if (IsPointPairDisabled(dict))
            {
                return false;
            }

            if (TryGetDouble(dict, "ImageX", out var imageX) &&
                TryGetDouble(dict, "ImageY", out var imageY) &&
                TryGetDouble(dict, "WorldX", out var worldX) &&
                TryGetDouble(dict, "WorldY", out var worldY))
            {
                pair = new NPointCalibrationPointPair(new Position(imageX, imageY), new Position(worldX, worldY));
                return true;
            }

            if (dict.TryGetValue("ImagePoint", out var imagePointObj) &&
                dict.TryGetValue("WorldPoint", out var worldPointObj) &&
                TryParsePoint(imagePointObj, out var imagePoint) &&
                TryParsePoint(worldPointObj, out var worldPoint))
            {
                pair = new NPointCalibrationPointPair(imagePoint, worldPoint);
                return true;
            }

            return false;
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(
                    entry => entry.Key!.ToString() ?? string.Empty,
                    entry => entry.Value ?? 0.0,
                    StringComparer.OrdinalIgnoreCase);
            return TryParsePointPair(normalized, out pair);
        }

        return false;
    }

    private static bool IsPointPairDisabled(JsonElement element)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.False => true,
                JsonValueKind.True => false,
                JsonValueKind.String => bool.TryParse(property.Value.GetString(), out var enabled) && !enabled,
                JsonValueKind.Number => property.Value.TryGetDouble(out var number) && Math.Abs(number) <= double.Epsilon,
                _ => false
            };
        }

        return false;
    }

    private static bool IsPointPairDisabled(IDictionary<string, object> dict)
    {
        if (!dict.TryGetValue("Enabled", out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            bool enabled => !enabled,
            string text => bool.TryParse(text, out var enabled) && !enabled,
            int number => number == 0,
            long number => number == 0,
            double number => Math.Abs(number) <= double.Epsilon,
            float number => Math.Abs(number) <= float.Epsilon,
            _ => false
        };
    }

    private static bool TryGetNumberProperty(JsonElement obj, string propertyName, out double value)
    {
        value = 0;
        foreach (var property in obj.EnumerateObject())
        {
            if (!property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Number)
            {
                return property.Value.TryGetDouble(out value);
            }

            if (property.Value.ValueKind == JsonValueKind.String &&
                double.TryParse(property.Value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }

            return false;
        }

        return false;
    }

    private static bool TryGetNestedPoint(JsonElement parent, string name, out Position point)
    {
        point = new Position(0, 0);
        foreach (var property in parent.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return TryParsePoint(property.Value, out point);
        }

        return false;
    }

    private static bool TryParsePoint(object? raw, out Position point)
    {
        point = new Position(0, 0);
        if (raw == null)
        {
            return false;
        }

        if (raw is Position position)
        {
            point = position;
            return true;
        }

        if (raw is JsonElement element)
        {
            if (TryGetNumberProperty(element, "X", out var x) && TryGetNumberProperty(element, "Y", out var y))
            {
                point = new Position(x, y);
                return true;
            }

            return false;
        }

        if (raw is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var dx) &&
            TryGetDouble(dict, "Y", out var dy))
        {
            point = new Position(dx, dy);
            return true;
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(
                    entry => entry.Key!.ToString() ?? string.Empty,
                    entry => entry.Value ?? 0.0,
                    StringComparer.OrdinalIgnoreCase);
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
            _ => double.TryParse(raw.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
        };
    }

    private static void DrawCalibrationPoints(Mat image, IReadOnlyList<NPointCalibrationPointPair> pointPairs)
    {
        for (var i = 0; i < pointPairs.Count; i++)
        {
            var x = (int)Math.Round(pointPairs[i].ImagePoint.X);
            var y = (int)Math.Round(pointPairs[i].ImagePoint.Y);
            Cv2.Circle(image, new Point(x, y), 4, new Scalar(0, 255, 0), -1);
            Cv2.PutText(
                image,
                (i + 1).ToString(CultureInfo.InvariantCulture),
                new Point(x + 6, y - 6),
                HersheyFonts.HersheySimplex,
                0.5,
                new Scalar(0, 255, 255),
                1);
        }
    }
}
