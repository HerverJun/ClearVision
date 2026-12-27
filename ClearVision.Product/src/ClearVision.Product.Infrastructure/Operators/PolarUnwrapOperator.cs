// PolarUnwrapOperator.cs
// 极坐标展开算子
// 将圆环区域转换为极坐标展开图像

using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "极坐标展开",
    Description = "将环形图像区域展开为矩形视图。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "polar",
    Keywords = new[] { "polar", "unwrap", "ring", "annular" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "圆环区域线性极坐标矩形展开",
    CoreApi = "PolarUnwrapCore / Cv2.WarpPolar / Cv2.Transpose / Cv2.Remap",
    ImplementationStrategy = "优先解析动态圆心端口（畸形或非有限载荷严格失败关闭，缺失或为空时回退严格解析静态 CenterX/CenterY 参数），按外径圆弧周长推导缺省展开宽度并执行尺寸与像素预算防溢出门禁；仅当全圆 360° 且起始角对齐精确整数采样行、径向开销在预算内时调用带 WarpFillOutliers 零填充的 Cv2.WarpPolar 截取内外径列并转置（消除二次 Resize 插值模糊与越界未初始化脏内存），其余局部圆弧、亚行角度偏移或大半径薄环统一由纯托管核心预计算 SinCos 表经 Marshal.Copy 批量填充 CV_32FC1 映射矩阵调用 Cv2.Remap 单次双线性重采样，原位保留 CV_8U/16U/32F 的 1/3/4 通道精度。",
    TimeComplexity = "O(W_out×H_out×C)",
    TypicalLatency = "全圆 WarpPolar 快速路径或 Marshal.Copy 批量映射 Remap 路径在常规百像素级环宽下约 1~4 毫秒",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "瓶盖、轴承端面、O 型圈、表盘或圆形法兰盘上的环形排布字符（OCR）与条码拉直展开识别", "圆形密封圈、镜头镜片边缘或圆孔内壁周向划痕、缺口与毛刺的一维水平条带化检测" },
    UnsuitableUseCases = new[] { "相机斜视拍摄导致目标在图像中呈现明显椭圆而非正圆的未透视纠偏图像（直接按定半径展开会产生径向波浪摆动）", "圆心定位偏差较大且环带极窄的场景（偏心会导致环形目标在展开图中呈正弦曲线扭曲甚至脱出内外径窗口）" },
    KnownLimitations = new[] { "展开图像单边上限为 20000 px 且总像素预算上限为 64M（8192×8192 等效像素），越出源图像边界的极坐标采样点统一以全通道零值常量（Scalar.All(0)）填充", "未连接 Center 端口（或传入 null）时回退读取 CenterX/CenterY 参数（默认值为 0, 0 即图像左上角）；若已连接 Center 端口但载荷畸形或含 NaN/Infinity 则严格失败关闭" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(PolarUnwrapImageContractProvider))]
