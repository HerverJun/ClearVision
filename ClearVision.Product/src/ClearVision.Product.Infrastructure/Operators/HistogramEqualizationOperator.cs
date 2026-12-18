using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "直方图均衡化",
    Description = "支持全局直方图均衡与 CLAHE，用于增强图像对比度。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "histogram",
    Keywords = new[] { "histogram", "equalization", "contrast", "clahe" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "全局直方图均衡化与自适应局部直方图均衡化",
    CoreApi = "HistogramEqualizationCore / Cv2.CreateCLAHE / CLAHE.Apply / Cv2.CvtColor",
    ImplementationStrategy = "按源图像原生位深精准路由：CV_8U 采用 256 级精确 CDF 或局部网格 CLAHE（多通道亮度模式 Global 走 YUV-Y、CLAHE 走 Lab-L）；CV_16U 全程保持 65536 级全量程 CDF 或 OpenCV 原生 16 位 CLAHE（多通道亮度模式走无损支持 16U 的 YCrCb-Y），彻底消除 8 位往返量化阶梯；CV_32F 前置拒绝非有限值并在保留源值域/常规浮点域下执行高分辨率连续插值 CDF 或双线性网格浮点 CLAHE（多通道亮度模式走双精度 BT.601 YCrCb-Y）；零动态范围平坦常值通道自动退化为恒等映射不坍缩为全黑 0；4 通道输入始终无损剥离并原样恢复原始位深 Alpha 通道。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素单通道或亮度通道均衡耗时约数毫秒；16U/32F 全程在原生位深直方图域直接完成无字节降级往返",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "整体偏暗、偏亮或动态范围狭窄图像的全局对比度拉伸（Global 模式，支持 8U/16U 65536 级/32F 高精度）", "光照梯度不均场景下兼顾亮部与暗部局部纹理细节增强（CLAHE 模式）" },
    UnsuitableUseCases = new[] { "需要严格保持原始色彩平衡却开启了 ApplyToEachChannel=true 的彩色检测场景（逐通道均衡会引起明显色相偏移）", "依赖像素绝对线性灰度比例的定量光度或密度测量任务" },
    KnownLimitations = new[] { "仅支持 CV_8U、CV_16U 与有限值 CV_32F 的 1/3/4 通道图像（有符号整型、CV_64F、2 通道及含 NaN/Infinity 浮点图严格失败关闭）", "CLAHE 模式下的网格固定为 TileGridSize×TileGridSize 正方形划分（如需非对称宽高网格可使用 CLAHE增强 算子）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(HistogramEqualizationImageContractProvider))]
[OperatorGenerationDependency(typeof(HistogramEqualizationCore))]
[OperatorGenerationDependency(typeof(HistogramEqualizationImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待增强对比度的源图像，原生支持 CV_8U、CV_16U（65536 级）与有限值 CV_32F 的单通道灰度或 3/4 通道彩色图像。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "直方图均衡化后的输出图像，原位保持输入图像的分辨率、通道数、位深与第 4 通道 Alpha（平坦常值图像保持原值不变）。")]
[OperatorParam("Method", "方法", "enum", Description = "直方图均衡化算法：Global 执行整图累积分布直方图均衡，CLAHE 执行限幅局部网格自适应直方图均衡。", DefaultValue = HistogramEqualizationCore.DefaultMethod, Options = new[] { "Global|全局均衡化", "CLAHE|CLAHE自适应" })]
[OperatorParam("ClipLimit", "裁剪限制", "double", Description = "仅 CLAHE 模式生效的局部直方图对比度裁剪上限（范围 0.0~100.0），用于抑制局部平坦背景的噪声放大。", DefaultValue = HistogramEqualizationCore.DefaultClipLimit, Min = HistogramEqualizationCore.MinClipLimit, Max = HistogramEqualizationCore.MaxClipLimit)]
[OperatorParam("TileGridSize", "网格大小", "int", Description = "仅 CLAHE 模式生效的正方形局部网格行列划分数量（范围 1~64，兼容旧流程 TileSize 参数）。", DefaultValue = HistogramEqualizationCore.DefaultTileGridSize, Min = HistogramEqualizationCore.MinTileGridSize, Max = HistogramEqualizationCore.MaxTileGridSize)]
[OperatorParam("ApplyToEachChannel", "逐通道处理", "bool", Description = "彩色图像处理策略：false 时仅增强亮度分量（8U Global 在 YUV-Y、8U CLAHE 在 Lab-L、16U/32F 在 YCrCb-Y）以保色，true 时对各色彩通道独立均衡（4 通道始终保留原 Alpha）。", DefaultValue = HistogramEqualizationCore.DefaultApplyToEachChannel)]
public class HistogramEqualizationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.HistogramEqualization;

    public HistogramEqualizationOperator(ILogger<HistogramEqualizationOperator> logger) : base(logger)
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
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));
        }

        if (!HistogramEqualizationCore.TryParseParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!HistogramEqualizationCore.TryBuildExecutionPlan(
                parameters,
                depthName,
                src.Channels(),
                out var plan,
                out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        Mat? dst = null;
        try
        {
            if (!TryExecutePlan(src, parameters, plan, out dst, out var executionError) || dst is null)
            {
                dst?.Dispose();
                return Task.FromResult(OperatorExecutionOutput.Failure(executionError));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var output = CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "Method", parameters.NormalizedMethod },
                { "ClipLimit", parameters.ClipLimit },
                { "TileGridSize", parameters.TileGridSize },
                { "ApplyToEachChannel", parameters.ApplyToEachChannel },
                { "Channels", dst.Channels() }
            });
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dst?.Dispose();
            return Task.FromResult(OperatorExecutionOutput.Failure($"Histogram equalization failed: {ex.Message}"));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        HistogramEqualizationCore.ValidateParameters(@operator);

    private static bool TryExecutePlan(
        Mat src,
        HistogramEqualizationParameters parameters,
        HistogramEqualizationExecutionPlan plan,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        if (plan.Depth == HistogramEqualizationCore.DepthCv32F)
        {
            return TryExecuteFloat32(src, parameters, plan, out dst, out error);
        }

        if (plan.Depth == HistogramEqualizationCore.DepthCv16U)
        {
            dst = ExecuteUInt16(src, parameters, plan);
            return true;
        }

        dst = ExecuteByte8U(src, parameters, plan);
        return true;
    }

    private static Mat ExecuteByte8U(
        Mat src,
        HistogramEqualizationParameters parameters,
        HistogramEqualizationExecutionPlan plan)
    {
        switch (plan.Route)
        {
            case HistogramEqualizationRoute.SingleChannel:
                return EqualizeSingleChannel8U(src, parameters);

            case HistogramEqualizationRoute.PerColorChannel:
                return ApplyPerColorChannels(src, plan.PreserveAlpha, ch => EqualizeSingleChannel8U(ch, parameters));

            case HistogramEqualizationRoute.ColorLuminanceLab8U:
                return ApplyColorLuminanceOpenCv(
                    src,
                    ColorConversionCodes.BGR2Lab,
                    ColorConversionCodes.Lab2BGR,
                    plan.PreserveAlpha,
                    ch => EqualizeSingleChannel8U(ch, parameters));

            case HistogramEqualizationRoute.ColorLuminanceYuv8U:
            default:
                return ApplyColorLuminanceOpenCv(
                    src,
                    ColorConversionCodes.BGR2YUV,
                    ColorConversionCodes.YUV2BGR,
                    plan.PreserveAlpha,
                    ch => EqualizeSingleChannel8U(ch, parameters));
        }
    }

    private static Mat ExecuteUInt16(
        Mat src,
        HistogramEqualizationParameters parameters,
        HistogramEqualizationExecutionPlan plan)
    {
        return plan.Route switch
        {
            HistogramEqualizationRoute.SingleChannel => EqualizeSingleChannel16U(src, parameters),
            HistogramEqualizationRoute.PerColorChannel => ApplyPerColorChannels(
                src,
                plan.PreserveAlpha,
                ch => EqualizeSingleChannel16U(ch, parameters)),
            HistogramEqualizationRoute.ColorLuminanceYCrCb16U => ApplyColorLuminanceOpenCv(
                src,
                ColorConversionCodes.BGR2YCrCb,
                ColorConversionCodes.YCrCb2BGR,
                plan.PreserveAlpha,
                ch => EqualizeSingleChannel16U(ch, parameters)),
            _ => throw new InvalidOperationException($"Unsupported 16U equalization route: {plan.Route}")
        };
    }

    private static bool TryExecuteFloat32(
        Mat src,
        HistogramEqualizationParameters parameters,
        HistogramEqualizationExecutionPlan plan,
        out Mat? dst,
        out string error)
    {
        dst = null;

        if (plan.Route == HistogramEqualizationRoute.SingleChannel)
        {
            var srcData = ReadSingleChannelFloat32(src);
            float[] dstData;
            var ok = parameters.Method == HistogramEqualizationMethod.Clahe
                ? HistogramEqualizationCore.TryEqualizeClahe32F(
                    srcData,
                    src.Cols,
                    src.Rows,
                    parameters.ClipLimit,
                    parameters.TileGridSize,
                    out dstData,
                    out error)
                : HistogramEqualizationCore.TryEqualizeGlobal32F(srcData, out dstData, out error);

            if (!ok)
            {
                return false;
            }

            dst = CreateSingleChannelFloat32Mat(dstData, src.Rows, src.Cols);
            return true;
        }

        Cv2.Split(src, out var channels);
        try
        {
            var bData = ReadSingleChannelFloat32(channels[0]);
            var gData = ReadSingleChannelFloat32(channels[1]);
            var rData = ReadSingleChannelFloat32(channels[2]);
            var aData = plan.PreserveAlpha && channels.Length == 4
                ? ReadSingleChannelFloat32(channels[3])
                : [];

            if (!HistogramEqualizationCore.TryEqualizeColor32F(
                    bData,
                    gData,
                    rData,
                    aData,
                    src.Cols,
                    src.Rows,
                    parameters,
                    out var outB,
                    out var outG,
                    out var outR,
                    out var outAlpha,
                    out error))
            {
                return false;
            }

            using var matB = CreateSingleChannelFloat32Mat(outB, src.Rows, src.Cols);
            using var matG = CreateSingleChannelFloat32Mat(outG, src.Rows, src.Cols);
            using var matR = CreateSingleChannelFloat32Mat(outR, src.Rows, src.Cols);

            if (outAlpha is not null)
            {
                using var matA = CreateSingleChannelFloat32Mat(outAlpha, src.Rows, src.Cols);
                dst = MergeChannels([matB, matG, matR, matA]);
            }
            else
            {
                dst = MergeChannels([matB, matG, matR]);
            }

            return true;
        }
        finally
        {
            DisposeAll(channels);
        }
    }

    private static Mat EqualizeSingleChannel8U(Mat singleChannel, HistogramEqualizationParameters parameters)
    {
        if (IsFlatSingleChannel(singleChannel))
        {
            return singleChannel.Clone();
        }

        if (parameters.Method == HistogramEqualizationMethod.Clahe)
        {
            using var clahe = CreateClaheForImage(singleChannel, parameters);
            var claheDst = new Mat();
            try
            {
                clahe.Apply(singleChannel, claheDst);
                return claheDst;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                claheDst.Dispose();
                throw;
            }
        }

        var srcBytes = ReadSingleChannelByte(singleChannel);
        var dstBytes = HistogramEqualizationCore.EqualizeGlobal8U(srcBytes);
        return CreateSingleChannelByteMat(dstBytes, singleChannel.Rows, singleChannel.Cols);
    }

    private static Mat EqualizeSingleChannel16U(Mat singleChannel, HistogramEqualizationParameters parameters)
    {
        if (IsFlatSingleChannel(singleChannel))
        {
            return singleChannel.Clone();
        }

        if (parameters.Method == HistogramEqualizationMethod.Clahe)
        {
            // OpenCV CLAHE 原生支持 CV_16UC1 全 65536 级局部直方图均衡，严禁降级至 8 位！
            using var clahe = CreateClaheForImage(singleChannel, parameters);
            var claheDst = new Mat();
            try
            {
                clahe.Apply(singleChannel, claheDst);
                return claheDst;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                claheDst.Dispose();
                throw;
            }
        }

        var srcWords = ReadSingleChannelUInt16(singleChannel);
        var dstWords = HistogramEqualizationCore.EqualizeGlobal16U(srcWords);
        return CreateSingleChannelUInt16Mat(dstWords, singleChannel.Rows, singleChannel.Cols);
    }

    private static Mat ApplyPerColorChannels(Mat src, bool preserveAlpha, Func<Mat, Mat> singleChannelProcessor)
    {
        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];

        try
        {
            var colorCount = preserveAlpha && channels.Length == 4 ? 3 : channels.Length;
            for (var i = 0; i < colorCount; i++)
            {
                processed[i] = singleChannelProcessor(channels[i]);
            }

            for (var i = colorCount; i < channels.Length; i++)
            {
                processed[i] = channels[i].Clone();
            }

            return MergeChannels(processed);
        }
        finally
        {
            DisposeAll(channels);
            DisposeAll(processed);
        }
    }

    private static Mat ApplyColorLuminanceOpenCv(
        Mat src,
        ColorConversionCodes toColorSpace,
        ColorConversionCodes fromColorSpace,
        bool preserveAlpha,
        Func<Mat, Mat> lumaProcessor)
    {
        if (preserveAlpha && src.Channels() == 4)
        {
            using var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
            using var alpha = new Mat();
            Cv2.ExtractChannel(src, alpha, 3);
            using var processedBgr = ApplyColorLuminanceOpenCv(bgr, toColorSpace, fromColorSpace, preserveAlpha: false, lumaProcessor);

            Cv2.Split(processedBgr, out var bgrChannels);
            try
            {
                return MergeChannels([bgrChannels[0], bgrChannels[1], bgrChannels[2], alpha]);
            }
            finally
            {
                DisposeAll(bgrChannels);
            }
        }

        if (src.Channels() != 3)
        {
            throw new InvalidOperationException($"Unsupported image channel count for luminance equalization: {src.Channels()}. Expected 3 or 4 channels.");
        }

        using var converted = new Mat();
        Cv2.CvtColor(src, converted, toColorSpace);
        Cv2.Split(converted, out var channels);

        try
        {
            // 平坦亮度通道恒等保护：直接原样克隆源 BGR 图像，避免平坦纯色图坍缩为 0 或引入色彩空间往返舍入漂移。
            if (IsFlatSingleChannel(channels[0]))
            {
                return src.Clone();
            }

            var enhancedLuma = lumaProcessor(channels[0]);
            channels[0].Dispose();
            channels[0] = enhancedLuma;

            using var merged = MergeChannels(channels);
            var result = new Mat();
            try
            {
                Cv2.CvtColor(merged, result, fromColorSpace);
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Dispose();
                throw;
            }
        }
        finally
        {
            DisposeAll(channels);
        }
    }

    private static CLAHE CreateClaheForImage(Mat singleChannel, HistogramEqualizationParameters parameters)
    {
        var gridX = Math.Clamp(parameters.TileGridSize, 1, Math.Max(1, singleChannel.Cols / 2));
        var gridY = Math.Clamp(parameters.TileGridSize, 1, Math.Max(1, singleChannel.Rows / 2));
        return Cv2.CreateCLAHE(parameters.ClipLimit, new Size(gridX, gridY));
    }

    private static bool IsFlatSingleChannel(Mat singleChannel)
    {
        Cv2.MinMaxLoc(singleChannel, out double minVal, out double maxVal);
        return maxVal <= minVal;
    }

    private static unsafe byte[] ReadSingleChannelByte(Mat mat)
    {
        var rows = mat.Rows;
        var cols = mat.Cols;
        var data = new byte[checked(rows * cols)];

        if (mat.IsContinuous() && mat.Step() == cols * sizeof(byte))
        {
            new ReadOnlySpan<byte>((void*)mat.Data, data.Length).CopyTo(data);
            return data;
        }

        for (var y = 0; y < rows; y++)
        {
            new ReadOnlySpan<byte>((void*)mat.Ptr(y), cols).CopyTo(data.AsSpan(y * cols, cols));
        }

        return data;
    }

    private static unsafe Mat CreateSingleChannelByteMat(byte[] data, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_8UC1);
        try
        {
            if (mat.IsContinuous() && mat.Step() == cols * sizeof(byte))
            {
                data.AsSpan().CopyTo(new Span<byte>((void*)mat.Data, data.Length));
            }
            else
            {
                for (var y = 0; y < rows; y++)
                {
                    data.AsSpan(y * cols, cols).CopyTo(new Span<byte>((void*)mat.Ptr(y), cols));
                }
            }

            return mat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            mat.Dispose();
            throw;
        }
    }

    private static unsafe ushort[] ReadSingleChannelUInt16(Mat mat)
    {
        var rows = mat.Rows;
        var cols = mat.Cols;
        var data = new ushort[checked(rows * cols)];

        if (mat.IsContinuous() && mat.Step() == (long)cols * sizeof(ushort))
        {
            new ReadOnlySpan<ushort>((void*)mat.Data, data.Length).CopyTo(data);
            return data;
        }

        for (var y = 0; y < rows; y++)
        {
            new ReadOnlySpan<ushort>((void*)mat.Ptr(y), cols).CopyTo(data.AsSpan(y * cols, cols));
        }

        return data;
    }

    private static unsafe Mat CreateSingleChannelUInt16Mat(ushort[] data, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_16UC1);
        try
        {
            if (mat.IsContinuous() && mat.Step() == (long)cols * sizeof(ushort))
            {
                data.AsSpan().CopyTo(new Span<ushort>((void*)mat.Data, data.Length));
            }
            else
            {
                for (var y = 0; y < rows; y++)
                {
                    data.AsSpan(y * cols, cols).CopyTo(new Span<ushort>((void*)mat.Ptr(y), cols));
                }
            }

            return mat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            mat.Dispose();
            throw;
        }
    }

    private static unsafe float[] ReadSingleChannelFloat32(Mat mat)
    {
        var rows = mat.Rows;
        var cols = mat.Cols;
        var data = new float[checked(rows * cols)];

        if (mat.IsContinuous() && mat.Step() == (long)cols * sizeof(float))
        {
            new ReadOnlySpan<float>((void*)mat.Data, data.Length).CopyTo(data);
            return data;
        }

        for (var y = 0; y < rows; y++)
        {
            new ReadOnlySpan<float>((void*)mat.Ptr(y), cols).CopyTo(data.AsSpan(y * cols, cols));
        }

        return data;
    }

    private static unsafe Mat CreateSingleChannelFloat32Mat(float[] data, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_32FC1);
        try
        {
            if (mat.IsContinuous() && mat.Step() == (long)cols * sizeof(float))
            {
                data.AsSpan().CopyTo(new Span<float>((void*)mat.Data, data.Length));
            }
            else
            {
                for (var y = 0; y < rows; y++)
                {
                    data.AsSpan(y * cols, cols).CopyTo(new Span<float>((void*)mat.Ptr(y), cols));
                }
            }

            return mat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            mat.Dispose();
            throw;
        }
    }

    private static Mat MergeChannels(IReadOnlyList<Mat> channels)
    {
        var merged = new Mat();
        try
        {
            Cv2.Merge(channels is Mat[] array ? array : channels.ToArray(), merged);
            return merged;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            merged.Dispose();
            throw;
        }
    }

    private static void DisposeAll(Mat?[] mats)
    {
        foreach (var mat in mats)
        {
            mat?.Dispose();
        }
    }
}
