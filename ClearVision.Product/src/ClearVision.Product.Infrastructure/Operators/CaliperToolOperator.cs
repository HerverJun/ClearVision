// CaliperToolOperator.cs
// 卡尺测量算子
// 基于边缘搜索执行宽度与位置测量，支持 Steger 1D 高斯导数亚像素模型、截尾鲁棒投影与宽度评分非相邻配对
// 作者：蘅芜君
using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Industrial caliper edge and edge-pair detector over a 1D scan band.
/// Supports legacy gradient centroid/moment modes as well as physical-space Steger 1D Gaussian-derivative,
/// alpha-trimmed robust band projection, single-edge localization, and Cognex/Halcon width-scored pairing.
/// </summary>
[OperatorMeta(
    DisplayName = "卡尺工具",
    Description = "沿扫描带检测单边缘或边缘对并输出亚像素位置与宽度，支持物理空间 Steger 高斯导数、截尾鲁棒投影与宽度评分非相邻配对。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "caliper",
    Keywords = new[] { "caliper", "edge pair", "single edge", "width", "distance", "edge", "steger", "gaussian derivative" },
    Version = "1.3.0"
)]
[AlgorithmInfo(
    Name = "一维条带鲁棒投影与物理空间 Steger 高斯导数卡尺测量",
    CoreApi = "CaliperMeasurementEngine（ComputeTrimmedMean 截尾投影 / DetectEdgesGaussianDerivative 高斯导数 / BuildScoredPairs 评分配对 / SelectSingleEdges）, IndustrialCaliperKernel, MeasurementEvidenceFactory, Cv2.CvtColor",
    ImplementationStrategy = "在搜索矩形 ROI 内构建一维扫描带，沿法向跨度执行双线性采样与 α-截尾均值鲁棒投影；支持物理空间 1D Steger 高斯一阶/二阶导数过零点亚像素边缘定位（含残差 RMSE 与定位不确定度估计）及梯度质心/梯度矩兼容模式；随后按模式执行单边缘优选，或结合极性组合、宽度上下界与期望宽度偏置的非相邻边缘对评分匹配。",
    TimeComplexity = "O(N*M + E^2)（N 为沿线采样点数，M 为法向投影采样点数及截尾开销，E 为候选边缘数）",
    TypicalLatency = "单 ROI 扫描约 0.3~2.5 ms（视 ROI 跨度与法向截尾投影采样规模而定）",
    SpaceComplexity = "O(W*H + N + M)（灰度/可视化图像缓冲及一维剖面与法向投影缓冲）",
    SuitableUseCases = new[]
    {
        "引脚宽度、焊盘间距、胶路/缝隙宽度及单边台阶位置的亚像素精密测量。",
        "表面存在局部毛刺、灰尘或反光噪点，需依靠法向 α-截尾投影与宽度评分非相邻配对抑制伪边缘的场景。"
    },
    UnsuitableUseCases = new[]
    {
        "边缘曲率大且投影宽度过大导致法向积分模糊弯曲边缘的场景（宜减小 ProjectionWidth 或改用圆弧卡尺）。",
        "目标位置与旋转角度大幅变化但未由上游定位动态提供跟随 SearchRegion 的盲测场景。"
    },
    KnownLimitations = new[]
    {
        "所有距离与位置输出均位于图像像素域（px），物理毫米尺寸转换需在下游标定模块完成。",
        "当两条紧邻边缘间距小于约 2*SigmaPx 时高斯导数滤波响应会发生混叠并标记 Ambiguous，此时应适当减小 SigmaPx。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行一维卡尺边缘扫描的输入图像（支持单通道灰度图或三通道彩色图像，计算于像素域 px）。")]
[InputPort("SearchRegion", "搜索区域", PortDataType.Rectangle, IsRequired = false, Description = "卡尺扫描矩形 ROI（Rect 或含 X/Y/Width/Height 像素坐标的字典）；未连接时默认使用整幅图像范围。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了扫描中心线、检出边缘点及测得宽度或边缘位置读数的可视化图像。")]
[OutputPort("Width", "Width", PortDataType.Float, Description = "边缘对模式下测得的平均边缘对像素宽度（px）；单边缘模式下固定输出 0。")]
[OutputPort("EdgePosition", "边缘位置", PortDataType.Float, Description = "主边缘沿扫描线距扫描起点的物理像素位置（px）；边缘对模式下取首对第一条边缘位置。")]
[OutputPort("EdgePairs", "边缘点对", PortDataType.PointList, Description = "图像像素坐标系下的边缘点序列（List<Position>，px）：边缘对模式按对依次排列首尾端点，单边缘模式为所选边缘点列表。")]
[OutputPort("PairCount", "边缘对数量", PortDataType.Integer, Description = "满足极性约束、宽度上下界及选择策略的有效边缘对数量；单边缘模式下固定为 0。")]
[OutputPort("PairDistances", "边缘对间距列表", PortDataType.Any, Description = "各有效边缘对的欧氏像素间距列表（List<double>，单位 px）；单边缘模式下为空列表。")]
[OutputPort("AverageDistance", "平均间距", PortDataType.Float, Description = "所有选中有效边缘对的像素间距算术平均值（px）。")]
[OutputPort("DistanceStdDev", "间距标准差", PortDataType.Float, Description = "多组有效边缘对像素间距的样本标准差（px）；单对或单边缘模式下为 0。")]
[OutputPort("MeasurementEvidence", "测量证据", PortDataType.Any, Description = "标准化测量证据对象（MeasurementEvidence，含主测量值 px、定位不确定度 UncertaintyPx、溯源模型与 Ambiguous 等质量标记）。")]
[OutputPort("EdgeDiagnostics", "边缘诊断", PortDataType.Any, Description = "逐边缘诊断字典数组（Dictionary<string, object>[]，含 Index、Model、ResidualRmse、LocalizationSigmaPx、Strength、PhysicalPositionPx、Ambiguous 与 Polarity）。")]
[OperatorParam("Direction", "Direction", "enum", DefaultValue = "Horizontal", Options = new[] { "Horizontal|水平扫描", "Vertical|垂直扫描", "Custom|自定义角度" }, Description = "卡尺一维扫描方向：水平、垂直或按 Angle 参数指定的自定义旋转角度方向。")]
[OperatorParam("Angle", "Angle", "double", DefaultValue = 0.0, Min = -180.0, Max = 180.0, Description = "Direction 为 Custom 时的扫描线角度（°，范围 -180°~180°，图像坐标系下顺时针为正）。")]
[OperatorParam("Polarity", "Polarity", "enum", DefaultValue = "Both", Options = new[] { "DarkToLight|由暗到亮", "LightToDark|由亮到暗", "Both|任意极性" }, Description = "沿扫描正方向允许检出的边缘灰度跃迁极性（由暗到亮、由亮到暗或双向均检）。")]
[OperatorParam("EdgeThreshold", "Edge Threshold", "double", DefaultValue = 18.0, Min = 1.0, Max = 255.0, Description = "边缘响应对比度梯度阈值（范围 1~255），低于该阈值的弱灰度跃迁将被抑制。")]
[OperatorParam("ExpectedCount", "Expected Count", "int", DefaultValue = 1, Min = 1, Max = 100, Description = "期望至少检出的边缘对数量（edge_pairs 模式）或单边缘数量（single_edge 模式），不足时返回 NoFeature 失败。")]
[OperatorParam("MeasureMode", "Measure Mode", "enum", DefaultValue = "edge_pairs", Options = new[] { "edge_pairs|边缘对测宽", "single_edge|单边缘定位" }, Description = "卡尺测量模式：edge_pairs 配对测量条带/缝隙宽度，single_edge 定位单条或多条独立边缘。")]
[OperatorParam("PairDirection", "Pair Direction", "enum", DefaultValue = "any", Options = new[] { "positive_to_negative|正到负极性（暗底亮条）", "negative_to_positive|负到正极性（亮底暗槽）", "any|不限极性组合" }, Description = "边缘对模式下首尾两条边缘的极性配对方向约束（正到负对应亮目标，负到正对应暗凹槽）。")]
[OperatorParam("PairSelect", "Pair Select", "enum", DefaultValue = "First", Options = new[] { "First|首对", "Last|末对", "Strongest|对比度最强", "BestScore|综合评分最优", "ClosestToCenter|最靠近扫描中心" }, Description = "候选边缘对筛选策略；选用非 First 或设置宽度约束时将启用非相邻边缘对综合评分优选。")]
[OperatorParam("EdgeSelect", "Edge Select", "enum", DefaultValue = "First", Options = new[] { "First|首条边缘", "Last|末条边缘", "Strongest|梯度最强边缘", "ClosestToCenter|最靠近中心边缘", "All|全部边缘" }, Description = "单边缘模式（single_edge）下从检出候选边缘中筛选目标边缘的排序策略。")]
[OperatorParam("ExpectedWidth", "Expected Width (px)", "double", DefaultValue = 0.0, Min = 0.0, Max = 10000.0, Description = "边缘对期望标称宽度（px）；设为 0 表示不启用期望宽度偏置，大于 0 时参与非相邻配对评分。")]
[OperatorParam("MinWidth", "Min Width (px)", "double", DefaultValue = 0.0, Min = 0.0, Max = 10000.0, Description = "边缘对允许的最小像素宽度下界（px）；设为 0 表示不限制最小宽度。")]
[OperatorParam("MaxWidth", "Max Width (px)", "double", DefaultValue = 0.0, Min = 0.0, Max = 10000.0, Description = "边缘对允许的最大像素宽度上界（px）；设为 0 表示不限制最大宽度。")]
[OperatorParam("SubpixelAccuracy", "Subpixel Accuracy", "bool", DefaultValue = false, Description = "是否启用亚像素边缘精定位；关闭时检出边缘位置将四舍五入量化至整采样步距。")]
[OperatorParam("SubPixelMode", "Sub Pixel Mode", "enum", DefaultValue = "gradient_centroid", Options = new[] { "gradient_centroid|梯度质心法", "gradient_moment|梯度矩法", "gaussian_derivative|一维高斯导数 (Steger 1D)", "zernike|Zernike 兼容别名" }, Description = "亚像素边缘定位模型，推荐使用物理空间一维 Steger 高斯导数以获得统计定位不确定度。")]
[OperatorParam("SigmaPx", "Gaussian Sigma (px)", "double", DefaultValue = 1.2, Min = 0.5, Max = 10.0, Description = "gaussian_derivative 模式下的一维高斯导数平滑核标准差 σ（px，范围 0.5~10.0）。")]
[OperatorParam("ProjectionWidth", "Projection Width (px)", "double", DefaultValue = 0.0, Min = 0.0, Max = 2000.0, Description = "垂直于扫描方向的条带投影积分宽度（px）；设为 0 表示自动铺满搜索区域的最大法向跨度。")]
[OperatorParam("ProjectionTrimRatio", "Projection Trim Ratio", "double", DefaultValue = 0.0, Min = 0.0, Max = 0.45, Description = "法向条带投影 α-截尾均值单侧剔除比例（0~0.45）；0 为普通均值，大于 0 可抑制局部脏污与反光离群像素。")]
[OperatorParameterRule("Angle", DisabledWhenAll = new[] { "Direction!=Custom" }, HiddenWhenAll = new[] { "Direction!=Custom" }, IgnoredWhenAll = new[] { "Direction!=Custom" }, ReasonCode = "CALIPER_ANGLE_ONLY_IN_CUSTOM_DIRECTION")]
[OperatorParameterRule("SigmaPx", DisabledWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, HiddenWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, IgnoredWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, ReasonCode = "CALIPER_SIGMA_ONLY_IN_GAUSSIAN_DERIVATIVE")]
[OperatorParameterRule("PairDirection", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS")]
[OperatorParameterRule("PairSelect", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS")]
[OperatorParameterRule("ExpectedWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS")]
[OperatorParameterRule("MinWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS")]
[OperatorParameterRule("MaxWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS")]
[OperatorParameterRule("EdgeSelect", DisabledWhenAll = new[] { "MeasureMode!=single_edge" }, HiddenWhenAll = new[] { "MeasureMode!=single_edge" }, IgnoredWhenAll = new[] { "MeasureMode!=single_edge" }, ReasonCode = "CALIPER_EDGE_SELECT_ONLY_IN_SINGLE_EDGE")]
public class CaliperToolOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CaliperTool;

    public CaliperToolOperator(ILogger<CaliperToolOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var direction = GetStringParam(@operator, "Direction", "Horizontal");
        var angleDeg = GetDoubleParam(@operator, "Angle", 0);
        var polarity = GetStringParam(@operator, "Polarity", "Both");
        var edgeThreshold = GetDoubleParam(@operator, "EdgeThreshold", 18.0, 1.0, 255.0);
        var expectedCount = GetIntParam(@operator, "ExpectedCount", 1, 1, 100);
        var measureMode = GetStringParam(@operator, "MeasureMode", "edge_pairs");
        var pairDirection = GetStringParam(@operator, "PairDirection", "any");
        var pairSelect = GetStringParam(@operator, "PairSelect", "First");
        var edgeSelect = GetStringParam(@operator, "EdgeSelect", "First");
        var expectedWidth = GetDoubleParam(@operator, "ExpectedWidth", 0.0, 0.0, 10000.0);
        var minWidth = GetDoubleParam(@operator, "MinWidth", 0.0, 0.0, 10000.0);
        var maxWidth = GetDoubleParam(@operator, "MaxWidth", 0.0, 0.0, 10000.0);
        var subpixel = GetBoolParam(@operator, "SubpixelAccuracy", false);
        var requestedSubPixelMode = GetStringParam(@operator, "SubPixelMode", "gradient_centroid");
        var subPixelMode = NormalizeSubPixelMode(requestedSubPixelMode);
        var sigmaPx = GetDoubleParam(@operator, "SigmaPx", 1.2, 0.5, 10.0);
        var projectionWidth = GetDoubleParam(@operator, "ProjectionWidth", 0.0, 0.0, 2000.0);
        var projectionTrimRatio = GetDoubleParam(@operator, "ProjectionTrimRatio", 0.0, 0.0, 0.45);

        var isSingleEdgeMode = measureMode.Equals("single_edge", StringComparison.OrdinalIgnoreCase);
        if (!isSingleEdgeMode && !measureMode.Equals("edge_pairs", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MeasureMode must be edge_pairs or single_edge"));
        }

        if (minWidth > 0.0 && maxWidth > 0.0 && minWidth > maxWidth)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MinWidth cannot be greater than MaxWidth"));
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

        var isGaussianDerivative = subPixelMode.Equals("gaussian_derivative", StringComparison.OrdinalIgnoreCase);
        var useBoundedProjection = isGaussianDerivative || projectionWidth > 0.0 || projectionTrimRatio > 1e-9;
        var roi = ParseSearchRect(inputs, gray.Width, gray.Height);
        var scan = useBoundedProjection
            ? BuildBoundedScanLine(roi, direction, angleDeg)
            : BuildScanLine(roi, direction, angleDeg);
        var sampleCount = isGaussianDerivative
            ? Math.Clamp((int)Math.Round(Math.Max(scan.Length, 1.0)) + 1, 8, 4096)
            : ResolveProfileSampleCount(scan.Length, subpixel);
        var samplePitchPx = scan.Length / Math.Max(sampleCount - 1, 1);

        double[] profile;
        if (useBoundedProjection)
        {
            var maxPerpSpan = ResolveMaxPerpendicularSpan(roi, direction);
            var effectiveSpan = projectionWidth > 0.0
                ? Math.Clamp(projectionWidth - 1.0, 0.0, maxPerpSpan)
                : Math.Clamp(maxPerpSpan, 0.0, 2000.0);
            profile = SampleBoundedBandProfile(
                gray,
                roi,
                scan.Start,
                scan.End,
                effectiveSpan,
                sampleCount,
                projectionTrimRatio,
                cancellationToken);
        }
        else
        {
            var averagingThickness = Math.Clamp(Math.Min(roi.Width, roi.Height) / 6.0, 3.0, 9.0);
            profile = IndustrialCaliperKernel.SampleBandProfile(
                gray,
                scan.Start,
                scan.End,
                averagingThickness,
                sampleCount,
                cancellationToken);
        }

        var detectedEdges = new List<DetectedEdge>();
        var engineEdges = new List<CaliperDetectedEdge>();
        var edgeModelName = isGaussianDerivative ? "GaussianDerivative" : "Legacy";

        if (isGaussianDerivative)
        {
            var dogEdges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
                profile,
                new CaliperGaussianDerivativeOptions(edgeThreshold, polarity, sigmaPx, samplePitchPx),
                cancellationToken);

            foreach (var edge in dogEdges)
            {
                var profilePosition = subpixel ? edge.SamplePosition : Math.Round(edge.SamplePosition);
                var physPos = profilePosition * samplePitchPx;
                var point = IndustrialCaliperKernel.InterpolatePosition(scan.Start, scan.End, profilePosition, sampleCount);
                var mappedPolarity = edge.Polarity == CaliperEdgePolarity.DarkToLight
                    ? EdgePolarity.DarkToLight
                    : EdgePolarity.LightToDark;

                engineEdges.Add(edge with { SamplePosition = profilePosition, PhysicalPositionPx = physPos });
                detectedEdges.Add(new DetectedEdge(
                    (int)Math.Round(profilePosition),
                    mappedPolarity,
                    point,
                    edge.LocalizationSigmaPx,
                    edge.ResidualRmse,
                    edge.Ambiguous,
                    edgeModelName,
                    edge.Strength,
                    physPos));
            }
        }
        else
        {
            var adaptiveThreshold = Math.Max(edgeThreshold, IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 3.0));
            var kernelEdges = IndustrialCaliperKernel.DetectEdges(profile, adaptiveThreshold, polarity);
            var subPixelDetector = subpixel ? new SubPixelEdgeDetector() : null;

            foreach (var edge in kernelEdges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profilePosition = edge.Position;
                if (subpixel)
                {
                    var polarityName = edge.Polarity == IndustrialCaliperPolarity.DarkToLight
                        ? "DarkToLight"
                        : "LightToDark";
                    var refinedT = RefineSubpixel(
                        profile,
                        (int)Math.Round(edge.Position),
                        edge.Position / Math.Max(sampleCount - 1, 1),
                        sampleCount,
                        adaptiveThreshold,
                        polarityName,
                        subPixelMode,
                        subPixelDetector);
                    profilePosition = refinedT * Math.Max(sampleCount - 1, 1);
                }
                else
                {
                    profilePosition = Math.Round(profilePosition);
                }

                var point = IndustrialCaliperKernel.InterpolatePosition(scan.Start, scan.End, profilePosition, sampleCount);
                var localizationSigmaPx = EstimateLocalizationSigmaPx(profile, profilePosition, sampleCount, scan.Length);
                var physPos = profilePosition * samplePitchPx;
                var mappedPolarity = edge.Polarity == IndustrialCaliperPolarity.DarkToLight
                    ? EdgePolarity.DarkToLight
                    : EdgePolarity.LightToDark;

                engineEdges.Add(new CaliperDetectedEdge(
                    profilePosition,
                    physPos,
                    edge.Strength,
                    edge.Polarity == IndustrialCaliperPolarity.DarkToLight
                        ? CaliperEdgePolarity.DarkToLight
                        : CaliperEdgePolarity.LightToDark,
                    double.NaN,
                    localizationSigmaPx,
                    false));

                detectedEdges.Add(new DetectedEdge(
                    (int)Math.Round(profilePosition),
                    mappedPolarity,
                    point,
                    localizationSigmaPx,
                    double.NaN,
                    false,
                    edgeModelName,
                    edge.Strength,
                    physPos));
            }
        }

        var finiteModelResiduals = detectedEdges.Where(edge => double.IsFinite(edge.ModelResidual)).Select(edge => edge.ModelResidual).ToArray();
        var fitResidual = finiteModelResiduals.Length > 0 ? Math.Sqrt(finiteModelResiduals.Average(value => value * value)) : double.NaN;
        var ambiguityCount = detectedEdges.Count(edge => edge.Ambiguous);
        var edgeDiagnostics = detectedEdges.Select(edge => new Dictionary<string, object>
        {
            ["Index"] = edge.Index,
            ["Model"] = edge.Model,
            ["ResidualRmse"] = edge.ModelResidual,
            ["LocalizationSigmaPx"] = edge.LocalizationSigmaPx,
            ["Strength"] = edge.Strength,
            ["PhysicalPositionPx"] = edge.PhysicalPositionPx,
            ["Ambiguous"] = edge.Ambiguous,
            ["Polarity"] = edge.Polarity.ToString()
        }).ToArray();

        if (isSingleEdgeMode)
        {
            return Task.FromResult(ExecuteSingleEdgeOutput(
                @operator,
                src,
                scan,
                sampleCount,
                samplePitchPx,
                expectedCount,
                edgeSelect,
                requestedSubPixelMode,
                subPixelMode,
                edgeModelName,
                isGaussianDerivative,
                engineEdges,
                detectedEdges,
                fitResidual,
                ambiguityCount,
                edgeDiagnostics));
        }

        var useScoredPairing = isGaussianDerivative
            || !pairSelect.Equals("First", StringComparison.OrdinalIgnoreCase)
            || expectedWidth > 0.0
            || minWidth > 0.0
            || maxWidth > 0.0;

        var pairs = new List<(int First, int Second)>();
        var pairScores = new List<double>();
        if (useScoredPairing)
        {
            var scoredPairs = CaliperMeasurementEngine.BuildScoredPairs(
                engineEdges,
                new CaliperPairSelectionOptions(
                    pairDirection,
                    pairSelect,
                    expectedCount,
                    expectedWidth,
                    minWidth,
                    maxWidth,
                    scan.Length * 0.5));
            foreach (var sp in scoredPairs)
            {
                pairs.Add((sp.FirstIndex, sp.SecondIndex));
                pairScores.Add(sp.Score);
            }
        }
        else
        {
            pairs = BuildEdgePairs(detectedEdges, pairDirection, expectedCount);
            foreach (var (first, second) in pairs)
            {
                pairScores.Add(0.5 * (detectedEdges[first].Strength + detectedEdges[second].Strength));
            }
        }

        var pairDistances = new List<double>(pairs.Count);
        var pairUncertainties = new List<double>(pairs.Count);
        var pairedEdgePoints = new List<Position>(pairs.Count * 2);

        foreach (var (first, second) in pairs)
        {
            var p1 = detectedEdges[first].Point;
            var p2 = detectedEdges[second].Point;
            var distance = Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y));
            pairDistances.Add(distance);
            pairUncertainties.Add(Math.Sqrt(
                (detectedEdges[first].LocalizationSigmaPx * detectedEdges[first].LocalizationSigmaPx) +
                (detectedEdges[second].LocalizationSigmaPx * detectedEdges[second].LocalizationSigmaPx)));
            pairedEdgePoints.Add(p1);
            pairedEdgePoints.Add(p2);
        }

        var averageDistance = pairDistances.Count > 0 ? pairDistances.Average() : 0.0;
        var variance = pairDistances.Count > 1
            ? pairDistances.Select(d => (d - averageDistance) * (d - averageDistance)).Sum() / (pairDistances.Count - 1)
            : 0.0;
        var distanceStdDev = Math.Sqrt(Math.Max(0, variance));
        var pairUncertainty = pairUncertainties.Count > 0 ? pairUncertainties.Average() : double.NaN;
        var pairCount = pairDistances.Count;
        var widthValue = averageDistance;
        var firstEdgePosition = pairs.Count > 0 ? detectedEdges[pairs[0].First].PhysicalPositionPx : 0.0;
        var reportedUncertaintyPx = pairCount > 0
            ? Math.Max(distanceStdDev, pairUncertainty)
            : double.NaN;

        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        var drawEdges = BuildDrawEdgeList(detectedEdges, pairs, pairedEdgePoints, measureMode);
        DrawScanAndEdges(resultImage, scan, drawEdges, pairCount, widthValue);

        if (pairCount < expectedCount)
        {
            resultImage.Dispose();
            var failure = OperatorExecutionOutput.Failure($"[NoFeature] Expected at least {expectedCount} edge pair(s), got {pairCount}");
            failure.OutputData = new Dictionary<string, object>
            {
                ["EdgeModel"] = edgeModelName,
                ["FitResidual"] = fitResidual,
                ["UncertaintyPx"] = reportedUncertaintyPx,
                ["AmbiguityCount"] = ambiguityCount,
                ["AmbiguityRate"] = detectedEdges.Count > 0 ? ambiguityCount / (double)detectedEdges.Count : 0.0,
                ["EdgeDiagnostics"] = edgeDiagnostics,
                ["DetectedEdgeCount"] = detectedEdges.Count,
                ["PairCount"] = pairCount,
                ["StatusCode"] = "NoFeature"
            };
            return Task.FromResult(failure);
        }

        var output = CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "Width", widthValue },
            { "EdgePosition", firstEdgePosition },
            { "EdgePairs", pairedEdgePoints },
            { "PairCount", pairCount },
            { "PairDistances", pairDistances },
            { "PairScores", pairScores },
            { "AverageDistance", averageDistance },
            { "DistanceStdDev", distanceStdDev },
            { "PairUncertainties", pairUncertainties },
            { "DetectedEdgeCount", detectedEdges.Count },
            { "SamplePitchPx", samplePitchPx },
            { "ProfileSampleCount", sampleCount },
            { "StatusCode", pairCount > 0 ? "OK" : "NoFeature" },
            { "StatusMessage", pairCount > 0 ? "Success" : "No edge pair found" },
            { "Confidence", pairCount > 0 ? 1.0 : 0.0 },
            { "UncertaintyPx", reportedUncertaintyPx }
        });
        output["RequestedSubPixelMode"] = requestedSubPixelMode;
        output["SubPixelMode"] = subPixelMode;
        output["EdgeModel"] = edgeModelName;
        output["FitResidual"] = fitResidual;
        output["AmbiguityCount"] = ambiguityCount;
        output["AmbiguityRate"] = detectedEdges.Count > 0 ? ambiguityCount / (double)detectedEdges.Count : 0.0;
        output["EdgeDiagnostics"] = edgeDiagnostics;
        output["MeasurementEvidence"] = BuildMeasurementEvidence(
            @operator,
            widthValue,
            reportedUncertaintyPx,
            isGaussianDerivative,
            edgeModelName,
            subPixelMode,
            ambiguityCount);
        // Override image width key with measured width to match operator output contract.
        output["Width"] = widthValue;

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    private OperatorExecutionOutput ExecuteSingleEdgeOutput(
        Operator @operator,
        Mat src,
        (Point2d Start, Point2d End, double Length) scan,
        int sampleCount,
        double samplePitchPx,
        int expectedCount,
        string edgeSelect,
        string requestedSubPixelMode,
        string subPixelMode,
        string edgeModelName,
        bool isGaussianDerivative,
        IReadOnlyList<CaliperDetectedEdge> engineEdges,
        IReadOnlyList<DetectedEdge> detectedEdges,
        double fitResidual,
        int ambiguityCount,
        Dictionary<string, object>[] edgeDiagnostics)
    {
        var selected = CaliperMeasurementEngine.SelectSingleEdges(engineEdges, edgeSelect, expectedCount, scan.Length * 0.5);
        var selectedPoints = selected
            .Select(e => IndustrialCaliperKernel.InterpolatePosition(scan.Start, scan.End, e.SamplePosition, sampleCount))
            .ToList();
        var primaryPosition = selected.Count > 0 ? selected[0].PhysicalPositionPx : 0.0;
        var reportedUncertaintyPx = selected.Count > 0
            ? selected.Average(static e => e.LocalizationSigmaPx)
            : double.NaN;

        if (selected.Count < expectedCount)
        {
            var failure = OperatorExecutionOutput.Failure($"[NoFeature] Expected at least {expectedCount} edge(s), got {selected.Count}");
            failure.OutputData = new Dictionary<string, object>
            {
                ["EdgeModel"] = edgeModelName,
                ["FitResidual"] = fitResidual,
                ["UncertaintyPx"] = reportedUncertaintyPx,
                ["AmbiguityCount"] = ambiguityCount,
                ["AmbiguityRate"] = detectedEdges.Count > 0 ? ambiguityCount / (double)detectedEdges.Count : 0.0,
                ["EdgeDiagnostics"] = edgeDiagnostics,
                ["DetectedEdgeCount"] = detectedEdges.Count,
                ["PairCount"] = 0,
                ["StatusCode"] = "NoFeature"
            };
            return failure;
        }

        var resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        DrawScanAndSingleEdges(resultImage, scan, selectedPoints, primaryPosition);

        var output = CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "Width", 0.0 },
            { "EdgePosition", primaryPosition },
            { "EdgePairs", selectedPoints },
            { "PairCount", 0 },
            { "PairDistances", new List<double>() },
            { "PairScores", new List<double>() },
            { "AverageDistance", 0.0 },
            { "DistanceStdDev", 0.0 },
            { "PairUncertainties", new List<double>() },
            { "DetectedEdgeCount", selected.Count },
            { "SamplePitchPx", samplePitchPx },
            { "ProfileSampleCount", sampleCount },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", 1.0 },
            { "UncertaintyPx", reportedUncertaintyPx }
        });
        output["RequestedSubPixelMode"] = requestedSubPixelMode;
        output["SubPixelMode"] = subPixelMode;
        output["EdgeModel"] = edgeModelName;
        output["FitResidual"] = fitResidual;
        output["AmbiguityCount"] = ambiguityCount;
        output["AmbiguityRate"] = detectedEdges.Count > 0 ? ambiguityCount / (double)detectedEdges.Count : 0.0;
        output["EdgeDiagnostics"] = edgeDiagnostics;
        output["MeasurementEvidence"] = BuildMeasurementEvidence(
            @operator,
            primaryPosition,
            reportedUncertaintyPx,
            isGaussianDerivative,
            edgeModelName,
            subPixelMode,
            ambiguityCount);
        output["Width"] = 0.0;

        return OperatorExecutionOutput.Success(output);
    }

    private static MeasurementEvidence BuildMeasurementEvidence(
        Operator @operator,
        double value,
        double uncertaintyPx,
        bool isGaussianDerivative,
        string edgeModelName,
        string subPixelMode,
        int ambiguityCount)
    {
        if (isGaussianDerivative)
        {
            var flags = ambiguityCount > 0 ? new[] { "Ambiguous" } : Array.Empty<string>();
            return MeasurementEvidenceFactory.Create(
                @operator,
                value,
                "px",
                "ImagePixel",
                uncertaintyPx,
                null,
                MeasurementEvidenceProvenance.StatisticalModel,
                $"{edgeModelName}/{subPixelMode}",
                flags);
        }

        return MeasurementEvidenceFactory.Create(
            @operator,
            value,
            "px",
            "ImagePixel",
            uncertaintyPx,
            null,
            MeasurementEvidenceProvenance.Heuristic,
            $"Legacy/{subPixelMode}",
            new[] { "HeuristicUncertainty", "LegacyCompatibility" }.Concat(ambiguityCount > 0 ? new[] { "Ambiguous" } : Array.Empty<string>()));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var direction = GetStringParam(@operator, "Direction", "Horizontal");
        var validDirections = new[] { "Horizontal", "Vertical", "Custom" };
        if (!validDirections.Contains(direction, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Direction must be Horizontal, Vertical or Custom");
        }

        var polarity = GetStringParam(@operator, "Polarity", "Both");
        var validPolarity = new[] { "DarkToLight", "LightToDark", "Both" };
        if (!validPolarity.Contains(polarity, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Polarity must be DarkToLight, LightToDark or Both");
        }

        var measureMode = GetStringParam(@operator, "MeasureMode", "edge_pairs");
        var validMeasureModes = new[] { "edge_pairs", "single_edge" };
        if (!validMeasureModes.Contains(measureMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("MeasureMode must be edge_pairs or single_edge");
        }

        var pairDirection = GetStringParam(@operator, "PairDirection", "any");
        var validPairDirections = new[] { "positive_to_negative", "negative_to_positive", "any" };
        if (!validPairDirections.Contains(pairDirection, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("PairDirection must be positive_to_negative, negative_to_positive or any");
        }

        var pairSelect = GetStringParam(@operator, "PairSelect", "First");
        var validPairSelect = new[] { "First", "Last", "Strongest", "BestScore", "ClosestToCenter" };
        if (!validPairSelect.Contains(pairSelect, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("PairSelect must be First, Last, Strongest, BestScore or ClosestToCenter");
        }

        var edgeSelect = GetStringParam(@operator, "EdgeSelect", "First");
        var validEdgeSelect = new[] { "First", "Last", "Strongest", "ClosestToCenter", "All" };
        if (!validEdgeSelect.Contains(edgeSelect, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("EdgeSelect must be First, Last, Strongest, ClosestToCenter or All");
        }

        var subPixelMode = NormalizeSubPixelMode(GetStringParam(@operator, "SubPixelMode", "gradient_centroid"));
        var validModes = new[] { "gradient_centroid", "gradient_moment", "gaussian_derivative" };
        if (!validModes.Contains(subPixelMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("SubPixelMode must be gradient_centroid, gradient_moment, gaussian_derivative, or legacy zernike");
        }

        var sigmaPx = GetDoubleParam(@operator, "SigmaPx", 1.2);
        if (!double.IsFinite(sigmaPx) || sigmaPx < 0.5 || sigmaPx > 10.0)
        {
            return ValidationResult.Invalid("SigmaPx must be between 0.5 and 10.0");
        }

        var trimRatio = GetDoubleParam(@operator, "ProjectionTrimRatio", 0.0);
        if (!double.IsFinite(trimRatio) || trimRatio < 0.0 || trimRatio > 0.45)
        {
            return ValidationResult.Invalid("ProjectionTrimRatio must be between 0.0 and 0.45");
        }

        var minWidth = GetDoubleParam(@operator, "MinWidth", 0.0);
        var maxWidth = GetDoubleParam(@operator, "MaxWidth", 0.0);
        if (minWidth < 0.0 || maxWidth < 0.0)
        {
            return ValidationResult.Invalid("MinWidth and MaxWidth must be non-negative");
        }

        if (minWidth > 0.0 && maxWidth > 0.0 && minWidth > maxWidth)
        {
            return ValidationResult.Invalid("MinWidth cannot be greater than MaxWidth");
        }

        return ValidationResult.Valid();
    }

    private static double ResolveMaxPerpendicularSpan(Rect roi, string direction)
    {
        if (direction.Equals("Vertical", StringComparison.OrdinalIgnoreCase))
        {
            return Math.Max(0.0, roi.Width - 1.0);
        }

        if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            return Math.Max(0.0, Math.Min(roi.Width, roi.Height) - 1.0);
        }

        return Math.Max(0.0, roi.Height - 1.0);
    }

    private static double[] SampleBoundedBandProfile(
        Mat gray,
        Rect roi,
        Point2d start,
        Point2d end,
        double perpendicularSpan,
        int sampleCount,
        double trimRatio,
        CancellationToken cancellationToken)
    {
        var profile = new double[Math.Max(sampleCount, 2)];
        var minX = (double)roi.Left;
        var maxX = (double)(roi.Right - 1);
        var minY = (double)roi.Top;
        var maxY = (double)(roi.Bottom - 1);
        const double boundaryEps = 1e-9;

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length <= 1e-9)
        {
            var singleValue = SampleGrayBilinear(
                gray,
                Math.Clamp(start.X, minX, maxX),
                Math.Clamp(start.Y, minY, maxY));
            Array.Fill(profile, singleValue);
            return profile;
        }

        var dirX = dx / length;
        var dirY = dy / length;
        var normalX = -dirY;
        var normalY = dirX;

        var safeSpan = Math.Max(0.0, perpendicularSpan);
        var acrossCount = safeSpan <= 1e-9 ? 1 : (int)Math.Ceiling(safeSpan) + 1;
        var halfSpan = safeSpan * 0.5;
        var acrossSamples = new double[acrossCount];
        var scratch = new double[acrossCount];

        for (var i = 0; i < profile.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var t = profile.Length <= 1 ? 0.0 : (double)i / (profile.Length - 1);
            var centerX = start.X + ((end.X - start.X) * t);
            var centerY = start.Y + ((end.Y - start.Y) * t);

            var validCount = 0;
            for (var j = 0; j < acrossCount; j++)
            {
                double offset;
                if (acrossCount == 1)
                {
                    offset = 0.0;
                }
                else if (j == 0)
                {
                    offset = -halfSpan;
                }
                else if (j == acrossCount - 1)
                {
                    offset = halfSpan;
                }
                else
                {
                    offset = -halfSpan + (safeSpan * j / (acrossCount - 1));
                }

                var sampleX = centerX + (normalX * offset);
                var sampleY = centerY + (normalY * offset);
                if (sampleX < minX - boundaryEps || sampleX > maxX + boundaryEps ||
                    sampleY < minY - boundaryEps || sampleY > maxY + boundaryEps)
                {
                    continue;
                }

                acrossSamples[validCount++] = SampleGrayBilinear(
                    gray,
                    Math.Clamp(sampleX, minX, maxX),
                    Math.Clamp(sampleY, minY, maxY));
            }

            if (validCount == 0)
            {
                acrossSamples[validCount++] = SampleGrayBilinear(
                    gray,
                    Math.Clamp(centerX, minX, maxX),
                    Math.Clamp(centerY, minY, maxY));
            }

            profile[i] = CaliperMeasurementEngine.ComputeTrimmedMean(
                acrossSamples.AsSpan(0, validCount),
                trimRatio,
                scratch);
        }

        return profile;
    }

    private static Rect ParseSearchRect(Dictionary<string, object>? inputs, int width, int height)
    {
        var fallback = new Rect(0, 0, width, height);
        if (inputs == null || !inputs.TryGetValue("SearchRegion", out var regionObj) || regionObj == null)
        {
            return fallback;
        }

        if (regionObj is Rect rect)
        {
            return ClampRect(rect, width, height);
        }

        if (regionObj is IDictionary<string, object> dict)
        {
            if (TryGetInt(dict, "X", out var x) &&
                TryGetInt(dict, "Y", out var y) &&
                TryGetInt(dict, "Width", out var w) &&
                TryGetInt(dict, "Height", out var h))
            {
                return ClampRect(new Rect(x, y, w, h), width, height);
            }
        }

        if (regionObj is IDictionary legacyDict)
        {
            var normalized = legacyDict.Cast<DictionaryEntry>()
                .Where(e => e.Key != null)
                .ToDictionary(e => e.Key!.ToString() ?? string.Empty, e => e.Value ?? 0, StringComparer.OrdinalIgnoreCase);
            if (TryGetInt(normalized, "X", out var x) &&
                TryGetInt(normalized, "Y", out var y) &&
                TryGetInt(normalized, "Width", out var w) &&
                TryGetInt(normalized, "Height", out var h))
            {
                return ClampRect(new Rect(x, y, w, h), width, height);
            }
        }

        return fallback;
    }

    private static Rect ClampRect(Rect rect, int width, int height)
    {
        var x = Math.Clamp(rect.X, 0, width - 1);
        var y = Math.Clamp(rect.Y, 0, height - 1);
        var w = Math.Clamp(rect.Width, 1, width - x);
        var h = Math.Clamp(rect.Height, 1, height - y);
        return new Rect(x, y, w, h);
    }

    private static (Point2d Start, Point2d End, double Length) BuildBoundedScanLine(Rect roi, string direction, double angleDeg)
    {
        var minX = (double)roi.Left;
        var maxX = (double)(roi.Right - 1);
        var minY = (double)roi.Top;
        var maxY = (double)(roi.Bottom - 1);
        var cx = (minX + maxX) * 0.5;
        var cy = (minY + maxY) * 0.5;

        Point2d start;
        Point2d end;

        if (direction.Equals("Vertical", StringComparison.OrdinalIgnoreCase))
        {
            start = new Point2d(cx, minY);
            end = new Point2d(cx, maxY);
        }
        else if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            var rad = angleDeg * Math.PI / 180.0;
            var dirX = Math.Cos(rad);
            var dirY = Math.Sin(rad);
            var halfX = (maxX - minX) * 0.5;
            var halfY = (maxY - minY) * 0.5;
            var tMax = double.PositiveInfinity;
            if (Math.Abs(dirX) > 1e-12)
            {
                tMax = Math.Min(tMax, halfX / Math.Abs(dirX));
            }

            if (Math.Abs(dirY) > 1e-12)
            {
                tMax = Math.Min(tMax, halfY / Math.Abs(dirY));
            }

            if (!double.IsFinite(tMax))
            {
                tMax = 0.0;
            }

            start = new Point2d(Math.Clamp(cx - (dirX * tMax), minX, maxX), Math.Clamp(cy - (dirY * tMax), minY, maxY));
            end = new Point2d(Math.Clamp(cx + (dirX * tMax), minX, maxX), Math.Clamp(cy + (dirY * tMax), minY, maxY));
        }
        else
        {
            start = new Point2d(minX, cy);
            end = new Point2d(maxX, cy);
        }

        var length = Math.Sqrt(((end.X - start.X) * (end.X - start.X)) + ((end.Y - start.Y) * (end.Y - start.Y)));
        return (start, end, length);
    }

    private static (Point2d Start, Point2d End, double Length) BuildScanLine(Rect roi, string direction, double angleDeg)
    {
        var cx = roi.X + roi.Width / 2.0;
        var cy = roi.Y + roi.Height / 2.0;

        Point2d start;
        Point2d end;

        if (direction.Equals("Vertical", StringComparison.OrdinalIgnoreCase))
        {
            start = new Point2d(cx, roi.Top);
            end = new Point2d(cx, roi.Bottom - 1);
        }
        else if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            var rad = angleDeg * Math.PI / 180.0;
            var halfLen = Math.Sqrt(roi.Width * roi.Width + roi.Height * roi.Height) / 2.0;
            var dx = Math.Cos(rad) * halfLen;
            var dy = Math.Sin(rad) * halfLen;
            start = new Point2d(cx - dx, cy - dy);
            end = new Point2d(cx + dx, cy + dy);
        }
        else
        {
            start = new Point2d(roi.Left, cy);
            end = new Point2d(roi.Right - 1, cy);
        }

        var length = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
        return (start, end, length);
    }

    private static double SampleGrayBilinear(Mat gray, double x, double y)
    {
        var clampedX = Math.Clamp(x, 0.0, gray.Width - 1.0);
        var clampedY = Math.Clamp(y, 0.0, gray.Height - 1.0);
        var x0 = (int)Math.Floor(clampedX);
        var y0 = (int)Math.Floor(clampedY);
        var x1 = Math.Min(x0 + 1, gray.Width - 1);
        var y1 = Math.Min(y0 + 1, gray.Height - 1);
        var fx = clampedX - x0;
        var fy = clampedY - y0;

        var v00 = gray.At<byte>(y0, x0);
        var v10 = gray.At<byte>(y0, x1);
        var v01 = gray.At<byte>(y1, x0);
        var v11 = gray.At<byte>(y1, x1);

        var top = v00 + ((v10 - v00) * fx);
        var bottom = v01 + ((v11 - v01) * fx);
        return top + ((bottom - top) * fy);
    }

    private enum EdgePolarity
    {
        DarkToLight,
        LightToDark
    }

    private readonly record struct DetectedEdge(
        int Index,
        EdgePolarity Polarity,
        Position Point,
        double LocalizationSigmaPx,
        double ModelResidual,
        bool Ambiguous,
        string Model,
        double Strength,
        double PhysicalPositionPx);

    private static int ResolveProfileSampleCount(double scanLength, bool subpixel)
    {
        var oversample = subpixel ? 6.0 : 2.5;
        var sampleCount = (int)Math.Ceiling(Math.Max(scanLength, 1.0) * oversample);
        return Math.Clamp(Math.Max(sampleCount, 48), 48, 4096);
    }

    private static double EstimateLocalizationSigmaPx(
        IReadOnlyList<double> samples,
        double edgePosition,
        int sampleCount,
        double physicalLengthPx)
    {
        if (samples.Count < 3)
        {
            return physicalLengthPx / Math.Max(sampleCount - 1, 1);
        }

        var centerIndex = Math.Clamp((int)Math.Round(edgePosition), 1, samples.Count - 2);
        var localGradient = Math.Max(
            Math.Max(
                Math.Abs(samples[centerIndex] - samples[centerIndex - 1]),
                Math.Abs(samples[centerIndex + 1] - samples[centerIndex])),
            Math.Abs(samples[centerIndex + 1] - samples[centerIndex - 1]) * 0.5);
        var localNoise = EstimateLocalNoise(samples, centerIndex, radius: 4);
        var samplePitchPx = physicalLengthPx / Math.Max(sampleCount - 1, 1);
        if (localGradient < 1e-6)
        {
            return samplePitchPx;
        }

        var sigmaSamples = Math.Clamp((localNoise + 0.25) / localGradient, 0.02, 1.0);
        return Math.Max(samplePitchPx * sigmaSamples, samplePitchPx * 0.05);
    }

    private static double EstimateLocalNoise(IReadOnlyList<double> samples, int centerIndex, int radius)
    {
        var start = Math.Max(1, centerIndex - radius);
        var end = Math.Min(samples.Count - 2, centerIndex + radius);
        if (end < start)
        {
            return 0.0;
        }

        var residuals = new List<double>(end - start + 1);
        for (var i = start; i <= end; i++)
        {
            var predicted = (samples[i - 1] + samples[i + 1]) * 0.5;
            residuals.Add(Math.Abs(samples[i] - predicted));
        }

        if (residuals.Count == 0)
        {
            return 0.0;
        }

        residuals.Sort();
        var median = residuals[residuals.Count / 2];
        return median * 1.4826;
    }

    private static List<(int First, int Second)> BuildEdgePairs(
        IReadOnlyList<DetectedEdge> edges,
        string pairDirection,
        int maxPairs)
    {
        var pairs = new List<(int First, int Second)>();
        if (maxPairs <= 0 || edges.Count < 2)
        {
            return pairs;
        }

        var normalizedDirection = pairDirection?.Trim().ToLowerInvariant() ?? "any";

        for (var i = 0; i < edges.Count - 1 && pairs.Count < maxPairs; i++)
        {
            var first = edges[i];
            var second = edges[i + 1];

            if (first.Polarity == second.Polarity)
            {
                continue;
            }

            if (!PairDirectionMatches(first.Polarity, second.Polarity, normalizedDirection))
            {
                continue;
            }

            pairs.Add((i, i + 1));
            i++; // Consume the second edge.
        }

        return pairs;
    }

    private static bool PairDirectionMatches(EdgePolarity first, EdgePolarity second, string pairDirection)
    {
        return pairDirection switch
        {
            "positive_to_negative" => first == EdgePolarity.DarkToLight && second == EdgePolarity.LightToDark,
            "negative_to_positive" => first == EdgePolarity.LightToDark && second == EdgePolarity.DarkToLight,
            "any" => true,
            _ => true
        };
    }

    private static string NormalizeSubPixelMode(string? mode)
    {
        var normalized = mode?.Trim().ToLowerInvariant() ?? "gradient_centroid";
        return normalized switch
        {
            "zernike" => "gradient_moment",
            "gradientmoment" => "gradient_moment",
            "gradient_moment" => "gradient_moment",
            "gradient_centroid" => "gradient_centroid",
            "gradientcentroid" => "gradient_centroid",
            "gaussianderivative" => "gaussian_derivative",
            "gaussian_derivative" => "gaussian_derivative",
            "steger" => "gaussian_derivative",
            _ => normalized
        };
    }

    private static List<Position> BuildDrawEdgeList(
        IReadOnlyList<DetectedEdge> detectedEdges,
        IReadOnlyList<(int First, int Second)> pairs,
        IReadOnlyList<Position> pairedEdgePoints,
        string measureMode)
    {
        var allEdges = detectedEdges.Select(e => e.Point).ToList();

        if (!measureMode.Equals("edge_pairs", StringComparison.OrdinalIgnoreCase) || pairs.Count == 0)
        {
            return allEdges;
        }

        var used = new bool[detectedEdges.Count];
        foreach (var (first, second) in pairs)
        {
            if (first >= 0 && first < used.Length)
            {
                used[first] = true;
            }

            if (second >= 0 && second < used.Length)
            {
                used[second] = true;
            }
        }

        var unpaired = new List<Position>(Math.Max(0, allEdges.Count - pairedEdgePoints.Count));
        for (var i = 0; i < detectedEdges.Count; i++)
        {
            if (!used[i])
            {
                unpaired.Add(detectedEdges[i].Point);
            }
        }

        var drawEdges = new List<Position>(pairedEdgePoints.Count + unpaired.Count);
        drawEdges.AddRange(pairedEdgePoints);
        drawEdges.AddRange(unpaired);
        return drawEdges;
    }

    private static double RefineSubpixel(
        IReadOnlyList<double> samples,
        int idx,
        double fallbackT,
        int sampleCount,
        double edgeThreshold,
        string polarity,
        string subPixelMode,
        SubPixelEdgeDetector? detector)
    {
        if (idx <= 0 || idx >= samples.Count - 1)
        {
            return fallbackT;
        }

        if (detector != null)
        {
            if (subPixelMode.Equals("gradient_moment", StringComparison.OrdinalIgnoreCase) &&
                TryRefineSubpixelGradientMoment(samples, idx, sampleCount, edgeThreshold, polarity, detector, out var refinedGradientMoment))
            {
                return refinedGradientMoment;
            }

            if (TryRefineSubpixelCentroid(samples, idx, sampleCount, edgeThreshold, polarity, detector, out var refinedCentroid))
            {
                return refinedCentroid;
            }
        }

        var g0 = samples[idx] - samples[idx - 1];
        var g1 = samples[idx + 1] - samples[idx];
        var denom = g0 - g1;
        if (Math.Abs(denom) < 1e-6)
        {
            return fallbackT;
        }

        var offset = 0.5 * (g0 + g1) / denom;
        var refinedIndex = idx + offset;
        return Math.Clamp(refinedIndex / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
    }

    private static bool TryBuildGradientWindow(
        IReadOnlyList<double> samples,
        int edgeIndex,
        int sampleCount,
        string polarity,
        out float[] window,
        out int start)
    {
        window = Array.Empty<float>();
        start = 0;

        var gradientCount = samples.Count - 1;
        if (gradientCount < 3)
        {
            return false;
        }

        var gradientIndex = edgeIndex - 1;
        if (gradientIndex < 0 || gradientIndex >= gradientCount)
        {
            return false;
        }

        var windowRadius = Math.Clamp(sampleCount / 20, 2, 6);
        start = Math.Max(0, gradientIndex - windowRadius);
        var end = Math.Min(gradientCount - 1, gradientIndex + windowRadius);
        var length = end - start + 1;
        if (length < 3)
        {
            return false;
        }

        window = new float[length];
        for (var i = 0; i < length; i++)
        {
            var grad = samples[start + i + 1] - samples[start + i];
            grad = polarity switch
            {
                var p when p.Equals("DarkToLight", StringComparison.OrdinalIgnoreCase) => Math.Max(0.0, grad),
                var p when p.Equals("LightToDark", StringComparison.OrdinalIgnoreCase) => Math.Max(0.0, -grad),
                _ => Math.Abs(grad)
            };
            window[i] = (float)Math.Min(255.0, grad);
        }

        return true;
    }

    private static bool TryRefineSubpixelCentroid(
        IReadOnlyList<double> samples,
        int edgeIndex,
        int sampleCount,
        double edgeThreshold,
        string polarity,
        SubPixelEdgeDetector detector,
        out double refinedT)
    {
        refinedT = 0;
        if (!TryBuildGradientWindow(samples, edgeIndex, sampleCount, polarity, out var window, out var start))
        {
            return false;
        }

        using var lineProfile = Mat.FromArray(window);
        lineProfile.Reshape(1, 1);
        var threshold = (byte)Math.Clamp(edgeThreshold, 1.0, 255.0);
        var centroid = detector.DetectCentroid(lineProfile, threshold);
        if (centroid < 0)
        {
            return false;
        }

        var refinedGradientIndex = start + centroid;
        var refinedSampleIndex = refinedGradientIndex + 1;
        refinedT = Math.Clamp(refinedSampleIndex / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
        return true;
    }

    private static bool TryRefineSubpixelGradientMoment(
        IReadOnlyList<double> samples,
        int edgeIndex,
        int sampleCount,
        double edgeThreshold,
        string polarity,
        SubPixelEdgeDetector detector,
        out double refinedT)
    {
        refinedT = 0;
        if (!TryBuildGradientWindow(samples, edgeIndex, sampleCount, polarity, out var window, out var start))
        {
            return false;
        }

        using var lineProfile = Mat.FromArray(window);
        lineProfile.Reshape(1, 1);
        detector.EdgeThreshold = (byte)Math.Clamp(edgeThreshold, 1.0, 255.0);
        var gradientMoment = detector.DetectGradientMoment(lineProfile);
        if (gradientMoment < 0)
        {
            return false;
        }

        var refinedGradientIndex = start + gradientMoment;
        var refinedSampleIndex = refinedGradientIndex + 1;
        refinedT = Math.Clamp(refinedSampleIndex / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
        return true;
    }

    private static void DrawScanAndEdges(Mat image, (Point2d Start, Point2d End, double Length) scan, IReadOnlyList<Position> edges, int pairCount, double width)
    {
        Cv2.Line(image,
            new Point((int)Math.Round(scan.Start.X), (int)Math.Round(scan.Start.Y)),
            new Point((int)Math.Round(scan.End.X), (int)Math.Round(scan.End.Y)),
            new Scalar(0, 255, 255),
            1);

        for (var i = 0; i < edges.Count; i++)
        {
            var p = edges[i];
            var color = i < pairCount * 2 ? new Scalar(0, 255, 0) : new Scalar(0, 165, 255);
            Cv2.Circle(image, new Point((int)Math.Round(p.X), (int)Math.Round(p.Y)), 3, color, -1);
        }

        Cv2.PutText(
            image,
            $"Caliper Width: {width:F2}px | Pairs: {pairCount}",
            new Point(8, 24),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
    }

    private static void DrawScanAndSingleEdges(Mat image, (Point2d Start, Point2d End, double Length) scan, IReadOnlyList<Position> edges, double primaryPosition)
    {
        Cv2.Line(image,
            new Point((int)Math.Round(scan.Start.X), (int)Math.Round(scan.Start.Y)),
            new Point((int)Math.Round(scan.End.X), (int)Math.Round(scan.End.Y)),
            new Scalar(0, 255, 255),
            1);

        foreach (var p in edges)
        {
            Cv2.Circle(image, new Point((int)Math.Round(p.X), (int)Math.Round(p.Y)), 3, new Scalar(0, 255, 0), -1);
        }

        Cv2.PutText(
            image,
            $"Caliper Edge: {primaryPosition:F2}px | Count: {edges.Count}",
            new Point(8, 24),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
    }

    private static bool TryGetInt(IDictionary<string, object> dict, string key, out int value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            int i => (value = i) == i,
            long l => (value = (int)l) == (int)l,
            float f => (value = (int)f) == (int)f,
            double d => (value = (int)d) == (int)d,
            _ => int.TryParse(raw.ToString(), out value)
        };
    }
}
