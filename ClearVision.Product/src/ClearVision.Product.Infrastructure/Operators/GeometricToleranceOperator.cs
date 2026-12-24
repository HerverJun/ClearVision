using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "二维几何公差判定",
    Description = "基于特征与基准评估平行度、垂直度、位置度、同心度等受限二维公差带并输出判定。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "geometric-tolerance",
    Keywords = new[]
    {
        "公差",
        "几何公差",
        "平行度",
        "垂直度",
        "位置度",
        "同心度",
        "GD&T",
        "Tolerance",
        "Datum"
    },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(GeometricToleranceImageContractProvider))]
[OperatorGenerationDependency(typeof(GeometricToleranceCore))]
[OperatorGenerationDependency(typeof(GeometricToleranceImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "局部锚点双精度二维基准系构建与受限 GD&T 几何公差带数值评定",
    CoreApi = "GeometricToleranceCore（TryParseParameters / TryEvaluate / BuildOverlayPlan / TryClipSegmentLiangBarsky）, ImageInputRuntimeContractEvaluator.TryValidate, OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas",
    ImplementationStrategy = "以 CultureInfo.InvariantCulture 与严格正有限公差限值（ZoneSize > 0）校验活跃参数，并在非 Position 模式下物理隔离 EvaluationMode / NominalX / NominalY；全程在 IEEE-754 双精度局部锚点中心化坐标系下评定平行度、垂直度端点法向/切向投影带宽、位置度双基准施密特正交基准系（DRF）L2/L∞/L1 径向偏移（拦截双基准平行/近似共线退化）及同心度圆心防溢出欧氏偏移，同步执行局部平移不变一阶不确定度传播；提供可选底图（CV_8U/CV_16U/CV_32F 的 1/3/4 通道）时安全归一化至 CV_8UC3 画布并经 [-16384, 16384] Liang-Barsky 裁剪叠加绘制。",
    TimeComplexity = "O(1)（双精度局部中心化几何公差评定与局部有限差分不确定度传播）；提供可选底图时可视化画布转换与叠加为 O(W*H)",
    TypicalLatency = "纯公差计算 < 0.05 ms；含图像叠加绘制约 1~3 ms",
    SpaceComplexity = "无输入图像时 O(1)，含可视化图像输出时 O(W*H)",
    SuitableUseCases = new[]
    {
        "机加工件或冲压件正交平面视图中边缘平行度、直角边垂直度、孔位相对双基准边位置度及内外圆同心度的在线合格判定。",
        "大视场拼接/世界大坐标偏移（1e8+）或上游几何提取算子附带 UncertaintyPx 时的无损亚像素公差裕量与置信度门禁。"
    },
    UnsuitableUseCases = new[]
    {
        "需要三维空间平面度、圆柱度、跳动公差或最大/最小实体要求（MMC/LMC）补偿的完整三维 ASME/ISO GD&T 计量。",
        "存在显著相机透视倾斜且未经平面单应性校正的图像直接替代物理毫米级形位公差评定。"
    },
    KnownLimitations = new[]
    {
        "采用二维图像像素域公差模型（DatumZone2D），ZoneSize（严格要求 > 0）、NominalX、NominalY 均以像素（px）为单位，需预先按标定当量换算。",
        "平行度与垂直度通过被测线段端点 Start/End 投影差度量线性偏差带，位置度要求 DatumA 与 DatumB 非平行且非近似共线（|u_A × u_B| > 1e-3）；DatumC 当前为预留端口。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = false, Description = "可选可视化底图（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道图像）；提供时安全转换为 CV_8UC3 画布并裁剪绘制基准、被测特征及 PASS/FAIL 判定标识。")]
[InputPort("FeaturePrimary", "被测主特征", PortDataType.Any, IsRequired = true, Description = "待评定公差的几何特征（平行度/垂直度需输入非退化直线；位置度需输入有限二维点或正半径圆；同心度需输入正半径圆，单位 px）。")]
[InputPort("DatumA", "第一基准 A", PortDataType.Any, IsRequired = true, Description = "第一基准几何元素（平行度/垂直度/位置度需输入非退化直线；同心度需输入正半径基准圆，单位 px）。")]
[InputPort("DatumB", "第二基准 B", PortDataType.Any, IsRequired = false, Description = "位置度（Position）模式下与 DatumA 非平行相交以构建二维正交基准坐标系的第二基准直线（单位 px）。")]
[InputPort("DatumC", "第三基准 C", PortDataType.Any, IsRequired = false, Description = "预留的辅助第三基准端口（当前二维 DatumZone2D 模型仅使用 DatumA 与 DatumB）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "提供可选底图时输出的 CV_8UC3 可视化图像，叠加经 [-16384, 16384] 安全裁剪的绿色基准 A、青黄色基准 B、红色被测特征及 PASS/FAIL 偏差读数。")]
[OutputPort("Tolerance", "公差带", PortDataType.Float, Description = "当前设定的公差带尺寸配置值 ZoneSize（px，> 0）。")]
[OutputPort("ZoneDeviation", "偏离公差带", PortDataType.Float, Description = "实测特征相对于基准的公差偏离量（px）：平行度/垂直度为端点投影带宽，位置度/同心度为中心偏移度量。")]
[OutputPort("AngularDeviationDeg", "角度偏差(度)", PortDataType.Float, Description = "平行度（相对 0°）或垂直度（相对 90°）的方向角度偏差绝对值（deg）；位置度与同心度下固定为 0。")]
[OutputPort("LinearBand", "线性偏差带(像素)", PortDataType.Float, Description = "被测特征在公差敏感方向上展开的线性偏差带宽或中心偏移距离（px）。")]
[OutputPort("MeasurementModel", "测量模型", PortDataType.String, Description = "当前二维几何公差评定所使用的数学模型标识（固定为 DatumZone2D）。")]
[OutputPort("Accepted", "判定通过", PortDataType.Boolean, Description = "几何公差合格判定结果：平行度/垂直度要求偏离量 ≤ ZoneSize，位置度/同心度要求偏移度量 ≤ ZoneSize/2。")]
[OperatorParam("ToleranceType", "Tolerance Type", "enum", DefaultValue = GeometricToleranceCore.DefaultToleranceType, Options = new[] { "Parallelism|平行度", "Perpendicularity|垂直度", "Position|位置度", "Concentricity|同心度" }, Description = "二维形位公差评定项目：平行度、垂直度（线对线）、位置度（点/圆对双线基准系）或同心度（圆对圆）。")]
[OperatorParam("ZoneSize", "Zone Size", "double", DefaultValue = GeometricToleranceCore.DefaultZoneSize, Min = GeometricToleranceCore.MinZoneSize, Description = "允许的公差带尺寸（px，严格要求 > 0）：平行度/垂直度下为全带宽上限，位置度/同心度下为直径公差带（允许半宽 ZoneSize/2）。")]
[OperatorParam("EvaluationMode", "Evaluation Mode", "enum", DefaultValue = GeometricToleranceCore.DefaultEvaluationMode, Options = new[] { "CircularZone|圆形公差带 (L2)", "RectangularZone|矩形公差带 (L∞)", "Projected2D|二维投影公差带 (L1)" }, Description = "仅在位置度（Position）模式下生效的偏差合成模式：圆形（欧氏径向偏移）、矩形（双轴最大偏移）或二维投影绝对偏移之和。")]
[OperatorParam("NominalX", "Nominal X", "double", DefaultValue = GeometricToleranceCore.DefaultNominalX, Description = "仅在位置度（Position）模式下生效：被测特征中心在 DatumA-DatumB 二维基准坐标系中的理论标称 X 像素坐标（px）。")]
[OperatorParam("NominalY", "Nominal Y", "double", DefaultValue = GeometricToleranceCore.DefaultNominalY, Description = "仅在位置度（Position）模式下生效：被测特征中心在 DatumA-DatumB 二维基准坐标系中的理论标称 Y 像素坐标（px）。")]
[OperatorParameterRule(
    "ToleranceType",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ReasonCode = GeometricToleranceCore.ToleranceTypeRuleReasonCode)]
[OperatorParameterRule(
    "ZoneSize",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ReasonCode = GeometricToleranceCore.ZoneSizeRuleReasonCode)]
[OperatorParameterRule(
    "EvaluationMode",
    DisabledWhenAll = new[] { "ToleranceType!=Position" },
    HiddenWhenAll = new[] { "ToleranceType!=Position" },
    IgnoredWhenAll = new[] { "ToleranceType!=Position" },
    ReasonCode = GeometricToleranceCore.EvaluationModeRuleReasonCode)]
[OperatorParameterRule(
    "NominalX",
    DisabledWhenAll = new[] { "ToleranceType!=Position" },
    HiddenWhenAll = new[] { "ToleranceType!=Position" },
    IgnoredWhenAll = new[] { "ToleranceType!=Position" },
    ReasonCode = GeometricToleranceCore.NominalCoordinateRuleReasonCode)]
[OperatorParameterRule(
    "NominalY",
    DisabledWhenAll = new[] { "ToleranceType!=Position" },
    HiddenWhenAll = new[] { "ToleranceType!=Position" },
    IgnoredWhenAll = new[] { "ToleranceType!=Position" },
    ReasonCode = GeometricToleranceCore.NominalCoordinateRuleReasonCode)]
public class GeometricToleranceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GeometricTolerance;

    public GeometricToleranceOperator(ILogger<GeometricToleranceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Mat? resultImage = null;
        try
        {
            if (!GeometricToleranceCore.TryEvaluate(@operator, inputs, out var evaluation, out var error))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(error));
            }

            var output = GeometricToleranceCore.BuildOutputPayload(evaluation);

            var hasImageInput = TryLookupInputCaseInsensitive(
                inputs,
                "Image",
                out _,
                out var rawImage,
                out var hasImageConflict,
                out var imageConflictKeys);
            if (hasImageConflict)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_INPUT_KEY_CONFLICT: Optional Image input contains ambiguous case-variant keys ({imageConflictKeys})."));
            }

            if (hasImageInput && rawImage != null)
            {
                if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure("Optional Image input is not a valid image payload."));
                }

                var src = imageWrapper.GetMat();
                if (src.Empty())
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure("Optional Image input is empty."));
                }

                if (!ImageInputRuntimeContractEvaluator.TryValidate(
                        GetType(),
                        OperatorType,
                        @operator,
                        inputs,
                        out var contractError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
                }

                if (src.Depth() == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(
                        $"{GeometricToleranceCore.FailureCodeNonFiniteInput}: Optional CV_32F input image contains NaN or Infinity."));
                }

                cancellationToken.ThrowIfCancellationRequested();

                TryLookupInputCaseInsensitive(inputs, "DatumB", out _, out var datumBRaw, out var hasDatumBConflict, out var datumBConflictKeys);
                if (hasDatumBConflict)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(
                        $"DatumB input contains ambiguous case-variant keys ({datumBConflictKeys})."));
                }

                var overlayPlan = GeometricToleranceCore.BuildOverlayPlan(
                    evaluation,
                    src.Width,
                    src.Height,
                    datumBRaw);

                resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
                DrawOverlayPlan(resultImage, overlayPlan);

                var imageOutput = CreateImageOutput(resultImage, output);
                resultImage = null;
                return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
            }

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "GeometricTolerance execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"GeometricTolerance execution failed: {ex.Message}"));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            return GeometricToleranceCore.ValidateParameters(@operator);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ValidationResult.Invalid($"GeometricTolerance parameter validation failed: {ex.Message}");
        }
    }

    internal static string NormalizeToleranceType(string? rawToleranceType) =>
        GeometricToleranceCore.NormalizeToleranceType(rawToleranceType);

    internal static string NormalizeEvaluationMode(string? rawEvaluationMode) =>
        GeometricToleranceCore.NormalizeEvaluationMode(rawEvaluationMode);

    private static void DrawOverlayPlan(Mat canvas, GeometricToleranceOverlayPlan plan)
    {
        foreach (var segment in plan.Segments)
        {
            Cv2.Line(
                canvas,
                new Point(segment.StartX, segment.StartY),
                new Point(segment.EndX, segment.EndY),
                ResolveRoleColor(segment.Role),
                segment.Thickness,
                LineTypes.AntiAlias);
        }

        foreach (var circle in plan.Circles)
        {
            Cv2.Circle(
                canvas,
                new Point(circle.CenterX, circle.CenterY),
                circle.Radius,
                ResolveRoleColor(circle.Role),
                circle.Thickness,
                LineTypes.AntiAlias);
        }

        Cv2.PutText(
            canvas,
            plan.LabelText,
            new Point(plan.LabelAnchor.X, plan.LabelAnchor.Y),
            HersheyFonts.HersheySimplex,
            0.6,
            plan.Accepted ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255),
            2,
            LineTypes.AntiAlias);
    }

    private static Scalar ResolveRoleColor(GeometricToleranceOverlayRole role) =>
        role switch
        {
            GeometricToleranceOverlayRole.DatumA => new Scalar(0, 255, 0),
            GeometricToleranceOverlayRole.DatumB => new Scalar(255, 200, 0),
            GeometricToleranceOverlayRole.DatumOrigin => new Scalar(0, 255, 255),
            GeometricToleranceOverlayRole.FeaturePrimary => new Scalar(0, 0, 255),
            _ => new Scalar(255, 255, 255)
        };
}