[OperatorGenerationDependency(typeof(PolarUnwrapCore))]
[OperatorGenerationDependency(typeof(PolarUnwrapImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "包含待展开圆形或圆环区域的源图像，支持 CV_8U/16U/32F 的 1/3/4 通道图像。")]
[InputPort("Center", "圆心坐标", PortDataType.Point, IsRequired = false, Description = "可选的动态极坐标圆心输入（支持 Position、Point/Point2f/Point2d、JSON 或含 X/Y 的字典），非空时优先于 CenterX/CenterY 参数。")]
[OutputPort("Image", "展开图像", PortDataType.Image, Description = "展开后的矩形条带图像：水平 X 轴从左到右对应 StartAngle 至 EndAngle 顺时针角度方向，垂直 Y 轴从上到下对应 InnerRadius 至 OuterRadius 径向，高度为 OuterRadius-InnerRadius，原位保持输入位深与通道数。")]
[OperatorParam("CenterX", "Center X", "int", Description = "未提供动态 Center 端口时使用的圆环中心水平 X 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。", DefaultValue = PolarUnwrapCore.DefaultCenterX)]
[OperatorParam("CenterY", "Center Y", "int", Description = "未提供动态 Center 端口时使用的圆环中心垂直 Y 坐标（单位 px，默认 0，建议配合实际圆心填写或连线输入）。", DefaultValue = PolarUnwrapCore.DefaultCenterY)]
[OperatorParam("InnerRadius", "Inner Radius", "int", Description = "展开圆环的内圆起始半径（单位 px，范围 >=0 且须小于外半径，展开高度 OuterRadius-InnerRadius 上限 20000 px）。", DefaultValue = PolarUnwrapCore.DefaultInnerRadius, Min = PolarUnwrapCore.MinInnerRadius, Max = PolarUnwrapCore.MaxRadius)]
[OperatorParam("OuterRadius", "Outer Radius", "int", Description = "展开圆环的外圆终止半径（单位 px，须大于内半径，展开高度 OuterRadius-InnerRadius 上限 20000 px）。", DefaultValue = PolarUnwrapCore.DefaultOuterRadius, Min = PolarUnwrapCore.MinOuterRadius, Max = PolarUnwrapCore.MaxRadius)]
[OperatorParam("StartAngle", "Start Angle", "double", Description = "圆环展开的起始极角（单位 °，0° 指向水平正右方，顺时针递增，不可与终止角度相等）。", DefaultValue = PolarUnwrapCore.DefaultStartAngle, Min = PolarUnwrapCore.MinAngle, Max = PolarUnwrapCore.MaxAngle)]
[OperatorParam("EndAngle", "End Angle", "double", Description = "圆环展开的终止极角（单位 °，小于起始角且差值大于 -360° 时自动加 360° 按顺时针正向跨度计算，总跨度上限 360°）。", DefaultValue = PolarUnwrapCore.DefaultEndAngle, Min = PolarUnwrapCore.MinAngle, Max = PolarUnwrapCore.MaxAngle)]
[OperatorParam("OutputWidth", "Output Width", "int", Description = "展开后矩形图像的水平像素宽度（单位 px）；设为 0 时按外径圆弧周长 round(2π×OuterRadius×角度跨度/360) 自动计算（上限 20000 px）。", DefaultValue = PolarUnwrapCore.DefaultOutputWidth, Min = PolarUnwrapCore.MinOutputWidth, Max = PolarUnwrapCore.MaxOutputDimension)]
[OperatorParam("UseWarpPolar", "Use WarpPolar", "bool", Description = "全圆且角度行精确对齐时是否优先使用 OpenCV 原生 Cv2.WarpPolar 单次插值快速路径（true 优先调用并在不满足无损对齐或异常时自动走直接 Remap，false 始终使用直接 Remap 映射）。", DefaultValue = PolarUnwrapCore.DefaultUseWarpPolar)]
[OperatorParameterRule(
    "CenterX",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "Center" },
    ReasonCode = PolarUnwrapCore.CenterFallbackRuleReasonCode)]
[OperatorParameterRule(
    "CenterY",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    SatisfiedByInputPorts = new[] { "Center" },
    ReasonCode = PolarUnwrapCore.CenterFallbackRuleReasonCode)]
