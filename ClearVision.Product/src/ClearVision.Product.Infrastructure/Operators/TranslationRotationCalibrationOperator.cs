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
    DisplayName = "平移旋转标定",
    Description = "从图像/机器人点对拟合二维刚性或相似变换，支持可选的 RANSAC 与 Huber 稳健模式。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "calibration",
    Keywords = new[] { "calibration", "translation", "rotation", "svd", "similarity", "ransac", "huber" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "二维平移旋转刚体/相似变换稳健标定（SVD / 最小二乘 + RANSAC / Huber）",
    CoreApi = "TranslationRotationCalibrationCore (Anchor-Centered & ScaleB Pre-Scaled 2D Umeyama SO(2) SVD / Similarity Least-Squares + RANSAC / IRLS Huber + Angle Constraint) -> OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "从至少 3 组非共线二维图像-机器人点对（支持输入端口或 JSON 参数提供及附加旋转角一致性约束）经局部锚点中心化与二进制指数无损预缩放求解 4 自由度相似变换（LeastSquares）或 3 自由度等距刚性变换（正交 SVD，严格 det(R)=+1 反射修正）；支持 None、RANSAC 两阶段一致性重拟合与 Huber 迭代重加权最小二乘（IRLS）三种抗离群模式及条件参数物理隔离，按内点 RMS<=0.15、最大残差<=0.30 评估门禁并输出 RigidTransform2D 类型的 CalibrationBundleV2，在可选 8U/16U/32F 1/3/4 通道图像上经 [-16384, 16384] 视口裁剪安全绘制内点与离群点标记。",
    TimeComplexity = "None 模式 O(N)；RANSAC 模式 O(I * N)；Huber IRLS 模式 O(K * N)，N 为标定点数，I/K 为迭代轮数",
    TypicalLatency = "< 1 ms（数十个点对以内的纯托管代数 SVD / IRLS / RANSAC 求解）",
    SpaceComplexity = "O(N)（无输入图像时）或 O(W*H + N)（传入可选图像转换至 CV_8UC3 绘制内点/离群点标记时）",
    SuitableUseCases = new[] { "相机正视安装且横纵像素当量一致时，仅需少量移动旋转点位即可建立图像到机械手的刚性/相似坐标变换。", "标定采样点混入个别视觉误检粗差或位于大世界坐标偏移时，利用 RANSAC 或 Huber 模式自动隔离离群点并输出无溢出逐点残差诊断。" },
    UnsuitableUseCases = new[] { "相机与工作平面存在明显倾斜透视畸变或 X/Y 轴存在非等比拉伸切变的场景（请改用 NPointCalibration 的 Affine 或 Perspective 模式）。", "所有采样点共线（且无可靠旋转角约束）或重合导致旋转角无法唯一约束的退化点位轨迹。" },
    KnownLimitations = new[] { "至少需要 3 个有效点对（无角度约束时须非共线）；启用 RANSAC 或 Huber 稳健模式时严禁输入含格式错误或非有限数值的畸形样本。", "质量验收硬门禁固定要求拟合收敛且内点 RMS 误差 <= 0.15 mm、最大误差 <= 0.30 mm。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(TranslationRotationCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(TranslationRotationCalibrationCore))]
[OperatorGenerationDependency(typeof(TranslationRotationCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationAssetCandidateOutput))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选背景图像（支持 CV_8U/CV_16U/CV_32F × 1/3/4 通道）；提供时统一归一化为 CV_8UC3 可视化画布并在安全视口内绘制内点与离群标定点标记。")]
[InputPort("CalibrationPoints", "标定点集", PortDataType.Any, IsRequired = false, Description = "可选标定点对集合输入（支持 JSON 数组字符串、JsonElement 或点对字典/对象列表）；连入时优先于 CalibrationPoints 参数。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "RigidTransform2D 类型（Rigid 或 Similarity 模型）的 CalibrationBundleV2 JSON 字符串。")]
[OutputPort("CalibrationError", "标定均方根误差", PortDataType.Float, Description = "内点样本集上的物理坐标重投影均方根残差（RMS Error，单位：mm，门禁要求 <= 0.15）。")]
[OutputPort("MaxCalibrationError", "最大标定误差", PortDataType.Float, Description = "内点样本集上的最大单点物理坐标重投影残差（单位：mm，门禁要求 <= 0.30）。")]
[OutputPort("Accepted", "质量达标", PortDataType.Boolean, Description = "标定是否收敛且同时满足内点 RMS <= 0.15 与最大误差 <= 0.30 的质量门禁。")]
[OutputPort("TransformModel", "变换模型", PortDataType.String, Description = "实际求解生成的二维变换模型名称（LeastSquares 对应 Similarity，SVD 对应 Rigid）。")]
[OutputPort("RotationDeg", "旋转角度(度)", PortDataType.Float, Description = "拟合得到的图像坐标系到机器人坐标系的平面旋转角（单位：度 deg，范围 -180~180）。")]
[OutputPort("AngleConstraintApplied", "已应用角度约束", PortDataType.Boolean, Description = "指示输入标定点数据中是否包含有效角度字段并在拟合中启用了旋转角一致性约束。")]
[OutputPort("RobustMode", "稳健拟合模式", PortDataType.String, Description = "本次标定实际运行的抗离群稳健模式名称（None、Ransac 或 Huber）。")]
[OutputPort("InlierCount", "内点数量", PortDataType.Integer, Description = "最终参与模型参数确定的有效内点样本数量。")]
[OutputPort("OutlierCount", "离群点数量", PortDataType.Integer, Description = "被稳健拟合或角度一致性检查判定为粗差并剔除的离群样本数量。")]
[OutputPort("Residuals", "逐点残差", PortDataType.Any, Description = "稳健模式下按原始样本索引映射的每个标定点物理重投影残差字典（Dictionary<int, double>）。")]
[OutputPort("Diagnostics", "拟合诊断信息", PortDataType.Any, Description = "记录求解方法、估计尺度、旋转角、迭代次数、收敛原因及离群索引的结构化诊断字符串列表。")]
[OutputPort("AllPointCalibrationError", "全样本均方根误差", PortDataType.Float, Description = "包含离群点在内的全部有效输入样本重投影均方根误差（RMS）。")]
[OutputPort("AllPointMaxCalibrationError", "全样本最大误差", PortDataType.Float, Description = "包含离群点在内的全部有效输入样本最大单点重投影误差。")]
[OutputPort("InlierIndices", "内点索引列表", PortDataType.Any, Description = "最终保留为内点的标定样本在原始输入数组中的零基索引数组（int[]）。")]
[OutputPort("OutlierIndices", "离群点索引列表", PortDataType.Any, Description = "被判定为离群点的标定样本在原始输入数组中的零基索引数组（int[]）。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的平移旋转标定资产标识符，用于工程级标定资产归档。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否符合受控候选标定资产契约，可供工程资产归档服务消费。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 哈希摘要。")]
[OperatorParam("CalibrationPoints", "Calibration Points", "string", DefaultValue = TranslationRotationCalibrationCore.DefaultPointsJson, IsRequired = false, Description = "图像与机器人坐标点对 JSON 数组（至少 3 个非共线点，支持像素/物理坐标字段及可选旋转角度约束字段；亦可通过 CalibrationPoints 输入端口提供）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = TranslationRotationCalibrationCore.DefaultMethod, Options = new[] { "LeastSquares|最小二乘相似变换", "SVD|SVD刚性正交变换" }, Description = "变换求解方法：LeastSquares 拟合含统一缩放尺度的 4 自由度相似变换；SVD 拟合纯旋转加平移的等距刚性变换（det(R)=+1）。")]
[OperatorParam("RobustMode", "Robust Mode", "enum", DefaultValue = TranslationRotationCalibrationCore.DefaultRobustMode, Options = new[] { "None|无稳健剔除", "Ransac|RANSAC随机采样一致性", "Huber|Huber迭代重加权" }, Description = "离群粗差抑制策略：None 使用全点直接拟合；Ransac 适合剔除大偏差野值；Huber 通过 IRLS 平滑降权中等偏差点。")]
[OperatorParam("RobustResidualThreshold", "Robust Residual Threshold", "double", DefaultValue = TranslationRotationCalibrationCore.DefaultRobustResidualThreshold, Min = TranslationRotationCalibrationCore.MinRobustResidualThreshold, Max = TranslationRotationCalibrationCore.MaxRobustResidualThreshold, Description = "RANSAC 或 Huber 稳健拟合判定样本为内点的最大物理残差阈值（单位：mm，默认 0.30；None 模式下隐藏并忽略）。")]
[OperatorParam("RobustMaxIterations", "Robust Max Iterations", "int", DefaultValue = TranslationRotationCalibrationCore.DefaultRobustMaxIterations, Min = TranslationRotationCalibrationCore.MinRobustMaxIterations, Max = TranslationRotationCalibrationCore.MaxRobustMaxIterations, Description = "RANSAC 采样或 Huber 迭代重加权求解的最大迭代轮数上限（1~10000，默认 256；None 模式下隐藏并忽略）。")]
[OperatorParam("RobustMinInlierRatio", "Robust Minimum Inlier Ratio", "double", DefaultValue = TranslationRotationCalibrationCore.DefaultRobustMinInlierRatio, Min = TranslationRotationCalibrationCore.MinRobustMinInlierRatio, Max = TranslationRotationCalibrationCore.MaxRobustMinInlierRatio, Description = "稳健拟合要求保留的最小内点占有效样本比例（0.1~1.0，默认 0.5，不足时判定拟合失败；None 模式下隐藏并忽略）。")]
[OperatorParam("HuberDelta", "Huber Delta", "double", DefaultValue = TranslationRotationCalibrationCore.DefaultHuberDelta, Min = TranslationRotationCalibrationCore.MinHuberDelta, Max = TranslationRotationCalibrationCore.MaxHuberDelta, Description = "Huber 损失函数由二次损失过渡到线性降权区的拐点残差阈值 delta（单位：mm，默认 0.15；仅 Huber 模式下生效）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", IsRequired = false, Description = "可选的标定资产唯一标识字符串，配置后输出候选资产标记与内容哈希。")]
[OperatorParameterRule(
    "CalibrationPoints",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "CalibrationPoints" },
    ReasonCode = TranslationRotationCalibrationCore.CalibrationPointsPortOrParamReasonCode)]
[OperatorParameterRule(
    "CalibrationAssetId",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    ReasonCode = TranslationRotationCalibrationCore.CalibrationAssetIdOptionalReasonCode)]
[OperatorParameterRule(
    "RobustResidualThreshold",
    DisabledWhenAll = new[] { "RobustMode==None" },
    HiddenWhenAll = new[] { "RobustMode==None" },
    IgnoredWhenAll = new[] { "RobustMode==None" },
    ReasonCode = TranslationRotationCalibrationCore.RobustParamsOnlyWhenRobustEnabledReasonCode)]
[OperatorParameterRule(
    "RobustMaxIterations",
    DisabledWhenAll = new[] { "RobustMode==None" },
    HiddenWhenAll = new[] { "RobustMode==None" },
    IgnoredWhenAll = new[] { "RobustMode==None" },
    ReasonCode = TranslationRotationCalibrationCore.RobustParamsOnlyWhenRobustEnabledReasonCode)]
[OperatorParameterRule(
    "RobustMinInlierRatio",
    DisabledWhenAll = new[] { "RobustMode==None" },
    HiddenWhenAll = new[] { "RobustMode==None" },
    IgnoredWhenAll = new[] { "RobustMode==None" },
    ReasonCode = TranslationRotationCalibrationCore.RobustParamsOnlyWhenRobustEnabledReasonCode)]
[OperatorParameterRule(
    "HuberDelta",
    DisabledWhenAll = new[] { "RobustMode!=Huber" },
    HiddenWhenAll = new[] { "RobustMode!=Huber" },
    IgnoredWhenAll = new[] { "RobustMode!=Huber" },
    ReasonCode = TranslationRotationCalibrationCore.HuberDeltaOnlyInHuberModeReasonCode)]
public class TranslationRotationCalibrationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.TranslationRotationCalibration;

    public TranslationRotationCalibrationOperator(ILogger<TranslationRotationCalibrationOperator> logger)
        : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TranslationRotationCalibrationCore.TryGetOptionalInputEntry(
                inputs,
                "Image",
                out _,
                out var hasImageInput,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        Mat? sourceImage = null;
        if (hasImageInput && inputs != null)
        {
            var normalizedInputs = inputs;
            if (!inputs.ContainsKey("Image"))
            {
                normalizedInputs = new Dictionary<string, object>(inputs, StringComparer.Ordinal);
                var matchedImageKey = inputs.Keys.FirstOrDefault(k => k.Equals("Image", StringComparison.OrdinalIgnoreCase));
                if (matchedImageKey != null)
                {
                    normalizedInputs.Remove(matchedImageKey);
                }

                normalizedInputs["Image"] = rawImagePayload!;
            }

            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    normalizedInputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }

            if (!TryGetInputImage(normalizedInputs, "Image", out var imageWrapper) || imageWrapper == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input reference image is invalid."));
            }

            sourceImage = imageWrapper.GetMat();
            if (sourceImage.Empty() || sourceImage.Rows <= 0 || sourceImage.Cols <= 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input reference image is empty."));
            }
        }

        if (!TranslationRotationCalibrationCore.TryExecuteCalibration(
                @operator,
                inputs,
                cancellationToken,
                out var executionResult,
                out var calibrationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(calibrationError));
        }

        if (sourceImage == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Success(executionResult.OutputData));
        }

        Mat? resultImage = null;
        try
        {
            var overlayPlan = TranslationRotationCalibrationCore.BuildOverlayPlan(
                executionResult.Points,
                executionResult.Fit.OutlierPositions,
                executionResult.Fit.Matrix,
                sourceImage.Cols,
                sourceImage.Rows);
            resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(sourceImage);
            DrawOverlayPlan(resultImage, overlayPlan);
            var imageOutput = CreateImageOutput(resultImage, executionResult.OutputData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "TranslationRotationCalibration visualization rendering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"TranslationRotationCalibration visualization failed: {ex.Message}"));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TranslationRotationCalibrationCore.ValidateParameters(@operator);

    private static void DrawOverlayPlan(Mat canvas, TranslationRotationCalibrationOverlayPlan plan)
    {
        var inlierColor = new Scalar(0, 255, 0);
        var outlierColor = new Scalar(0, 0, 255);
        var residualColor = new Scalar(255, 200, 0);

        foreach (var segment in plan.ResidualSegments)
        {
            Cv2.Line(
                canvas,
                new Point(segment.StartX, segment.StartY),
                new Point(segment.EndX, segment.EndY),
                segment.IsOutlier ? outlierColor : residualColor,
                1,
                LineTypes.AntiAlias);
        }

        foreach (var marker in plan.Markers)
        {
            var color = marker.IsOutlier ? outlierColor : inlierColor;
            Cv2.Circle(canvas, new Point(marker.CenterX, marker.CenterY), 4, color, -1, LineTypes.AntiAlias);
            Cv2.PutText(
                canvas,
                marker.LabelText,
                new Point(marker.LabelX, marker.LabelY),
                HersheyFonts.HersheySimplex,
                0.45,
                color,
                1,
                LineTypes.AntiAlias);
        }
    }
}
