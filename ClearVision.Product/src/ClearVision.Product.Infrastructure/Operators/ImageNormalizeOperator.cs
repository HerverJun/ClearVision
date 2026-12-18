// ImageNormalizeOperator.cs
// 图像归一化算子
// 对图像像素进行范围或分布归一化处理
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像归一化",
    Description = "MinMax 映射像素范围；ZScore 返回均值约 0、总体标准差约 1 的浮点标准分。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "normalize",
    Keywords = new[] { "normalize", "minmax", "zscore", "standard score", "equalize" },
    Version = "1.0.3"
)]
[OperatorImageContractProvider(typeof(ImageNormalizeImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageNormalizeCore))]
[OperatorGenerationDependency(typeof(ImageNormalizeImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule("Method", ReasonCode = "IMAGE_NORMALIZE_METHOD")]
[OperatorParameterRule("Alpha", DisabledWhenAll = new[] { "Method!=MinMax" }, HiddenWhenAll = new[] { "Method!=MinMax" }, IgnoredWhenAll = new[] { "Method!=MinMax" }, ReasonCode = "IMAGE_NORMALIZE_RANGE_ONLY_FOR_MINMAX")]
[OperatorParameterRule("Beta", DisabledWhenAll = new[] { "Method!=MinMax" }, HiddenWhenAll = new[] { "Method!=MinMax" }, IgnoredWhenAll = new[] { "Method!=MinMax" }, ReasonCode = "IMAGE_NORMALIZE_RANGE_ONLY_FOR_MINMAX")]
[OperatorParameterRule("ColorMode", ReasonCode = "IMAGE_NORMALIZE_COLOR_MODE")]
[OperatorOutputRule("Image", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("Method", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("ColorMode", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("Channels", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("OutputMatType", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[OperatorOutputRule("SigmaDegenerate", ReasonCode = "IMAGE_NORMALIZE_OUTPUT")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行范围或统计分布归一化的输入图像，支持 1 通道灰度图或 3/4 通道彩色图（浮点输入要求所有像素值有限）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "归一化结果图像：MinMax 保留输入位深与通道数，ZScore 输出单精度浮点，Histogram 输出 8 位无符号图像。")]
[OutputPort("Method", "实际归一化方法", PortDataType.String, Description = "本次执行实际采用的归一化算法名称（MinMax、ZScore 或 Histogram）。")]
[OutputPort("ColorMode", "实际颜色模式", PortDataType.String, Description = "实际生效的通道归一化模式：单通道输入固定返回 Gray，多通道彩色输入返回 LumaOnly 或 PerChannel。")]
[OutputPort("Channels", "输出通道数", PortDataType.Integer, Description = "归一化输出图像的通道数量（1、3 或 4）。")]
[OutputPort("OutputMatType", "输出 Mat 类型", PortDataType.String, Description = "输出图像的 OpenCV MatType 类型标识（如 CV_8UC1、CV_8UC4、CV_16UC3、CV_32FC1、CV_32FC3 等）。")]
[OutputPort("SigmaDegenerate", "标准差退化", PortDataType.Boolean, Description = "ZScore 模式下的标准差退化标记：任一处理通道标准差小于等于 1e-6 时输出全零浮点图并标记为 true。")]
[OperatorParam("Method", "Method", "enum", Description = "MinMax 按目标范围映射；ZScore 返回浮点标准分；Histogram 执行 8 位直方图均衡。", DefaultValue = "MinMax", Options = new[] { "MinMax|极值范围映射", "ZScore|标准分归一化", "Histogram|直方图均衡" })]
[OperatorParam("Alpha", "Alpha", "double", Description = "仅用于 MinMax 的目标下界。", DefaultValue = 0.0, Min = -10000.0, Max = 10000.0)]
[OperatorParam("Beta", "Beta", "double", Description = "仅用于 MinMax 的目标上界。", DefaultValue = 255.0, Min = -10000.0, Max = 10000.0)]
[OperatorParam("ColorMode", "Color Mode", "enum", Description = "PerChannel 独立处理各通道；彩色 ZScore 不支持 LumaOnly，需显式选择 PerChannel。", DefaultValue = "LumaOnly", Options = new[] { "LumaOnly|仅亮度通道", "PerChannel|逐通道独立处理" })]
[AlgorithmInfo(
    Name = "极值范围归一化、浮点标准分（Z-Score）与直方图归一化",
    CoreApi = "ImageNormalizeCore / Cv2.CvtColor / Cv2.Split / Cv2.Merge",
    ImplementationStrategy = "全浮点路径前置拦截 NaN/±Infinity（及 ZScore 下超出 CV_32F 表示范围的 CV_64F 输入）；MinMax 按目标区间线性映射（默认 0~255 参数下 16U 自动映射 0~65535、浮点自动映射 0~1，平坦常值图安全落于目标下界不产生除零）；ZScore 在双精度补偿累加域计算均值与总体标准差并输出 CV_32F（sigma<=1e-6 时输出全零并标记 SigmaDegenerate）；Histogram 在 8 位域执行 256 桶累积分布均衡（平坦常值图保持恒等灰度）；4 通道输入在 LumaOnly 下无损剥离并恢复第 4 通道 Alpha。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素图像单通道或多通道归一化耗时通常在 1~5 毫秒以内",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "将不同曝光、位深或动态范围的图像经 MinMax 映射至统一显示区间或下游固定阈值契约范围", "深度学习推理、相关性度量或浮点特征提取前使用 ZScore 消除全局均值偏移与对比度尺度差异" },
    UnsuitableUseCases = new[] { "画面中存在孤立极亮反光噪点或坏点时的全局 MinMax 归一化（单个异常极值会严重压缩正常灰度区间）", "双通道复数图像输入（当前仅支持 1/3/4 通道图像）" },
    KnownLimitations = new[] { "Histogram 模式会将非 CV_8U 输入量化转换至 8 位无符号域执行直方图均衡，输出降为 8 位深度", "多通道彩色图像在 ZScore 模式下不支持 ColorMode=LumaOnly（因亮度转 CV_32F 后与原 U/V 通道位深不一致），彩色 ZScore 需选择 PerChannel" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class ImageNormalizeOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageNormalize;

    public ImageNormalizeOperator(ILogger<ImageNormalizeOperator> logger) : base(logger)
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

        if (!ImageNormalizeCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!ImageNormalizeCore.TryBuildExecutionPlan(
                parameters,
                depthName,
                src.Channels(),
                out var plan,
                out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        Mat? result = null;
        try
        {
            if (plan.RequiresFiniteCheck && !TryValidateMatFloatingValues(src, plan, out var nonFiniteError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(nonFiniteError));
            }

            bool sigmaDegenerate;
            string executionError;
            bool ok;

            if (plan.InputChannels == 1)
            {
                ok = TryNormalizeSingleChannel(src, parameters, plan, out result, out sigmaDegenerate, out executionError);
            }
            else if (plan.ColorMode == ImageNormalizeColorMode.PerChannel)
            {
                ok = TryExecutePerChannel(src, parameters, plan, out result, out sigmaDegenerate, out executionError);
            }
            else
            {
                ok = TryExecuteLumaOnly(src, parameters, plan, out result, out sigmaDegenerate, out executionError);
            }

            if (!ok || result is null)
            {
                result?.Dispose();
                result = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(executionError));
            }

            if ((result.Depth() == MatType.CV_32F || result.Depth() == MatType.CV_64F) &&
                !Cv2.CheckRange(result, quiet: true))
            {
                var nonFiniteOutputType = result.Type().ToString();
                result.Dispose();
                result = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    ImageNormalizeCore.FormatNonFiniteOutputError(plan.ContractMode, nonFiniteOutputType)));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var output = CreateImageOutput(result, new Dictionary<string, object>
            {
                { "Method", plan.NormalizedMethod },
                { "ColorMode", plan.EffectiveColorMode },
                { "Channels", result.Channels() },
                { "OutputMatType", result.Type().ToString() },
                { "SigmaDegenerate", sigmaDegenerate }
            });
            result = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result?.Dispose();
            result = null;
            return Task.FromResult(OperatorExecutionOutput.Failure($"Image normalization failed: {ex.Message}"));
        }
        finally
        {
            result?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageNormalizeCore.ValidateParameters(@operator);

    private static bool TryValidateMatFloatingValues(
        Mat src,
        ImageNormalizeExecutionPlan plan,
        out string error)
    {
        var matTypeName = src.Type().ToString();

        if (src.Channels() == 1)
        {
            if (src.Depth() == MatType.CV_32F)
            {
                var samples = ReadSingleChannel<float>(src);
                return ImageNormalizeCore.TryValidateFloatingValues32F(samples, plan.ContractMode, out error, matTypeName);
            }

            if (src.Depth() == MatType.CV_64F)
            {
                var samples = ReadSingleChannel<double>(src);
                return ImageNormalizeCore.TryValidateFloatingValues64F(
                    samples,
                    plan.RequiresFloat32RepresentableCheck,
                    plan.ContractMode,
                    out error,
                    matTypeName);
            }

            error = string.Empty;
            return true;
        }

        Cv2.Split(src, out var channels);
        try
        {
            if (src.Depth() == MatType.CV_32F)
            {
                foreach (var channel in channels)
                {
                    var samples = ReadSingleChannel<float>(channel);
                    if (!ImageNormalizeCore.TryValidateFloatingValues32F(samples, plan.ContractMode, out error, matTypeName))
                    {
                        return false;
                    }
                }

                error = string.Empty;
                return true;
            }

            if (src.Depth() == MatType.CV_64F)
            {
                var channelBuffers = new double[channels.Length][];
                for (var i = 0; i < channels.Length; i++)
                {
                    channelBuffers[i] = ReadSingleChannel<double>(channels[i]);
                    if (!ImageNormalizeCore.TryValidateFloatingValues64F(
                            channelBuffers[i],
                            requireFloat32Representable: false,
                            plan.ContractMode,
                            out error,
                            matTypeName))
                    {
                        return false;
                    }
                }

                if (plan.RequiresFloat32RepresentableCheck)
                {
                    for (var i = 0; i < channelBuffers.Length; i++)
                    {
                        if (!ImageNormalizeCore.TryValidateFloatingValues64F(
                                channelBuffers[i],
                                requireFloat32Representable: true,
                                plan.ContractMode,
                                out error,
                                matTypeName))
                        {
                            return false;
                        }
                    }
                }
            }

            error = string.Empty;
            return true;
        }
        finally
        {
            DisposeMats(channels);
        }
    }

    private static bool TryNormalizeSingleChannel(
        Mat src,
        ImageNormalizeParameters parameters,
        ImageNormalizeExecutionPlan plan,
        out Mat? dst,
        out bool sigmaDegenerate,
        out string error)
    {
        dst = null;
        sigmaDegenerate = false;
        error = string.Empty;

        var rows = src.Rows;
        var cols = src.Cols;
        var matTypeName = src.Type().ToString();

        switch (parameters.Method)
        {
            case ImageNormalizeMethod.MinMax:
                return TryNormalizeSingleChannelMinMax(src, rows, cols, parameters, plan, matTypeName, out dst, out error);

            case ImageNormalizeMethod.ZScore:
                return TryNormalizeSingleChannelZScore(src, rows, cols, plan, matTypeName, out dst, out sigmaDegenerate, out error);

            case ImageNormalizeMethod.Histogram:
                return TryNormalizeSingleChannelHistogram(src, rows, cols, plan, matTypeName, out dst, out error);

            default:
                error = "Unsupported normalize method.";
                return false;
        }
    }

    private static bool TryNormalizeSingleChannelMinMax(
        Mat src,
        int rows,
        int cols,
        ImageNormalizeParameters parameters,
        ImageNormalizeExecutionPlan plan,
        string matTypeName,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        var depth = src.Depth();
        if (depth == MatType.CV_8U)
        {
            var src8 = ReadSingleChannel<byte>(src);
            var out8 = ImageNormalizeCore.NormalizeMinMax8U(src8, parameters.Alpha, parameters.Beta);
            dst = CreateSingleChannelMat(out8, rows, cols, MatType.CV_8UC1);
            return true;
        }

        if (depth == MatType.CV_16U)
        {
            var src16 = ReadSingleChannel<ushort>(src);
            var out16 = ImageNormalizeCore.NormalizeMinMax16U(src16, parameters.Alpha, parameters.Beta);
            dst = CreateSingleChannelMat(out16, rows, cols, MatType.CV_16UC1);
            return true;
        }

        if (depth == MatType.CV_32F)
        {
            var src32 = ReadSingleChannel<float>(src);
            if (!ImageNormalizeCore.TryNormalizeMinMax32F(
                    src32,
                    parameters.Alpha,
                    parameters.Beta,
                    plan.ContractMode,
                    out var out32,
                    out error,
                    matTypeName))
            {
                return false;
            }

            dst = CreateSingleChannelMat(out32, rows, cols, MatType.CV_32FC1);
            return true;
        }

        if (depth == MatType.CV_64F)
        {
            var src64 = ReadSingleChannel<double>(src);
            if (!ImageNormalizeCore.TryNormalizeMinMax64F(
                    src64,
                    parameters.Alpha,
                    parameters.Beta,
                    plan.ContractMode,
                    out var out64,
                    out error,
                    matTypeName))
            {
                return false;
            }

            dst = CreateSingleChannelMat(out64, rows, cols, MatType.CV_64FC1);
            return true;
        }

        error = $"{ImageNormalizeCore.DepthUnsupportedFailureCode}: Unsupported single-channel depth '{depth}'.";
        return false;
    }

    private static bool TryNormalizeSingleChannelZScore(
        Mat src,
        int rows,
        int cols,
        ImageNormalizeExecutionPlan plan,
        string matTypeName,
        out Mat? dst,
        out bool sigmaDegenerate,
        out string error)
    {
        dst = null;
        sigmaDegenerate = false;
        error = string.Empty;

        var depth = src.Depth();
        ImageNormalizeZScoreResult zResult;

        if (depth == MatType.CV_8U)
        {
            zResult = ImageNormalizeCore.NormalizeZScore8U(ReadSingleChannel<byte>(src));
        }
        else if (depth == MatType.CV_16U)
        {
            zResult = ImageNormalizeCore.NormalizeZScore16U(ReadSingleChannel<ushort>(src));
        }
        else if (depth == MatType.CV_32F)
        {
            if (!ImageNormalizeCore.TryNormalizeZScore32F(
                    ReadSingleChannel<float>(src),
                    plan.ContractMode,
                    out zResult,
                    out error,
                    matTypeName))
            {
                return false;
            }
        }
        else if (depth == MatType.CV_64F)
        {
            if (!ImageNormalizeCore.TryNormalizeZScore64F(
                    ReadSingleChannel<double>(src),
                    plan.ContractMode,
                    out zResult,
                    out error,
                    matTypeName))
            {
                return false;
            }
        }
        else
        {
            error = $"{ImageNormalizeCore.DepthUnsupportedFailureCode}: Unsupported single-channel depth '{depth}'.";
            return false;
        }

        sigmaDegenerate = zResult.SigmaDegenerate;
        dst = CreateSingleChannelMat(zResult.Data, rows, cols, MatType.CV_32FC1);
        return true;
    }

    private static bool TryNormalizeSingleChannelHistogram(
        Mat src,
        int rows,
        int cols,
        ImageNormalizeExecutionPlan plan,
        string matTypeName,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        var depth = src.Depth();
        byte[] equalized;

        if (depth == MatType.CV_8U)
        {
            equalized = ImageNormalizeCore.EqualizeHistogram8U(ReadSingleChannel<byte>(src));
        }
        else if (depth == MatType.CV_16U)
        {
            equalized = ImageNormalizeCore.EqualizeHistogram16UTo8U(ReadSingleChannel<ushort>(src));
        }
        else if (depth == MatType.CV_32F)
        {
            if (!ImageNormalizeCore.TryEqualizeHistogram32FTo8U(
                    ReadSingleChannel<float>(src),
                    plan.ContractMode,
                    out equalized,
                    out error,
                    matTypeName))
            {
                return false;
            }
        }
        else if (depth == MatType.CV_64F)
        {
            if (!ImageNormalizeCore.TryEqualizeHistogram64FTo8U(
                    ReadSingleChannel<double>(src),
                    plan.ContractMode,
                    out equalized,
                    out error,
                    matTypeName))
            {
                return false;
            }
        }
        else
        {
            error = $"{ImageNormalizeCore.DepthUnsupportedFailureCode}: Unsupported single-channel depth '{depth}'.";
            return false;
        }

        dst = CreateSingleChannelMat(equalized, rows, cols, MatType.CV_8UC1);
        return true;
    }

    private static bool TryExecutePerChannel(
        Mat src,
        ImageNormalizeParameters parameters,
        ImageNormalizeExecutionPlan plan,
        out Mat? dst,
        out bool sigmaDegenerate,
        out string error)
    {
        dst = null;
        sigmaDegenerate = false;
        error = string.Empty;

        Cv2.Split(src, out var channels);
        var processed = new Mat[channels.Length];

        try
        {
            for (var i = 0; i < channels.Length; i++)
            {
                if (!TryNormalizeSingleChannel(
                        channels[i],
                        parameters,
                        plan,
                        out var channelDst,
                        out var channelDegenerate,
                        out error) ||
                    channelDst is null)
                {
                    channelDst?.Dispose();
                    return false;
                }

                processed[i] = channelDst;
                sigmaDegenerate |= channelDegenerate;
            }

            var merged = new Mat();
            try
            {
                Cv2.Merge(processed, merged);
                dst = merged;
                return true;
            }
            catch
            {
                merged.Dispose();
                throw;
            }
        }
        finally
        {
            DisposeMats(channels);
            DisposeMats(processed);
        }
    }

    private static bool TryExecuteLumaOnly(
        Mat src,
        ImageNormalizeParameters parameters,
        ImageNormalizeExecutionPlan plan,
        out Mat? dst,
        out bool sigmaDegenerate,
        out string error)
    {
        sigmaDegenerate = false;

        if (plan.Method == ImageNormalizeMethod.Histogram)
        {
            return TryExecuteHistogramLumaOnly(src, plan, out dst, out error);
        }

        return TryExecuteMinMaxLumaOnly(src, parameters, plan, out dst, out error);
    }

    private static bool TryExecuteMinMaxLumaOnly(
        Mat src,
        ImageNormalizeParameters parameters,
        ImageNormalizeExecutionPlan plan,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        Mat? extractedBgr = null;
        Mat? extractedAlpha = null;

        try
        {
            Mat bgrView;
            if (src.Channels() == 4)
            {
                extractedBgr = new Mat();
                Cv2.CvtColor(src, extractedBgr, ColorConversionCodes.BGRA2BGR);
                extractedAlpha = new Mat();
                Cv2.ExtractChannel(src, extractedAlpha, 3);
                bgrView = extractedBgr;
            }
            else
            {
                bgrView = src;
            }

            using var yuv = new Mat();
            Cv2.CvtColor(bgrView, yuv, ColorConversionCodes.BGR2YUV);
            Cv2.Split(yuv, out var yuvChannels);

            try
            {
                if (!TryNormalizeSingleChannelMinMax(
                        yuvChannels[0],
                        yuv.Rows,
                        yuv.Cols,
                        parameters,
                        plan,
                        src.Type().ToString(),
                        out var normalizedY,
                        out error) ||
                    normalizedY is null)
                {
                    normalizedY?.Dispose();
                    return false;
                }

                yuvChannels[0].Dispose();
                yuvChannels[0] = normalizedY;

                using var mergedYuv = new Mat();
                Cv2.Merge(yuvChannels, mergedYuv);

                var normalizedBgr = new Mat();
                try
                {
                    Cv2.CvtColor(mergedYuv, normalizedBgr, ColorConversionCodes.YUV2BGR);
                }
                catch
                {
                    normalizedBgr.Dispose();
                    throw;
                }

                if (extractedAlpha is null)
                {
                    dst = normalizedBgr;
                    return true;
                }

                using (normalizedBgr)
                {
                    dst = MergeBgrWithAlpha(normalizedBgr, extractedAlpha);
                    return true;
                }
            }
            finally
            {
                DisposeMats(yuvChannels);
            }
        }
        finally
        {
            extractedBgr?.Dispose();
            extractedAlpha?.Dispose();
        }
    }

    private static bool TryExecuteHistogramLumaOnly(
        Mat src,
        ImageNormalizeExecutionPlan plan,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        Mat? byteBgr = null;
        Mat? byteAlpha = null;

        try
        {
            if (!TryPrepareByteBgrAndAlpha(src, plan, out byteBgr, out byteAlpha, out error) || byteBgr is null)
            {
                return false;
            }

            using var yuv = new Mat();
            Cv2.CvtColor(byteBgr, yuv, ColorConversionCodes.BGR2YUV);
            Cv2.Split(yuv, out var yuvChannels);

            try
            {
                var equalizedYBytes = ImageNormalizeCore.EqualizeHistogram8U(ReadSingleChannel<byte>(yuvChannels[0]));
                var equalizedYMat = CreateSingleChannelMat(equalizedYBytes, yuv.Rows, yuv.Cols, MatType.CV_8UC1);
                yuvChannels[0].Dispose();
                yuvChannels[0] = equalizedYMat;

                using var mergedYuv = new Mat();
                Cv2.Merge(yuvChannels, mergedYuv);

                var equalizedBgr = new Mat();
                try
                {
                    Cv2.CvtColor(mergedYuv, equalizedBgr, ColorConversionCodes.YUV2BGR);
                }
                catch
                {
                    equalizedBgr.Dispose();
                    throw;
                }

                if (byteAlpha is null)
                {
                    dst = equalizedBgr;
                    return true;
                }

                using (equalizedBgr)
                {
                    dst = MergeBgrWithAlpha(equalizedBgr, byteAlpha);
                    return true;
                }
            }
            finally
            {
                DisposeMats(yuvChannels);
            }
        }
        finally
        {
            byteBgr?.Dispose();
            byteAlpha?.Dispose();
        }
    }

    private static bool TryPrepareByteBgrAndAlpha(
        Mat src,
        ImageNormalizeExecutionPlan plan,
        out Mat? byteBgr,
        out Mat? byteAlpha,
        out string error)
    {
        byteBgr = null;
        byteAlpha = null;
        error = string.Empty;

        var rows = src.Rows;
        var cols = src.Cols;
        var depth = src.Depth();

        if (depth == MatType.CV_8U)
        {
            if (src.Channels() == 4)
            {
                byteBgr = new Mat();
                Cv2.CvtColor(src, byteBgr, ColorConversionCodes.BGRA2BGR);
                byteAlpha = new Mat();
                Cv2.ExtractChannel(src, byteAlpha, 3);
            }
            else
            {
                byteBgr = src.Clone();
            }

            return true;
        }

        Cv2.Split(src, out var channels);
        try
        {
            if (depth == MatType.CV_16U)
            {
                var b16 = ReadSingleChannel<ushort>(channels[0]);
                var g16 = ReadSingleChannel<ushort>(channels[1]);
                var r16 = ReadSingleChannel<ushort>(channels[2]);
                ImageNormalizeCore.QuantizeColorChannels16UTo8U(b16, g16, r16, out var b8, out var g8, out var r8);

                byteBgr = CreateMergedThreeChannelByteMat(b8, g8, r8, rows, cols);
                if (channels.Length == 4)
                {
                    var a16 = ReadSingleChannel<ushort>(channels[3]);
                    var a8 = ImageNormalizeCore.QuantizeAlpha16UTo8U(a16);
                    byteAlpha = CreateSingleChannelMat(a8, rows, cols, MatType.CV_8UC1);
                }

                return true;
            }

            if (depth == MatType.CV_32F)
            {
                var matTypeName = src.Type().ToString();
                var b32 = ReadSingleChannel<float>(channels[0]);
                var g32 = ReadSingleChannel<float>(channels[1]);
                var r32 = ReadSingleChannel<float>(channels[2]);
                if (!ImageNormalizeCore.TryQuantizeColorChannels32FTo8U(
                        b32,
                        g32,
                        r32,
                        plan.ContractMode,
                        out var b8,
                        out var g8,
                        out var r8,
                        out error,
                        matTypeName))
                {
                    return false;
                }

                if (channels.Length == 4)
                {
                    var a32 = ReadSingleChannel<float>(channels[3]);
                    if (!ImageNormalizeCore.TryQuantizeAlpha32FTo8U(
                            a32,
                            plan.ContractMode,
                            out var a8,
                            out error,
                            matTypeName))
                    {
                        return false;
                    }

                    byteAlpha = CreateSingleChannelMat(a8, rows, cols, MatType.CV_8UC1);
                }

                byteBgr = CreateMergedThreeChannelByteMat(b8, g8, r8, rows, cols);
                return true;
            }

            error = $"{ImageNormalizeCore.DepthUnsupportedFailureCode}: Unsupported depth '{depth}' for LumaOnly histogram normalization.";
            return false;
        }
        finally
        {
            DisposeMats(channels);
        }
    }

    private static Mat CreateMergedThreeChannelByteMat(byte[] b8, byte[] g8, byte[] r8, int rows, int cols)
    {
        using var bMat = CreateSingleChannelMat(b8, rows, cols, MatType.CV_8UC1);
        using var gMat = CreateSingleChannelMat(g8, rows, cols, MatType.CV_8UC1);
        using var rMat = CreateSingleChannelMat(r8, rows, cols, MatType.CV_8UC1);
        var merged = new Mat();
        try
        {
            Cv2.Merge([bMat, gMat, rMat], merged);
            return merged;
        }
        catch
        {
            merged.Dispose();
            throw;
        }
    }

    private static Mat MergeBgrWithAlpha(Mat bgr, Mat alpha)
    {
        Cv2.Split(bgr, out var bgrChannels);
        try
        {
            var bgra = new Mat();
            try
            {
                Cv2.Merge([bgrChannels[0], bgrChannels[1], bgrChannels[2], alpha], bgra);
                return bgra;
            }
            catch
            {
                bgra.Dispose();
                throw;
            }
        }
        finally
        {
            DisposeMats(bgrChannels);
        }
    }

    private static void DisposeMats(Mat?[] mats)
    {
        foreach (var mat in mats)
        {
            mat?.Dispose();
        }
    }

    private static unsafe T[] ReadSingleChannel<T>(Mat channel) where T : unmanaged
    {
        var rows = channel.Rows;
        var cols = channel.Cols;
        var total = checked(rows * cols);
        var buffer = new T[total];
        if (total == 0)
        {
            return buffer;
        }

        var rowBytes = (long)cols * sizeof(T);
        var step = (long)channel.Step();
        var basePtr = (byte*)channel.DataPointer;

        fixed (T* dstBase = buffer)
        {
            if (channel.IsContinuous() && step == rowBytes)
            {
                var totalBytes = (long)total * sizeof(T);
                Buffer.MemoryCopy(basePtr, dstBase, totalBytes, totalBytes);
            }
            else
            {
                var dstBytes = (byte*)dstBase;
                for (var y = 0; y < rows; y++)
                {
                    Buffer.MemoryCopy(basePtr + (y * step), dstBytes + (y * rowBytes), rowBytes, rowBytes);
                }
            }
        }

        return buffer;
    }

    private static unsafe Mat CreateSingleChannelMat<T>(T[] data, int rows, int cols, MatType matType) where T : unmanaged
    {
        var mat = new Mat(rows, cols, matType);
        var total = checked(rows * cols);
        if (total == 0)
        {
            return mat;
        }

        var rowBytes = (long)cols * sizeof(T);
        var step = (long)mat.Step();
        var dstBase = (byte*)mat.DataPointer;

        fixed (T* srcBase = data)
        {
            if (mat.IsContinuous() && step == rowBytes)
            {
                var totalBytes = (long)total * sizeof(T);
                Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
            }
            else
            {
                var srcBytes = (byte*)srcBase;
                for (var y = 0; y < rows; y++)
                {
                    Buffer.MemoryCopy(srcBytes + (y * rowBytes), dstBase + (y * step), rowBytes, rowBytes);
                }
            }
        }

        return mat;
    }
}
