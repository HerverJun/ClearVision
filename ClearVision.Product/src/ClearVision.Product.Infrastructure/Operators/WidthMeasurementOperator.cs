// WidthMeasurementOperator.cs
// 宽度测量算子
// 基于边缘或线段测量目标宽度参数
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

/// <summary>
/// Measures width between two approximately parallel edges/lines using multi-scan subpixel calipers
/// and robust MAD outlier rejection.
/// </summary>
[OperatorMeta(
    DisplayName = "宽度测量",
    Description = "沿平行边缘或参考直线执行多扫描亚像素卡尺测宽，并支持 MAD 鲁棒离群剔除。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "ruler",
    Keywords = new[] { "width", "thickness", "gap", "distance" }
)]
[AlgorithmInfo(
    Name = "双参考线引导的多截面物理空间高斯导数卡尺测宽与跨扫描一致性配对",
    CoreApi = "WidthMeasurementCore（BuildReferenceScanPairs / DetectPhysicalStepEdges / SelectConsistentEdgePairsAcrossScans / ComputeSummary 多扫描一致性测宽）, IndustrialCaliperKernel.SampleBandProfile, Cv2.Canny/HoughLinesP",
    ImplementationStrategy = "由外部 Line1/Line2 或 Canny+HoughLinesP 自动平行线配对建立两侧参考边界，沿重叠跨度均布 10~256 条正交或指定角度卡尺扫描带；每条剖面在物理像素空间执行一维高斯导数阶跃边缘亚像素定位（σ=1.1 px），跨全体扫描线联合锚点先验筛选极性与位置一致的边缘对，最后经带 0.25 px 量化下限保护（保持 50% 崩溃点）的 MAD 鲁棒离群剔除统计均值、极值、P95 与标准差。",
    TimeComplexity = "ManualLines 模式为 O(K * S * T + K * E^2)（K 为扫描线数，S 为剖面采样数，T 为条带厚度，E 为候选边缘数）；AutoEdge 模式附加 O(W*H)",
    TypicalLatency = "ManualLines（24 条扫描线）约 0.5~2.5 ms；AutoEdge 含 2MP 图像平行线检测约 3~10 ms",
    SpaceComplexity = "O(W*H + K*S)（灰度/结果可视化图像及多扫描剖面与边缘候选缓冲）",
    SuitableUseCases = new[]
    {
        "胶路宽度、PCB 铜箔走线宽度、带材厚度、机械凹槽及引脚宽度的多截面亚像素统计测量。",
        "边缘局部存在毛刺、脏污或缺口，需依赖跨扫描线一致性配对与 MAD 鲁棒离群剔除获取稳健平均宽度及最小/最大极值的质检场景。"
    },
    UnsuitableUseCases = new[]
    {
        "复杂多直线背景中不加 ROI 约束直接运行 AutoEdge 模式（HoughLinesP 可能误配背景平行结构，生产流程推荐由上游提供 Line1/Line2 使用 ManualLines）。",
        "被测宽度小于 2 px 或参考线段重叠跨度短于 4 px 的极细微结构。"
    },
    KnownLimitations = new[]
    {
        "AutoEdge 模式仅匹配夹角不超过 10°、间距不小于 2 px 且霍夫线段长度不低于 50 px 的平行线对；短边缘或大锥度目标请改用 ManualLines 模式。",
        "Custom 自定义角度模式下若横截角度与参考边界近似平行导致无法跨越双线，将因无法生成有效参考扫描对而返回 NoFeature 失败。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(WidthMeasurementCore))]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行多扫描亚像素卡尺宽度测量的输入图像（支持单通道灰度图及 BGR/BGRA 彩色图像）。")]
[InputPort("Line1", "直线 1", PortDataType.LineData, IsRequired = false, Description = "ManualLines 模式下定义被测目标第一侧参考边界的直线（LineData 或含端点坐标的字典，单位 px）。")]
[InputPort("Line2", "直线 2", PortDataType.LineData, IsRequired = false, Description = "ManualLines 模式下定义被测目标第二侧参考边界的直线（LineData 或含端点坐标的字典，单位 px）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了两侧参考线、抽样亚像素卡尺测宽连线及均值/最小/最大宽度标注的可视化图像。")]
[OutputPort("Width", "Width", PortDataType.Float, Description = "经可选 MAD 鲁棒离群剔除后的主测量平均像素宽度（px，与 MeanWidth 数值一致）。")]
[OutputPort("MeanWidth", "平均宽度", PortDataType.Float, Description = "所有保留有效扫描样本的算术平均像素宽度（px）。")]
[OutputPort("MinWidth", "最小宽度", PortDataType.Float, Description = "所有保留有效扫描样本中的最小像素宽度（px），可用于识别局部缩颈缺陷。")]
[OutputPort("MaxWidth", "最大宽度", PortDataType.Float, Description = "所有保留有效扫描样本中的最大像素宽度（px），可用于识别局部涨边或溢胶。")]
[OutputPort("P95Width", "P95 宽度", PortDataType.Float, Description = "保留有效宽度样本升序排列后的第 95 百分位像素宽度（px）。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "保留有效宽度样本的样本标准差（px），反映被测目标沿长度方向的宽度波动。")]
[OutputPort("ValidSampleRate", "有效样本率", PortDataType.Float, Description = "经亚像素优选与鲁棒离群剔除后保留的有效样本数占总扫描线数 MultiScanCount 的比例（范围 0~1）。")]
[OperatorParam("MeasureMode", "Measure Mode", "enum", DefaultValue = "AutoEdge", Options = new[] { "AutoEdge|自动平行线检测", "ManualLines|外部双参考线引导" }, Description = "参考边界来源模式：AutoEdge 自动从图像检出最优平行线段对，ManualLines 使用输入端口 Line1/Line2 引导扫描。")]
[OperatorParam("SampleCount", "Sample Count", "int", DefaultValue = 24, Min = 10, Max = 256, Description = "基准采样线数（兼容历史 NumSamples）；未显式配置 MultiScanCount 时作为实际扫描线数，并作为 MultiScanCount 的下界。")]
[OperatorParam("Direction", "Direction", "enum", DefaultValue = "Perpendicular", Options = new[] { "Perpendicular|正交法向测量", "Custom|自定义角度测量" }, Description = "多扫描卡尺线的测宽横截方向：Perpendicular 垂直于双参考线平均走向，Custom 按 CustomAngle 角度横截。")]
[OperatorParam("CustomAngle", "Custom Angle", "double", DefaultValue = 0.0, Min = -180.0, Max = 180.0, Description = "Direction 为 Custom 时多扫描卡尺线的横截角度（°，范围 -180°~180°）。")]
[OperatorParam("RobustMode", "Robust Mode", "bool", DefaultValue = true, Description = "是否对多扫描宽度序列启用保持 50% 崩溃点的 MAD 中位数绝对偏差鲁棒离群值剔除。")]
[OperatorParam("OutlierSigmaK", "Outlier Sigma K", "double", DefaultValue = 3.0, Min = 0.5, Max = 10.0, Description = "RobustMode 开启时判定异常宽度样本的鲁棒标准差 σ 倍数门限（范围 0.5~10.0，默认 3.0）。")]
[OperatorParam("MinValidSamples", "Min Valid Samples", "int", DefaultValue = 0, Min = 0, Max = 256, Description = "判定测宽成功所需的最少有效扫描样本数下限（0~256）；设为 0 表示不限制最少有效样本数。")]
[OperatorParam("MultiScanCount", "Multi Scan Count", "int", DefaultValue = 24, Min = 10, Max = 256, Description = "多扫描卡尺实际执行的总扫描线数，须大于等于 SampleCount。")]
[OperatorParameterRule("CustomAngle", DisabledWhenAll = new[] { "Direction!=Custom" }, HiddenWhenAll = new[] { "Direction!=Custom" }, IgnoredWhenAll = new[] { "Direction!=Custom" }, ReasonCode = "WIDTH_CUSTOM_ANGLE_ONLY_IN_CUSTOM_DIRECTION")]
[OperatorParameterRule("OutlierSigmaK", DisabledWhenAll = new[] { "RobustMode==false" }, HiddenWhenAll = new[] { "RobustMode==false" }, IgnoredWhenAll = new[] { "RobustMode==false" }, ReasonCode = "WIDTH_OUTLIER_SIGMA_ONLY_IN_ROBUST_MODE")]
public class WidthMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.WidthMeasurement;

    public WidthMeasurementOperator(ILogger<WidthMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var validation = ValidateParameters(@operator);
        if (!validation.IsValid)
        {
            var message = validation.Errors.Count > 0
                ? string.Join("; ", validation.Errors)
                : "Invalid width measurement parameters";
            return Task.FromResult(OperatorExecutionOutput.Failure(message));
        }

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var mode = GetStringParam(@operator, "MeasureMode", "AutoEdge");
        var scanConfig = WidthMeasurementCore.ResolveScanConfig(@operator);
        var direction = GetStringParam(@operator, "Direction", "Perpendicular");
        var customAngle = 0.0;
        if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            _ = WidthMeasurementCore.TryReadStrictDoubleParam(@operator, "CustomAngle", 0.0, out customAngle);
        }

        var robustMode = GetBoolParam(@operator, "RobustMode", true);
        var outlierSigmaK = 3.0;
        if (robustMode)
        {
            _ = WidthMeasurementCore.TryReadStrictDoubleParam(@operator, "OutlierSigmaK", 3.0, out outlierSigmaK);
        }

        _ = WidthMeasurementCore.TryReadStrictIntParam(@operator, "MinValidSamples", 0, out var minValidSamples);
        var sampleCount = scanConfig.SampleCount;
        var multiScanCount = scanConfig.MultiScanCount;

        using var gray = ConvertToGrayMat(src);

        LineData line1;
        LineData line2;

        if (mode.Equals("ManualLines", StringComparison.OrdinalIgnoreCase))
        {
            if (inputs == null ||
                !inputs.TryGetValue("Line1", out var line1Obj) || !TryParseLine(line1Obj, out line1) ||
                !inputs.TryGetValue("Line2", out var line2Obj) || !TryParseLine(line2Obj, out line2))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("ManualLines mode requires Line1 and Line2 inputs"));
            }
        }
        else
        {
            if (!TryDetectParallelLines(gray, out line1, out line2))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Unable to detect two parallel lines from image"));
            }
        }

        var measurements = BuildMeasurementSamples(
            gray,
            line1,
            line2,
            multiScanCount,
            direction,
            customAngle,
            cancellationToken);
        if (measurements.Count == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[NoFeature] No valid edge-backed width samples generated"));
        }

        var allWidths = new List<double>(measurements.Count);
        var refinedWidths = new List<double>(measurements.Count);
        foreach (var measurement in measurements)
        {
            allWidths.Add(measurement.Width);
            if (measurement.UsedSubpixel)
            {
                refinedWidths.Add(measurement.Width);
            }
        }

        var refinedSampleCount = refinedWidths.Count;
        var preferredWidths = refinedSampleCount > 0 ? refinedWidths : allWidths;

        if (minValidSamples > 0 && preferredWidths.Count < minValidSamples)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"[NoFeature] Valid sample count {preferredWidths.Count} is below MinValidSamples {minValidSamples}"));
        }

        var summary = WidthMeasurementCore.ComputeSummary(
            preferredWidths,
            multiScanCount,
            robustMode,
            outlierSigmaK);
        if (summary.ValidSampleCount == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[NoFeature] No width samples remained after robust filtering"));
        }

        if (minValidSamples > 0 && summary.ValidSampleCount < minValidSamples)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"[NoFeature] Robust valid sample count {summary.ValidSampleCount} is below MinValidSamples {minValidSamples}"));
        }

        var resultImage = src.Clone();
        DrawMeasurementOverlay(resultImage, line1, line2, measurements, summary.MeanWidth, summary.MinWidth, summary.MaxWidth);

        var output = CreateImageOutput(resultImage, "ImageWidth", "ImageHeight", new Dictionary<string, object>
        {
            { "Width", summary.MeanWidth },
            { "MeanWidth", summary.MeanWidth },
            { "MinWidth", summary.MinWidth },
            { "MaxWidth", summary.MaxWidth },
            { "P95Width", summary.P95Width },
            { "StdDev", summary.StdDev },
            { "ValidSampleRate", summary.ValidSampleRate },
            { "Direction", direction },
            { "RefinedSampleCount", refinedSampleCount },
            { "SampleCount", sampleCount },
            { "MultiScanCount", multiScanCount },
            { "ExecutedScanCount", measurements.Count },
            { "ValidSampleCount", summary.ValidSampleCount },
            { "RobustMode", robustMode },
            { "OutlierSigmaK", outlierSigmaK },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", summary.Confidence },
            { "UncertaintyPx", summary.StdDev }
        });

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "MeasureMode", "AutoEdge");
        var scanConfig = WidthMeasurementCore.ResolveScanConfig(@operator);
        var direction = GetStringParam(@operator, "Direction", "Perpendicular");
        var robustMode = GetBoolParam(@operator, "RobustMode", true);

        var customAngle = 0.0;
        if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase) &&
            !WidthMeasurementCore.TryReadStrictDoubleParam(@operator, "CustomAngle", 0.0, out customAngle))
        {
            return ValidationResult.Invalid("CustomAngle must be a finite value within [-180.0, 180.0]");
        }

        var outlierSigmaK = 3.0;
        if (robustMode &&
            !WidthMeasurementCore.TryReadStrictDoubleParam(@operator, "OutlierSigmaK", 3.0, out outlierSigmaK))
        {
            return ValidationResult.Invalid($"OutlierSigmaK must be within [{WidthMeasurementCore.MinOutlierSigmaK:0.0}, {WidthMeasurementCore.MaxOutlierSigmaK:0.0}]");
        }

        if (!WidthMeasurementCore.TryReadStrictIntParam(@operator, "MinValidSamples", 0, out var minValidSamples))
        {
            return ValidationResult.Invalid($"MinValidSamples must be within [0, {WidthMeasurementCore.MaxScanCount}]");
        }

        return WidthMeasurementCore.ValidateParameters(
            mode,
            scanConfig,
            direction,
            customAngle,
            outlierSigmaK,
            minValidSamples);
    }

    private static Mat ConvertToGrayMat(Mat src)
    {
        if (src.Channels() == 1)
        {
            return new Mat(src, new Rect(0, 0, src.Width, src.Height));
        }

        var gray = new Mat();
        var conversion = src.Channels() == 4
            ? ColorConversionCodes.BGRA2GRAY
            : ColorConversionCodes.BGR2GRAY;
        Cv2.CvtColor(src, gray, conversion);
        return gray;
    }

    private static List<MeasurementSample> BuildMeasurementSamples(
        Mat gray,
        LineData line1,
        LineData line2,
        int numSamples,
        string direction,
        double customAngle,
        CancellationToken cancellationToken)
    {
        var referencePairs = WidthMeasurementCore.BuildReferenceScanPairs(
            line1,
            line2,
            numSamples,
            direction,
            customAngle);

        var validSegments = new List<(ReferenceScanPair Pair, CaliperScanSegment Segment)>(referencePairs.Count);
        var scanEdges = new List<IReadOnlyList<IndustrialCaliperEdge>>(referencePairs.Count);
        var expectedAnchors = new List<(double ExpectedStartPos, double ExpectedEndPos)>(referencePairs.Count);

        foreach (var referencePair in referencePairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WidthMeasurementCore.TryBuildCaliperScanSegment(
                    referencePair.ReferenceStart,
                    referencePair.ReferenceEnd,
                    out var segment))
            {
                continue;
            }

            var profile = IndustrialCaliperKernel.SampleBandProfile(
                gray,
                new Point2d(segment.ScanStart.X, segment.ScanStart.Y),
                new Point2d(segment.ScanEnd.X, segment.ScanEnd.Y),
                segment.AveragingThickness,
                segment.ProfileSampleCount,
                cancellationToken);

            var edges = WidthMeasurementCore.DetectPhysicalStepEdges(
                profile,
                segment.SamplePitchPx,
                cancellationToken: cancellationToken);
            if (edges.Count < 2)
            {
                continue;
            }

            validSegments.Add((referencePair, segment));
            scanEdges.Add(edges);
            expectedAnchors.Add((segment.ExpectedStartPos, segment.ExpectedEndPos));
        }

        var selectedPairs = WidthMeasurementCore.SelectConsistentEdgePairsAcrossScans(scanEdges, expectedAnchors);
        var measurements = new List<MeasurementSample>(validSegments.Count);
        for (var i = 0; i < validSegments.Count; i++)
        {
            if (!selectedPairs[i].HasValue)
            {
                continue;
            }

            var bestPair = selectedPairs[i]!.Value;
            var (referencePair, segment) = validSegments[i];
            var startEdge = IndustrialCaliperKernel.InterpolatePosition(
                segment.ScanStart,
                segment.ScanEnd,
                bestPair.First.Position,
                segment.ProfileSampleCount);
            var endEdge = IndustrialCaliperKernel.InterpolatePosition(
                segment.ScanStart,
                segment.ScanEnd,
                bestPair.Second.Position,
                segment.ProfileSampleCount);
            var width = WidthMeasurementCore.Distance(startEdge, endEdge);
            if (width <= 1e-6)
            {
                continue;
            }

            measurements.Add(new MeasurementSample(
                referencePair.ReferenceStart,
                referencePair.ReferenceEnd,
                startEdge,
                endEdge,
                width,
                true));
        }

        return measurements;
    }

    private static bool TryDetectParallelLines(Mat gray, out LineData line1, out LineData line2)
    {
        line1 = new LineData();
        line2 = new LineData();

        using var edges = new Mat();
        Cv2.Canny(gray, edges, 60, 160);

        var segments = Cv2.HoughLinesP(edges, 1, Math.PI / 180, 60, 50, 15);
        if (segments == null || segments.Length < 2)
        {
            return false;
        }

        var candidates = segments
            .Select(s => new LineData(s.P1.X, s.P1.Y, s.P2.X, s.P2.Y))
            .OrderByDescending(l => l.Length)
            .Take(24)
            .ToList();

        if (candidates.Count < 2)
        {
            return false;
        }

        var bestScore = double.MinValue;
        (LineData L1, LineData L2)? bestPair = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            for (var j = i + 1; j < candidates.Count; j++)
            {
                var a = candidates[i];
                var b = candidates[j];
                var angleDiff = WidthMeasurementCore.AngleDiffDeg(a.Angle, b.Angle);
                if (angleDiff > 10)
                {
                    continue;
                }

                var separation = WidthMeasurementCore.DistancePointToLine(a.MidX, a.MidY, b);
                if (separation < 2)
                {
                    continue;
                }

                var score = a.Length + b.Length + (separation * 0.5) - (angleDiff * 10);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPair = (a, b);
                }
            }
        }

        if (!bestPair.HasValue)
        {
            return false;
        }

        line1 = bestPair.Value.L1;
        line2 = bestPair.Value.L2;
        return true;
    }

    private static void DrawMeasurementOverlay(Mat image, LineData line1, LineData line2, IReadOnlyList<MeasurementSample> measurements, double mean, double min, double max)
    {
        Cv2.Line(image, new Point((int)line1.StartX, (int)line1.StartY), new Point((int)line1.EndX, (int)line1.EndY), new Scalar(0, 255, 0), 2);
        Cv2.Line(image, new Point((int)line2.StartX, (int)line2.StartY), new Point((int)line2.EndX, (int)line2.EndY), new Scalar(255, 200, 0), 2);

        var step = Math.Max(1, measurements.Count / 6);
        for (var i = 0; i < measurements.Count; i += step)
        {
            var sample = measurements[i];
            var start = sample.UsedSubpixel ? sample.StartEdge : sample.ReferenceStart;
            var end = sample.UsedSubpixel ? sample.EndEdge : sample.ReferenceEnd;
            var color = sample.UsedSubpixel ? new Scalar(0, 0, 255) : new Scalar(0, 165, 255);

            Cv2.Line(
                image,
                new Point((int)Math.Round(start.X), (int)Math.Round(start.Y)),
                new Point((int)Math.Round(end.X), (int)Math.Round(end.Y)),
                color,
                1);

            Cv2.Circle(image, new Point((int)Math.Round(start.X), (int)Math.Round(start.Y)), 2, color, -1);
            Cv2.Circle(image, new Point((int)Math.Round(end.X), (int)Math.Round(end.Y)), 2, color, -1);
        }

        Cv2.PutText(
            image,
            $"Width Mean:{mean:F2}px Min:{min:F2}px Max:{max:F2}px",
            new Point(8, 24),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
    }

    private static bool TryParseLine(object? obj, out LineData line)
    {
        line = new LineData();
        if (obj == null)
        {
            return false;
        }

        if (obj is LineData lineData)
        {
            line = lineData;
            return true;
        }

        if (obj is IDictionary<string, object> dict)
        {
            if (TryGetFloat(dict, "StartX", out var sx) &&
                TryGetFloat(dict, "StartY", out var sy) &&
                TryGetFloat(dict, "EndX", out var ex) &&
                TryGetFloat(dict, "EndY", out var ey))
            {
                line = new LineData(sx, sy, ex, ey);
                return true;
            }

            if (TryGetFloat(dict, "X1", out sx) &&
                TryGetFloat(dict, "Y1", out sy) &&
                TryGetFloat(dict, "X2", out ex) &&
                TryGetFloat(dict, "Y2", out ey))
            {
                line = new LineData(sx, sy, ex, ey);
                return true;
            }
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0f, StringComparer.OrdinalIgnoreCase);
            return TryParseLine(normalized, out line);
        }

        return false;
    }

    private static bool TryGetFloat(IDictionary<string, object> dict, string key, out float value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            float f => float.IsFinite(f) && (value = f) == f,
            double d => double.IsFinite(d) && (value = (float)d) == (float)d,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => float.TryParse(raw.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && float.IsFinite(value)
        };
    }

    private sealed record MeasurementSample(
        Position ReferenceStart,
        Position ReferenceEnd,
        Position StartEdge,
        Position EndEdge,
        double Width,
        bool UsedSubpixel);
}