public class PolarUnwrapOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PolarUnwrap;

    public PolarUnwrapOperator(ILogger<PolarUnwrapOperator> logger) : base(logger)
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
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count {channels} (expected 1, 3, or 4)."));
        }

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image bit depth {depth} (expected CV_8U, CV_16U, or CV_32F)."));
        }

        if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Input floating-point image contains NaN or Infinity."));
        }

        if (!PolarUnwrapCore.TryResolveRuntimeSettings(@operator, inputs, out var settings, out var settingsError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(settingsError));
        }

        cancellationToken.ThrowIfCancellationRequested();

        Mat? unwrapped = null;
        try
        {
            string method;
            if (PolarUnwrapCore.CanUseExactWarpPolar(settings, out var alignedStartRow, out var fallbackReason) &&
                TryUnwrapByExactWarpPolar(src, settings, alignedStartRow, out unwrapped, out fallbackReason))
            {
                method = "WarpPolar";
            }
            else
            {
                unwrapped = UnwrapByRemap(src, settings, cancellationToken);
                method = "Remap";
                if (settings.Parameters.UseWarpPolar && !string.IsNullOrWhiteSpace(fallbackReason))
                {
                    Logger.LogDebug("[PolarUnwrap] Fallback to Remap: {Reason}", fallbackReason);
                }
            }

            var output = CreateImageOutput(unwrapped!, new Dictionary<string, object>
            {
                { "Method", method },
                { "UseWarpPolar", settings.Parameters.UseWarpPolar }
            });
            unwrapped = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            unwrapped?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PolarUnwrapCore.ValidateParameters(@operator);

    private static bool TryUnwrapByExactWarpPolar(
        Mat src,
        PolarUnwrapRuntimeSettings settings,
        int alignedStartRow,
        out Mat? unwrapped,
        out string reason)
    {
        unwrapped = null;
        reason = string.Empty;

        var p = settings.Parameters;
        Mat? dst = null;
        try
        {
            using var polar = new Mat();
            Cv2.WarpPolar(
                src,
                polar,
                new Size(p.OuterRadius, p.ResolvedWidth),
                new Point2f((float)settings.Center.X, (float)settings.Center.Y),
                p.OuterRadius,
                InterpolationFlags.Linear | InterpolationFlags.WarpFillOutliers,
                WarpPolarMode.Linear);

            if (polar.Empty() || polar.Rows != p.ResolvedWidth || polar.Cols != p.OuterRadius)
            {
                reason = "WarpPolar returned empty or unexpected-dimension image.";
                return false;
            }

            dst = new Mat();
            if (alignedStartRow == 0)
            {
                using var radialSubMat = polar.ColRange(p.InnerRadius, p.OuterRadius);
                Cv2.Transpose(radialSubMat, dst);
            }
            else
            {
                using var tailPart = polar.SubMat(alignedStartRow, polar.Rows, p.InnerRadius, p.OuterRadius);
                using var headPart = polar.SubMat(0, alignedStartRow, p.InnerRadius, p.OuterRadius);
                using var wrappedAnnulus = new Mat();
                Cv2.VConcat([tailPart, headPart], wrappedAnnulus);
                Cv2.Transpose(wrappedAnnulus, dst);
            }

            if (dst.Empty() || dst.Width != p.ResolvedWidth || dst.Height != p.ResolvedHeight)
            {
                reason = "WarpPolar transpose result dimensions did not match target.";
                dst.Dispose();
                dst = null;
                return false;
            }

            unwrapped = dst;
            dst = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            dst?.Dispose();
            unwrapped?.Dispose();
            unwrapped = null;
            return false;
        }
    }

    private static Mat UnwrapByRemap(Mat src, PolarUnwrapRuntimeSettings settings, CancellationToken cancellationToken)
    {
        var p = settings.Parameters;
        PolarUnwrapCore.BuildRemapTables(settings, out var mapXData, out var mapYData, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        using var mapX = new Mat(p.ResolvedHeight, p.ResolvedWidth, MatType.CV_32FC1);
        using var mapY = new Mat(p.ResolvedHeight, p.ResolvedWidth, MatType.CV_32FC1);
        CopyFloatBufferToMat(mapXData, mapX, p.ResolvedWidth, p.ResolvedHeight);
        CopyFloatBufferToMat(mapYData, mapY, p.ResolvedWidth, p.ResolvedHeight);

        var unwrapped = new Mat();
        try
        {
            Cv2.Remap(
                src,
                unwrapped,
                mapX,
                mapY,
                InterpolationFlags.Linear,
                BorderTypes.Constant,
                Scalar.All(0));
            return unwrapped;
        }
        catch
        {
            unwrapped.Dispose();
            throw;
        }
    }

    private static void CopyFloatBufferToMat(float[] source, Mat destination, int width, int height)
    {
        if (destination.IsContinuous())
        {
            Marshal.Copy(source, 0, destination.Data, source.Length);
            return;
        }

        for (var row = 0; row < height; row++)
        {
            Marshal.Copy(source, row * width, destination.Ptr(row), width);
        }
    }
}
