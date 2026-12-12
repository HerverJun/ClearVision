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
    CoreApi = "Cv2.GetRotationMatrix2D / Cv2.WarpAffine",
    ImplementationStrategy = "解析旋转中心（负数时自动取图像几何中心）并调用 Cv2.GetRotationMatrix2D 生成 2×3 旋转缩放矩阵；若开启 AutoResize 则按旋转角余弦与正弦重算外接矩形宽高并补偿中心平移量，最后以双线性插值和全黑常量边界执行 Cv2.WarpAffine。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "常规百万像素图像任意角度双线性旋转耗时约 1~4 毫秒（开启 AutoResize 后画布增大时耗时随输出面积略增）",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "OCR 字符识别、条码读取或尺寸卡尺测量前根据定位角度将倾斜工件摆正至水平或垂直方向", "相机安装角度偏差的固定角度纠偏且需保留完整四角不裁切（开启 AutoResize）" },
    UnsuitableUseCases = new[] { "仅需 90°/180°/270° 无插值严格无损整像素翻转且不允许任何双线性插值平滑的精密位图处理", "三维空间俯仰或偏航倾斜引起的透视变形（平面旋转无法消除透视梯形畸变）" },
    KnownLimitations = new[] { "AutoResize 外接画布尺寸按原图宽高与旋转角三角函数计算（未乘 Scale 因子且假设绕中心对称），当 Scale>1 或自定义偏心旋转中心时边缘仍可能被裁切", "固定采用双线性插值（InterpolationFlags.Linear）及纯黑（Scalar(0,0,0)）边界填充，四角新增三角形空白区域均为黑色" },
    Dependencies = new[] { "OpenCvSharp" }
)]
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
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var angle = GetDoubleParam(@operator, "Angle", 0.0, min: -360, max: 360);
        var centerX = GetIntParam(@operator, "CenterX", -1);
        var centerY = GetIntParam(@operator, "CenterY", -1);
        var scale = GetDoubleParam(@operator, "Scale", 1.0, min: 0.1, max: 10.0);
        var autoResize = GetBoolParam(@operator, "AutoResize", true);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var center = new Point2f(
            centerX < 0 ? src.Width / 2f : centerX,
            centerY < 0 ? src.Height / 2f : centerY
        );

        using var rotationMatrix = Cv2.GetRotationMatrix2D(center, angle, scale);

        Size dstSize;
        if (autoResize)
        {
            double cos = Math.Abs(Math.Cos(angle * Math.PI / 180.0));
            double sin = Math.Abs(Math.Sin(angle * Math.PI / 180.0));
            int newWidth = (int)(src.Width * cos + src.Height * sin);
            int newHeight = (int)(src.Width * sin + src.Height * cos);
            dstSize = new Size(newWidth, newHeight);

            rotationMatrix.At<double>(0, 2) += (dstSize.Width - src.Width) / 2.0;
            rotationMatrix.At<double>(1, 2) += (dstSize.Height - src.Height) / 2.0;
        }
        else
        {
            dstSize = new Size(src.Width, src.Height);
        }

        var dst = new Mat();
        Cv2.WarpAffine(src, dst, rotationMatrix, dstSize, InterpolationFlags.Linear, BorderTypes.Constant, new Scalar(0, 0, 0));

        // P0: 使用ImageWrapper实现零拷贝输出
        var additionalData = new Dictionary<string, object>
        {
            { "Angle", angle },
            { "Scale", scale }
        };
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var angle = GetDoubleParam(@operator, "Angle", 0.0);
        var scale = GetDoubleParam(@operator, "Scale", 1.0);

        if (angle < -360 || angle > 360)
            return ValidationResult.Invalid("旋转角度必须在 -360 到 360 之间");
        if (scale < 0.1 || scale > 10.0)
            return ValidationResult.Invalid("缩放比例必须在 0.1-10.0 之间");

        return ValidationResult.Valid();
    }
}
