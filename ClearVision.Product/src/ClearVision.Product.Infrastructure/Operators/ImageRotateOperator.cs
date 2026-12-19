// ImageRotateOperator.cs
// 图像旋转算子 - 任意角度旋转
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像旋转算子 - 任意角度旋转
/// </summary>
[OperatorMeta(
    DisplayName = "图像旋转",
    Description = "支持绕图像中心或指定锚点进行任意角度旋转、缩放与画布自适应扩充。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "rotate",
    Keywords = new[] { "旋转", "角度", "翻转", "校正", "Rotate", "Angle", "Flip" }
)]
[AlgorithmInfo(
    Name = "二维图像任意角度旋转与外接画布自适应重采样",
    CoreApi = "ImageRotateCore / Cv2.WarpAffine",
    ImplementationStrategy = "由纯托管核心 ImageRotateCore 严格解析参数、归一化角度并对 90° 整数倍采用精确三角值消除 1px 浮点抖动，构建双精度 2×3 仿射矩阵；开启 AutoResize 时按缩放后四角外接包围盒重算安全画布并补偿平移量，经运行时契约与浮点有限值校验后执行 Cv2.WarpAffine。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "常规百万像素图像任意角度双线性旋转耗时约 1~4 毫秒（开启 AutoResize 后画布增大时耗时随输出面积略增）",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "OCR 字符识别、条码读取或尺寸卡尺测量前根据定位角度将倾斜工件摆正至水平或垂直方向", "相机安装角度偏差的固定角度纠偏且需保留完整四角不裁切（开启 AutoResize）" },
    UnsuitableUseCases = new[] { "仅需 90°/180°/270° 无插值严格无损整像素翻转且不允许任何双线性插值平滑的精密位图处理", "三维空间俯仰或偏航倾斜引起的透视变形（平面旋转无法消除透视梯形畸变）" },
    KnownLimitations = new[] { "固定采用双线性插值（InterpolationFlags.Linear）及纯黑（Scalar(0,0,0)）边界填充，四角新增三角形空白区域均为黑色", "输出画布受单边 32768px 与总像素 268435456 安全上限约束，防止极端缩放引发 OOM" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ImageRotateImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageRotateCore))]
[OperatorGenerationDependency(typeof(ImageRotateImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待执行平面角度旋转的源图像，支持单通道灰度或多通道彩色图像。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "旋转重采样后的输出图像，保留输入通道数与位深，旋转露出的空白边角以黑色填充。")]
[OperatorParam("Angle", "旋转角度", "double", Description = "绕旋转中心逆时针旋转的角度值（单位 °，范围 -360.0~360.0，负值表示顺时针旋转）。", DefaultValue = 0.0, Min = -360.0, Max = 360.0)]
[OperatorParam("CenterX", "中心X", "int", Description = "旋转锚点的水平像素列坐标（单位 px）；设为负数（默认 -1）时自动取输入图像水平中心 Width/2。", DefaultValue = -1)]
[OperatorParam("CenterY", "中心Y", "int", Description = "旋转锚点的垂直像素行坐标（单位 px）；设为负数（默认 -1）时自动取输入图像垂直中心 Height/2。", DefaultValue = -1)]
[OperatorParam("Scale", "缩放比例", "double", Description = "旋转同时施加的等比例缩放系数（范围 0.1~10.0，1.0 表示保持原始比例大小）。", DefaultValue = 1.0, Min = 0.1, Max = 10.0)]
[OperatorParam("AutoResize", "自动调整尺寸", "bool", Description = "是否自适应扩大输出画布宽高以容纳旋转后的原图四角：true 自动扩充外接尺寸，false 保持输入原始宽高并裁切越界边角。", DefaultValue = true)]
public class ImageRotateOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageRotate;

    public ImageRotateOperator(ILogger<ImageRotateOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeImageInputPortKey(inputs, ImageRotateCore.InputPortImage, out var portKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portKeyError));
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

        if (!TryGetInputImage(inputs, ImageRotateCore.InputPortImage, out var imageWrapper) || imageWrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        if (!ImageRotateCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (!TryEnsureFiniteFloatingMat(src, "输入图像", out var inputFiniteError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputFiniteError));
        }

        if (!ImageRotateCore.TryBuildPlan(src.Width, src.Height, parameters, out var plan, out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var rotationMatrix = new Mat(2, 3, MatType.CV_64FC1);
        rotationMatrix.Set(0, 0, plan.Matrix[0, 0]);
        rotationMatrix.Set(0, 1, plan.Matrix[0, 1]);
        rotationMatrix.Set(0, 2, plan.Matrix[0, 2]);
        rotationMatrix.Set(1, 0, plan.Matrix[1, 0]);
        rotationMatrix.Set(1, 1, plan.Matrix[1, 1]);
        rotationMatrix.Set(1, 2, plan.Matrix[1, 2]);

        var dstSize = new Size(plan.TargetWidth, plan.TargetHeight);
        Mat? dst = new Mat();
        try
        {
            Cv2.WarpAffine(
                src,
                dst,
                rotationMatrix,
                dstSize,
                InterpolationFlags.Linear,
                BorderTypes.Constant,
                new Scalar(0, 0, 0));

            if (!TryEnsureFiniteFloatingMat(dst, "输出图像", out var outputFiniteError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(outputFiniteError));
            }

            // P0: 使用 ImageWrapper 实现零拷贝输出
            var additionalData = new Dictionary<string, object>
            {
                { "Angle", parameters.AngleDegrees },
                { "Scale", parameters.Scale }
            };
            var output = CreateImageOutput(dst, additionalData);
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ImageRotateCore.ValidateParameters(@operator);
    }

    private static bool TryNormalizeImageInputPortKey(
        Dictionary<string, object>? inputs,
        string canonicalKey,
        out string error)
    {
        error = "未提供输入图像";
        if (inputs is null || inputs.Count == 0)
        {
            return false;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, canonicalKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Duplicate input port key detected for '{canonicalKey}': '{matchedKey}' and '{key}'.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is null)
        {
            return false;
        }

        error = string.Empty;
        if (!string.Equals(matchedKey, canonicalKey, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    private static bool TryEnsureFiniteFloatingMat(Mat mat, string roleLabel, out string error)
    {
        error = string.Empty;
        var depth = mat.Depth();
        if (depth != MatType.CV_32F && depth != MatType.CV_64F)
        {
            return true;
        }

        if (!Cv2.CheckRange(mat, quiet: true))
        {
            error = $"IMAGE_NONFINITE_INPUT: {roleLabel}包含 NaN 或 Infinity 非有限浮点像素值。";
            return false;
        }

        return true;
    }
}
