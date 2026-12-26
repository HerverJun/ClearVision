using System.Globalization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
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
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "基于 RANSAC / 直接最小二乘与射影几何校验的二维 N 点仿射/透视标定",
    CoreApi = "NPointCalibrationCore -> NPointCalibrationSolver.Solve -> OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "严格按 InvariantCulture 解析点对与标定参数（支持 Enabled 开关过滤与条件参数隔离），校验源点与目标点非共线及四点射影一般位置（General Position）；委托 NPointCalibrationSolver 统一求解 Affine（2x3，Kahan 奇异值条件数门禁）或 Perspective（3x3，Hartley 归一化条件数与视平线手性门禁），一致输出内点与全样本 RMS/Mean/Max 重投影误差、PlanarTransform2D 类型 CalibrationBundleV2，并在可选 8U/16U/32F 1/3/4 通道参考图上安全裁剪叠加标定点与重投影残差。",
    TimeComplexity = "RANSAC 模式 O(I * N)；直接最小二乘模式 O(N)（无图像时）或 O(W*H + N)（连入参考图像绘制叠加时）",
    TypicalLatency = "< 2 ms（常规 9 点、12 点或数十点标定求解）",
    SpaceComplexity = "O(N)（无输入图像时）或 O(W*H + N)（传入图像归一化为 CV_8UC3 叠加绘制标定点时）",
    SuitableUseCases = new[] { "经典九点标定、十二点标定等二维平面相机与机械手/XY 平台之间的像素到物理坐标映射标定。", "相机存在明显倾斜安装角度需采用 Perspective 透视单应矩阵补偿平面透视形变的引导场景。" },
    UnsuitableUseCases = new[] { "标定点呈近似共线排列、四点单应中存在三点共线退化或集中于极小局部区域的退化点集。", "待测目标不在同一标定工作平面（存在显著高度 Z 变化）的三维场景。" },
    KnownLimitations = new[] { "Affine 模式至少需要 3 对非共线有效点，Perspective 模式至少需要 4 对处于射影一般位置（存在无三点共线四元组）的有效点。", "本身不拟合镜头非线性径向畸变，广角或大畸变镜头需先经过 Undistort 去畸变后再提取标定点。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(NPointCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(NPointCalibrationCore))]
[OperatorGenerationDependency(typeof(NPointCalibrationSolver))]
[OperatorGenerationDependency(typeof(NPointCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(CalibrationAssetCandidateOutput))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选参考图像（支持 CV_8U/CV_16U/CV_32F × 1/3/4 通道）；连入时将安全归一化为 CV_8UC3 画布并叠加绘制内点/离群标定点、序号与重投影残差。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "PlanarTransform2D 类型（Affine 或 Homography 模型）的 CalibrationBundleV2 JSON 字符串。")]
[OutputPort("ReprojectionError", "重投影误差", PortDataType.Float, Description = "主重投影误差指标（等同于内点平均重投影误差，单位由 CalibrationUnit 指定，默认 mm）。")]
[OutputPort("RmsReprojectionError", "均方根重投影误差", PortDataType.Float, Description = "当前统计口径（Inlier 内点集）下的物理重投影均方根误差（RMS）。")]
[OutputPort("MeanReprojectionError", "平均重投影误差", PortDataType.Float, Description = "当前统计口径（Inlier 内点集）下的平均物理重投影误差。")]
[OutputPort("MaxReprojectionError", "最大重投影误差", PortDataType.Float, Description = "当前统计口径（Inlier 内点集）下的最大单点物理重投影误差。")]
[OutputPort("InlierMeanReprojectionError", "内点平均误差", PortDataType.Float, Description = "保留内点样本在目标物理坐标系下的平均重投影残差。")]
[OutputPort("InlierRmsReprojectionError", "内点均方根误差", PortDataType.Float, Description = "保留内点样本在目标物理坐标系下的均方根重投影残差（RMS）。")]
[OutputPort("InlierMaxReprojectionError", "内点最大误差", PortDataType.Float, Description = "保留内点样本在目标物理坐标系下的最大单点重投影残差。")]
[OutputPort("AllSampleMeanReprojectionError", "全样本平均误差", PortDataType.Float, Description = "包含被剔除离群点在内的全部输入有效点对的平均物理重投影误差。")]
[OutputPort("AllSampleRmsReprojectionError", "全样本均方根误差", PortDataType.Float, Description = "包含被剔除离群点在内的全部输入有效点对的均方根物理重投影误差（RMS）。")]
[OutputPort("AllSampleMaxReprojectionError", "全样本最大误差", PortDataType.Float, Description = "包含被剔除离群点在内的全部输入有效点对的最大单点物理重投影误差。")]
[OutputPort("ReprojectionErrorScope", "误差统计范围", PortDataType.String, Description = "主重投影误差端口所采用的样本统计范围标识（固定输出 Inlier）。")]
[OutputPort("InlierCount", "内点数量", PortDataType.Integer, Description = "参与最终标定模型拟合的有效内点数量。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "有效内点占全部已启用输入点对的比例（0.0~1.0）。")]
[OutputPort("Accepted", "质量达标", PortDataType.Boolean, Description = "标定结果是否满足最大允许重投影误差及最少内点数/内点率质量门禁。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的二维平面标定资产标识符，用于工程级标定资产归档。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否符合候选标定资产契约，可供受控工程资产归档服务消费。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 哈希摘要。")]
[OutputPort("Image", "可视化图像", PortDataType.Image, Description = "叠加了标定内点/离群点位置、序号与重投影误差标注的 CV_8UC3 可视化结果图像（仅在提供输入图像时输出）。")]
[OperatorParam("CalibrationMode", "Calibration Mode", "enum", DefaultValue = "Affine", Options = new[] { "Affine|仿射变换", "Perspective|透视单应变换" }, Description = "二维变换模型：Affine 求解 6 自由度仿射矩阵（需>=3个非共线点，适合相机正视平面）；Perspective 求解 8 自由度单应矩阵（需>=4个射影一般位置点，适合倾斜视角）。")]
[OperatorParam("PointPairs", "Point Pairs", "string", DefaultValue = "", Description = "图像像素与物理世界坐标点对集合（JSON 数组，支持 ImageX/ImageY/WorldX/WorldY、ImagePoint/WorldPoint 或 PixelX/PixelY/PhysicalX/PhysicalY 字段及 Enabled 开关）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", IsRequired = false, Description = "可选的标定资产唯一标识字符串，用于输出候选资产标记与内容哈希。")]
[OperatorParam("UseRansac", "Use RANSAC", "bool", DefaultValue = true, Description = "是否启用 RANSAC 鲁棒离群点剔除；开启（默认）时自动筛除粗差并重拟合内点，关闭时采用全部有效点直接拟合。")]
[OperatorParam("RansacReprojectionThreshold", "RANSAC Reprojection Threshold", "double", DefaultValue = 3.0, Min = 0.000001, Max = 100000.0, Description = "RANSAC 内点判定的最大重投影残差阈值（单位与 CalibrationUnit 一致，默认 3.0 mm），超出该阈值的点对视为离群点。")]
[OperatorParam("RansacMaxIterations", "RANSAC Max Iterations", "int", DefaultValue = 3000, Min = 1, Max = 100000, Description = "RANSAC 随机采样一致性搜索的最大迭代次数上限（1~100000，默认 3000）。")]
[OperatorParam("RansacConfidence", "RANSAC Confidence", "double", DefaultValue = 0.995, Min = 0.001, Max = 0.999999, Description = "RANSAC 期望采样到全内点子集的置信度概率（0.001~0.999999，默认 0.995）。")]
[OperatorParam("MaxAcceptedReprojectionError", "Max Accepted Reprojection Error", "double", DefaultValue = 3.0, Min = 0.0, Max = 100000.0, Description = "标定质量验收门禁允许的最大内点重投影误差上限（单位同 CalibrationUnit，默认 3.0）；超过则 Accepted 置为 false。")]
[OperatorParam("MinInlierCount", "Minimum Inlier Count", "int", DefaultValue = 0, Min = 0, Max = 1000000, Description = "质量验收要求的最少内点数量；设为 0 时自动采用当前模型的最小几何点数（仿射 3 点，透视 4 点）。")]
[OperatorParam("MinInlierRatio", "Minimum Inlier Ratio", "double", DefaultValue = 0.5, Min = 0.0, Max = 1.0, Description = "质量验收要求的最小内点占总有效点对比例（0.0~1.0，默认 0.5）；低于该比例时拒绝通过门禁。")]
[OperatorParam("CalibrationUnit", "Calibration Unit", "string", DefaultValue = "mm", Description = "目标世界坐标系的物理长度单位符号（默认 mm），写入 CalibrationBundleV2 供下游坐标转换统一量纲契约。")]
[OperatorParameterRule(
    "CalibrationAssetId",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ReasonCode = "NPOINT_CALIBRATION_ASSET_ID_OPTIONAL")]
[OperatorParameterRule(
    "RansacReprojectionThreshold",
    DisabledWhenAll = new[] { "UseRansac==false" },
    HiddenWhenAll = new[] { "UseRansac==false" },
    IgnoredWhenAll = new[] { "UseRansac==false" },
    ReasonCode = "NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED")]
[OperatorParameterRule(
    "RansacMaxIterations",
    DisabledWhenAll = new[] { "UseRansac==false" },
    HiddenWhenAll = new[] { "UseRansac==false" },
    IgnoredWhenAll = new[] { "UseRansac==false" },
    ReasonCode = "NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED")]
[OperatorParameterRule(
    "RansacConfidence",
    DisabledWhenAll = new[] { "UseRansac==false" },
    HiddenWhenAll = new[] { "UseRansac==false" },
    IgnoredWhenAll = new[] { "UseRansac==false" },
    ReasonCode = "NPOINT_RANSAC_PARAMS_ONLY_WHEN_RANSAC_ENABLED")]
[OperatorParameterRule(
    "MinInlierCount",
    DisabledWhenAll = new[] { "UseRansac==false" },
    HiddenWhenAll = new[] { "UseRansac==false" },
    IgnoredWhenAll = new[] { "UseRansac==false" },
    ReasonCode = "NPOINT_INLIER_GATE_ONLY_WHEN_RANSAC_ENABLED")]
[OperatorParameterRule(
    "MinInlierRatio",
    DisabledWhenAll = new[] { "UseRansac==false" },
    HiddenWhenAll = new[] { "UseRansac==false" },
    IgnoredWhenAll = new[] { "UseRansac==false" },
    ReasonCode = "NPOINT_INLIER_GATE_ONLY_WHEN_RANSAC_ENABLED")]
public class NPointCalibrationOperator : OperatorBase
{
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!NPointCalibrationCore.TryResolveParameters(
                @operator,
                inputs,
                requirePointPairs: true,
                out var resolved,
                out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (inputs != null &&
            inputs.Any(kvp => kvp.Key.Equals("Image", StringComparison.OrdinalIgnoreCase) && kvp.Value != null))
        {
            if (!TryGetInputImage(inputs, out var candidateWrapper) ||
                candidateWrapper == null ||
                candidateWrapper.GetMat().Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input reference image is empty or invalid."));
            }

            var refMat = candidateWrapper.GetMat();
            var refDepth = refMat.Depth();
            if (refDepth != MatType.CV_8U && refDepth != MatType.CV_16U && refDepth != MatType.CV_32F)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_DEPTH_UNSUPPORTED: Unsupported reference image depth '{refDepth}'. Expected CV_8U, CV_16U, or CV_32F."));
            }

            var refChannels = refMat.Channels();
            if (refChannels is not (1 or 3 or 4))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported reference image channel count '{refChannels}'. Expected 1, 3, or 4 channels."));
            }

            if (refDepth == MatType.CV_32F && !Cv2.CheckRange(refMat, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "IMAGE_NONFINITE_INPUT: Reference image contains non-finite values (NaN or Infinity)."));
            }
        }

        var result = _solver.Solve(new NPointCalibrationRequest(
            resolved.Mode,
            resolved.PointPairs,
            resolved.Options));
        if (!result.Success)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(result.ErrorMessage));
        }

        return Task.FromResult(BuildSuccessOutput(inputs, resolved, result));
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        NPointCalibrationCore.ValidateParameters(@operator);

    private OperatorExecutionOutput BuildSuccessOutput(
        Dictionary<string, object>? inputs,
        NPointResolvedParameters resolved,
        NPointCalibrationResult result)
    {
        var pointPairs = resolved.PointPairs;
        var options = resolved.Options;
        var bundle = result.Bundle;
        var errorStats = result.ErrorStats;
        var calibrationJson = CalibrationBundleV2Json.Serialize(bundle);
        var inlierMask = result.InlierFlags.ToArray();

        var resultData = new Dictionary<string, object>
        {
            ["CalibrationData"] = calibrationJson,
            ["CalibrationBundle"] = bundle,
            ["ReprojectionError"] = errorStats.MeanError,
            ["RmsReprojectionError"] = errorStats.RmsError,
            ["MaxReprojectionError"] = errorStats.MaxError,
            ["MeanReprojectionError"] = errorStats.MeanError,
            ["InlierMeanReprojectionError"] = errorStats.InlierMeanError,
            ["InlierRmsReprojectionError"] = errorStats.InlierRmsError,
            ["InlierMaxReprojectionError"] = errorStats.InlierMaxError,
            ["AllSampleMeanReprojectionError"] = errorStats.AllSampleMeanError,
            ["AllSampleRmsReprojectionError"] = errorStats.AllSampleRmsError,
            ["AllSampleMaxReprojectionError"] = errorStats.AllSampleMaxError,
            ["ReprojectionErrorScope"] = "Inlier",
            ["InlierCount"] = errorStats.InlierCount,
            ["TotalSampleCount"] = pointPairs.Count,
            ["InlierRatio"] = errorStats.InlierRatio,
            ["InlierMask"] = inlierMask,
            ["Accepted"] = bundle.Quality.Accepted,
            ["UseRansac"] = options.UseRansac,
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
            resolved.CalibrationAssetId,
            calibrationJson);

        if (TryGetInputImage(inputs, out var imageWrapper) && imageWrapper != null)
        {
            var src = imageWrapper.GetMat();
            if (!src.Empty())
            {
                Mat? resultImage = null;
                try
                {
                    resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
                    DrawCalibrationOverlay(resultImage, pointPairs, result);
                    var imageOutput = CreateImageOutput(resultImage, resultData);
                    resultImage = null;
                    return OperatorExecutionOutput.Success(imageOutput);
                }
                catch
                {
                    resultImage?.Dispose();
                    throw;
                }
            }
        }

        return OperatorExecutionOutput.Success(resultData);
    }

    private static void DrawCalibrationOverlay(
        Mat canvas,
        IReadOnlyList<NPointCalibrationPointPair> pointPairs,
        NPointCalibrationResult result)
    {
        var width = canvas.Cols;
        var height = canvas.Rows;
        var margin = NPointCalibrationCore.DefaultDrawViewportMargin;
        var inlierColor = new Scalar(0, 255, 0);
        var outlierColor = new Scalar(0, 0, 255);
        var residualColor = new Scalar(255, 200, 0);
        var labelColor = new Scalar(0, 255, 255);

        for (var i = 0; i < pointPairs.Count; i++)
        {
            var isInlier = i < result.InlierFlags.Count && result.InlierFlags[i];
            var samplePt = pointPairs[i].ImagePoint;

            if (NPointCalibrationCore.TryProjectWorldToImage(
                    result.TransformModel,
                    result.TransformMatrix,
                    pointPairs[i].WorldPoint,
                    out var reprojectedPt))
            {
                if (NPointCalibrationCore.TryClipSegmentToViewport(
                        samplePt.X,
                        samplePt.Y,
                        reprojectedPt.X,
                        reprojectedPt.Y,
                        width,
                        height,
                        margin,
                        out var segStart,
                        out var segEnd))
                {
                    Cv2.Line(canvas, new Point(segStart.X, segStart.Y), new Point(segEnd.X, segEnd.Y), residualColor, 1);
                }

                if (NPointCalibrationCore.TryGetSafeDrawPoint(reprojectedPt.X, reprojectedPt.Y, width, height, margin, out var reprojDrawPt))
                {
                    Cv2.Circle(canvas, new Point(reprojDrawPt.X, reprojDrawPt.Y), 2, residualColor, 1);
                }
            }

            if (NPointCalibrationCore.TryGetSafeDrawPoint(samplePt.X, samplePt.Y, width, height, margin, out var drawPt))
            {
                Cv2.Circle(canvas, new Point(drawPt.X, drawPt.Y), 4, isInlier ? inlierColor : outlierColor, -1);
                Cv2.PutText(
                    canvas,
                    (i + 1).ToString(CultureInfo.InvariantCulture),
                    new Point(drawPt.X + 6, drawPt.Y - 6),
                    HersheyFonts.HersheySimplex,
                    0.5,
                    labelColor,
                    1);
            }
        }
    }
}
