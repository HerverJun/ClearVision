using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "像素世界映射",
    Description = "通过 CalibrationBundleV2 执行坐标转换，可使用 Transform2D 或相机射线与平面求交。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "coordinate-transform",
    Keywords = new[] { "pixel", "world", "coordinate", "transform", "calibration", "ray-plane" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多坐标系双向像素-世界映射（支持二维平面变换与三维相机射线-平面求交）",
    CoreApi = "SpatialCalibrationTransformService.TryTransformPlanar / Ray-Plane Intersection + BrownConrady/KannalaBrandt Undistort",
    ImplementationStrategy = "支持内联标定包或运行时标定资产解析；若标定包携带 Transform2D 则走二维平面正逆变换，若携带相机内参/外参则走三维相机视线去畸变（兼容 Brown-Conrady 与 Kannala-Brandt）与指定高度 Z 世界平面求交（或反向投影加畸变）；自动感知并传递 ROI/整图 SpatialContextV1 坐标系链、量纲换算与往返精度验证报告。",
    TimeComplexity = "O(M)（M 为待转换点数量，迭代反向去畸变每点固定常数次收敛）；含可视化绘制时附加 O(W*H)",
    TypicalLatency = "< 1 ms（百点以内纯坐标映射与精度自检）；约 1~3 ms（含可视化图像渲染）",
    SpaceComplexity = "O(M + W*H)（始终生成或基于输入图像克隆输出可视化图像）",
    SuitableUseCases = new[] { "批量特征点在整图像素、ROI 局部像素、去畸变像素与二维世界平面（指定 Z 高度）之间的双向坐标转换。", "串联在 ROI 裁剪算子之后，自动利用 SpatialContextV1 补偿 ROI 偏移量并输出世界物理坐标。" },
    UnsuitableUseCases = new[] { "未知目标表面高度 Z 的任意三维曲面单目深度恢复（单目射线求交必须已知目标所在平面 WorldPlaneZ）。", "视线方向与目标世界平面近似平行（掠射角接近 0°）的极端几何构型。" },
    KnownLimitations = new[] { "仅接受 Quality.Accepted 为 true 的 CalibrationBundleV2 标定包或已发布运行时标定资产。", "未提供输入图像时默认生成 640x480 黑色背景可视化预览图。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PixelToWorldTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(PixelToWorldTransformCore))]
[OperatorGenerationDependency(typeof(PixelToWorldTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[OperatorGenerationDependency(typeof(CalibrationPlanarTransformRuntime))]
[OperatorGenerationDependency(typeof(SpatialCalibrationTransformService))]
[OperatorGenerationDependency(typeof(SpatialContextV1))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Calibration/SpatialContextV1.cs")]
[OperatorGenerationDependency(typeof(SpatialTransform2DV1))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选背景图像；提供时在其上绘制输入点与转换结果可视化，并读取其关联的图像空间上下文（SpatialContext）。")]
[InputPort("Points", "输入点集", PortDataType.PointList, IsRequired = false, Description = "待转换的二维或三维点列表；未连接时自动回退使用参数 InputPointX 与 InputPointY 构成单点输入。")]
[InputPort("CalibrationData", "标定数据", PortDataType.String, IsRequired = false, Description = "通过质量门禁的 CalibrationBundleV2 JSON 字符串；未连接时可通过运行时标定资产 ID 或内联参数解析。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "绘制了输入坐标点与转换后坐标映射标注的可视化结果图像。")]
[OutputPort("TransformedPoints", "转换后点集", PortDataType.PointList, Description = "转换至目标坐标系后的输出点列表（Position 列表），同时附带更新后的 TransformedPointsSpatialContext 侧车数据。")]
[OutputPort("TransformResult", "变换详情", PortDataType.Any, Description = "包含实际生效的输入/输出坐标系、量纲单位、变换路径链、标定资产版本与诊断日志的结构化字典。")]
[OperatorParam("TransformMode", "Transform Mode", "enum", DefaultValue = "PixelToWorld", Options = new[] { "PixelToWorld|像素到世界坐标", "WorldToPixel|世界到像素坐标" }, Description = "映射方向：PixelToWorld 将图像/ROI 像素坐标映射至世界物理坐标；WorldToPixel 将世界物理坐标反向投影回像素坐标。")]
[OperatorParam("InputFrame", "Input Frame", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动推断", "ImageFull|整图像素坐标系", "RoiLocal|ROI局部坐标系", "Undistorted|去畸变像素坐标系", "World2D|二维世界坐标系" }, Description = "输入点所属参考坐标系：Auto 会优先根据上游点集的 SpatialContextV1 自动识别整图或 ROI 局部坐标并自动补偿偏移。")]
[OperatorParam("OutputFrame", "Output Frame", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动推断", "ImageFull|整图像素坐标系", "RoiLocal|ROI局部坐标系", "Undistorted|去畸变像素坐标系", "World2D|二维世界坐标系" }, Description = "期望输出的目标参考坐标系：Auto 在正向模式下默认输出 World2D，反向模式下默认输出 ImageFull 整图像素系。")]
[OperatorParam("WorldPlaneZ", "World Plane Z (mm)", "double", DefaultValue = 0.0, Description = "相机射线-平面求交路径下目标工作平面在世界坐标系中的 Z 轴高度（单位：mm，默认 0.0 即标定板基准面）。")]
[OperatorParam("UnitScale", "Unit Scale (mm per unit)", "double", DefaultValue = 1.0, Min = 0.0001, Max = 10000.0, Description = "每个标定世界坐标单位对应的毫米换算系数（mm/unit，范围 0.0001~10000.0，标定单位为 mm 时保持 1.0）。")]
[OperatorParam("InputPointX", "Input Point X (Single Point Mode)", "double", DefaultValue = 0.0, Description = "未连接 Points 点集输入端口时，单点转换模式下使用的输入点 X 坐标（像素 px 或世界物理单位）。")]
[OperatorParam("InputPointY", "Input Point Y (Single Point Mode)", "double", DefaultValue = 0.0, Description = "未连接 Points 点集输入端口时，单点转换模式下使用的输入点 Y 坐标（像素 px 或世界物理单位）。")]
[OperatorParam("CalibrationAssetId", "Runtime Calibration Asset Id", "string", DefaultValue = "", IsRequired = false, Description = "未直接传入 CalibrationData 时，从工程运行时资产库检索标定包的标定资产 ID。")]
[OperatorParam("CalibrationBundleId", "Runtime Calibration Bundle Id", "string", DefaultValue = "", IsRequired = false, Description = "未直接传入 CalibrationData 时，按指定标定包唯一 BundleId 精确绑定运行时标定数据。")]
[OperatorParam("CalibrationData", "Calibration Data", "string", DefaultValue = "", IsRequired = false, Description = "未连接 CalibrationData 输入端口时使用的内联 CalibrationBundleV2 JSON 字符串。")]
[OperatorParam("UseDistortion", "Use Distortion Model", "bool", DefaultValue = true, Description = "在三维相机射线投影/反投影路径中是否启用标定包内的镜头畸变模型（Brown-Conrady 或鱼眼 Kannala-Brandt）。")]
[OperatorParam("GenerateReport", "Generate Accuracy Report", "bool", DefaultValue = true, Description = "是否对转换点执行正逆往返重投影自检并生成包含最大/平均往返残差的 AccuracyReport 精度报告。")]
[OperatorParameterRule(
    "CalibrationData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationData" },
    ReasonCode = "PIXEL_TO_WORLD_CALIBRATION_DATA_SATISFIED_BY_INPUT_PORT")]
public class PixelToWorldTransformOperator : OperatorBase
{
    private const double Epsilon = PixelToWorldTransformCore.Epsilon;

    public override OperatorType OperatorType => OperatorType.PixelToWorldTransform;

    public PixelToWorldTransformOperator(ILogger<PixelToWorldTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PixelToWorldTransformCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!PixelToWorldTransformCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var isPixelToWorld = parameters.IsPixelToWorld;
        var worldPlaneZ = parameters.WorldPlaneZ;
        var configuredUnitScale = parameters.UnitScale;
        var requestedInputFrame = parameters.InputFrame;
        var requestedOutputFrame = parameters.OutputFrame;
        var useDistortion = parameters.UseDistortion;
        var generateReport = parameters.GenerateReport;

        if (!TryResolveCalibrationData(@operator, inputs, out var calibrationJson, out var runtimeCalibrationAsset, out var calibrationResolveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(calibrationResolveError ?? "CalibrationBundleV2 data is required."));
        }

        if (!PixelToWorldTransformCore.TryValidateCalibrationBundleJson(calibrationJson, out var bundle, out var bundleError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(bundleError));
        }

        if (!SpatialCalibrationTransformService.TryResolveWorldUnitContract(
                bundle.Unit,
                configuredUnitScale,
                PixelToWorldTransformCore.IsParameterExplicitlyConfigured(@operator, "UnitScale"),
                out var worldUnit,
                out var unitError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(unitError));
        }

        if (!TryGetInputPoints(parameters, inputs, out var inputPoints, out var pointError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(pointError));
        }

        if (!TryResolveInputSpatialContexts(
                inputs,
                out var pointsSpatialContext,
                out var imageSpatialContext,
                out var spatialContextDiagnostics,
                out var omitImageSpatialContextSidecar,
                out var pointsSpatialContextProvided,
                out var spatialContextError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(spatialContextError));
        }

        if (bundle.Transform2D != null)
        {
            return Task.FromResult(ExecutePlanarPath(
                @operator,
                inputs,
                bundle,
                runtimeCalibrationAsset,
                inputPoints,
                pointsSpatialContext,
                imageSpatialContext,
                omitImageSpatialContextSidecar,
                pointsSpatialContextProvided,
                spatialContextDiagnostics,
                isPixelToWorld,
                requestedInputFrame,
                requestedOutputFrame,
                worldPlaneZ,
                worldUnit,
                generateReport));
        }

        return Task.FromResult(ExecuteRayPlanePath(
            @operator,
            inputs,
            bundle,
            runtimeCalibrationAsset,
            inputPoints,
            pointsSpatialContext,
            imageSpatialContext,
            omitImageSpatialContextSidecar,
            pointsSpatialContextProvided,
            spatialContextDiagnostics,
            isPixelToWorld,
            requestedInputFrame,
            requestedOutputFrame,
            worldPlaneZ,
            worldUnit,
            useDistortion,
            generateReport));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PixelToWorldTransformCore.ValidateParameters(@operator);

    private OperatorExecutionOutput ExecutePlanarPath(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CalibrationBundleV2 bundle,
        RuntimeCalibrationBundleAsset? runtimeCalibrationAsset,
        IReadOnlyList<Point3d> inputPoints,
        SpatialContextV1? spatialContext,
        SpatialContextV1? imageSpatialContext,
        bool omitImageSpatialContextSidecar,
        bool pointsSpatialContextProvided,
        IReadOnlyList<string> spatialContextDiagnostics,
        bool isPixelToWorld,
        string? requestedInputFrame,
        string? requestedOutputFrame,
        double worldPlaneZ,
        WorldUnitContract worldUnit,
        bool generateReport)
    {
        if (!IsSupportedPlanarKind(bundle.CalibrationKind))
        {
            return OperatorExecutionOutput.Failure(
                $"Planar path requires CalibrationKind PlanarTransform2D/RigidTransform2D, got {bundle.CalibrationKind}.");
        }

        if (!CalibrationPlanarTransformRuntime.TryCreate(
                bundle,
                new[] { TransformModelV2.ScaleOffset, TransformModelV2.Rigid, TransformModelV2.Similarity, TransformModelV2.Affine, TransformModelV2.Homography },
                out var runtime,
                out var runtimeError))
        {
            return OperatorExecutionOutput.Failure(runtimeError);
        }

        if (!SpatialCalibrationTransformService.TryTransformPlanar(
                new SpatialCalibrationTransformRequest(
                    inputPoints,
                    spatialContext,
                    bundle,
                    runtime,
                    isPixelToWorld
                        ? SpatialCalibrationTransformMode.PixelToWorld
                        : SpatialCalibrationTransformMode.WorldToPixel,
                    worldPlaneZ,
                    worldUnit,
                    pointsSpatialContextProvided,
                    requestedInputFrame,
                    requestedOutputFrame),
                out var transformResult,
                out var transformError))
        {
            return OperatorExecutionOutput.Failure(transformError);
        }

        Dictionary<string, object>? accuracyReport = null;
        if (generateReport &&
            !TryBuildPlanarAccuracyReport(
                bundle,
                worldUnit,
                runtime,
                spatialContext,
                inputPoints,
                transformResult.OutputPoints,
                isPixelToWorld,
                transformResult,
                transformResult.Diagnostics,
                out accuracyReport,
                out var reportError))
        {
            return OperatorExecutionOutput.Failure(reportError);
        }
        var outputDiagnostics = transformResult.Diagnostics.Concat(spatialContextDiagnostics).ToList();

        return BuildSuccessOutput(
            @operator,
            inputs,
            inputPoints,
            transformResult.OutputPoints,
            isPixelToWorld ? "PixelToWorld" : "WorldToPixel",
            "PlanarTransform2D",
            runtime.Model.ToString(),
            bundle,
            runtimeCalibrationAsset,
            transformResult,
            imageSpatialContext,
            omitImageSpatialContextSidecar,
            worldPlaneZ,
            worldUnit.MillimetersPerUnit,
            generateReport,
            accuracyReport,
            outputDiagnostics);
    }

    private OperatorExecutionOutput ExecuteRayPlanePath(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CalibrationBundleV2 bundle,
        RuntimeCalibrationBundleAsset? runtimeCalibrationAsset,
        IReadOnlyList<Point3d> inputPoints,
        SpatialContextV1? spatialContext,
        SpatialContextV1? imageSpatialContext,
        bool omitImageSpatialContextSidecar,
        bool pointsSpatialContextProvided,
        IReadOnlyList<string> spatialContextDiagnostics,
        bool isPixelToWorld,
        string? requestedInputFrame,
        string? requestedOutputFrame,
        double worldPlaneZ,
        WorldUnitContract worldUnit,
        bool useDistortion,
        bool generateReport)
    {
        if (!TryCreateRayPlaneContext(bundle, out var context, out var contextError))
        {
            return OperatorExecutionOutput.Failure(contextError);
        }

        if (!TryCreateDistortionContext(bundle, useDistortion, out var distortion, out var distortionError))
        {
            return OperatorExecutionOutput.Failure(distortionError);
        }

        var diagnostics = new List<string>();
        if (!TryResolveRayPlaneCalibrationFrames(
                bundle,
                worldUnit,
                out var calibrationSourceFrame,
                out var calibrationTargetFrame,
                out var frameDiagnostics,
                out var frameError))
        {
            return OperatorExecutionOutput.Failure(frameError);
        }

        diagnostics.AddRange(frameDiagnostics);
        if (distortion.Enabled)
        {
            diagnostics.Add($"Distortion model applied in ray-plane PixelToWorld path: {distortion.Model}.");
        }

        if (!TryExecuteRayPlaneTransform(
                inputPoints,
                spatialContext,
                context,
                distortion,
                calibrationSourceFrame,
                calibrationTargetFrame,
                isPixelToWorld,
                requestedInputFrame,
                requestedOutputFrame,
                worldPlaneZ,
                worldUnit,
                pointsSpatialContextProvided,
                diagnostics,
                out var outputPoints,
                out var frameResult,
                out var transformError))
        {
            return OperatorExecutionOutput.Failure(transformError);
        }

        Dictionary<string, object>? accuracyReport = null;
        if (generateReport &&
            !TryBuildRayPlaneAccuracyReport(
                context,
                distortion,
                spatialContext,
                inputPoints,
                outputPoints,
                isPixelToWorld,
                worldPlaneZ,
                frameResult,
                frameResult.Diagnostics,
                out accuracyReport,
                out var reportError))
        {
            return OperatorExecutionOutput.Failure(reportError);
        }
        var outputDiagnostics = frameResult.Diagnostics.Concat(spatialContextDiagnostics).ToList();

        return BuildSuccessOutput(
            @operator,
            inputs,
            inputPoints,
            outputPoints,
            isPixelToWorld ? "PixelToWorld" : "WorldToPixel",
            "RayPlaneIntersection",
            "Projection",
            bundle,
            runtimeCalibrationAsset,
            frameResult,
            imageSpatialContext,
            omitImageSpatialContextSidecar,
            worldPlaneZ,
            worldUnit.MillimetersPerUnit,
            generateReport,
            accuracyReport,
            outputDiagnostics);
    }

    private static bool TryExecuteRayPlaneTransform(
        IReadOnlyList<Point3d> inputPoints,
        SpatialContextV1? spatialContext,
        RayPlaneContext context,
        DistortionContext distortion,
        FrameRefV1 calibrationSourceFrame,
        FrameRefV1 calibrationTargetFrame,
        bool isPixelToWorld,
        string? requestedInputFrame,
        string? requestedOutputFrame,
        double worldPlaneZ,
        WorldUnitContract worldUnit,
        bool useSpatialContextAsWorldInput,
        IReadOnlyList<string> baseDiagnostics,
        out IReadOnlyList<Point3d> outputPoints,
        out SpatialCalibrationTransformResult frameResult,
        out string error)
    {
        outputPoints = Array.Empty<Point3d>();
        frameResult = new SpatialCalibrationTransformResult(
            Array.Empty<Point3d>(),
            calibrationSourceFrame,
            calibrationSourceFrame,
            calibrationTargetFrame,
            calibrationTargetFrame,
            calibrationSourceFrame.UnitSymbol,
            calibrationTargetFrame.UnitSymbol,
            0,
            Array.Empty<string>(),
            false,
            baseDiagnostics);
        error = string.Empty;

        return isPixelToWorld
            ? TryExecuteRayPlanePixelToWorld(
                inputPoints,
                spatialContext,
                context,
                distortion,
                calibrationSourceFrame,
                calibrationTargetFrame,
                requestedInputFrame,
                requestedOutputFrame,
                worldPlaneZ,
                worldUnit,
                useSpatialContextAsWorldInput,
                baseDiagnostics,
                out outputPoints,
                out frameResult,
                out error)
            : TryExecuteRayPlaneWorldToPixel(
                inputPoints,
                spatialContext,
                context,
                distortion,
                calibrationSourceFrame,
                calibrationTargetFrame,
                requestedInputFrame,
                requestedOutputFrame,
                worldPlaneZ,
                worldUnit,
                useSpatialContextAsWorldInput,
                baseDiagnostics,
                out outputPoints,
                out frameResult,
                out error);
    }

    private static bool TryExecuteRayPlanePixelToWorld(
        IReadOnlyList<Point3d> inputPoints,
        SpatialContextV1? spatialContext,
        RayPlaneContext context,
        DistortionContext distortion,
        FrameRefV1 calibrationSourceFrame,
        FrameRefV1 calibrationTargetFrame,
        string? requestedInputFrame,
        string? requestedOutputFrame,
        double worldPlaneZ,
        WorldUnitContract worldUnit,
        bool useSpatialContextAsWorldInput,
        IReadOnlyList<string> baseDiagnostics,
        out IReadOnlyList<Point3d> outputPoints,
        out SpatialCalibrationTransformResult frameResult,
        out string error)
    {
        outputPoints = Array.Empty<Point3d>();
        frameResult = EmptyRayPlaneResult(baseDiagnostics, calibrationSourceFrame, calibrationTargetFrame);
        error = string.Empty;

        if (!SpatialCalibrationTransformService.TryResolveInputFrame(
                requestedInputFrame,
                spatialContext,
                calibrationSourceFrame,
                out var inputFrame,
                out var inputDiagnostics,
                out error))
        {
            return false;
        }

        var diagnostics = baseDiagnostics.Concat(worldUnit.Diagnostics).Concat(inputDiagnostics).ToList();
        if (inputFrame.Kind == SpatialFrameKindV1.World2D)
        {
            error = "SPATIAL_FRAME_DIRECTION_INVALID: PixelToWorld input frame cannot be World2D.";
            return false;
        }

        if (!SpatialCalibrationTransformService.TryNormalizeRequestedFrame(
                requestedOutputFrame,
                calibrationTargetFrame,
                out var outputFrame,
                out var outputDiagnostics,
                out error))
        {
            return false;
        }

        diagnostics.AddRange(outputDiagnostics);
        if (outputFrame.Kind != SpatialFrameKindV1.World2D)
        {
            error = $"SPATIAL_FRAME_DIRECTION_INVALID: PixelToWorld output frame must be World2D, got {outputFrame.Kind}.";
            return false;
        }

        if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                spatialContext,
                inputFrame,
                calibrationSourceFrame,
                allowInverse: false,
                out var inputToCalibration,
                out var spatialPath,
                out error))
        {
            return false;
        }

        var transformed = new List<Point3d>(inputPoints.Count);
        foreach (var point in inputPoints)
        {
            if (!inputToCalibration.TryApply(point.X, point.Y, out var pixelX, out var pixelY, out error))
            {
                error = $"Spatial input transform failed: {error}";
                return false;
            }

            if (!TryPixelToWorldByRayPlane(context, distortion, pixelX, pixelY, worldPlaneZ, out var worldPointMm, out error))
            {
                error = $"Ray-plane PixelToWorld failed: {error}";
                return false;
            }

            var worldPoint = new Point3d(
                worldPointMm.X / worldUnit.MillimetersPerUnit,
                worldPointMm.Y / worldUnit.MillimetersPerUnit,
                worldPointMm.Z / worldUnit.MillimetersPerUnit);
            if (!IsFinite(worldPoint))
            {
                error = "Ray-plane PixelToWorld produced non-finite output.";
                return false;
            }

            transformed.Add(worldPoint);
        }

        outputPoints = transformed;
        frameResult = new SpatialCalibrationTransformResult(
            transformed,
            inputFrame,
            calibrationSourceFrame,
            calibrationTargetFrame,
            outputFrame,
            inputFrame.UnitSymbol,
            worldUnit.UnitSymbol,
            spatialPath.Count,
            SpatialCalibrationTransformService.DescribeTransformChain(
                spatialPath,
                calibrationSourceFrame,
                calibrationTargetFrame,
                SpatialCalibrationTransformMode.PixelToWorld),
            diagnostics.Count > 0,
            diagnostics);
        return true;
    }

    private static bool TryExecuteRayPlaneWorldToPixel(
        IReadOnlyList<Point3d> inputPoints,
        SpatialContextV1? spatialContext,
        RayPlaneContext context,
        DistortionContext distortion,
        FrameRefV1 calibrationSourceFrame,
        FrameRefV1 calibrationTargetFrame,
        string? requestedInputFrame,
        string? requestedOutputFrame,
        double worldPlaneZ,
        WorldUnitContract worldUnit,
        bool useSpatialContextAsWorldInput,
        IReadOnlyList<string> baseDiagnostics,
        out IReadOnlyList<Point3d> outputPoints,
        out SpatialCalibrationTransformResult frameResult,
        out string error)
    {
        outputPoints = Array.Empty<Point3d>();
        frameResult = EmptyRayPlaneResult(baseDiagnostics, calibrationSourceFrame, calibrationTargetFrame);
        error = string.Empty;

        if (!TryResolveRayPlaneWorldToPixelInputFrame(
                requestedInputFrame,
                spatialContext,
                useSpatialContextAsWorldInput,
                calibrationTargetFrame,
                out var inputFrame,
                out var inputDiagnostics,
                out error))
        {
            return false;
        }

        var diagnostics = baseDiagnostics.Concat(worldUnit.Diagnostics).Concat(inputDiagnostics).ToList();
        if (inputFrame.Kind != SpatialFrameKindV1.World2D)
        {
            error = $"SPATIAL_FRAME_DIRECTION_INVALID: WorldToPixel input frame must be World2D, got {inputFrame.Kind}.";
            return false;
        }

        if (!SpatialCalibrationTransformService.TryGetMillimetersPerUnit(inputFrame.Unit, out var inputMillimetersPerUnit, out var inputUnitSymbol, out error))
        {
            return false;
        }

        if (!SpatialCalibrationTransformService.TryResolveOutputFrame(
                requestedOutputFrame,
                spatialContext,
                calibrationSourceFrame,
                out var outputFrame,
                out var outputDiagnostics,
                out error))
        {
            return false;
        }

        diagnostics.AddRange(outputDiagnostics);
        if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                spatialContext,
                calibrationSourceFrame,
                outputFrame,
                allowInverse: true,
                out var calibrationToOutput,
                out var spatialPath,
                out error))
        {
            return false;
        }

        var transformed = new List<Point3d>(inputPoints.Count);
        foreach (var point in inputPoints)
        {
            var hasExplicitZ = Math.Abs(point.Z) > Epsilon;
            var worldZmm = hasExplicitZ ? point.Z * inputMillimetersPerUnit : worldPlaneZ;
            var worldPointMm = new Point3d(point.X * inputMillimetersPerUnit, point.Y * inputMillimetersPerUnit, worldZmm);
            if (!TryWorldToPixelByProjection(context, distortion, worldPointMm, out var calibrationPixelPoint, out error))
            {
                error = $"Ray-plane WorldToPixel failed: {error}";
                return false;
            }

            if (!calibrationToOutput.TryApply(calibrationPixelPoint.X, calibrationPixelPoint.Y, out var outputX, out var outputY, out error))
            {
                error = $"Spatial output transform failed: {error}";
                return false;
            }

            var outputPoint = new Point3d(outputX, outputY, 0);
            if (!IsFinite(outputPoint))
            {
                error = "Ray-plane WorldToPixel produced non-finite output.";
                return false;
            }

            transformed.Add(outputPoint);
        }

        outputPoints = transformed;
        frameResult = new SpatialCalibrationTransformResult(
            transformed,
            inputFrame,
            calibrationSourceFrame,
            calibrationTargetFrame,
            outputFrame,
            inputUnitSymbol,
            outputFrame.UnitSymbol,
            spatialPath.Count,
            SpatialCalibrationTransformService.DescribeTransformChain(
                spatialPath,
                calibrationSourceFrame,
                calibrationTargetFrame,
                SpatialCalibrationTransformMode.WorldToPixel),
            diagnostics.Count > 0,
            diagnostics);
        return true;
    }

    private static bool TryResolveRayPlaneWorldToPixelInputFrame(
        string? requestedInputFrame,
        SpatialContextV1? spatialContext,
        bool useSpatialContextAsWorldInput,
        FrameRefV1 calibrationTargetFrame,
        out FrameRefV1 inputFrame,
        out IReadOnlyList<string> diagnostics,
        out string error)
    {
        if (spatialContext != null && useSpatialContextAsWorldInput)
        {
            inputFrame = spatialContext.CurrentFrame;
            error = string.Empty;
            var resolvedDiagnostics = new List<string>
            {
                $"WorldToPixel input frame resolved from PointsSpatialContext '{inputFrame.FrameId}' ({inputFrame.Kind}, {inputFrame.UnitSymbol})."
            };
            if (!IsAutoFrameToken(requestedInputFrame))
            {
                if (!SpatialCalibrationTransformService.TryNormalizeRequestedFrame(
                        requestedInputFrame,
                        calibrationTargetFrame,
                        out var requested,
                        out var requestedDiagnostics,
                        out error))
                {
                    diagnostics = resolvedDiagnostics;
                    return false;
                }

                resolvedDiagnostics.AddRange(requestedDiagnostics);
                if (requested.Kind != SpatialFrameKindV1.World2D)
                {
                    diagnostics = resolvedDiagnostics;
                    error = $"SPATIAL_FRAME_DIRECTION_INVALID: WorldToPixel input frame must be World2D, got {requested.Kind}.";
                    return false;
                }
            }

            diagnostics = resolvedDiagnostics;
            return true;
        }

        return SpatialCalibrationTransformService.TryNormalizeRequestedFrame(
            requestedInputFrame,
            calibrationTargetFrame,
            out inputFrame,
            out diagnostics,
            out error);
    }

    private static bool IsAutoFrameToken(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("Auto", StringComparison.OrdinalIgnoreCase);

    private static SpatialCalibrationTransformResult EmptyRayPlaneResult(
        IReadOnlyList<string> diagnostics,
        FrameRefV1 calibrationSourceFrame,
        FrameRefV1 calibrationTargetFrame) =>
        new(
            Array.Empty<Point3d>(),
            calibrationSourceFrame,
            calibrationSourceFrame,
            calibrationTargetFrame,
            calibrationTargetFrame,
            calibrationSourceFrame.UnitSymbol,
            calibrationTargetFrame.UnitSymbol,
            0,
            Array.Empty<string>(),
            diagnostics.Count > 0,
            diagnostics);

    private OperatorExecutionOutput BuildSuccessOutput(
        Operator @operator,
        Dictionary<string, object>? inputs,
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        string transformMode,
        string path,
        string model,
        CalibrationBundleV2 bundle,
        RuntimeCalibrationBundleAsset? runtimeCalibrationAsset,
        SpatialCalibrationTransformResult? frameResult,
        SpatialContextV1? inputSpatialContext,
        bool omitImageSpatialContextSidecar,
        double worldPlaneZ,
        double unitScale,
        bool generateReport,
        Dictionary<string, object>? accuracyReport,
        IReadOnlyList<string>? additionalDiagnostics)
    {
        var isPixelToWorld = transformMode.Equals("PixelToWorld", StringComparison.OrdinalIgnoreCase);
        object transformedPoints = isPixelToWorld
            ? outputPoints.Select(p => new Point3d(p.X, p.Y, p.Z)).ToList()
            : outputPoints.Select(p => new Position(p.X, p.Y)).ToList();
        var transformedPlanarPoints = outputPoints.Select(p => new Position(p.X, p.Y)).ToList();
        var outputDiagnostics = additionalDiagnostics?.ToList() ?? new List<string>();
        var hasRealInputImage = TryGetInputImage(inputs, "Image", out var imageWrapper) && imageWrapper != null;
        if (!hasRealInputImage)
        {
            outputDiagnostics.Add("SYNTHETIC_IMAGE_SPATIAL_CONTEXT_OMITTED: visualization image is synthetic preview output and has no business ImageFull SpatialContext.");
        }

        var transformResult = new Dictionary<string, object>
        {
            ["TransformMode"] = transformMode,
            ["Path"] = path,
            ["Model"] = model,
            ["InputCount"] = inputPoints.Count,
            ["OutputCount"] = outputPoints.Count,
            ["OutputPointDimension"] = isPixelToWorld ? 3 : 2,
            ["WorldPlaneZ"] = worldPlaneZ,
            ["UnitScale"] = unitScale,
            ["BundleId"] = bundle.BundleId,
            ["CalibrationBundleId"] = bundle.BundleId,
            ["CalibrationVersion"] = bundle.CalibrationVersion,
            ["DatasetFingerprint"] = bundle.DatasetFingerprint,
            ["ChecksumSha256"] = bundle.ChecksumSha256,
            ["CalibrationDataSource"] = runtimeCalibrationAsset == null ? "InlineCalibrationData" : "RuntimePackageAsset",
            ["CalibrationKind"] = bundle.CalibrationKind.ToString(),
            ["TransformModel"] = bundle.TransformModel.ToString(),
            ["SourceFrame"] = bundle.SourceFrame,
            ["TargetFrame"] = bundle.TargetFrame,
            ["InputFrame"] = frameResult?.InputFrame.FrameId ?? bundle.SourceFrame,
            ["CalibrationSourceFrame"] = frameResult?.CalibrationSourceFrame.FrameId ?? bundle.SourceFrame,
            ["CalibrationTargetFrame"] = frameResult?.CalibrationTargetFrame.FrameId ?? bundle.TargetFrame,
            ["OutputFrame"] = frameResult?.OutputFrame.FrameId ?? bundle.TargetFrame,
            ["InputUnit"] = frameResult?.InputUnit ?? (isPixelToWorld ? "px" : "mm"),
            ["OutputUnit"] = frameResult?.OutputUnit ?? (isPixelToWorld ? "mm" : "px"),
            ["AppliedSpatialTransformCount"] = frameResult?.AppliedSpatialTransformCount ?? 0,
            ["TransformChain"] = frameResult?.TransformChain.ToList() ?? new List<string>(),
            ["CompatibilityMode"] = frameResult?.CompatibilityMode ?? false,
            ["Diagnostics"] = outputDiagnostics
        };

        if (runtimeCalibrationAsset != null)
        {
            transformResult["CalibrationAssetId"] = runtimeCalibrationAsset.AssetId;
            transformResult["CalibrationAssetKind"] = runtimeCalibrationAsset.Kind;
            transformResult["CalibrationAssetVersion"] = runtimeCalibrationAsset.Version;
            transformResult["CalibrationAssetProjectRevision"] = runtimeCalibrationAsset.ProjectRevision;
            transformResult["CalibrationContentHash"] = runtimeCalibrationAsset.ContentHash;
            transformResult["CalibrationFileHash"] = runtimeCalibrationAsset.FileHash;
            transformResult["CalibrationAssetRelativePath"] = runtimeCalibrationAsset.RelativePath;
        }

        var resultData = new Dictionary<string, object>
        {
            ["TransformedPoints"] = transformedPoints,
            ["TransformedPlanarPoints"] = transformedPlanarPoints,
            ["TransformResult"] = transformResult,
            ["TransformedPointsSpatialContext"] = BuildTransformedPointsSpatialContext(@operator, frameResult, transformMode, unitScale)
        };

        if (hasRealInputImage && !omitImageSpatialContextSidecar)
        {
            resultData[RoiManagerOperator.SpatialContextOutputKey] = BuildImageSpatialContext(@operator, inputSpatialContext);
        }

        if (generateReport)
        {
            resultData["AccuracyReport"] = accuracyReport ?? CreateFallbackAccuracyReport(inputPoints, outputPoints, additionalDiagnostics);
        }

        Mat visualization;
        if (hasRealInputImage)
        {
            var image = imageWrapper!.GetMat();
            if (image.Empty())
            {
                return OperatorExecutionOutput.Failure("Input image is invalid.");
            }

            visualization = DrawVisualization(image, inputPoints, outputPoints, transformMode);
        }
        else
        {
            using var blankCanvas = new Mat(480, 640, MatType.CV_8UC3, Scalar.Black);
            visualization = DrawVisualization(blankCanvas, inputPoints, outputPoints, transformMode);
        }

        return OperatorExecutionOutput.Success(CreateImageOutput(visualization, resultData));
    }

    private static SpatialContextV1 BuildTransformedPointsSpatialContext(
        Operator @operator,
        SpatialCalibrationTransformResult? frameResult,
        string transformMode,
        double unitScale)
    {
        var outputFrame = frameResult?.OutputFrame ??
            (transformMode.Equals("PixelToWorld", StringComparison.OrdinalIgnoreCase)
                ? FrameRefV1.World2D()
                : FrameRefV1.ImageFull());

        return new SpatialContextV1(
            outputFrame,
            [SpatialTransform2DV1.Identity(outputFrame)],
            CreateSpatialBinding(@operator, "TransformedPoints"));
    }

    private static SpatialContextV1 BuildImageSpatialContext(
        Operator @operator,
        SpatialContextV1? inputSpatialContext)
    {
        var source = inputSpatialContext ?? SpatialContextV1.DefaultImageFull();
        return new SpatialContextV1(
            source.CurrentFrame,
            source.Transforms,
            CreateSpatialBinding(@operator, "Image"));
    }

    private static SpatialContextBindingV1 CreateSpatialBinding(Operator @operator, string outputName)
    {
        var outputPortId = @operator.OutputPorts
            .FirstOrDefault(port => port.Name.Equals(outputName, StringComparison.OrdinalIgnoreCase))
            ?.Id;
        return new SpatialContextBindingV1
        {
            SourceOperatorId = @operator.Id,
            OutputPortId = outputPortId,
            OutputName = outputName
        };
    }

    private static bool TryResolveInputSpatialContexts(
        IReadOnlyDictionary<string, object>? inputs,
        out SpatialContextV1? pointsContext,
        out SpatialContextV1? imageContext,
        out IReadOnlyList<string> diagnostics,
        out bool omitImageSpatialContextSidecar,
        out bool pointsContextProvided,
        out string error)
    {
        pointsContext = null;
        imageContext = null;
        diagnostics = Array.Empty<string>();
        omitImageSpatialContextSidecar = false;
        pointsContextProvided = false;
        error = string.Empty;
        if (inputs == null || inputs.Count == 0)
        {
            return true;
        }

        var diagnosticList = new List<string>();
        SpatialContextV1? legacyContext = null;

        if (TryGetInputValue(inputs, "PointsSpatialContext", out var rawPointsContext))
        {
            if (!SpatialCalibrationTransformService.TryReadSpatialContext(rawPointsContext, out var parsed, out var parseError))
            {
                error = $"Malformed SpatialContext input 'PointsSpatialContext': {parseError}";
                return false;
            }

            pointsContext = parsed;
            pointsContextProvided = true;
        }

        var imageContextMalformed = false;
        if (TryGetInputValue(inputs, RoiManagerOperator.ImageSpatialContextInputKey, out var rawImageContext))
        {
            if (SpatialCalibrationTransformService.TryReadSpatialContext(rawImageContext, out var parsed, out var parseError))
            {
                imageContext = parsed;
            }
            else
            {
                imageContextMalformed = true;
                omitImageSpatialContextSidecar = true;
                diagnosticList.Add($"IMAGE_SPATIAL_CONTEXT_MALFORMED: Image SpatialContext was ignored for coordinate math and Image sidecar was omitted: {parseError}");
            }
        }

        if (imageContextMalformed && pointsContext == null)
        {
            error = "Malformed SpatialContext input 'ImageSpatialContext': no valid PointsSpatialContext is available to own coordinate math.";
            return false;
        }

        if (TryGetInputValue(inputs, RoiManagerOperator.SpatialContextOutputKey, out var rawLegacyContext))
        {
            if (SpatialCalibrationTransformService.TryReadSpatialContext(rawLegacyContext, out var parsed, out var parseError))
            {
                legacyContext = parsed;
            }
            else if (pointsContext == null && imageContext == null)
            {
                error = $"Malformed SpatialContext input '{RoiManagerOperator.SpatialContextOutputKey}': {parseError}";
                return false;
            }
            else
            {
                diagnosticList.Add($"LEGACY_SPATIAL_CONTEXT_MALFORMED: scoped SpatialContext was used and legacy fallback was ignored: {parseError}");
            }
        }

        if (legacyContext != null)
        {
            if (pointsContext != null && !SpatialContextsEquivalent(pointsContext, legacyContext))
            {
                error = "SPATIAL_CONTEXT_SCOPE_CONFLICT: legacy SpatialContext conflicts with PointsSpatialContext.";
                return false;
            }

            if (imageContext != null && !SpatialContextsEquivalent(imageContext, legacyContext))
            {
                error = "SPATIAL_CONTEXT_SCOPE_CONFLICT: legacy SpatialContext conflicts with ImageSpatialContext.";
                return false;
            }

            pointsContext ??= legacyContext;
            imageContext ??= legacyContext;
        }

        if (pointsContext == null && imageContext != null)
        {
            pointsContext = imageContext;
            diagnosticList.Add("Compatibility SpatialContext fallback: coordinates used ImageSpatialContext because PointsSpatialContext was absent.");
        }

        diagnostics = diagnosticList;
        return true;
    }

    private static bool SpatialContextsEquivalent(SpatialContextV1 left, SpatialContextV1 right)
    {
        if (!Equals(left.CurrentFrame, right.CurrentFrame) ||
            !Equals(left.Binding, right.Binding) ||
            left.Transforms.Count != right.Transforms.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Transforms.Count; i++)
        {
            var leftTransform = left.Transforms[i];
            var rightTransform = right.Transforms[i];
            if (!Equals(leftTransform.SourceFrame, rightTransform.SourceFrame) ||
                !Equals(leftTransform.TargetFrame, rightTransform.TargetFrame) ||
                !MatricesEqual(leftTransform.Matrix3x3, rightTransform.Matrix3x3))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatricesEqual(double[][] left, double[][] right) =>
        PixelToWorldTransformCore.MatricesEqual(left, right);

    private static bool TryGetInputValue(
        IReadOnlyDictionary<string, object> inputs,
        string key,
        out object? value)
    {
        foreach (var pair in inputs)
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

    private static bool TryBuildPlanarAccuracyReport(
        CalibrationBundleV2 bundle,
        WorldUnitContract worldUnit,
        CalibrationPlanarTransformRuntime runtime,
        SpatialContextV1? spatialContext,
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        bool isPixelToWorld,
        SpatialCalibrationTransformResult frameResult,
        IReadOnlyList<string>? diagnostics,
        out Dictionary<string, object> report,
        out string error)
    {
        report = new Dictionary<string, object>();
        error = string.Empty;

        if (inputPoints.Count != outputPoints.Count)
        {
            error = "SPATIAL_ROUND_TRIP_INVALID: output point count must match input point count.";
            return false;
        }

        var matrixInBundleUnit = SpatialCalibrationTransformService.IsBundleMatrixNativeToDeclaredUnit(bundle);
        var roundTripErrors = new List<double>(inputPoints.Count);
        if (isPixelToWorld)
        {
            if (!SpatialCalibrationTransformService.TryGetMillimetersPerUnit(
                    frameResult.OutputFrame.Unit,
                    out var outputMillimetersPerUnit,
                    out _,
                    out error))
            {
                return false;
            }

            if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                    spatialContext,
                    frameResult.CalibrationSourceFrame,
                    frameResult.InputFrame,
                    allowInverse: true,
                    out var sourceToInput,
                    out _,
                    out error))
            {
                error = $"SPATIAL_ROUND_TRIP_INVALID: {error}";
                return false;
            }

            var outputToMatrixScale = matrixInBundleUnit
                ? outputMillimetersPerUnit / worldUnit.MillimetersPerUnit
                : outputMillimetersPerUnit;

            for (var i = 0; i < inputPoints.Count; i++)
            {
                var worldXForMatrix = outputPoints[i].X * outputToMatrixScale;
                var worldYForMatrix = outputPoints[i].Y * outputToMatrixScale;
                if (!runtime.TryApplyInverse(worldXForMatrix, worldYForMatrix, out var sourceX, out var sourceY, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Planar inverse transform failed: {error}";
                    return false;
                }

                if (!sourceToInput.TryApply(sourceX, sourceY, out var inputX, out var inputY, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Spatial reverse transform failed: {error}";
                    return false;
                }

                roundTripErrors.Add(MeasurementGeometryHelper.Distance(inputPoints[i].X, inputPoints[i].Y, inputX, inputY));
            }
        }
        else
        {
            if (!SpatialCalibrationTransformService.TryGetMillimetersPerUnit(
                    frameResult.InputFrame.Unit,
                    out var inputMillimetersPerUnit,
                    out _,
                    out error))
            {
                return false;
            }

            if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                    spatialContext,
                    frameResult.OutputFrame,
                    frameResult.CalibrationSourceFrame,
                    allowInverse: true,
                    out var outputToSource,
                    out _,
                    out error))
            {
                error = $"SPATIAL_ROUND_TRIP_INVALID: {error}";
                return false;
            }

            var matrixToInputDivisor = matrixInBundleUnit
                ? inputMillimetersPerUnit / worldUnit.MillimetersPerUnit
                : inputMillimetersPerUnit;

            for (var i = 0; i < inputPoints.Count; i++)
            {
                if (!outputToSource.TryApply(outputPoints[i].X, outputPoints[i].Y, out var sourceX, out var sourceY, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Spatial reverse transform failed: {error}";
                    return false;
                }

                if (!runtime.TryApplyForward(sourceX, sourceY, out var worldXRaw, out var worldYRaw, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Planar forward transform failed: {error}";
                    return false;
                }

                roundTripErrors.Add(MeasurementGeometryHelper.Distance(
                    inputPoints[i].X,
                    inputPoints[i].Y,
                    worldXRaw / matrixToInputDivisor,
                    worldYRaw / matrixToInputDivisor));
            }
        }

        report = BuildAccuracyReportPayload(
            inputPoints,
            outputPoints,
            roundTripErrors,
            frameResult.InputUnit,
            frameResult.InputFrame.FrameId,
            frameResult.AppliedSpatialTransformCount,
            diagnostics);
        return true;
    }

    private static bool TryBuildRayPlaneAccuracyReport(
        RayPlaneContext context,
        DistortionContext distortion,
        SpatialContextV1? spatialContext,
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        bool isPixelToWorld,
        double worldPlaneZ,
        SpatialCalibrationTransformResult frameResult,
        IReadOnlyList<string>? diagnostics,
        out Dictionary<string, object> report,
        out string error)
    {
        report = new Dictionary<string, object>();
        error = string.Empty;

        if (inputPoints.Count != outputPoints.Count)
        {
            error = "SPATIAL_ROUND_TRIP_INVALID: output point count must match input point count.";
            return false;
        }

        var roundTripErrors = new List<double>(inputPoints.Count);
        if (isPixelToWorld)
        {
            if (!SpatialCalibrationTransformService.TryGetMillimetersPerUnit(
                    frameResult.OutputFrame.Unit,
                    out var outputMillimetersPerUnit,
                    out _,
                    out error))
            {
                return false;
            }

            if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                    spatialContext,
                    frameResult.CalibrationSourceFrame,
                    frameResult.InputFrame,
                    allowInverse: true,
                    out var sourceToInput,
                    out _,
                    out error))
            {
                error = $"SPATIAL_ROUND_TRIP_INVALID: {error}";
                return false;
            }

            for (var i = 0; i < inputPoints.Count; i++)
            {
                var worldPointMm = new Point3d(
                    outputPoints[i].X * outputMillimetersPerUnit,
                    outputPoints[i].Y * outputMillimetersPerUnit,
                    outputPoints[i].Z * outputMillimetersPerUnit);
                if (!TryWorldToPixelByProjection(context, distortion, worldPointMm, out var sourcePoint, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Ray-plane inverse projection failed: {error}";
                    return false;
                }

                if (!sourceToInput.TryApply(sourcePoint.X, sourcePoint.Y, out var inputX, out var inputY, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Spatial reverse transform failed: {error}";
                    return false;
                }

                roundTripErrors.Add(MeasurementGeometryHelper.Distance(inputPoints[i].X, inputPoints[i].Y, inputX, inputY));
            }
        }
        else
        {
            if (!SpatialCalibrationTransformService.TryGetMillimetersPerUnit(
                    frameResult.InputFrame.Unit,
                    out var inputMillimetersPerUnit,
                    out _,
                    out error))
            {
                return false;
            }

            if (!SpatialCalibrationTransformService.TryResolveSpatialPathForCalibration(
                    spatialContext,
                    frameResult.OutputFrame,
                    frameResult.CalibrationSourceFrame,
                    allowInverse: true,
                    out var outputToSource,
                    out _,
                    out error))
            {
                error = $"SPATIAL_ROUND_TRIP_INVALID: {error}";
                return false;
            }

            for (var i = 0; i < inputPoints.Count; i++)
            {
                if (!outputToSource.TryApply(outputPoints[i].X, outputPoints[i].Y, out var sourceX, out var sourceY, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Spatial reverse transform failed: {error}";
                    return false;
                }

                var planeZmm = Math.Abs(inputPoints[i].Z) > Epsilon
                    ? inputPoints[i].Z * inputMillimetersPerUnit
                    : worldPlaneZ;
                if (!TryPixelToWorldByRayPlane(context, distortion, sourceX, sourceY, planeZmm, out var worldPointMm, out error))
                {
                    error = $"SPATIAL_ROUND_TRIP_INVALID: Ray-plane forward projection failed: {error}";
                    return false;
                }

                roundTripErrors.Add(MeasurementGeometryHelper.Distance(
                    inputPoints[i].X,
                    inputPoints[i].Y,
                    worldPointMm.X / inputMillimetersPerUnit,
                    worldPointMm.Y / inputMillimetersPerUnit));
            }
        }

        report = BuildAccuracyReportPayload(
            inputPoints,
            outputPoints,
            roundTripErrors,
            frameResult.InputUnit,
            frameResult.InputFrame.FrameId,
            frameResult.AppliedSpatialTransformCount,
            diagnostics);
        return true;
    }

    private static Dictionary<string, object> BuildAccuracyReportPayload(
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        IReadOnlyList<double> roundTripErrors,
        string roundTripUnit,
        string roundTripFrame,
        int roundTripSpatialTransformCount,
        IReadOnlyList<string>? diagnostics)
    {
        var mean = roundTripErrors.Count > 0 ? roundTripErrors.Average() : 0.0;
        var max = roundTripErrors.Count > 0 ? roundTripErrors.Max() : 0.0;
        var rmse = roundTripErrors.Count > 0
            ? Math.Sqrt(roundTripErrors.Select(static error => error * error).Average())
            : 0.0;

        return new Dictionary<string, object>
        {
            ["InputPoints"] = inputPoints.Select(p => new { p.X, p.Y, p.Z }).ToList(),
            ["OutputPoints"] = outputPoints.Select(p => new { p.X, p.Y, p.Z }).ToList(),
            ["RoundTripErrors"] = roundTripErrors.ToList(),
            ["RoundTripFrame"] = roundTripFrame,
            ["RoundTripUnit"] = roundTripUnit,
            ["RoundTripSpatialTransformCount"] = roundTripSpatialTransformCount,
            ["RoundTripMean"] = mean,
            ["RoundTripMax"] = max,
            ["RoundTripP95"] = ComputePercentile(roundTripErrors, 0.95),
            ["RoundTripRmse"] = rmse,
            ["Diagnostics"] = diagnostics?.ToList() ?? new List<string>(),
            ["TimestampUtc"] = DateTime.UtcNow
        };
    }

    private static Dictionary<string, object> CreateFallbackAccuracyReport(
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        IReadOnlyList<string>? diagnostics)
    {
        return new Dictionary<string, object>
        {
            ["InputPoints"] = inputPoints.Select(p => new { p.X, p.Y, p.Z }).ToList(),
            ["OutputPoints"] = outputPoints.Select(p => new { p.X, p.Y, p.Z }).ToList(),
            ["RoundTripErrors"] = new List<double>(),
            ["RoundTripFrame"] = string.Empty,
            ["RoundTripUnit"] = string.Empty,
            ["RoundTripSpatialTransformCount"] = 0,
            ["RoundTripMean"] = 0.0,
            ["RoundTripMax"] = 0.0,
            ["RoundTripP95"] = 0.0,
            ["RoundTripRmse"] = 0.0,
            ["Diagnostics"] = diagnostics?.ToList() ?? new List<string>(),
            ["TimestampUtc"] = DateTime.UtcNow
        };
    }

    private static double ComputePercentile(IReadOnlyList<double> values, double percentile) =>
        PixelToWorldTransformCore.ComputePercentile(values, percentile);

    private static Mat DrawVisualization(
        Mat source,
        IReadOnlyList<Point3d> inputPoints,
        IReadOnlyList<Point3d> outputPoints,
        string transformMode)
    {
        var result = EnsureDepthSafeBgr8Canvas(source);
        try
        {
            var isPixelToWorld = transformMode.Equals("PixelToWorld", StringComparison.OrdinalIgnoreCase);
            for (var i = 0; i < inputPoints.Count && i < outputPoints.Count; i++)
            {
                var pixelPoint = isPixelToWorld ? inputPoints[i] : outputPoints[i];
                var x = (int)Math.Round(pixelPoint.X);
                var y = (int)Math.Round(pixelPoint.Y);
                DrawSafeCross(result, new Point(x, y), 4, new Scalar(0, 0, 255), 2);
                var label = isPixelToWorld
                    ? $"W({outputPoints[i].X:F2},{outputPoints[i].Y:F2})"
                    : $"P({outputPoints[i].X:F1},{outputPoints[i].Y:F1})";
                DrawSafeText(
                    result,
                    label,
                    new Point(x + 6, y - 6),
                    HersheyFonts.HersheySimplex,
                    0.4,
                    new Scalar(0, 255, 0),
                    1);
            }

            DrawSafeText(
                result,
                $"Mode: {transformMode}",
                new Point(10, 25),
                HersheyFonts.HersheySimplex,
                0.6,
                new Scalar(255, 255, 0),
                2);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        using var gray8 = ConvertLumaTo8U(luma);
        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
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
        Mat? luma = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        catch
        {
            luma?.Dispose();
            throw;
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

    private static Mat ConvertLumaTo8U(Mat luma)
    {
        if (luma.Type() == MatType.CV_8UC1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        var gray8 = new Mat();
        try
        {
            if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
                return gray8;
            }

            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
                return gray8;
            }

            // Overflow-safe half-scaling for extreme CV_64F dynamic ranges (e.g. ±1e308).
            using var half = new Mat();
            luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (double.IsFinite(halfRange) && double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
            {
                half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                return gray8;
            }

            Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
            return gray8;
        }
        catch
        {
            gray8.Dispose();
            throw;
        }
    }

    private static void DrawSafeCross(Mat canvas, Point center, int halfSize, Scalar color, int thickness)
    {
        DrawSafeLineSegment(canvas, center.X - halfSize, center.Y, center.X + halfSize, center.Y, color, thickness);
        DrawSafeLineSegment(canvas, center.X, center.Y - halfSize, center.X, center.Y + halfSize, color, thickness);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        var pad = Math.Max(2, thickness);
        var minX = Math.Max(0, Math.Min(x1, x2) - pad);
        var minY = Math.Max(0, Math.Min(y1, y2) - pad);
        var maxX = Math.Min(canvas.Width, Math.Max(x1, x2) + pad + 1);
        var maxY = Math.Min(canvas.Height, Math.Max(y1, y2) + pad + 1);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.Line(
            local,
            new Point(x1 - minX, y1 - minY),
            new Point(x2 - minX, y2 - minY),
            color,
            thickness);
    }

    private static void DrawSafeText(Mat canvas, string text, Point org, HersheyFonts fontFace, double fontScale, Scalar color, int thickness)
    {
        var size = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness + 2);
        var minX = Math.Max(0, org.X - pad);
        var minY = Math.Max(0, org.Y - size.Height - pad);
        var maxX = Math.Min(canvas.Width, org.X + size.Width + pad);
        var maxY = Math.Min(canvas.Height, org.Y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(org.X - minX, org.Y - minY), fontFace, fontScale, color, thickness);
    }

    private static bool IsSupportedPlanarKind(CalibrationKindV2 kind) =>
        PixelToWorldTransformCore.IsSupportedPlanarKind(kind);

    private bool TryResolveCalibrationData(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out string? calibrationData,
        out RuntimeCalibrationBundleAsset? runtimeCalibrationAsset,
        out string? error)
    {
        calibrationData = null;
        runtimeCalibrationAsset = null;
        error = null;
        if (inputs != null &&
            TryGetInputValue(inputs, PixelToWorldTransformCore.CalibrationDataPortName, out var dataObj))
        {
            var inlineData = dataObj switch
            {
                string text => text,
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                JsonElement { ValueKind: JsonValueKind.Object } element => element.GetRawText(),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(inlineData))
            {
                calibrationData = inlineData;
                return true;
            }
        }

        var inlineParameterData = PixelToWorldTransformCore.ReadOptionalStringParam(@operator, PixelToWorldTransformCore.CalibrationDataPortName);
        if (!string.IsNullOrWhiteSpace(inlineParameterData))
        {
            calibrationData = inlineParameterData;
            return true;
        }

        if (!TryGetRuntimeAssetContext(inputs, out var assetContext) || assetContext.IsEmpty)
        {
            error = "CalibrationBundleV2 data is required.";
            return false;
        }

        var requestedAssetId = ReadStringInputOrParameter(@operator, inputs, "CalibrationAssetId", "CalibrationAssetID");
        if (!string.IsNullOrWhiteSpace(requestedAssetId))
        {
            if (assetContext.TryGetCalibrationBundleByAssetId(requestedAssetId, out var asset))
            {
                return SelectRuntimeCalibrationAsset(asset, out calibrationData, out runtimeCalibrationAsset);
            }

            error = $"RUNTIME_CALIBRATION_BUNDLE_MISSING: Calibration asset '{requestedAssetId}' was not found in runtime package assets.";
            return false;
        }

        var requestedBundleId = ReadStringInputOrParameter(@operator, inputs, "CalibrationBundleId", "BundleId");
        if (!string.IsNullOrWhiteSpace(requestedBundleId))
        {
            if (assetContext.TryGetCalibrationBundleByBundleId(requestedBundleId, out var asset))
            {
                return SelectRuntimeCalibrationAsset(asset, out calibrationData, out runtimeCalibrationAsset);
            }

            error = $"RUNTIME_CALIBRATION_BUNDLE_MISSING: Calibration bundle '{requestedBundleId}' was not found in runtime package assets.";
            return false;
        }

        var candidates = assetContext.FindCalibrationBundlesByKind("CalibrationBundleV2");
        if (candidates.Count == 1)
        {
            return SelectRuntimeCalibrationAsset(candidates[0], out calibrationData, out runtimeCalibrationAsset);
        }

        if (candidates.Count == 0)
        {
            error = "RUNTIME_CALIBRATION_BUNDLE_MISSING: no CalibrationBundleV2 runtime package asset is available.";
            return false;
        }

        error = $"RUNTIME_CALIBRATION_BUNDLE_AMBIGUOUS: {candidates.Count} CalibrationBundleV2 runtime package assets are available; configure CalibrationAssetId or CalibrationBundleId.";
        return false;
    }

    private static bool SelectRuntimeCalibrationAsset(
        RuntimeCalibrationBundleAsset asset,
        out string? calibrationData,
        out RuntimeCalibrationBundleAsset? runtimeCalibrationAsset)
    {
        calibrationData = asset.PayloadJson;
        runtimeCalibrationAsset = asset;
        return !string.IsNullOrWhiteSpace(calibrationData);
    }

    private static bool TryGetRuntimeAssetContext(
        Dictionary<string, object>? inputs,
        out IRuntimeAssetContext assetContext)
    {
        assetContext = RuntimeAssetContext.Empty;
        if (inputs == null ||
            !TryGetInputValue(inputs, RuntimeAssetInputKeys.RuntimeAssetContext, out var rawContext) ||
            rawContext is not IRuntimeAssetContext typedContext)
        {
            return false;
        }

        assetContext = typedContext;
        return true;
    }

    private static string ReadStringInputOrParameter(
        Operator @operator,
        Dictionary<string, object>? inputs,
        params string[] names)
    {
        if (inputs != null)
        {
            foreach (var name in names)
            {
                if (TryGetInputValue(inputs, name, out var value) &&
                    PixelToWorldTransformCore.TryReadNonEmptyString(value, out var text))
                {
                    return text;
                }
            }
        }

        foreach (var name in names)
        {
            var value = PixelToWorldTransformCore.ReadOptionalStringParam(@operator, name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    private static bool TryGetInputPoints(
        PixelToWorldTransformParameters parameters,
        Dictionary<string, object>? inputs,
        out List<Point3d> points,
        out string error)
    {
        points = new List<Point3d>();
        error = string.Empty;

        if (inputs != null && inputs.TryGetValue(PixelToWorldTransformCore.PointsPortName, out var rawPoints) && rawPoints != null)
        {
            var managedPoints = new List<ManagedPoint3D>();
            if (!PixelToWorldTransformCore.TryAppendInputPoints(rawPoints, managedPoints, out error))
            {
                return false;
            }

            foreach (var mp in managedPoints)
            {
                points.Add(new Point3d(mp.X, mp.Y, mp.Z));
            }
        }

        if (points.Count > 0)
        {
            return true;
        }

        if (inputs != null && inputs.ContainsKey(PixelToWorldTransformCore.PointsPortName))
        {
            error = "Points input is provided but contains no valid points.";
            return false;
        }

        points.Add(new Point3d(parameters.InputPointX, parameters.InputPointY, 0));
        return true;
    }

    private static bool TryResolveRayPlaneCalibrationFrames(
        CalibrationBundleV2 bundle,
        WorldUnitContract worldUnit,
        out FrameRefV1 calibrationSourceFrame,
        out FrameRefV1 calibrationTargetFrame,
        out IReadOnlyList<string> diagnostics,
        out string error)
    {
        calibrationSourceFrame = FrameRefV1.ImageFull();
        calibrationTargetFrame = FrameRefV1.World2D(unit: worldUnit.SpatialUnit);
        diagnostics = Array.Empty<string>();
        error = string.Empty;

        if (!TryMapRayPlaneFrame(bundle.SourceFrame, out var source))
        {
            error = $"Unsupported SourceFrame for ray-plane path: '{bundle.SourceFrame}'.";
            return false;
        }

        if (!TryMapRayPlaneFrame(bundle.TargetFrame, out var target))
        {
            error = $"Unsupported TargetFrame for ray-plane path: '{bundle.TargetFrame}'.";
            return false;
        }

        if (!((source == RayPlaneFrame.Camera && target == RayPlaneFrame.World) ||
              (source == RayPlaneFrame.World && target == RayPlaneFrame.Camera)))
        {
            error = $"Unsupported SourceFrame/TargetFrame combination for ray-plane path: '{bundle.SourceFrame}' -> '{bundle.TargetFrame}'.";
            return false;
        }

        var sourceToken = SpatialCalibrationTransformService.NormalizeFrameToken(bundle.SourceFrame);
        var targetToken = SpatialCalibrationTransformService.NormalizeFrameToken(bundle.TargetFrame);
        calibrationSourceFrame = sourceToken is "imageundistorted" or "undistorted" or "undistortedimage" ||
                                 targetToken is "imageundistorted" or "undistorted" or "undistortedimage"
            ? FrameRefV1.Undistorted()
            : FrameRefV1.ImageFull();
        calibrationTargetFrame = FrameRefV1.World2D(unit: worldUnit.SpatialUnit);

        var result = new List<string>();
        var pixelFrameAlreadyExplicit =
            calibrationSourceFrame.Kind == SpatialFrameKindV1.Undistorted
                ? (bundle.SourceFrame?.Trim().Equals("image.undistorted", StringComparison.OrdinalIgnoreCase) == true ||
                   bundle.TargetFrame?.Trim().Equals("image.undistorted", StringComparison.OrdinalIgnoreCase) == true)
                : (bundle.SourceFrame?.Trim().Equals("image.full", StringComparison.OrdinalIgnoreCase) == true ||
                   bundle.TargetFrame?.Trim().Equals("image.full", StringComparison.OrdinalIgnoreCase) == true);
        if (!pixelFrameAlreadyExplicit)
        {
            result.Add($"Compatibility frame mapping: ray-plane camera/image frame '{SelectRayPlaneCameraFrameToken(bundle)}' -> '{calibrationSourceFrame.FrameId}' ({calibrationSourceFrame.Kind}, {calibrationSourceFrame.UnitSymbol}).");
        }

        var worldFrameAlreadyExplicit =
            bundle.SourceFrame?.Trim().Equals("world.2d", StringComparison.OrdinalIgnoreCase) == true ||
            bundle.TargetFrame?.Trim().Equals("world.2d", StringComparison.OrdinalIgnoreCase) == true;
        if (!worldFrameAlreadyExplicit)
        {
            result.Add($"Compatibility frame mapping: ray-plane world frame '{SelectRayPlaneWorldFrameToken(bundle)}' -> '{calibrationTargetFrame.FrameId}' ({calibrationTargetFrame.Kind}, {calibrationTargetFrame.UnitSymbol}).");
        }

        diagnostics = result;
        return true;
    }

    private static string SelectRayPlaneCameraFrameToken(CalibrationBundleV2 bundle)
    {
        return TryMapRayPlaneFrame(bundle.SourceFrame, out var source) && source == RayPlaneFrame.Camera
            ? bundle.SourceFrame ?? string.Empty
            : bundle.TargetFrame ?? string.Empty;
    }

    private static string SelectRayPlaneWorldFrameToken(CalibrationBundleV2 bundle)
    {
        return TryMapRayPlaneFrame(bundle.SourceFrame, out var source) && source == RayPlaneFrame.World
            ? bundle.SourceFrame ?? string.Empty
            : bundle.TargetFrame ?? string.Empty;
    }

    private static bool TryCreateRayPlaneContext(
        CalibrationBundleV2 bundle,
        out RayPlaneContext context,
        out string error)
    {
        context = default;
        error = string.Empty;

        if (bundle.Intrinsics == null || !CalibrationBundleV2Json.HasMatrix(bundle.Intrinsics.CameraMatrix, 3, 3))
        {
            error = "Ray-plane path requires Intrinsics.CameraMatrix (3x3).";
            return false;
        }

        if (bundle.Transform3D == null || !CalibrationBundleV2Json.HasMatrix(bundle.Transform3D.Matrix, 4, 4))
        {
            error = "Ray-plane path requires Transform3D.Matrix (4x4).";
            return false;
        }

        if (!CalibrationBundleV2Helpers.IsFiniteMatrix(bundle.Intrinsics.CameraMatrix) ||
            !CalibrationBundleV2Helpers.IsFiniteMatrix(bundle.Transform3D.Matrix))
        {
            error = "Calibration matrix data contains NaN or Infinity.";
            return false;
        }

        var k = bundle.Intrinsics.CameraMatrix;
        var fx = k[0][0];
        var skew = k[0][1];
        var fy = k[1][1];
        var cx = k[0][2];
        var cy = k[1][2];

        if (fx <= Epsilon || fy <= Epsilon)
        {
            error = "Camera matrix is invalid because fx/fy must be positive.";
            return false;
        }

        if (Math.Abs(k[1][0]) > 1e-9 ||
            Math.Abs(k[2][0]) > 1e-9 ||
            Math.Abs(k[2][1]) > 1e-9 ||
            Math.Abs(k[2][2] - 1.0) > 1e-9)
        {
            error = "Camera matrix must be upper-triangular with bottom row [0, 0, 1].";
            return false;
        }

        if (!TryMapRayPlaneFrame(bundle.SourceFrame, out var source))
        {
            error = $"Unsupported SourceFrame for ray-plane path: '{bundle.SourceFrame}'.";
            return false;
        }

        if (!TryMapRayPlaneFrame(bundle.TargetFrame, out var target))
        {
            error = $"Unsupported TargetFrame for ray-plane path: '{bundle.TargetFrame}'.";
            return false;
        }

        var rawTransform = bundle.Transform3D.Matrix;

        double[][] cameraToWorld;
        if (source == RayPlaneFrame.Camera && target == RayPlaneFrame.World)
        {
            cameraToWorld = CloneMatrix(rawTransform);
        }
        else if (source == RayPlaneFrame.World && target == RayPlaneFrame.Camera)
        {
            if (!TryInvert4x4(rawTransform, out cameraToWorld))
            {
                error = "Transform3D is singular and cannot be inverted.";
                return false;
            }
        }
        else
        {
            error = $"Unsupported SourceFrame/TargetFrame combination for ray-plane path: '{bundle.SourceFrame}' -> '{bundle.TargetFrame}'.";
            return false;
        }

        if (!TryInvert4x4(cameraToWorld, out var worldToCamera))
        {
            error = "Camera-to-world matrix is singular.";
            return false;
        }

        context = new RayPlaneContext(fx, fy, cx, cy, skew, cameraToWorld, worldToCamera);
        return true;
    }

    private static bool TryPixelToWorldByRayPlane(
        RayPlaneContext context,
        DistortionContext distortion,
        double pixelX,
        double pixelY,
        double worldPlaneZ,
        out Point3d worldPoint,
        out string error)
    {
        worldPoint = default;
        if (!TryResolveNormalizedCameraPoint(context, distortion, pixelX, pixelY, out var normalized, out error))
        {
            return false;
        }

        if (!PixelToWorldTransformCore.TryIntersectRayWithWorldPlane(
                context.CameraToWorld,
                normalized.X,
                normalized.Y,
                worldPlaneZ,
                out var managedWorld,
                out error))
        {
            return false;
        }

        worldPoint = new Point3d(managedWorld.X, managedWorld.Y, managedWorld.Z);
        return true;
    }

    private static bool TryCreateDistortionContext(
        CalibrationBundleV2 bundle,
        bool useDistortion,
        out DistortionContext context,
        out string error)
    {
        context = DistortionContext.Disabled;
        error = string.Empty;

        if (!useDistortion)
        {
            return true;
        }

        var distortion = bundle.Distortion;
        if (distortion == null || distortion.Model == DistortionModelV2.None || distortion.Coefficients.Length == 0)
        {
            return true;
        }

        if (!PixelToWorldTransformCore.IsFiniteVector(distortion.Coefficients))
        {
            error = "Distortion coefficients contain NaN or Infinity.";
            return false;
        }

        switch (distortion.Model)
        {
            case DistortionModelV2.BrownConrady:
                if (!PixelToWorldTransformCore.IsValidBrownConradyCoeffLength(distortion.Coefficients.Length))
                {
                    error = "BrownConrady distortion in ray-plane path requires one of coefficient lengths: 4, 5, 8, 12, 14.";
                    return false;
                }

                context = new DistortionContext(true, distortion.Model, distortion.Coefficients.ToArray());
                return true;
            case DistortionModelV2.KannalaBrandt:
                if (distortion.Coefficients.Length != 4)
                {
                    error = "KannalaBrandt distortion requires exactly 4 coefficients in this operator.";
                    return false;
                }

                context = new DistortionContext(true, distortion.Model, distortion.Coefficients.ToArray());
                return true;
            default:
                error = $"Unsupported distortion model in ray-plane path: {distortion.Model}.";
                return false;
        }
    }

    private static bool TryResolveNormalizedCameraPoint(
        RayPlaneContext context,
        DistortionContext distortion,
        double pixelX,
        double pixelY,
        out Point2d normalized,
        out string error)
    {
        normalized = default;
        error = string.Empty;

        if (!distortion.Enabled)
        {
            var ny = (pixelY - context.Cy) / context.Fy;
            var nx = (pixelX - context.Cx - context.Skew * ny) / context.Fx;
            normalized = new Point2d(nx, ny);
            return true;
        }

        using var cameraMatrix = CreateCameraMatrix(context);
        using var distCoeffs = CreateDistortionVector(distortion.Coefficients);

        using var srcPoints = new Mat(1, 1, MatType.CV_64FC2);
        srcPoints.Set(0, 0, new Vec2d(pixelX, pixelY));

        using var undistortedPoints = new Mat();
        switch (distortion.Model)
        {
            case DistortionModelV2.BrownConrady:
                Cv2.UndistortPoints(srcPoints, undistortedPoints, cameraMatrix, distCoeffs);
                break;
            case DistortionModelV2.KannalaBrandt:
                using (var emptyR = new Mat())
                using (var emptyP = new Mat())
                {
                    Cv2.FishEye.UndistortPoints(srcPoints, undistortedPoints, cameraMatrix, distCoeffs, emptyR, emptyP);
                }
                break;
            default:
                error = $"Unsupported distortion model in ray-plane normalization: {distortion.Model}.";
                return false;
        }

        if (undistortedPoints.Empty())
        {
            error = "UndistortPoints returned an empty result.";
            return false;
        }

        var uv = undistortedPoints.At<Vec2d>(0, 0);
        if (!double.IsFinite(uv.Item0) || !double.IsFinite(uv.Item1))
        {
            error = "UndistortPoints produced non-finite normalized coordinates.";
            return false;
        }

        normalized = new Point2d(uv.Item0, uv.Item1);
        return true;
    }

    private static bool TryWorldToPixelByProjection(
        RayPlaneContext context,
        DistortionContext distortion,
        Point3d worldPoint,
        out Point3d pixelPoint,
        out string error)
    {
        pixelPoint = default;
        error = string.Empty;

        var cameraPoint = TransformPoint(context.WorldToCamera, worldPoint);
        if (cameraPoint.Z <= Epsilon)
        {
            error = "Point is behind or on the camera focal plane (camera Z <= 0).";
            return false;
        }

        var x = cameraPoint.X / cameraPoint.Z;
        var y = cameraPoint.Y / cameraPoint.Z;
        double u;
        double v;

        if (!distortion.Enabled)
        {
            u = context.Fx * x + context.Skew * y + context.Cx;
            v = context.Fy * y + context.Cy;
        }
        else
        {
            if (!TryProjectWithDistortion(context, distortion, cameraPoint, out u, out v, out error))
            {
                return false;
            }
        }

        pixelPoint = new Point3d(u, v, 0);

        if (!IsFinite(pixelPoint))
        {
            error = "Projected pixel point is not finite.";
            return false;
        }

        return true;
    }

    private static bool TryProjectWithDistortion(
        RayPlaneContext context,
        DistortionContext distortion,
        Point3d cameraPoint,
        out double u,
        out double v,
        out string error)
    {
        u = 0;
        v = 0;
        error = string.Empty;

        using var cameraMatrix = CreateCameraMatrix(context);
        using var distCoeffs = CreateDistortionVector(distortion.Coefficients);
        using var objectPoints = new Mat(1, 1, MatType.CV_64FC3);
        objectPoints.Set(0, 0, new Vec3d(cameraPoint.X, cameraPoint.Y, cameraPoint.Z));
        using var zeroRvec = new Mat(3, 1, MatType.CV_64FC1, Scalar.All(0));
        using var zeroTvec = new Mat(3, 1, MatType.CV_64FC1, Scalar.All(0));
        using var imagePoints = new Mat();

        using var emptyJacobian = new Mat();
        switch (distortion.Model)
        {
            case DistortionModelV2.BrownConrady:
                Cv2.ProjectPoints(objectPoints, zeroRvec, zeroTvec, cameraMatrix, distCoeffs, imagePoints, emptyJacobian, 0.0);
                break;
            case DistortionModelV2.KannalaBrandt:
                Cv2.FishEye.ProjectPoints(objectPoints, imagePoints, zeroRvec, zeroTvec, cameraMatrix, distCoeffs, 0.0, emptyJacobian);
                break;
            default:
                error = $"Unsupported distortion model in projection path: {distortion.Model}.";
                return false;
        }

        if (imagePoints.Empty())
        {
            error = "Projection returned an empty result.";
            return false;
        }

        var uv = imagePoints.At<Vec2d>(0, 0);
        if (!double.IsFinite(uv.Item0) || !double.IsFinite(uv.Item1))
        {
            error = "Projection produced non-finite pixel coordinates.";
            return false;
        }

        u = uv.Item0;
        v = uv.Item1;
        return true;
    }

    private static Mat CreateCameraMatrix(RayPlaneContext context)
    {
        var cameraMatrix = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        cameraMatrix.Set(0, 0, context.Fx);
        cameraMatrix.Set(0, 1, context.Skew);
        cameraMatrix.Set(1, 1, context.Fy);
        cameraMatrix.Set(0, 2, context.Cx);
        cameraMatrix.Set(1, 2, context.Cy);
        cameraMatrix.Set(2, 2, 1.0);
        return cameraMatrix;
    }

    private static Mat CreateDistortionVector(IReadOnlyList<double> coefficients)
    {
        var distCoeffs = new Mat(coefficients.Count, 1, MatType.CV_64FC1);
        for (var i = 0; i < coefficients.Count; i++)
        {
            distCoeffs.Set(i, 0, coefficients[i]);
        }

        return distCoeffs;
    }

    private static Point3d TransformPoint(double[][] matrix, Point3d point)
    {
        var transformed = PixelToWorldTransformCore.TransformPoint(matrix, new ManagedPoint3D(point.X, point.Y, point.Z));
        return new Point3d(transformed.X, transformed.Y, transformed.Z);
    }

    private static bool TryInvert4x4(double[][] matrix, out double[][] inverse) =>
        PixelToWorldTransformCore.TryInvert4x4(matrix, out inverse);

    private static bool IsFinite(Point3d point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

    private static double[][] CloneMatrix(double[][] source) =>
        PixelToWorldTransformCore.CloneMatrix(source);

    private static bool TryMapRayPlaneFrame(string? frame, out RayPlaneFrame mapped)
    {
        mapped = default;
        var normalized = NormalizeFrameToken(frame);
        if (string.IsNullOrEmpty(normalized))
        {
            return false;
        }

        switch (normalized)
        {
            case "camera":
            case "cam":
            case "cameraframe":
            case "image":
            case "imagefull":
            case "imagepixel":
            case "imagepixels":
            case "fullimage":
            case "imageundistorted":
            case "undistorted":
            case "undistortedimage":
                mapped = RayPlaneFrame.Camera;
                return true;
            case "world":
            case "world2d":
            case "worldframe":
            case "base":
            case "robot":
            case "robot2d":
            case "robotframe":
            case "robotbase":
                mapped = RayPlaneFrame.World;
                return true;
            default:
                return false;
        }
    }

    private static string NormalizeFrameToken(string? frame)
    {
        if (string.IsNullOrWhiteSpace(frame))
        {
            return string.Empty;
        }

        return new string(frame.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    private enum RayPlaneFrame
    {
        Camera = 0,
        World = 1
    }

    private readonly record struct RayPlaneContext(
        double Fx,
        double Fy,
        double Cx,
        double Cy,
        double Skew,
        double[][] CameraToWorld,
        double[][] WorldToCamera);

    private readonly record struct DistortionContext(
        bool Enabled,
        DistortionModelV2 Model,
        double[] Coefficients)
    {
        public static DistortionContext Disabled => new(false, DistortionModelV2.None, Array.Empty<double>());
    }
}
