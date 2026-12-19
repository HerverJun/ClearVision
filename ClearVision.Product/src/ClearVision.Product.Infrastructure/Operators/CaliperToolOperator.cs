// CaliperToolOperator.cs
// 卡尺测量算子
// 基于边缘搜索执行宽度与位置测量，支持 Steger 1D 高斯导数亚像素模型、截尾鲁棒投影、高位深保精度映射与宽度评分非相邻配对
// 作者：蘅芜君

using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Industrial caliper edge and edge-pair detector over a 1D scan band.
/// Supports legacy gradient centroid/moment modes as well as physical-space Steger 1D Gaussian-derivative,
/// alpha-trimmed robust band projection, single-edge localization, high-bit-depth continuous domain projection,
/// and Cognex/Halcon width-scored pairing.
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
    CoreApi = "CaliperToolCore + CaliperMeasurementEngine（ComputeTrimmedMean 截尾投影 / DetectEdgesGaussianDerivative 高斯导数 / BuildScoredPairs 评分配对 / SelectSingleEdges）, IndustrialCaliperKernel, OperatorImageDepthHelper, MeasurementEvidenceFactory",
    ImplementationStrategy = "在经严格边界校验的搜索矩形 ROI 内构建一维扫描带，支持 CV_8U/CV_16U/CV_32F（1/3/4 通道，32F 前置拦截 NaN/Infinity）保精度连续灰度采样与法向 α-截尾均值鲁棒投影；支持物理空间 1D Steger 高斯一阶导数亚像素边缘定位（含残差 RMSE 与定位不确定度估计）及梯度质心/梯度矩兼容模式；随后按模式执行单边缘优选，或结合极性组合、宽度上下界与期望宽度偏置的非相邻边缘对评分匹配，并在 CV_8UC3 画布上经 [-16384, 16384] Liang-Barsky 视口裁剪安全绘制叠加层。",
    TimeComplexity = "O(W*H + N*M + E^2)（N 为沿线采样点数，M 为法向投影采样点数及截尾开销，E 为候选边缘数）",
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
[OperatorImageContractProvider(typeof(CaliperToolImageContractProvider))]
[OperatorGenerationDependency(typeof(CaliperToolCore))]
[OperatorGenerationDependency(typeof(CaliperToolImageContractProvider))]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(MeasurementEvidenceFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行一维卡尺边缘扫描的输入图像（支持 CV_8U / CV_16U / CV_32F 位深的 1 通道灰度、3 通道 BGR 或 4 通道 BGRA 图像，计算于像素域 px）。")]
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
[OperatorParameterRule("Angle", DisabledWhenAll = new[] { "Direction!=Custom" }, HiddenWhenAll = new[] { "Direction!=Custom" }, IgnoredWhenAll = new[] { "Direction!=Custom" }, ReasonCode = CaliperToolCore.AngleRuleReasonCode)]
[OperatorParameterRule("SigmaPx", DisabledWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, HiddenWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, IgnoredWhenAll = new[] { "SubPixelMode!=gaussian_derivative" }, ReasonCode = CaliperToolCore.SigmaRuleReasonCode)]
[OperatorParameterRule("PairDirection", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = CaliperToolCore.PairParamsRuleReasonCode)]
[OperatorParameterRule("PairSelect", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = CaliperToolCore.PairParamsRuleReasonCode)]
[OperatorParameterRule("ExpectedWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = CaliperToolCore.PairParamsRuleReasonCode)]
[OperatorParameterRule("MinWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = CaliperToolCore.PairParamsRuleReasonCode)]
[OperatorParameterRule("MaxWidth", DisabledWhenAll = new[] { "MeasureMode!=edge_pairs" }, HiddenWhenAll = new[] { "MeasureMode!=edge_pairs" }, IgnoredWhenAll = new[] { "MeasureMode!=edge_pairs" }, ReasonCode = CaliperToolCore.PairParamsRuleReasonCode)]
[OperatorParameterRule("EdgeSelect", DisabledWhenAll = new[] { "MeasureMode!=single_edge" }, HiddenWhenAll = new[] { "MeasureMode!=single_edge" }, IgnoredWhenAll = new[] { "MeasureMode!=single_edge" }, ReasonCode = CaliperToolCore.EdgeSelectRuleReasonCode)]
public class CaliperToolOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CaliperTool;

    public CaliperToolOperator(ILogger<CaliperToolOperator> logger) : base(logger)
    {
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        CaliperToolCore.ValidateParameters(@operator);

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CaliperToolCore.TryGetInputEntryCaseInsensitive(
                inputs,
                "Image",
                out var matchedImageKey,
                out var hasImageValue,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        if (!hasImageValue || inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        // 若大小写与规范端口名 "Image" 不完全一致（如 "image"），先规范化键名并补调权威图像输入契约门禁
        if (!inputs.ContainsKey("Image"))
        {
            inputs.Remove(matchedImageKey);
            inputs["Image"] = rawImagePayload!;
            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Cols <= 0 || src.Rows <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var depth = src.Depth();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!CaliperToolCore.TryValidateImageLayout(
                depthName,
                src.Channels(),
                hasNonFiniteFloat,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!CaliperToolCore.TryResolveParameters(@operator, out var settings, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!CaliperToolCore.TryGetInputEntryCaseInsensitive(
                inputs,
                "SearchRegion",
                out _,
                out var hasSearchRegion,
                out var rawSearchRegion,
                out var regionKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(regionKeyError));
        }

        var normalizedSearchRegion = hasSearchRegion
            ? UnwrapOpenCvRectIfNeeded(rawSearchRegion)
            : null;
        if (!CaliperToolCore.TryResolveSearchRegion(
                normalizedSearchRegion,
                src.Cols,
                src.Rows,
                in settings,
                out var roi,
                out var scanLine,
                out var regionError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(regionError));
        }

        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        if (depth == MatType.CV_32F && !Cv2.CheckRange(grayNative, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{CaliperToolCore.FailureCodeNonFiniteInput}: Grayscale CV_32F image contains non-finite values (NaN or Infinity)."));
        }

        if (!TrySampleProfileWithNativePrecision(
                grayNative,
                depth,
                depthName,
                roi,
                in scanLine,
                settings.ProjectionTrimRatio,
                cancellationToken,
                out var profile,
                out var sampleError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(sampleError));
        }

        if (!CaliperToolCore.TryEvaluateProfileMeasurement(
                profile,
                in settings,
                in scanLine,
                out var outcome,
                out var evalError,
                cancellationToken))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(evalError));
        }

        if (!outcome.MeetsExpectedCount)
        {
            var failure = OperatorExecutionOutput.Failure(outcome.FailureMessage);
            failure.OutputData = new Dictionary<string, object>
            {
                ["EdgeModel"] = outcome.EdgeModelName,
                ["FitResidual"] = outcome.FitResidual,
                ["UncertaintyPx"] = outcome.ReportedUncertaintyPx,
                ["AmbiguityCount"] = outcome.AmbiguityCount,
                ["AmbiguityRate"] = outcome.AmbiguityRate,
                ["EdgeDiagnostics"] = outcome.EdgeDiagnostics,
                ["DetectedEdgeCount"] = outcome.TotalDetectedEdgeCount,
                ["PairCount"] = outcome.PairCount,
                ["StatusCode"] = "NoFeature"
            };
            return Task.FromResult(failure);
        }

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
            var overlayPlan = CaliperToolCore.BuildOverlayPlan(
                resultImage.Cols,
                resultImage.Rows,
                in scanLine,
                outcome,
                settings.IsSingleEdgeMode);
            RenderOverlayPlan(resultImage, overlayPlan);

            var primaryEvidenceValue = settings.IsSingleEdgeMode
                ? outcome.PrimaryEdgePosition
                : outcome.WidthValue;

            var measurementEvidence = BuildMeasurementEvidence(
                @operator,
                primaryEvidenceValue,
                outcome.ReportedUncertaintyPx,
                settings.IsGaussianDerivative,
                outcome.EdgeModelName,
                settings.EffectiveSubPixelMode,
                outcome.AmbiguityCount);

            var output = CreateImageOutput(resultImage, new Dictionary<string, object>
            {
                { "Width", outcome.WidthValue },
                { "EdgePosition", outcome.PrimaryEdgePosition },
                { "EdgePairs", outcome.OutputEdgePoints.ToList() },
                { "PairCount", outcome.PairCount },
                { "PairDistances", outcome.PairDistances.ToList() },
                { "PairScores", outcome.PairScores.ToList() },
                { "AverageDistance", outcome.AverageDistance },
                { "DistanceStdDev", outcome.DistanceStdDev },
                { "PairUncertainties", outcome.PairUncertainties.ToList() },
                { "DetectedEdgeCount", outcome.ReportedDetectedEdgeCount },
                { "SamplePitchPx", scanLine.SamplePitchPx },
                { "ProfileSampleCount", scanLine.SampleCount },
                { "StatusCode", "OK" },
                { "StatusMessage", "Success" },
                { "Confidence", 1.0 },
                { "UncertaintyPx", outcome.ReportedUncertaintyPx },
                { "RequestedSubPixelMode", settings.RequestedSubPixelMode },
                { "SubPixelMode", settings.EffectiveSubPixelMode },
                { "EdgeModel", outcome.EdgeModelName },
                { "FitResidual", outcome.FitResidual },
                { "AmbiguityCount", outcome.AmbiguityCount },
                { "AmbiguityRate", outcome.AmbiguityRate },
                { "EdgeDiagnostics", outcome.EdgeDiagnostics },
                { "MeasurementEvidence", measurementEvidence }
            });
            resultImage = null;
            // Override image width key with measured width to match operator output contract.
            output["Width"] = outcome.WidthValue;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            resultImage?.Dispose();
            resultImage = null;
            throw;
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    private static object? UnwrapOpenCvRectIfNeeded(object? rawSearchRegion) =>
        rawSearchRegion switch
        {
            Rect r => new CaliperToolRawRect(r.X, r.Y, r.Width, r.Height),
            Rect2f r2f => new CaliperToolRawRect(r2f.X, r2f.Y, r2f.Width, r2f.Height),
            Rect2d r2d => new CaliperToolRawRect(r2d.X, r2d.Y, r2d.Width, r2d.Height),
            _ => rawSearchRegion
        };

    private static bool TrySampleProfileWithNativePrecision(
        Mat grayNative,
        MatType depth,
        string depthName,
        CaliperToolRect roi,
        in CaliperToolScanLine scanLine,
        double trimRatio,
        CancellationToken cancellationToken,
        out double[] profile,
        out string error)
    {
        profile = Array.Empty<double>();
        error = string.Empty;

        if (depth == MatType.CV_8U)
        {
            if (scanLine.UseBoundedProjection)
            {
                var bytePlane = CopyMatToFlatByteArray(grayNative);
                profile = CaliperToolCore.SampleBoundedBandProfile(
                    bytePlane,
                    grayNative.Cols,
                    grayNative.Rows,
                    roi,
                    in scanLine,
                    trimRatio,
                    cancellationToken);
            }
            else
            {
                profile = IndustrialCaliperKernel.SampleBandProfile(
                    grayNative,
                    new Point2d(scanLine.StartX, scanLine.StartY),
                    new Point2d(scanLine.EndX, scanLine.EndY),
                    scanLine.LegacyAveragingThickness,
                    scanLine.SampleCount,
                    cancellationToken);
            }

            return true;
        }

        Cv2.MinMaxLoc(grayNative, out double minVal, out double maxVal);
        if (!CaliperToolCore.TryPlanContinuousIntensityDomain(
                depthName,
                minVal,
                maxVal,
                out var domainPlan,
                out error))
        {
            return false;
        }

        var rawDoubles = ExtractSingleChannelNativeAsDoubleArray(grayNative, depth);
        var mappedDoubles = new double[rawDoubles.Length];
        if (!CaliperToolCore.TryMapBufferToContinuousByteDomain(
                rawDoubles,
                in domainPlan,
                mappedDoubles,
                out error))
        {
            return false;
        }

        if (scanLine.UseBoundedProjection)
        {
            profile = CaliperToolCore.SampleBoundedBandProfile(
                mappedDoubles,
                grayNative.Cols,
                grayNative.Rows,
                roi,
                in scanLine,
                trimRatio,
                cancellationToken);
            return true;
        }

        using var workingGray64F = CreateContinuousDoubleMat(grayNative.Rows, grayNative.Cols, mappedDoubles);
        if (!Cv2.CheckRange(workingGray64F, quiet: true))
        {
            error = $"{CaliperToolCore.FailureCodeNonFiniteInput}: Continuous working grayscale image contains non-finite values.";
            return false;
        }

        profile = IndustrialCaliperKernel.SampleBandProfile(
            workingGray64F,
            new Point2d(scanLine.StartX, scanLine.StartY),
            new Point2d(scanLine.EndX, scanLine.EndY),
            scanLine.LegacyAveragingThickness,
            scanLine.SampleCount,
            cancellationToken);
        return true;
    }

    private static void RenderOverlayPlan(Mat resultImage, CaliperToolOverlayPlan overlayPlan)
    {
        if (overlayPlan.ScanSegment is { } seg)
        {
            Cv2.Line(
                resultImage,
                new Point(seg.StartX, seg.StartY),
                new Point(seg.EndX, seg.EndY),
                new Scalar(0, 255, 255),
                1);
        }

        for (var i = 0; i < overlayPlan.EdgeMarkers.Count; i++)
        {
            var marker = overlayPlan.EdgeMarkers[i];
            var color = marker.IsPairedOrSelected
                ? new Scalar(0, 255, 0)
                : new Scalar(0, 165, 255);
            Cv2.Circle(
                resultImage,
                new Point(marker.CenterX, marker.CenterY),
                marker.Radius,
                color,
                -1);
        }

        Cv2.PutText(
            resultImage,
            overlayPlan.LabelText,
            new Point(overlayPlan.LabelAnchor.X, overlayPlan.LabelAnchor.Y),
            HersheyFonts.HersheySimplex,
            0.6,
            new Scalar(255, 255, 255),
            2);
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
            new[] { "HeuristicUncertainty", "LegacyCompatibility" }
                .Concat(ambiguityCount > 0 ? new[] { "Ambiguous" } : Array.Empty<string>()));
    }

    private static byte[] CopyMatToFlatByteArray(Mat mat)
    {
        var width = mat.Cols;
        var height = mat.Rows;
        var buffer = new byte[checked(width * height)];
        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var stepBytes = (long)mat.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = (nint)(mat.Data.ToInt64() + (y * stepBytes));
            Marshal.Copy(rowPtr, buffer, y * width, width);
        }

        return buffer;
    }

    private static double[] ExtractSingleChannelNativeAsDoubleArray(Mat grayNative, MatType depth)
    {
        var width = grayNative.Cols;
        var height = grayNative.Rows;
        var total = checked(width * height);
        var result = new double[total];

        if (depth == MatType.CV_16U)
        {
            var rawShort = new short[total];
            if (grayNative.IsContinuous())
            {
                Marshal.Copy(grayNative.Data, rawShort, 0, total);
            }
            else
            {
                var stepBytes = (long)grayNative.Step();
                for (var y = 0; y < height; y++)
                {
                    var rowPtr = (nint)(grayNative.Data.ToInt64() + (y * stepBytes));
                    Marshal.Copy(rowPtr, rawShort, y * width, width);
                }
            }

            for (var i = 0; i < total; i++)
            {
                result[i] = (ushort)rawShort[i];
            }

            return result;
        }

        if (depth == MatType.CV_32F)
        {
            var rawFloat = new float[total];
            if (grayNative.IsContinuous())
            {
                Marshal.Copy(grayNative.Data, rawFloat, 0, total);
            }
            else
            {
                var stepBytes = (long)grayNative.Step();
                for (var y = 0; y < height; y++)
                {
                    var rowPtr = (nint)(grayNative.Data.ToInt64() + (y * stepBytes));
                    Marshal.Copy(rowPtr, rawFloat, y * width, width);
                }
            }

            for (var i = 0; i < total; i++)
            {
                result[i] = rawFloat[i];
            }

            return result;
        }

        throw new InvalidOperationException($"Unsupported grayscale depth '{depth}' for high-bit-depth extraction.");
    }

    private static Mat CreateContinuousDoubleMat(int rows, int cols, double[] values)
    {
        var mat = new Mat(rows, cols, MatType.CV_64FC1);
        try
        {
            Marshal.Copy(values, 0, mat.Data, values.Length);
            return mat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            mat.Dispose();
            throw;
        }
    }
}
