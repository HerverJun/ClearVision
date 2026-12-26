// GapMeasurementOperator.cs
// 间隙测量算子
// 计算目标边缘或轮廓之间的间隙距离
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
    DisplayName = "间隙测量",
    Description = "通过点或图像投影方式测量间距。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "gap",
    Keywords = new[] { "gap", "spacing", "pitch", "distance" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "点集主轴差分与多子带聚合投影卡尺间隙统计",
    CoreApi = "GapMeasurementCore, Cv2.Reduce (分段行/列均值投影), IndustrialCaliperKernel, MeasurementStatisticsHelper, OperatorImageDepthHelper",
    ImplementationStrategy = "支持双输入路径：当提供不少于 2 个特征点时，按指定方向或最大坐标跨度主轴排序并计算相邻正差分；当仅输入图像时，按 MultiScanCount 划分无重叠非空子带调用 Cv2.Reduce 聚合一维灰度剖面（Auto 下对比横纵投影方差择优），通过 IndustrialCaliperKernel 配对亮/暗条带边缘并择优选取方差更稳定的条带间净间隙（无配对时回退至亮/暗条带中心节距），最后执行上下界过滤、带量化下限保护的 MAD 鲁棒离群剔除及低对比度/过曝诊断。",
    TimeComplexity = "点集模式 O(P log P)（P 为输入点数）；图像投影模式 O(W*H + L log L)（L 为主轴像素长度）",
    TypicalLatency = "点集模式 < 0.2 ms；2MP 图像多子带投影模式约 1.5~5 ms",
    SpaceComplexity = "O(W*H + L)（灰度/可视化图像缓冲及一维聚合投影数组）",
    SuitableUseCases = new[]
    {
        "连接器排针、引脚阵列、光栅条纹或散热鳍片的周期性相邻间隙均值、P95 与一致性标准差统计。",
        "接收上游多目标定位点列表（Points），直接计算水平或垂直排布特征的相邻像素间距分布。"
    },
    UnsuitableUseCases = new[]
    {
        "目标呈显著任意倾斜角度（非水平/垂直对齐）且未经旋转校正的图像直投测距。",
        "视野内包含大面积复杂无关背景干扰、未裁剪至周期性目标局部区域的整图投影。"
    },
    KnownLimitations = new[]
    {
        "点集与图像投影均沿正交像素轴（水平 X 或垂直 Y）度量间距，倾斜排列目标会引入余弦投影偏差。",
        "图像模式下若条带边缘无法成对闭合，将自动回退为相邻亮/暗条带中心距（节距 Pitch）作为间隙估计。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(GapMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(GapMeasurementCore))]
[OperatorGenerationDependency(typeof(GapMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "图像多子带投影测距模式的输入图像，或在提供 Points 输入时作为可视化绘制底图（与 Points 至少提供一个）。")]
[InputPort("Points", "特征点列表", PortDataType.PointList, IsRequired = false, Description = "直接参与间距计算的特征点集合（IEnumerable<Position> 等，单位 px）；不少于 2 点时优先执行点集测距。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了排序点连线或投影边缘位置线及间隙统计摘要的可视化图像。")]
[OutputPort("Gaps", "间隙列表", PortDataType.Any, Description = "经范围过滤与鲁棒离群剔除后保留的有效相邻像素间隙列表（List<double>，单位 px）。")]
[OutputPort("MeanGap", "平均间隙", PortDataType.Float, Description = "所有有效间隙样本的算术平均值（px）。")]
[OutputPort("MinGap", "Min Gap", PortDataType.Float, Description = "所有有效间隙样本中的最小像素间距（px）。")]
[OutputPort("MaxGap", "Max Gap", PortDataType.Float, Description = "所有有效间隙样本中的最大像素间距（px）。")]
[OutputPort("P95Gap", "P95 间隙", PortDataType.Float, Description = "有效间隙样本升序排列后的第 95 百分位像素间距（px）。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "有效间隙样本的样本标准差（px），用于衡量多间隙排布的均匀度。")]
[OutputPort("ValidSampleRate", "有效样本率", PortDataType.Float, Description = "过滤与离群剔除后保留的有效间隙数占原始检出间隙数的比例（范围 0~1）。")]
[OutputPort("Count", "有效数量", PortDataType.Integer, Description = "最终保留的有效间隙样本数量。")]
[OperatorParam("Direction", "Direction", "enum", DefaultValue = "Auto", Options = new[] { "Horizontal|水平方向", "Vertical|垂直方向", "Auto|自动主轴" }, Description = "间隙度量与投影扫描方向；Auto 按点集最大跨度或横纵投影方差自动选择主轴。")]
[OperatorParam("MinGap", "Min Gap", "double", DefaultValue = 0.0, Min = 0.0, Max = 1000000.0, Description = "允许保留的最小像素间隙下界（px）；设为 0 表示不限制最小间隙。")]
[OperatorParam("MaxGap", "Max Gap", "double", DefaultValue = 0.0, Min = 0.0, Max = 1000000.0, Description = "允许保留的最大像素间隙上界（px）；设为 0 表示不限制最大间隙。")]
[OperatorParam("ExpectedCount", "Expected Count", "int", DefaultValue = 0, Min = 0, Max = 10000, Description = "最多截取保留的前 N 个间隙样本数量上限（0~10000）；设为 0 表示保留全部有效样本。")]
[OperatorParam("RobustMode", "Robust Mode", "bool", DefaultValue = true, Description = "是否启用 MAD 鲁棒离群间隙剔除，并在图像投影边缘检测中采用更稳健的高斯平滑（σ=1.6）。")]
[OperatorParam("OutlierSigmaK", "Outlier Sigma K", "double", DefaultValue = 3.0, Min = 0.5, Max = 10.0, Description = "RobustMode 开启时基于 MAD 鲁棒标准差（1.4826×MAD）剔除异常间隙的 σ 倍数阈值（0.5~10.0）。")]
[OperatorParam("MinValidSamples", "Min Valid Samples", "int", DefaultValue = 0, Min = 0, Max = 256, Description = "判定测量有效所需的最少间隙样本数门禁（0~256）；设为 0 表示不强制要求最少样本数。")]
[OperatorParam("MultiScanCount", "Multi Scan Count", "int", DefaultValue = 8, Min = 1, Max = 64, Description = "图像投影模式下沿正交方向划分平行子带分段投影求均值的条带数（1~64），用于平滑局部噪声。")]
[OperatorParameterRule("OutlierSigmaK", DisabledWhenAll = new[] { "RobustMode==false" }, HiddenWhenAll = new[] { "RobustMode==false" }, IgnoredWhenAll = new[] { "RobustMode==false" }, ReasonCode = "GAP_OUTLIER_SIGMA_ONLY_IN_ROBUST_MODE")]
public class GapMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GapMeasurement;

    public GapMeasurementOperator(ILogger<GapMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!GapMeasurementCore.TryNormalizeInputPorts(inputs, out var normalizeError))
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));

        if (!TryResolveParameters(@operator, out var config, out var validation))
        {
            var message = validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid gap measurement parameters";
            return Task.FromResult(OperatorExecutionOutput.Failure(message));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));

        if (!TryExtractPointList(inputs, out var points, out var pointError))
            return Task.FromResult(OperatorExecutionOutput.Failure(pointError!));

        List<double> rawGaps;
        var featurePositions = new List<double>();
        bool useHorizontal;
        var usedPointMode = false;
        Mat? visualSource = null;
        var diagnostics = GapDiagnostics.None;

        if (points.Count >= 2)
        {
            usedPointMode = true;
            useHorizontal = GapMeasurementCore.ResolveDirectionByPoints(config.Direction, points);
            rawGaps = GapMeasurementCore.ComputeGapsFromPoints(points, useHorizontal);

            if (TryGetInputImage(inputs, out var sourceImage) && sourceImage != null)
            {
                var src = sourceImage.GetMat();
                if (!src.Empty()) visualSource = src;
            }
        }
        else if (TryGetInputImage(inputs, out var imageWrapper) && imageWrapper != null)
        {
            var src = imageWrapper.GetMat();
            if (src.Empty())
                return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));

            visualSource = src;
            rawGaps = ComputeGapsFromImage(
                src, config.Direction, config.RobustMode, config.MultiScanCount,
                cancellationToken, out featurePositions, out useHorizontal, out diagnostics);
        }
        else
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Either Image or Points input is required"));
        }

        var summary = GapMeasurementCore.FilterAndSummarizeGaps(
            rawGaps, config.MinGap, config.MaxGap, config.ExpectedCount, config.RobustMode, config.OutlierSigmaK);

        if (config.MinValidSamples > 0 && summary.Count < config.MinValidSamples)
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"[NoFeature] Valid gap samples {summary.Count} are below MinValidSamples {config.MinValidSamples}"));

        if (summary.Count == 0 && diagnostics.LowContrast)
            return Task.FromResult(OperatorExecutionOutput.Failure("[LowContrast] Gap profile contrast is too low"));

        if (summary.Count == 0 && diagnostics.OverExposed)
            return Task.FromResult(OperatorExecutionOutput.Failure("[NoFeature] Overexposed scene suppressed stable peak detection"));

        var outputData = new Dictionary<string, object>
        {
            { "Gaps", summary.Gaps },
            { "MeanGap", summary.MeanGap },
            { "MinGap", summary.MinGap },
            { "MaxGap", summary.MaxGap },
            { "P95Gap", summary.P95Gap },
            { "StdDev", summary.StdDev },
            { "ValidSampleRate", summary.ValidSampleRate },
            { "Count", summary.Count },
            { "RawCount", summary.RawCount },
            { "RobustMode", config.RobustMode },
            { "OutlierSigmaK", config.OutlierSigmaK },
            { "MultiScanCount", config.MultiScanCount },
            { "StatusCode", summary.StatusCode },
            { "StatusMessage", summary.StatusMessage },
            { "Confidence", summary.Confidence },
            { "UncertaintyPx", summary.UncertaintyPx },
            { "LowContrast", diagnostics.LowContrast },
            { "OverExposed", diagnostics.OverExposed },
            { "WideBrightStripe", diagnostics.WideBrightStripe }
        };

        if (visualSource != null)
        {
            Mat? imageToDraw = null;
            try
            {
                imageToDraw = CreateVisualizationMat(visualSource);
                if (usedPointMode) DrawPointGaps(imageToDraw, points, useHorizontal);
                else DrawProjectionFeatures(imageToDraw, featurePositions, useHorizontal);

                DrawSafePutText(imageToDraw, $"Gap Count:{summary.Count} Mean:{summary.MeanGap:F2}px",
                    8, 24, 0.6, new Scalar(255, 255, 255), 2);

                var output = CreateImageOutput(imageToDraw, outputData);
                imageToDraw = null;
                return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
            finally
            {
                imageToDraw?.Dispose();
            }
        }

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        _ = TryResolveParameters(@operator, out _, out var validation);
        return validation;
    }

    private static bool TryResolveParameters(Operator @operator, out ResolvedGapParameters resolved, out ValidationResult validation)
    {
        resolved = default;

        if (!GapMeasurementCore.TryReadStrictStringParam(@operator, "Direction", "Auto", out var rawDirection))
        {
            validation = ValidationResult.Invalid("Direction must be Horizontal, Vertical or Auto");
            return false;
        }

        if (!GapMeasurementCore.TryReadStrictDoubleParam(@operator, "MinGap", 0.0, out var minGap) ||
            !GapMeasurementCore.TryReadStrictDoubleParam(@operator, "MaxGap", 0.0, out var maxGap))
        {
            validation = ValidationResult.Invalid("MinGap and MaxGap must be finite values within [0, 1000000]");
            return false;
        }

        if (!GapMeasurementCore.TryReadStrictIntParam(@operator, "ExpectedCount", 0, out var expectedCount))
        {
            validation = ValidationResult.Invalid("ExpectedCount must be within [0, 10000]");
            return false;
        }

        if (!GapMeasurementCore.TryReadStrictBoolParam(@operator, "RobustMode", true, out var robustMode))
        {
            validation = ValidationResult.Invalid("RobustMode must be a valid boolean");
            return false;
        }

        var outlierSigmaK = 3.0;
        if (robustMode && !GapMeasurementCore.TryReadStrictDoubleParam(@operator, "OutlierSigmaK", 3.0, out outlierSigmaK))
        {
            validation = ValidationResult.Invalid("OutlierSigmaK must be within [0.5, 10.0]");
            return false;
        }

        if (!GapMeasurementCore.TryReadStrictIntParam(@operator, "MinValidSamples", 0, out var minValidSamples))
        {
            validation = ValidationResult.Invalid("MinValidSamples must be within [0, 256]");
            return false;
        }

        if (!GapMeasurementCore.TryReadStrictIntParam(@operator, "MultiScanCount", 8, out var multiScanCount))
        {
            validation = ValidationResult.Invalid("MultiScanCount must be within [1, 64]");
            return false;
        }

        validation = GapMeasurementCore.ValidateParameters(
            rawDirection, minGap, maxGap, expectedCount, robustMode, outlierSigmaK, minValidSamples, multiScanCount);
        if (!validation.IsValid) return false;

        resolved = new ResolvedGapParameters(
            GapMeasurementCore.NormalizeDirection(rawDirection)!, minGap, maxGap,
            expectedCount, robustMode, outlierSigmaK, minValidSamples, multiScanCount);
        return true;
    }

    private static List<double> ComputeGapsFromImage(
        Mat src, string direction, bool robustMode, int multiScanCount, CancellationToken cancellationToken,
        out List<double> positions, out bool horizontal, out GapDiagnostics diagnostics)
    {
        using var gray = CreateNormalizedGray8U(src);

        double[] profile;
        if (direction.Equals("Horizontal", StringComparison.OrdinalIgnoreCase))
        {
            horizontal = true;
            profile = BuildAggregatedProjection(gray, horizontal: true, multiScanCount, cancellationToken);
        }
        else if (direction.Equals("Vertical", StringComparison.OrdinalIgnoreCase))
        {
            horizontal = false;
            profile = BuildAggregatedProjection(gray, horizontal: false, multiScanCount, cancellationToken);
        }
        else
        {
            var xProjection = BuildAggregatedProjection(gray, horizontal: true, multiScanCount, cancellationToken);
            var yProjection = BuildAggregatedProjection(gray, horizontal: false, multiScanCount, cancellationToken);
            horizontal = GapMeasurementCore.ComputeVariance(xProjection) >= GapMeasurementCore.ComputeVariance(yProjection);
            profile = horizontal ? xProjection : yProjection;
        }

        diagnostics = AssessDiagnostics(gray, profile);
        var analysis = GapMeasurementCore.AnalyzeProfileFeatures(profile, robustMode);
        positions = analysis.FeaturePositions;
        return analysis.Gaps;
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat ConvertDepthSafeLumaToGray8U(Mat luma)
    {
        if (luma.Depth() == MatType.CV_8U)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
        }
        else
        {
            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
            }
            else
            {
                using var half = new Mat();
                luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
                var halfMin = minVal * 0.5;
                var halfRange = (maxVal * 0.5) - halfMin;
                var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
                if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
                {
                    half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                }
                else
                {
                    Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
                }
            }
        }

        return gray8;
    }

    private static Mat CreateNormalizedGray8U(Mat src)
    {
        var singleChannel = EnsureDepthSafeSingleChannelGray(src);
        if (singleChannel.Depth() == MatType.CV_8U) return singleChannel;
        try { return ConvertDepthSafeLumaToGray8U(singleChannel); }
        finally { singleChannel.Dispose(); }
    }

    private static Mat CreateVisualizationMat(Mat src)
    {
        if (src.Depth() == MatType.CV_8U) return OperatorImageDepthHelper.EnsureBgrColor(src);
        using var gray8u = CreateNormalizedGray8U(src);
        return OperatorImageDepthHelper.EnsureBgrColor(gray8u);
    }

    private static double[] BuildAggregatedProjection(Mat gray, bool horizontal, int multiScanCount, CancellationToken cancellationToken)
    {
        var orthogonalLength = horizontal ? gray.Rows : gray.Cols;
        var ranges = GapMeasurementCore.BuildProjectionBandRanges(orthogonalLength, multiScanCount);
        if (ranges.Count <= 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return GetProjection(gray, horizontal);
        }

        var profileLength = horizontal ? gray.Cols : gray.Rows;
        var bandProfiles = new double[ranges.Count][];
        for (var i = 0; i < ranges.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var range = ranges[i];
            var roi = horizontal
                ? new Rect(0, range.Start, gray.Cols, range.Length)
                : new Rect(range.Start, 0, range.Length, gray.Rows);

            using var band = new Mat(gray, roi);
            bandProfiles[i] = GetProjection(band, horizontal);
        }

        var aggregated = new double[profileLength];
        if (ranges.Count >= 3)
        {
            var columnSamples = new double[ranges.Count];
            for (var p = 0; p < profileLength; p++)
            {
                for (var i = 0; i < ranges.Count; i++)
                {
                    columnSamples[i] = bandProfiles[i][p];
                }

                aggregated[p] = MeasurementStatisticsHelper.ComputeMedian(columnSamples);
            }
        }
        else
        {
            for (var p = 0; p < profileLength; p++)
            {
                var sum = 0.0;
                for (var i = 0; i < ranges.Count; i++)
                {
                    sum += bandProfiles[i][p];
                }

                aggregated[p] = sum / ranges.Count;
            }
        }

        return aggregated;
    }

    private static double[] GetProjection(Mat gray, bool horizontal)
    {
        using var projection = new Mat();
        Cv2.Reduce(gray, projection, horizontal ? ReduceDimension.Row : ReduceDimension.Column, ReduceTypes.Avg, MatType.CV_64F);

        var length = horizontal ? projection.Cols : projection.Rows;
        var values = new double[length];
        for (var i = 0; i < length; i++)
            values[i] = horizontal ? projection.At<double>(0, i) : projection.At<double>(i, 0);

        return values;
    }

    private static GapDiagnostics AssessDiagnostics(Mat gray, IReadOnlyList<double> profile)
    {
        Cv2.MeanStdDev(gray, out _, out var stdDev);
        using var overExposedMask = new Mat();
        Cv2.Threshold(gray, overExposedMask, 245, 255, ThresholdTypes.Binary);
        var overExposedRatio = gray.Total() > 0 ? Cv2.CountNonZero(overExposedMask) / (double)gray.Total() : 0.0;
        return GapMeasurementCore.AssessProfileDiagnostics(profile, stdDev.Val0, overExposedRatio);
    }

    private static void DrawProjectionFeatures(Mat image, IReadOnlyList<double> positions, bool horizontal)
    {
        foreach (var pos in positions)
        {
            if (!double.IsFinite(pos)) continue;
            var rounded = (int)Math.Round(pos);
            if (horizontal)
                DrawSafeLine(image, rounded, 0, rounded, image.Rows - 1, new Scalar(0, 255, 255), 1);
            else
                DrawSafeLine(image, 0, rounded, image.Cols - 1, rounded, new Scalar(0, 255, 255), 1);
        }
    }

    private static void DrawPointGaps(Mat image, IReadOnlyList<Position> points, bool horizontal)
    {
        foreach (var point in points)
            DrawSafeCircle(image, (int)Math.Round(point.X), (int)Math.Round(point.Y), 3, new Scalar(0, 255, 0), -1);

        var sorted = horizontal ? points.OrderBy(static p => p.X).ToList() : points.OrderBy(static p => p.Y).ToList();
        for (var i = 1; i < sorted.Count; i++)
        {
            var x1 = (int)Math.Round(sorted[i - 1].X);
            var y1 = (int)Math.Round(sorted[i - 1].Y);
            var x2 = (int)Math.Round(sorted[i].X);
            var y2 = (int)Math.Round(sorted[i].Y);
            DrawSafeLine(image, x1, y1, x2, y2, new Scalar(255, 0, 0), 1);
        }
    }

    private static void DrawSafeLine(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        if (canvas.Empty()) return;

        foreach (var seg in GapMeasurementCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var pad = Math.Max(2, thickness);
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Cols, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Rows, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY) continue;

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static void DrawSafeCircle(Mat canvas, int x, int y, int radius, Scalar color, int thickness)
    {
        if (canvas.Empty()) return;

        var pad = Math.Max(2, radius + Math.Max(1, Math.Abs(thickness)));
        var minX = Math.Max(0, x - pad);
        var minY = Math.Max(0, y - pad);
        var maxX = Math.Min(canvas.Cols, x + pad + 1);
        var maxY = Math.Min(canvas.Rows, y + pad + 1);
        if (maxX <= minX || maxY <= minY) return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.Circle(local, new Point(x - minX, y - minY), radius, color, thickness);
    }

    private static void DrawSafePutText(Mat canvas, string text, int x, int y, double fontScale, Scalar color, int thickness)
    {
        if (canvas.Empty() || string.IsNullOrEmpty(text)) return;

        var padX = Math.Max(512, text.Length * 24);
        var padY = 64;
        var minX = Math.Max(0, x - 4);
        var minY = Math.Max(0, y - padY);
        var maxX = Math.Min(canvas.Cols, x + padX);
        var maxY = Math.Min(canvas.Rows, y + Math.Max(16, thickness + 8));
        if (maxX <= minX || maxY <= minY) return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(x - minX, y - minY), HersheyFonts.HersheySimplex, fontScale, color, thickness);
    }

    private static bool TryExtractPointList(Dictionary<string, object>? inputs, out List<Position> points, out string? errorMessage)
    {
        points = new List<Position>();
        errorMessage = null;
        if (inputs == null || !inputs.TryGetValue("Points", out var pointsObj) || pointsObj == null) return true;

        if (pointsObj is IEnumerable<Position> typed)
        {
            foreach (var item in typed)
            {
                if (!double.IsFinite(item.X) || !double.IsFinite(item.Y))
                {
                    errorMessage = "Points input contains non-finite coordinates";
                    return false;
                }

                points.Add(item);
            }

            return true;
        }

        if (pointsObj is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (!TryParsePoint(item, out var point, out var hasNonFinite))
                {
                    if (hasNonFinite) { errorMessage = "Points input contains non-finite coordinates"; return false; }
                    continue;
                }

                points.Add(point);
            }
        }

        return true;
    }

    private static bool TryParsePoint(object? obj, out Position point, out bool hasNonFinite)
    {
        point = new Position(0, 0);
        hasNonFinite = false;
        if (obj == null) return false;

        switch (obj)
        {
            case Position p:
                hasNonFinite = !double.IsFinite(p.X) || !double.IsFinite(p.Y);
                point = p;
                return !hasNonFinite;
            case Point cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
            case Point2f cvPointF:
                hasNonFinite = !float.IsFinite(cvPointF.X) || !float.IsFinite(cvPointF.Y);
                point = new Position(cvPointF.X, cvPointF.Y);
                return !hasNonFinite;
            case Point2d cvPointD:
                hasNonFinite = !double.IsFinite(cvPointD.X) || !double.IsFinite(cvPointD.Y);
                point = new Position(cvPointD.X, cvPointD.Y);
                return !hasNonFinite;
            case IDictionary<string, object> dict:
                if (!dict.TryGetValue("X", out var rawX) || !dict.TryGetValue("Y", out var rawY)) return false;
                if (!GapMeasurementCore.TryParseFiniteDouble(rawX, out var x) || !GapMeasurementCore.TryParseFiniteDouble(rawY, out var y))
                {
                    hasNonFinite = IsExplicitNonFinite(rawX) || IsExplicitNonFinite(rawY);
                    return false;
                }

                point = new Position(x, y);
                return true;
            case IDictionary legacy:
                var normalized = legacy.Cast<DictionaryEntry>()
                    .Where(static e => e.Key != null)
                    .ToDictionary(static e => e.Key!.ToString() ?? string.Empty, static e => e.Value ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                return TryParsePoint(normalized, out point, out hasNonFinite);
            default:
                return false;
        }
    }

    private static bool IsExplicitNonFinite(object? raw) => raw switch
    {
        double d => !double.IsFinite(d),
        float f => !float.IsFinite(f),
        string s => double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && !double.IsFinite(parsed),
        _ => false
    };
}
