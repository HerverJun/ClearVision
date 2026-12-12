using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "表面缺陷检测",
    Description = "使用梯度、配准后的参考差分或局部对比度检测表面缺陷。",
    CategoryId = OperatorCategoryId.DefectDetection,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "基于梯度、参考差分和局部对比度的传统缺陷候选，需要现场样本调参与误检验证。",
    IconName = "surface-defect",
    Keywords = new[] { "surface defect", "scratch", "stain", "traditional detection" },
    Tags = new[] { "experimental", "industrial-remediation", "surface-defect" },
    Version = "2.0.1"
)]
[OperatorImageContractProvider(typeof(SurfaceDefectDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(SurfaceDefectDetectionCore))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "Image", PortDataType.Image, IsRequired = true)]
[InputPort("Reference", "Reference", PortDataType.Image, IsRequired = false)]
[OutputPort("Image", "Image", PortDataType.Image)]
[OutputPort("DefectMask", "Defect Mask", PortDataType.Image)]
[OutputPort("ResponseImage", "Response Image", PortDataType.Image)]
[OutputPort("DefectCount", "Defect Count", PortDataType.Integer)]
[OutputPort("DefectArea", "Defect Area", PortDataType.Float)]
[OutputPort("AlignmentScore", "Alignment Score", PortDataType.Float)]
[OutputPort("RejectedReason", "Rejected Reason", PortDataType.String)]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any)]
[OperatorParam("Method", "Method", "enum", DefaultValue = "GradientMagnitude", Options = new[] { "GradientMagnitude|GradientMagnitude", "ReferenceDiff|ReferenceDiff", "LocalContrast|LocalContrast" })]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 35.0, Min = 0.0, Max = 255.0)]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 20, Min = 0, Max = 10000000)]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 1000000, Min = 0, Max = 10000000)]
[OperatorParam("MorphCleanSize", "Morph Clean Size", "int", DefaultValue = 3, Min = 1, Max = 301)]
[OperatorParam("MorphMode", "Morph Mode", "enum", DefaultValue = "OpenClose", Options = new[] { "None|None", "OpenClose|Open then close", "CloseOpen|Close then open", "CloseOnly|Close only" })]
[OperatorParam("AlignmentMode", "Alignment Mode", "enum", DefaultValue = "PhaseCorrelation", Options = new[] { "None|None", "PhaseCorrelation|PhaseCorrelation" })]
[OperatorParam("NormalizationMode", "Normalization Mode", "enum", DefaultValue = "LocalMean", Options = new[] { "None|None", "LocalMean|LocalMean", "ClaheLocalMean|CLAHE + LocalMean" })]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "Auto", Options = new[] { "Auto|Auto", "Manual|Manual", "Otsu|Otsu", "ReferenceStats|ReferenceStats" })]
[OperatorParam("BackgroundKernelSize", "Background Kernel Size", "int", DefaultValue = 31, Min = 3, Max = 301)]
[OperatorParam("ClaheClipLimit", "CLAHE Clip Limit", "double", DefaultValue = 2.0, Min = 0.1, Max = 40.0)]
[OperatorParam("ClaheTileGridSize", "CLAHE Tile Grid Size", "int", DefaultValue = 8, Min = 2, Max = 64)]
[OperatorParam("ReferenceStatsSigma", "Reference Stats Sigma", "double", DefaultValue = 2.5, Min = 0.1, Max = 10.0)]
[OperatorParam("RobustReferenceStats", "Robust Reference Stats", "bool", DefaultValue = false)]
[OperatorParam("ResponseNormalizeMode", "Response Normalize Mode", "enum", DefaultValue = "RawClamp", Options = new[] { "RawClamp|Raw clamp", "MinMax|Min/max", "PercentileClip|Percentile clip" })]
[OperatorParam("ComponentFilterMode", "Component Filter Mode", "enum", DefaultValue = "AreaOnly", Options = new[] { "AreaOnly|Area only", "ResponseStats|Response statistics", "ShapeAndResponseStats|Shape and response statistics" })]
[OperatorParam("SmallNoiseAreaMax", "Small Noise Area Max", "int", DefaultValue = 0, Min = 0, Max = 10000000)]
[OperatorParam("MinElongationForSmallComponent", "Min Elongation For Small Component", "double", DefaultValue = 0.0, Min = 0.0, Max = 50.0)]
[OperatorParam("CompactNoiseAreaMax", "Compact Noise Area Max", "int", DefaultValue = 0, Min = 0, Max = 10000000)]
[OperatorParam("CompactNoiseCircularityMin", "Compact Noise Circularity Min", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0)]
[OperatorParam("CompactNoiseFillRatioMin", "Compact Noise Fill Ratio Min", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0)]
[OperatorParam("MinLocalResponseProminence", "Min Local Response Prominence", "double", DefaultValue = 0.0, Min = 0.0, Max = 255.0)]
[OperatorParam("EnableCandidateProfile", "Enable Candidate Profile", "bool", DefaultValue = false)]
[OperatorParam("CandidateProfile", "Candidate Profile", "enum", DefaultValue = "default", Options = new[] { "default|Default", "taxonomy_v2|Surface taxonomy v2" })]
[OperatorParameterRule(
    "Threshold",
    DisabledWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_THRESHOLD_IGNORED_IN_OTSU")]
[OperatorParameterRule(
    "MorphCleanSize",
    DisabledWhenAll = new[] { "MorphMode==None" },
    HiddenWhenAll = new[] { "MorphMode==None" },
    IgnoredWhenAll = new[] { "MorphMode==None" },
    ReasonCode = "SURFACE_DEFECT_MORPH_CLEAN_SIZE_ONLY_WITH_MORPH")]
[OperatorParameterRule(
    "AlignmentMode",
    DisabledWhenAll = new[] { "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_ALIGNMENT_ONLY_IN_REFERENCE_DIFF")]
[OperatorParameterRule(
    "BackgroundKernelSize",
    DisabledWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    HiddenWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    IgnoredWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    ReasonCode = "SURFACE_DEFECT_BG_KERNEL_ONLY_WITH_LOCAL_NORMALIZATION")]
[OperatorParameterRule(
    "ClaheClipLimit",
    DisabledWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    HiddenWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    IgnoredWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    ReasonCode = "SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION")]
[OperatorParameterRule(
    "ClaheTileGridSize",
    DisabledWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    HiddenWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    IgnoredWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    ReasonCode = "SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION")]
[OperatorParameterRule(
    "ReferenceStatsSigma",
    DisabledWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE")]
[OperatorParameterRule(
    "RobustReferenceStats",
    DisabledWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE")]
[OperatorParameterRule(
    "ResponseNormalizeMode",
    DisabledWhenAll = new[] { "Method!=GradientMagnitude" },
    HiddenWhenAll = new[] { "Method!=GradientMagnitude" },
    IgnoredWhenAll = new[] { "Method!=GradientMagnitude" },
    ReasonCode = "SURFACE_DEFECT_RESPONSE_NORMALIZE_ONLY_IN_GRADIENT_MAGNITUDE")]
[OperatorParameterRule(
    "SmallNoiseAreaMax",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "MinElongationForSmallComponent",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseAreaMax",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseCircularityMin",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseFillRatioMin",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "MinLocalResponseProminence",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CandidateProfile",
    DisabledWhenAll = new[] { "EnableCandidateProfile==false" },
    HiddenWhenAll = new[] { "EnableCandidateProfile==false" },
    IgnoredWhenAll = new[] { "EnableCandidateProfile==false" },
    ReasonCode = "SURFACE_DEFECT_CANDIDATE_PROFILE_ONLY_WHEN_ENABLED")]
public class SurfaceDefectDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.SurfaceDefectDetection;

    public SurfaceDefectDetectionOperator(ILogger<SurfaceDefectDetectionOperator> logger) : base(logger)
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

        var validation = ValidateParameters(@operator);
        if (!validation.IsValid)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid surface defect detection parameters."));
        }

        var method = GetStringParam(@operator, "Method", "GradientMagnitude");
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 35.0, out var manualThreshold);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MinArea", 20, out var minArea);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MaxArea", 1_000_000, out var maxArea);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MorphCleanSize", 3, out var cleanSize);
        var morphMode = GetStringParam(@operator, "MorphMode", "OpenClose");
        var alignmentMode = GetStringParam(@operator, "AlignmentMode", "PhaseCorrelation");
        var normalizationMode = GetStringParam(@operator, "NormalizationMode", "LocalMean");
        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Auto");
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "BackgroundKernelSize", 31, out var backgroundKernelSize);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ClaheClipLimit", 2.0, out var claheClipLimit);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "ClaheTileGridSize", 8, out var claheTileGridSize);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ReferenceStatsSigma", 2.5, out var referenceStatsSigma);
        var robustReferenceStats = GetBoolParam(@operator, "RobustReferenceStats", false);
        var responseNormalizeMode = GetStringParam(@operator, "ResponseNormalizeMode", "RawClamp");
        var componentFilterMode = GetStringParam(@operator, "ComponentFilterMode", "AreaOnly");
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "SmallNoiseAreaMax", 0, out var smallNoiseAreaMax);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinElongationForSmallComponent", 0.0, out var minElongationForSmallComponent);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "CompactNoiseAreaMax", 0, out var compactNoiseAreaMax);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseCircularityMin", 0.0, out var compactNoiseCircularityMin);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseFillRatioMin", 0.0, out var compactNoiseFillRatioMin);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinLocalResponseProminence", 0.0, out var minLocalResponseProminence);
        var candidateProfile = ResolveCandidateProfile(@operator);

        if (candidateProfile.Enabled && candidateProfile.Profile == SurfaceDefectDetectionCore.CandidateProfileTaxonomyV2)
        {
            method = "LocalContrast";
            thresholdMode = "Manual";
            manualThreshold = Math.Max(manualThreshold, SurfaceDefectDetectionCore.TaxonomyV2ManualThresholdFloor);
            minArea = Math.Max(minArea, 6);
            maxArea = Math.Max(maxArea, minArea);
            cleanSize = Math.Max(cleanSize, 3);
            morphMode = "CloseOpen";
            normalizationMode = "ClaheLocalMean";
            backgroundKernelSize = 21;
            claheClipLimit = 1.5;
            claheTileGridSize = 8;
            responseNormalizeMode = "RawClamp";
            componentFilterMode = "ShapeAndResponseStats";
            smallNoiseAreaMax = Math.Max(smallNoiseAreaMax, 32);
            minElongationForSmallComponent = Math.Max(minElongationForSmallComponent, 2.5);
            compactNoiseAreaMax = Math.Max(compactNoiseAreaMax, 64);
            compactNoiseCircularityMin = Math.Max(compactNoiseCircularityMin, 0.68);
            compactNoiseFillRatioMin = Math.Max(compactNoiseFillRatioMin, 0.45);
            minLocalResponseProminence = Math.Max(minLocalResponseProminence, 4.0);
            candidateProfile = candidateProfile with { Applied = true };
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

        using var response = BuildResponseMap(
            method,
            gray,
            inputs,
            alignmentMode,
            normalizationMode,
            responseNormalizeMode,
            backgroundKernelSize,
            claheClipLimit,
            claheTileGridSize,
            out var alignmentScore,
            out var alignmentShift,
            out var rejectedReason);

        if (method.Equals("ReferenceDiff", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(rejectedReason))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(rejectedReason));
        }

        if (response.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Failed to compute defect response map"));
        }

        using var binary = new Mat();
        var appliedThreshold = ApplyThreshold(response, binary, method, thresholdMode, manualThreshold, referenceStatsSigma, robustReferenceStats);
        var candidateAreaBeforeMorph = Cv2.CountNonZero(binary);

        var oddKernel = SurfaceDefectDetectionCore.ComputeOddKernelSize(cleanSize, 1);
        if (oddKernel > 1 && !morphMode.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(oddKernel, oddKernel));
            ApplyMorphology(binary, kernel, morphMode);
        }

        var candidateAreaAfterMorph = Cv2.CountNonZero(binary);

        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        Mat? resultImage = null;
        Mat? defectMask = null;
        Mat? responseImage = null;
        ImageWrapper? defectMaskWrapper = null;
        ImageWrapper? responseImageWrapper = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgrColor(src);
            defectMask = new Mat(binary.Size(), MatType.CV_8UC1, Scalar.Black);
            responseImage = response.Clone();

            var defectCount = 0;
            var defectArea = 0.0;
            var componentResponseRejectedCount = 0;
            var componentShapeRejectedCount = 0;
            var componentCompactNoiseRejectedCount = 0;
            var componentLocalProminenceRejectedCount = 0;
            Cv2.MeanStdDev(response, out var responseMean, out var responseStdDev);
            var responseStatsFilter =
                componentFilterMode.Equals("ResponseStats", StringComparison.OrdinalIgnoreCase) ||
                componentFilterMode.Equals("ShapeAndResponseStats", StringComparison.OrdinalIgnoreCase);
            var shapeStatsFilter = componentFilterMode.Equals("ShapeAndResponseStats", StringComparison.OrdinalIgnoreCase);
            var (componentMeanGate, componentPeakGate) = SurfaceDefectDetectionCore.ComputeComponentResponseGates(
                responseStatsFilter,
                appliedThreshold,
                responseMean.Val0,
                responseStdDev.Val0);

            foreach (var contour in contours)
            {
                var area = Cv2.ContourArea(contour);
                if (area < minArea || area > maxArea)
                {
                    continue;
                }

                if (responseStatsFilter &&
                    !AcceptComponentByResponseStats(response, contour, componentMeanGate, componentPeakGate, out _, out _))
                {
                    componentResponseRejectedCount++;
                    continue;
                }

                if (shapeStatsFilter &&
                    !AcceptComponentByShapeStats(
                        contour,
                        area,
                        smallNoiseAreaMax,
                        minElongationForSmallComponent,
                        compactNoiseAreaMax,
                        compactNoiseCircularityMin,
                        compactNoiseFillRatioMin,
                        out _,
                        out _,
                        out _,
                        out var shapeRejectReason))
                {
                    if (shapeRejectReason == "CompactTextureNoise")
                    {
                        componentCompactNoiseRejectedCount++;
                    }

                    componentShapeRejectedCount++;
                    continue;
                }

                if (shapeStatsFilter &&
                    !AcceptComponentByLocalResponseProminence(
                        response,
                        contour,
                        area,
                        compactNoiseAreaMax,
                        minLocalResponseProminence,
                        out _,
                        out _,
                        out _))
                {
                    componentLocalProminenceRejectedCount++;
                    continue;
                }

                defectCount++;
                defectArea += area;

                Cv2.DrawContours(defectMask, new[] { contour }, -1, Scalar.White, -1);
                var rect = Cv2.BoundingRect(contour);
                Cv2.Rectangle(resultImage, rect, new Scalar(0, 0, 255), 2);
            }

            Cv2.PutText(resultImage, $"Defects:{defectCount} Area:{defectArea:F1}", new Point(8, 24), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 2);
            Cv2.PutText(resultImage, $"Thr:{appliedThreshold:F1} Align:{alignmentScore:F2}", new Point(8, 48), HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 255, 0), 1);

            var diagnostics = new Dictionary<string, object>
            {
                { "Method", method },
                { "AlignmentMode", alignmentMode },
                { "NormalizationMode", normalizationMode },
                { "ResponseNormalizeMode", responseNormalizeMode },
                { "ComponentFilterMode", componentFilterMode },
                { "ThresholdMode", SurfaceDefectDetectionCore.ResolveThresholdMode(method, thresholdMode) },
                { "AppliedThreshold", appliedThreshold },
                { "ClaheClipLimit", claheClipLimit },
                { "ClaheTileGridSize", claheTileGridSize },
                { "RobustReferenceStats", robustReferenceStats },
                { "MorphMode", morphMode },
                { "CandidateAreaBeforeMorph", candidateAreaBeforeMorph },
                { "CandidateAreaAfterMorph", candidateAreaAfterMorph },
                { "AlignmentScore", alignmentScore },
                { "AlignmentShiftX", alignmentShift.X },
                { "AlignmentShiftY", alignmentShift.Y },
                { "CandidateCount", contours.Length },
                { "AcceptedCount", defectCount },
                { "ComponentRejectedCount", componentResponseRejectedCount + componentShapeRejectedCount + componentLocalProminenceRejectedCount },
                { "ComponentResponseRejectedCount", componentResponseRejectedCount },
                { "ComponentShapeRejectedCount", componentShapeRejectedCount },
                { "ComponentCompactNoiseRejectedCount", componentCompactNoiseRejectedCount },
                { "ComponentLocalProminenceRejectedCount", componentLocalProminenceRejectedCount },
                { "ComponentMeanGate", componentMeanGate },
                { "ComponentPeakGate", componentPeakGate },
                { "SmallNoiseAreaMax", smallNoiseAreaMax },
                { "MinElongationForSmallComponent", minElongationForSmallComponent },
                { "CompactNoiseAreaMax", compactNoiseAreaMax },
                { "CompactNoiseCircularityMin", compactNoiseCircularityMin },
                { "CompactNoiseFillRatioMin", compactNoiseFillRatioMin },
                { "MinLocalResponseProminence", minLocalResponseProminence },
                { "CandidateProfileEnabled", candidateProfile.Enabled },
                { "CandidateProfile", candidateProfile.Profile },
                { "CandidateProfileApplied", candidateProfile.Applied },
                { "RejectedReason", rejectedReason },
                { "ResponseMean", responseMean.Val0 },
                { "ResponseStdDev", responseStdDev.Val0 }
            };

            defectMaskWrapper = new ImageWrapper(defectMask);
            defectMask = null;
            responseImageWrapper = new ImageWrapper(responseImage);
            responseImage = null;

            var additional = new Dictionary<string, object>
            {
                { "DefectMask", defectMaskWrapper },
                { "ResponseImage", responseImageWrapper },
                { "DefectCount", defectCount },
                { "DefectArea", defectArea },
                { "AlignmentScore", alignmentScore },
                { "RejectedReason", rejectedReason },
                { "Diagnostics", diagnostics }
            };

            var output = CreateImageOutput(resultImage, additional);
            resultImage = null;
            defectMaskWrapper = null;
            responseImageWrapper = null;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch
        {
            resultImage?.Dispose();
            defectMask?.Dispose();
            responseImage?.Dispose();
            defectMaskWrapper?.Dispose();
            responseImageWrapper?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var method = GetStringParam(@operator, "Method", "GradientMagnitude");
        var validMethods = new[] { "GradientMagnitude", "ReferenceDiff", "LocalContrast" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be GradientMagnitude, ReferenceDiff or LocalContrast");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 35.0, out var manualThreshold) ||
            !double.IsFinite(manualThreshold) || manualThreshold < 0.0 || manualThreshold > 255.0)
        {
            return ValidationResult.Invalid("Threshold must be between 0 and 255.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MinArea", 20, out var minArea) ||
            !SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MaxArea", 1_000_000, out var maxArea) ||
            minArea < 0 || maxArea <= 0 || minArea > maxArea)
        {
            return ValidationResult.Invalid("Invalid MinArea/MaxArea range");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MorphCleanSize", 3, out var cleanSize) ||
            cleanSize < 1 || cleanSize > 301)
        {
            return ValidationResult.Invalid("MorphCleanSize must be between 1 and 301.");
        }

        var alignmentMode = GetStringParam(@operator, "AlignmentMode", "PhaseCorrelation");
        var validAlignmentModes = new[] { "None", "PhaseCorrelation" };
        if (!validAlignmentModes.Contains(alignmentMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("AlignmentMode must be None or PhaseCorrelation");
        }

        var normalizationMode = GetStringParam(@operator, "NormalizationMode", "LocalMean");
        var validNormalizationModes = new[] { "None", "LocalMean", "ClaheLocalMean" };
        if (!validNormalizationModes.Contains(normalizationMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("NormalizationMode must be None, LocalMean or ClaheLocalMean");
        }

        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Auto");
        var validThresholdModes = new[] { "Auto", "Manual", "Otsu", "ReferenceStats" };
        if (!validThresholdModes.Contains(thresholdMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdMode must be Auto, Manual, Otsu or ReferenceStats");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "BackgroundKernelSize", 31, out var backgroundKernelSize) ||
            backgroundKernelSize < 3 || backgroundKernelSize > 301)
        {
            return ValidationResult.Invalid("BackgroundKernelSize must be between 3 and 301.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ReferenceStatsSigma", 2.5, out var referenceStatsSigma) ||
            !double.IsFinite(referenceStatsSigma) || referenceStatsSigma < 0.1 || referenceStatsSigma > 10.0)
        {
            return ValidationResult.Invalid("ReferenceStatsSigma must be between 0.1 and 10.");
        }

        var morphMode = GetStringParam(@operator, "MorphMode", "OpenClose");
        var validMorphModes = new[] { "None", "OpenClose", "CloseOpen", "CloseOnly" };
        if (!validMorphModes.Contains(morphMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("MorphMode must be None, OpenClose, CloseOpen or CloseOnly");
        }

        var responseNormalizeMode = GetStringParam(@operator, "ResponseNormalizeMode", "RawClamp");
        var validResponseNormalizeModes = new[] { "RawClamp", "MinMax", "PercentileClip" };
        if (!validResponseNormalizeModes.Contains(responseNormalizeMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ResponseNormalizeMode must be RawClamp, MinMax or PercentileClip");
        }

        var componentFilterMode = GetStringParam(@operator, "ComponentFilterMode", "AreaOnly");
        var validComponentFilterModes = new[] { "AreaOnly", "ResponseStats", "ShapeAndResponseStats" };
        if (!validComponentFilterModes.Contains(componentFilterMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ComponentFilterMode must be AreaOnly, ResponseStats or ShapeAndResponseStats");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "SmallNoiseAreaMax", 0, out var smallNoiseAreaMax) ||
            smallNoiseAreaMax < 0)
        {
            return ValidationResult.Invalid("SmallNoiseAreaMax must be non-negative.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinElongationForSmallComponent", 0.0, out var minElongationForSmallComponent) ||
            !double.IsFinite(minElongationForSmallComponent) || minElongationForSmallComponent < 0.0 || minElongationForSmallComponent > 50.0)
        {
            return ValidationResult.Invalid("MinElongationForSmallComponent must be between 0 and 50.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "CompactNoiseAreaMax", 0, out var compactNoiseAreaMax) ||
            compactNoiseAreaMax < 0)
        {
            return ValidationResult.Invalid("CompactNoiseAreaMax must be non-negative.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseCircularityMin", 0.0, out var compactNoiseCircularityMin) ||
            !double.IsFinite(compactNoiseCircularityMin) || compactNoiseCircularityMin < 0.0 || compactNoiseCircularityMin > 1.0)
        {
            return ValidationResult.Invalid("CompactNoiseCircularityMin must be between 0 and 1.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseFillRatioMin", 0.0, out var compactNoiseFillRatioMin) ||
            !double.IsFinite(compactNoiseFillRatioMin) || compactNoiseFillRatioMin < 0.0 || compactNoiseFillRatioMin > 1.0)
        {
            return ValidationResult.Invalid("CompactNoiseFillRatioMin must be between 0 and 1.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinLocalResponseProminence", 0.0, out var minLocalResponseProminence) ||
            !double.IsFinite(minLocalResponseProminence) || minLocalResponseProminence < 0.0 || minLocalResponseProminence > 255.0)
        {
            return ValidationResult.Invalid("MinLocalResponseProminence must be between 0 and 255.");
        }

        var candidateProfile = ResolveCandidateProfile(@operator);
        if (!SurfaceDefectDetectionCore.IsSupportedCandidateProfile(candidateProfile.Profile))
        {
            return ValidationResult.Invalid("CandidateProfile must be 'default' or 'taxonomy_v2'.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ClaheClipLimit", 2.0, out var claheClipLimit) ||
            !double.IsFinite(claheClipLimit) || claheClipLimit <= 0 || claheClipLimit > 40)
        {
            return ValidationResult.Invalid("ClaheClipLimit must be in (0, 40].");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "ClaheTileGridSize", 8, out var claheTileGridSize) ||
            claheTileGridSize < 2 || claheTileGridSize > 64)
        {
            return ValidationResult.Invalid("ClaheTileGridSize must be between 2 and 64.");
        }

        return ValidationResult.Valid();
    }

    private Mat BuildResponseMap(
        string method,
        Mat gray,
        Dictionary<string, object>? inputs,
        string alignmentMode,
        string normalizationMode,
        string responseNormalizeMode,
        int backgroundKernelSize,
        double claheClipLimit,
        int claheTileGridSize,
        out double alignmentScore,
        out Point2d alignmentShift,
        out string rejectedReason)
    {
        alignmentScore = 0;
        alignmentShift = new Point2d(0, 0);
        rejectedReason = string.Empty;

        switch (method.ToLowerInvariant())
        {
            case "gradientmagnitude":
            {
                using var normalized = NormalizeForComparison(gray, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
                using var gradX = new Mat();
                using var gradY = new Mat();
                using var magnitude = new Mat();
                Cv2.Sobel(normalized, gradX, MatType.CV_32FC1, 1, 0, 3);
                Cv2.Sobel(normalized, gradY, MatType.CV_32FC1, 0, 1, 3);
                Cv2.Magnitude(gradX, gradY, magnitude);
                return NormalizeResponseToByte(magnitude, responseNormalizeMode);
            }

            case "referencediff":
            {
                if (!TryGetInputImage(inputs, "Reference", out var referenceWrapper) || referenceWrapper == null)
                {
                    rejectedReason = "Reference image is required in ReferenceDiff mode";
                    return new Mat();
                }

                var reference = referenceWrapper.GetMat();
                if (reference.Empty())
                {
                    rejectedReason = "Reference image is invalid";
                    return new Mat();
                }

                using var referenceGray = OperatorImageDepthHelper.EnsureSingleChannelGray(reference);
                using var resized = EnsureSize(referenceGray, gray.Size());
                using var aligned = AlignReferenceToSource(gray, resized, alignmentMode, out alignmentScore, out alignmentShift, out rejectedReason);
                if (!string.IsNullOrWhiteSpace(rejectedReason))
                {
                    return new Mat();
                }

                using var normalizedSource = NormalizeForComparison(gray, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
                using var normalizedReference = NormalizeForComparison(aligned, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);

                var result = new Mat();
                try
                {
                    Cv2.Absdiff(normalizedSource, normalizedReference, result);
                    return result;
                }
                catch
                {
                    result.Dispose();
                    throw;
                }
            }

            case "localcontrast":
            {
                var localNormalizationMode = normalizationMode.Equals("None", StringComparison.OrdinalIgnoreCase)
                    ? "LocalMean"
                    : normalizationMode;
                return NormalizeForComparison(gray, localNormalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
            }

            default:
                throw new InvalidOperationException("Unsupported defect detection method");
        }
    }

    private static Mat EnsureSize(Mat source, Size size)
    {
        if (source.Size() == size)
        {
            return source.Clone();
        }

        var resized = new Mat();
        try
        {
            Cv2.Resize(source, resized, size);
            return resized;
        }
        catch
        {
            resized.Dispose();
            throw;
        }
    }

    private static void ApplyMorphology(Mat binary, Mat kernel, string morphMode)
    {
        if (morphMode.Equals("CloseOnly", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
            return;
        }

        if (morphMode.Equals("CloseOpen", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
            Cv2.MorphologyEx(binary, binary, MorphTypes.Open, kernel);
            return;
        }

        Cv2.MorphologyEx(binary, binary, MorphTypes.Open, kernel);
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
    }

    private static Mat NormalizeResponseToByte(Mat response32, string responseNormalizeMode)
    {
        var result = new Mat();
        try
        {
            if (responseNormalizeMode.Equals("RawClamp", StringComparison.OrdinalIgnoreCase))
            {
                response32.ConvertTo(result, MatType.CV_8UC1);
                return result;
            }

            if (responseNormalizeMode.Equals("MinMax", StringComparison.OrdinalIgnoreCase))
            {
                using var normalized = new Mat();
                Cv2.Normalize(response32, normalized, 0, 255, NormTypes.MinMax);
                normalized.ConvertTo(result, MatType.CV_8UC1);
                return result;
            }

            var (low, high) = EstimateFloatPercentiles(response32, 0.01, 0.99);
            if (!SurfaceDefectDetectionCore.TryComputeLinearByteMapping(low, high, out var scale, out var shift))
            {
                using var normalized = new Mat();
                Cv2.Normalize(response32, normalized, 0, 255, NormTypes.MinMax);
                normalized.ConvertTo(result, MatType.CV_8UC1);
                return result;
            }

            response32.ConvertTo(result, MatType.CV_8UC1, scale, shift);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static (double Low, double High) EstimateFloatPercentiles(Mat values32f, double lowPercentile, double highPercentile)
    {
        var stride = SurfaceDefectDetectionCore.ComputeSamplingStride(values32f.Rows, values32f.Cols);
        var estimatedCount = (int)Math.Min((long)values32f.Rows * values32f.Cols, 262_144L);
        var values = new List<float>(Math.Max(0, estimatedCount));
        for (var y = 0; y < values32f.Rows; y += stride)
        {
            for (var x = 0; x < values32f.Cols; x += stride)
            {
                var value = values32f.At<float>(y, x);
                if (float.IsFinite(value))
                {
                    values.Add(value);
                }
            }
        }

        return SurfaceDefectDetectionCore.ComputeFloatPercentiles(values, lowPercentile, highPercentile);
    }

    private static Mat NormalizeForComparison(
        Mat gray,
        string normalizationMode,
        int backgroundKernelSize,
        double claheClipLimit,
        int claheTileGridSize)
    {
        if (normalizationMode.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return gray.Clone();
        }

        using var comparisonSource = CreateComparisonSource(gray, normalizationMode, claheClipLimit, claheTileGridSize);
        var kernelSize = SurfaceDefectDetectionCore.ComputeOddKernelSize(backgroundKernelSize, 3);

        using var background = new Mat();
        Cv2.GaussianBlur(comparisonSource, background, new Size(kernelSize, kernelSize), 0);

        var normalized = new Mat();
        try
        {
            Cv2.Absdiff(comparisonSource, background, normalized);
            return normalized;
        }
        catch
        {
            normalized.Dispose();
            throw;
        }
    }

    private static Mat CreateComparisonSource(Mat gray, string normalizationMode, double claheClipLimit, int claheTileGridSize)
    {
        if (!normalizationMode.Equals("ClaheLocalMean", StringComparison.OrdinalIgnoreCase))
        {
            return gray.Clone();
        }

        using var gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
        using var clahe = Cv2.CreateCLAHE(
            Math.Clamp(claheClipLimit, 0.1, 40.0),
            new Size(Math.Clamp(claheTileGridSize, 2, 64), Math.Clamp(claheTileGridSize, 2, 64)));
        var enhanced = new Mat();
        try
        {
            clahe.Apply(gray8, enhanced);
            return enhanced;
        }
        catch
        {
            enhanced.Dispose();
            throw;
        }
    }

    private static bool AcceptComponentByResponseStats(
        Mat response,
        Point[] contour,
        double componentMeanGate,
        double componentPeakGate,
        out double componentMean,
        out double componentPeak)
    {
        var bounds = Cv2.BoundingRect(contour);
        var (rx, ry, rw, rh) = SurfaceDefectDetectionCore.ComputePaddedRoi(
            bounds.X, bounds.Y, bounds.Width, bounds.Height, response.Width, response.Height, 0);
        if (rw <= 0 || rh <= 0)
        {
            componentMean = 0.0;
            componentPeak = 0.0;
            return false;
        }

        var roiRect = new Rect(rx, ry, rw, rh);
        using var responseRoi = new Mat(response, roiRect);
        using var mask = new Mat(roiRect.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1, LineTypes.Link8, null, int.MaxValue, new Point(-rx, -ry));
        componentMean = Cv2.Mean(responseRoi, mask).Val0;
        Cv2.MinMaxLoc(responseRoi, out _, out componentPeak, out _, out _, mask);
        return SurfaceDefectDetectionCore.AcceptComponentByResponseStats(
            componentMean, componentPeak, componentMeanGate, componentPeakGate);
    }

    private static bool AcceptComponentByShapeStats(
        Point[] contour,
        double area,
        int smallNoiseAreaMax,
        double minElongationForSmallComponent,
        int compactNoiseAreaMax,
        double compactNoiseCircularityMin,
        double compactNoiseFillRatioMin,
        out double elongation,
        out double fillRatio,
        out double circularity,
        out string rejectReason)
    {
        var minAreaRect = Cv2.MinAreaRect(contour);
        var perimeter = Cv2.ArcLength(contour, true);
        return SurfaceDefectDetectionCore.EvaluateComponentShapeStats(
            area,
            minAreaRect.Size.Width,
            minAreaRect.Size.Height,
            perimeter,
            smallNoiseAreaMax,
            minElongationForSmallComponent,
            compactNoiseAreaMax,
            compactNoiseCircularityMin,
            compactNoiseFillRatioMin,
            out elongation,
            out fillRatio,
            out circularity,
            out rejectReason);
    }

    private static bool AcceptComponentByLocalResponseProminence(
        Mat response,
        Point[] contour,
        double area,
        int compactNoiseAreaMax,
        double minLocalResponseProminence,
        out double componentMean,
        out double ringMean,
        out double peakProminence)
    {
        componentMean = 0.0;
        ringMean = 0.0;
        peakProminence = 0.0;
        if (compactNoiseAreaMax <= 0 || minLocalResponseProminence <= 0.0 || area > compactNoiseAreaMax)
        {
            return true;
        }

        var bounds = Cv2.BoundingRect(contour);
        var (rx, ry, rw, rh) = SurfaceDefectDetectionCore.ComputePaddedRoi(
            bounds.X, bounds.Y, bounds.Width, bounds.Height, response.Width, response.Height, 4);
        if (rw <= 0 || rh <= 0)
        {
            return true;
        }

        var roiRect = new Rect(rx, ry, rw, rh);
        using var responseRoi = new Mat(response, roiRect);
        using var mask = new Mat(roiRect.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1, LineTypes.Link8, null, int.MaxValue, new Point(-rx, -ry));
        componentMean = Cv2.Mean(responseRoi, mask).Val0;
        Cv2.MinMaxLoc(responseRoi, out _, out var componentPeak, out _, out _, mask);

        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(9, 9));
        using var dilated = new Mat();
        Cv2.Dilate(mask, dilated, kernel);
        using var ring = new Mat();
        Cv2.Subtract(dilated, mask, ring);
        if (Cv2.CountNonZero(ring) <= 0)
        {
            return true;
        }

        ringMean = Cv2.Mean(responseRoi, ring).Val0;
        return SurfaceDefectDetectionCore.EvaluateLocalResponseProminence(
            area,
            compactNoiseAreaMax,
            minLocalResponseProminence,
            componentPeak,
            ringMean,
            out peakProminence);
    }

    private sealed record CandidateProfileState(bool Enabled, string Profile, bool Applied = false);

    private CandidateProfileState ResolveCandidateProfile(Operator @operator)
    {
        return new CandidateProfileState(
            GetBoolParam(@operator, "EnableCandidateProfile", false),
            SurfaceDefectDetectionCore.NormalizeCandidateProfile(
                GetStringParam(@operator, "CandidateProfile", SurfaceDefectDetectionCore.CandidateProfileDefault)));
    }

    private static Mat AlignReferenceToSource(
        Mat sourceGray,
        Mat referenceGray,
        string alignmentMode,
        out double alignmentScore,
        out Point2d alignmentShift,
        out string rejectedReason)
    {
        alignmentScore = 1.0;
        alignmentShift = new Point2d(0, 0);
        rejectedReason = string.Empty;

        if (alignmentMode.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return referenceGray.Clone();
        }

        Mat? aligned = null;
        try
        {
            using var source32 = new Mat();
            using var reference32 = new Mat();
            sourceGray.ConvertTo(source32, MatType.CV_32FC1);
            referenceGray.ConvertTo(reference32, MatType.CV_32FC1);

            using var window = new Mat();
            var rawShift = Cv2.PhaseCorrelate(source32, reference32, window, out var response);
            // PhaseCorrelate reports the shift from source toward reference; invert it because we warp the reference onto the source.
            var shift = new Point2d(-rawShift.X, -rawShift.Y);
            alignmentScore = double.IsFinite(response) ? response : 0.0;
            alignmentShift = double.IsFinite(shift.X) && double.IsFinite(shift.Y) ? shift : new Point2d(0, 0);

            if (!double.IsFinite(response) || !double.IsFinite(shift.X) || !double.IsFinite(shift.Y))
            {
                rejectedReason = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
                    shift.X, shift.Y, response, sourceGray.Width, sourceGray.Height, 0.0, 0.0);
                return referenceGray.Clone();
            }

            using var transform = new Mat(2, 3, MatType.CV_64FC1, Scalar.All(0));
            transform.Set(0, 0, 1.0);
            transform.Set(1, 1, 1.0);
            transform.Set(0, 2, shift.X);
            transform.Set(1, 2, shift.Y);

            aligned = new Mat();
            Cv2.WarpAffine(referenceGray, aligned, transform, sourceGray.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);

            var baselineDifference = ComputeMeanAbsoluteDifference(sourceGray, referenceGray);
            var alignedDifference = ComputeMeanAbsoluteDifference(sourceGray, aligned);

            rejectedReason = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
                shift.X,
                shift.Y,
                response,
                sourceGray.Width,
                sourceGray.Height,
                baselineDifference,
                alignedDifference);

            if (!string.IsNullOrEmpty(rejectedReason))
            {
                aligned.Dispose();
                aligned = null;
                return referenceGray.Clone();
            }

            var result = aligned;
            aligned = null;
            return result;
        }
        catch (Exception ex)
        {
            aligned?.Dispose();
            alignmentScore = 0.0;
            alignmentShift = new Point2d(0, 0);
            rejectedReason = $"Alignment failed: {ex.Message}";
            return referenceGray.Clone();
        }
    }

    private static double ComputeMeanAbsoluteDifference(Mat first, Mat second)
    {
        using var diff = new Mat();
        Cv2.Absdiff(first, second, diff);
        return Cv2.Mean(diff).Val0;
    }

    private static double ApplyThreshold(
        Mat response,
        Mat binary,
        string method,
        string thresholdMode,
        double manualThreshold,
        double referenceStatsSigma,
        bool robustReferenceStats)
    {
        var resolvedMode = SurfaceDefectDetectionCore.ResolveThresholdMode(method, thresholdMode);
        switch (resolvedMode.ToLowerInvariant())
        {
            case "manual":
                Cv2.Threshold(response, binary, manualThreshold, 255, ThresholdTypes.Binary);
                return manualThreshold;
            case "otsu":
                Cv2.MinMaxLoc(response, out double minVal, out double maxVal);
                if (maxVal <= minVal)
                {
                    binary.Create(response.Size(), MatType.CV_8UC1);
                    binary.SetTo(Scalar.Black);
                    return minVal;
                }

                return Cv2.Threshold(response, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            case "referencestats":
                var computed = robustReferenceStats
                    ? ComputeRobustReferenceStatsThreshold(response, manualThreshold, referenceStatsSigma)
                    : ComputeReferenceStatsThreshold(response, manualThreshold, referenceStatsSigma);
                Cv2.Threshold(response, binary, computed, 255, ThresholdTypes.Binary);
                return computed;
            default:
                Cv2.Threshold(response, binary, manualThreshold, 255, ThresholdTypes.Binary);
                return manualThreshold;
        }
    }

    private static double ComputeReferenceStatsThreshold(Mat response, double manualFloor, double sigma)
    {
        Cv2.MeanStdDev(response, out var mean, out var stddev);
        return SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(mean.Val0, stddev.Val0, manualFloor, sigma);
    }

    private static double ComputeRobustReferenceStatsThreshold(Mat response, double manualFloor, double sigma)
    {
        using var responseByte = response.Depth() == MatType.CV_8U
            ? response.Clone()
            : OperatorImageDepthHelper.ConvertSingleChannelToByte(response, out _, out _);

        var histogram = BuildByteHistogram(responseByte);
        var computedByte = SurfaceDefectDetectionCore.ComputeRobustReferenceStatsThresholdByte(histogram, manualFloor, sigma);

        return response.Depth() == MatType.CV_8U
            ? computedByte
            : OperatorImageDepthHelper.ResolveThresholdToNativeRange(response, computedByte);
    }

    private static int[] BuildByteHistogram(Mat image)
    {
        if (image.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException("Expected a single-channel 8-bit image.", nameof(image));
        }

        var histogram = new int[256];
        for (var y = 0; y < image.Rows; y++)
        {
            for (var x = 0; x < image.Cols; x++)
            {
                histogram[image.At<byte>(y, x)]++;
            }
        }

        return histogram;
    }
}
