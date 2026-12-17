// PerspectiveTransformOperator.cs
// 透视变换算子 - 四边形透视校正
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 透视变换算子 - 四边形透视校正
/// </summary>
[OperatorMeta(
    DisplayName = "透视变换",
    Description = "通过四对非退化源控制点与目标点求解单应性矩阵执行四边形透视校正。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "perspective",
    Keywords = new[] { "透视", "变换", "矫正", "仿射", "四边形", "Perspective", "Warp", "Transform" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "四点单应性平面透视投影校正",
    CoreApi = "PerspectiveTransformCore.TryBuildPerspectiveMatrix / Cv2.WarpPerspective",
    ImplementationStrategy = "按三级严格成对优先级解析源与目标四点坐标（动态端口 SrcPoints/DstPoints > JSON 参数 SrcPointsJson/DstPointsJson > 16 个独立坐标参数，彻底隔离低优先级隐藏参数），校验四点严格凸包一般位置与源-目标对应拓扑无沙漏自交后，经 Hartley 归一化双精度高斯主元消元求解 3×3 透视矩阵（验证有限性、行列式非奇异及正逆齐次分母不跨无穷远极线），最后调用 Cv2.WarpPerspective 原位保留输入位深与 1/3/4 通道数重采样至目标尺寸。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "3×3 矩阵求解开销 < 0.05 毫秒，主要耗时为输出画布双线性透视重采样，百万像素级输出通常在 1~4 毫秒内",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "相机倾斜拍摄导致的铭牌、屏幕、文档、托盘或方形工件的梯形透视畸变正视图展平校正", "基于四个定位靶标角点将斜视视野映射至标准矩形像素测量坐标系" },
    UnsuitableUseCases = new[] { "鱼眼或广角镜头的非线性桶形/枕形径向畸变校正（直线已弯曲，单应性透视矩阵无法将曲线拉直）", "被测表面为圆柱面、球面或高低起伏三维非平面物体的几何展开" },
    KnownLimitations = new[] { "SrcPoints 与 DstPoints（或对应的 JSON 参数）必须成对同时提供，禁止单侧连线静默混用低优先级参数；若点集超过 4 个点，仅截取前 4 个点且对应拓扑必须一致无自交", "重采样固定使用双线性插值（InterpolationFlags.Linear）与零常量边界（Scalar.All(0)），输出宽高范围为 1×1 至 8192×8192" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PerspectiveTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(PerspectiveTransformCore))]
[OperatorGenerationDependency(typeof(PerspectiveTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待执行四边形透视投影校正的源图像，支持 CV_8U/16U/16S/32F/64F 的 1/3/4 通道图像。")]
[InputPort("SrcPoints", "源点集合", PortDataType.PointList, IsRequired = false, Description = "可选的动态源四边形顶点集合（支持 Position/Point/Point2f 列表或 JSON，至少 4 点），提供时须同步提供目标点集合且优先级最高。")]
[InputPort("DstPoints", "目标点集合", PortDataType.PointList, IsRequired = false, Description = "可选的动态目标四边形顶点集合（与源点集合按顶点顺序一一对应，至少 4 点），提供时优先级高于静态参数。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "经 3×3 透视矩阵投影校正后的正视图输出图像，分辨率为 OutputWidth×OutputHeight，原位保持输入通道数与位深。")]
[OutputPort("TransformMatrix", "透视变换矩阵", PortDataType.Any, Description = "实际应用的 3×3 双精度透视变换矩阵，以 double[3][3] 二维锯齿数组形式输出。")]
[OperatorParam("SrcPointsJson", "源点集合(JSON)", "string", Description = "源图像 4 个四边形控制点的 JSON 数组（如 [[x1,y1],[x2,y2],[x3,y3],[x4,y4]]，单位 px）；非空时须与目标点 JSON 成对提供。", DefaultValue = "")]
[OperatorParam("DstPointsJson", "目标点集合(JSON)", "string", Description = "目标画布 4 个对应顶点的 JSON 数组（单位 px）；非空时优先于下方独立点坐标参数（但低于动态输入端口）。", DefaultValue = "")]
[OperatorParam("SrcX1", "源点1 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcY1", "源点1 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 1 个顶点（通常为左上角）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcX2", "源点2 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）水平 X 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcY2", "源点2 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 2 个顶点（通常为右上角）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcX3", "源点3 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）水平 X 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcY3", "源点3 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 3 个顶点（通常为右下角）垂直 Y 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("SrcX4", "源点4 X", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("SrcY4", "源点4 Y", "double", Description = "未提供点集端口与 JSON 时生效的源四边形第 4 个顶点（通常为左下角）垂直 Y 坐标（单位 px）。", DefaultValue = 100.0)]
[OperatorParam("DstX1", "目标点1 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstY1", "目标点1 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 1 个顶点（与源点 1 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstX2", "目标点2 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）水平 X 坐标（单位 px）。", DefaultValue = 640.0)]
[OperatorParam("DstY2", "目标点2 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 2 个顶点（与源点 2 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstX3", "目标点3 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）水平 X 坐标（单位 px）。", DefaultValue = 640.0)]
[OperatorParam("DstY3", "目标点3 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 3 个顶点（与源点 3 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 480.0)]
[OperatorParam("DstX4", "目标点4 X", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）水平 X 坐标（单位 px）。", DefaultValue = 0.0)]
[OperatorParam("DstY4", "目标点4 Y", "double", Description = "未提供点集端口与 JSON 时生效的目标四边形第 4 个顶点（与源点 4 对应）垂直 Y 坐标（单位 px）。", DefaultValue = 480.0)]
[OperatorParam("OutputWidth", "输出宽度", "int", Description = "透视校正后输出目标画布的像素宽度（单位 px，范围 1~8192）。", DefaultValue = PerspectiveTransformCore.DefaultOutputWidth, Min = PerspectiveTransformCore.MinOutputDimension, Max = PerspectiveTransformCore.MaxOutputDimension)]
[OperatorParam("OutputHeight", "输出高度", "int", Description = "透视校正后输出目标画布的像素高度（单位 px，范围 1~8192）。", DefaultValue = PerspectiveTransformCore.DefaultOutputHeight, Min = PerspectiveTransformCore.MinOutputDimension, Max = PerspectiveTransformCore.MaxOutputDimension)]
[OperatorParameterRule("SrcPointsJson", SatisfiedByInputPorts = new[] { "SrcPoints" }, ReasonCode = PerspectiveTransformCore.JsonRuleReasonCode)]
[OperatorParameterRule("DstPointsJson", SatisfiedByInputPorts = new[] { "DstPoints" }, ReasonCode = PerspectiveTransformCore.JsonRuleReasonCode)]
[OperatorParameterRule("SrcX1", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcY1", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcX2", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcY2", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcX3", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcY3", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcX4", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("SrcY4", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstX1", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstY1", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstX2", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstY2", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstX3", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstY3", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstX4", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
[OperatorParameterRule("DstY4", DisabledWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, HiddenWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, IgnoredWhenAny = new[] { "SrcPointsJson:not-empty", "DstPointsJson:not-empty" }, SatisfiedByInputPorts = new[] { "SrcPoints", "DstPoints" }, ReasonCode = PerspectiveTransformCore.LegacyCoordRuleReasonCode)]
public class PerspectiveTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PerspectiveTransform;

    public PerspectiveTransformOperator(ILogger<PerspectiveTransformOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"IMAGE_CHANNELS_UNSUPPORTED: 不支持的图像通道数 {channels}（仅支持 1/3/4 通道）。"));
        }

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_16S &&
            depth != MatType.CV_32F && depth != MatType.CV_64F)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"IMAGE_DEPTH_UNSUPPORTED: 不支持的图像位深 {depth}。"));
        }

        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("IMAGE_NONFINITE_INPUT: 输入浮点图像包含 NaN 或 Infinity。"));
        }

        if (!PerspectiveTransformCore.TryResolveSettings(@operator, inputs, out var settings, out var settingsError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(settingsError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var perspectiveMatrix = new Mat(3, 3, MatType.CV_64FC1);
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                perspectiveMatrix.Set(r, c, settings.TransformMatrix[r][c]);
            }
        }

        Mat? dst = new Mat();
        try
        {
            Cv2.WarpPerspective(
                src,
                dst,
                perspectiveMatrix,
                new Size(settings.OutputWidth, settings.OutputHeight),
                InterpolationFlags.Linear,
                BorderTypes.Constant,
                Scalar.All(0));

            var output = CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "PointSetMode", settings.PointSetMode },
                { "PointCount", PerspectiveTransformCore.RequiredPointCount },
                { "TransformMatrix", settings.TransformMatrix }
            });
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PerspectiveTransformCore.ValidateParameters(@operator);
}
