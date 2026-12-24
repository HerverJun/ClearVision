// AffineTransformOperator.cs
// 仿射变换算子
// 执行旋转、缩放、平移及三点对应仿射变换
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "仿射变换",
    Description = "使用三点或旋转-缩放-平移模式执行二维仿射变换。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "affine",
    Keywords = new[] { "affine", "warp", "rotate", "scale", "translate" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维图像仿射几何变换",
    CoreApi = "AffineTransformCore / Cv2.WarpAffine",
    ImplementationStrategy = "根据模式由纯托管核心求解三对非共线控制点的双精度 2×3 仿射矩阵或绕图像中心构建旋转缩放平移 2×3 仿射矩阵（校验有限性与行列式非奇异），随后以双线性插值与黑色常量边界执行 Cv2.WarpAffine 重采样并输出变换矩阵。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "耗时与输出图像分辨率成正比，常规 200 万像素图像 CPU 双线性重采样约数毫秒",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "基于定位基准点的工件平面刚性或仿射姿态摆正（平移、旋转、缩放与剪切校正）", "多工位相机平行视角下的平面线性坐标对齐与图像配准预处理" },
    UnsuitableUseCases = new[] { "相机倾斜拍摄导致的近大远小梯形透视畸变（应使用透视变换算子）", "镜头径向/切向非线性畸变或柔性材料局部非刚性形变校正" },
    KnownLimitations = new[] { "重采样固定采用双线性插值（InterpolationFlags.Linear），图像边界外区域固定以黑色常量（Scalar.Black）填充", "ThreePoint 模式仅取前 3 个控制点求解且要求三点严格不重合且不共线" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(AffineTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(AffineTransformCore))]
[OperatorGenerationDependency(typeof(AffineTransformImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行二维仿射几何变换的源图像，支持单通道灰度或多通道彩色图像。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经二维仿射重采样后的输出图像，保留输入通道数与位深，越界区域填充为黑色。")]
[OutputPort("TransformMatrix", "仿射变换矩阵", PortDataType.Any, Description = "实际应用的 2×3 浮点仿射变换矩阵，以 double[2][3] 二维锯齿数组形式输出。")]
[OperatorParam("Mode", "Mode", "enum", Description = "仿射矩阵构建方式：ThreePoint 通过三对控制点求解，RotateScaleTranslate 绕图像中心旋转缩放并平移。", DefaultValue = "RotateScaleTranslate", Options = new[] { "ThreePoint|三点映射", "RotateScaleTranslate|旋转缩放平移" })]
[OperatorParam("SrcPoints", "Source Points", "string", Description = "三点模式下的源图像控制点 JSON 数组（支持 [[x,y],...] 或对象数组，单位 px），至少需 3 个不共线点。", DefaultValue = "[[0,0],[100,0],[0,100]]")]
[OperatorParam("DstPoints", "Destination Points", "string", Description = "三点模式下的目标图像对应控制点 JSON 数组（单位 px），取前 3 个不共线点与源控制点一一对应。", DefaultValue = "[[0,0],[100,0],[0,100]]")]
[OperatorParam("Angle", "Angle", "double", Description = "旋转缩放平移模式下绕输入图像中心逆时针旋转的角度（单位 °，范围 -3600~3600）。", DefaultValue = 0.0, Min = -3600.0, Max = 3600.0)]
[OperatorParam("Scale", "Scale", "double", Description = "旋转缩放平移模式下的等比例缩放因子（必须大于 0，1.0 表示保持原尺寸比例）。", DefaultValue = 1.0, Min = 0.001, Max = 1000.0)]
[OperatorParam("TranslateX", "Translate X", "double", Description = "旋转缩放平移模式下沿水平 X 轴附加的平移量（单位 px，正值向右平移）。", DefaultValue = 0.0, Min = -100000.0, Max = 100000.0)]
[OperatorParam("TranslateY", "Translate Y", "double", Description = "旋转缩放平移模式下沿垂直 Y 轴附加的平移量（单位 px，正值向下平移）。", DefaultValue = 0.0, Min = -100000.0, Max = 100000.0)]
[OperatorParam("OutputWidth", "Output Width", "int", Description = "输出图像目标宽度（单位 px）；设为 0 时自动沿用输入图像的宽度。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("OutputHeight", "Output Height", "int", Description = "输出图像目标高度（单位 px）；设为 0 时自动沿用输入图像的高度。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParameterRule("SrcPoints", RequiredWhenAll = new[] { "Mode==ThreePoint" }, DisabledWhenAll = new[] { "Mode!=ThreePoint" }, HiddenWhenAll = new[] { "Mode!=ThreePoint" }, IgnoredWhenAll = new[] { "Mode!=ThreePoint" }, ReasonCode = "AFFINE_POINTS_ONLY_IN_THREE_POINT_MODE")]
[OperatorParameterRule("DstPoints", RequiredWhenAll = new[] { "Mode==ThreePoint" }, DisabledWhenAll = new[] { "Mode!=ThreePoint" }, HiddenWhenAll = new[] { "Mode!=ThreePoint" }, IgnoredWhenAll = new[] { "Mode!=ThreePoint" }, ReasonCode = "AFFINE_POINTS_ONLY_IN_THREE_POINT_MODE")]
[OperatorParameterRule("Angle", DisabledWhenAll = new[] { "Mode!=RotateScaleTranslate" }, HiddenWhenAll = new[] { "Mode!=RotateScaleTranslate" }, IgnoredWhenAll = new[] { "Mode!=RotateScaleTranslate" }, ReasonCode = "AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE")]
[OperatorParameterRule("Scale", DisabledWhenAll = new[] { "Mode!=RotateScaleTranslate" }, HiddenWhenAll = new[] { "Mode!=RotateScaleTranslate" }, IgnoredWhenAll = new[] { "Mode!=RotateScaleTranslate" }, ReasonCode = "AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE")]
[OperatorParameterRule("TranslateX", DisabledWhenAll = new[] { "Mode!=RotateScaleTranslate" }, HiddenWhenAll = new[] { "Mode!=RotateScaleTranslate" }, IgnoredWhenAll = new[] { "Mode!=RotateScaleTranslate" }, ReasonCode = "AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE")]
[OperatorParameterRule("TranslateY", DisabledWhenAll = new[] { "Mode!=RotateScaleTranslate" }, HiddenWhenAll = new[] { "Mode!=RotateScaleTranslate" }, IgnoredWhenAll = new[] { "Mode!=RotateScaleTranslate" }, ReasonCode = "AFFINE_RST_ONLY_IN_ROTATE_SCALE_TRANSLATE_MODE")]
public class AffineTransformOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.AffineTransform;

    public AffineTransformOperator(ILogger<AffineTransformOperator> logger) : base(logger)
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

        if ((src.Depth() == MatType.CV_32F || src.Depth() == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: AffineTransform input image contains NaN or Infinity."));
        }

        if (!AffineTransformCore.TryResolveSettings(@operator, out var settings, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var outputWidth = settings.OutputWidth == 0 ? src.Width : settings.OutputWidth;
        var outputHeight = settings.OutputHeight == 0 ? src.Height : settings.OutputHeight;

        double[][] matrixArray;
        string matrixError;
        var built = settings.Mode == AffineTransformMode.ThreePoint
            ? AffineTransformCore.TryBuildThreePointMatrix(settings.SrcPoints, settings.DstPoints, out matrixArray, out matrixError)
            : AffineTransformCore.TryBuildRotateScaleTranslateMatrix(
                src.Width,
                src.Height,
                settings.AngleDegrees,
                settings.Scale,
                settings.TranslateX,
                settings.TranslateY,
                out matrixArray,
                out matrixError);
        if (!built)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(matrixError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var affineMatrix = new Mat(2, 3, MatType.CV_64FC1);
        affineMatrix.Set(0, 0, matrixArray[0][0]);
        affineMatrix.Set(0, 1, matrixArray[0][1]);
        affineMatrix.Set(0, 2, matrixArray[0][2]);
        affineMatrix.Set(1, 0, matrixArray[1][0]);
        affineMatrix.Set(1, 1, matrixArray[1][1]);
        affineMatrix.Set(1, 2, matrixArray[1][2]);

        Mat? transformed = new Mat();
        try
        {
            Cv2.WarpAffine(
                src,
                transformed,
                affineMatrix,
                new Size(outputWidth, outputHeight),
                InterpolationFlags.Linear,
                BorderTypes.Constant,
                Scalar.Black);

            var output = CreateImageOutput(transformed, new Dictionary<string, object>
            {
                { "TransformMatrix", matrixArray }
            });
            transformed = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            transformed?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return AffineTransformCore.ValidateParameters(@operator);
    }
}
