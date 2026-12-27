// FrameAveragingOperator.cs
// 帧平均算子
// 对连续帧进行时域均值或时域中值融合降噪

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "帧平均",
    Description = "对多帧输入取平均以降低时域噪声。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "frame-average",
    Keywords = new[] { "frame", "averaging", "multi-frame", "denoise" },
    Version = "1.0.1"
)]
[OperatorParameterRule("FrameCount", ReasonCode = FrameAveragingCore.FrameCountRuleReasonCode)]
[OperatorParameterRule("Mode", ReasonCode = FrameAveragingCore.ModeRuleReasonCode)]
[OperatorOutputRule("Image", ReasonCode = FrameAveragingCore.OutputRuleReasonCode)]
[OperatorOutputRule("FrameCount", ReasonCode = FrameAveragingCore.OutputRuleReasonCode)]
[OperatorImageContractProvider(typeof(FrameAveragingImageContractProvider))]
[OperatorGenerationDependency(typeof(FrameAveragingCore))]
[OperatorGenerationDependency(typeof(FrameAveragingWindowStore))]
[OperatorGenerationDependency(typeof(FrameAveragingImageContractProvider))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs")]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "多帧滑动窗口时域均值与中值融合",
    CoreApi = "FrameAveragingCore / FrameAveragingWindowStore / ExecutionStateKey / Cv2.CheckRange",
    ImplementationStrategy = "前置严格解析 FrameCount（1~64）与 Mode（Mean/Median），规范化输入图像键并执行 28 变体精确图像契约校验与 CV_32F/CV_64F 非有限值门禁（异常帧在进入窗口锁前立即拒绝，绝不污染既有历史缓存帧）；随后按 ExecutionStateKey 维护带 30 分钟 TTL 清理的纯托管滑动窗口快照：Mean 模式对无符号整数采用 64 位精确整数求和四舍五入、对浮点采用二进制指数预缩放无漂移双精度均值；Median 模式采用三路划分快速选择，无符号整数保持离散上中位数，连续浮点在偶数帧下采用符号感知防溢出中点公式。",
    TimeComplexity = "O(W×H×C×N)，N 为当前滑动窗口缓存帧数（1~64）",
    TypicalLatency = "常规分辨率图像多帧窗口快照时域融合耗时通常在数毫秒级；大帧数下随缓存帧数 N 线性增长",
    SpaceComplexity = "O(N×W×H×C)",
    SuitableUseCases = new[] { "相机与被测工件静止状态下的弱光高感光度传感器热噪声无损抑制（信噪比约提升 √N 倍）", "固定机位连续采集中利用时域中值融合剔除飞虫、粉尘掠过或偶发频闪等瞬态异常干扰" },
    UnsuitableUseCases = new[] { "流水线高速运动目标在线检测（多帧时域叠加会产生严重运动拖影与轮廓重影）", "单次孤立拍照且无连续历史帧输入的静态单张离线图片处理（N=1 时退化为原图克隆）" },
    KnownLimitations = new[] { "合法输入图像分辨率、通道数或位深发生改变时会自动清空已有历史帧缓存重新累积；超过 30 分钟未访问的窗口状态会被定时回收", "仅准入 CV_8U、CV_16U、有限 CV_32F 和有限 CV_64F 的 1/3/4 通道图像（拒绝 2 通道图像、有符号整数位深及含 NaN/Infinity 的浮点帧）" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "按时间顺序送入滑动窗口的当前帧图像；要求连续帧尺寸与类型一致，变化时会自动重置窗口缓存。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "当前滑动窗口内已缓存帧经时域均值或时域中值融合后的降噪图像，保持与输入帧一致的通道数与位深。")]
[OutputPort("FrameCount", "Frame Count", PortDataType.Integer, Description = "本次融合计算实际使用的窗口缓存帧数（冷启动填充期间从 1 递增至配置的 FrameCount 上限）。")]
[OperatorParam("FrameCount", "Frame Count", "int", Description = "滑动时间窗口缓存的最大连续帧数（单位 帧，范围 1~64），帧数越多静态降噪越强但内存占用与状态滞后越大。", DefaultValue = 8, Min = 1, Max = 64)]
[OperatorParam("Mode", "Mode", "enum", Description = "多帧时域融合算法：Mean 用窗口快照无漂移累加求均值，Median 用逐像素快速选择求时域中值。", DefaultValue = "Mean", Options = new[] { "Mean|时域均值", "Median|时域中值" })]
public class FrameAveragingOperator : OperatorBase, IDisposable
{
    private readonly FrameAveragingWindowStore _windowStore = new();

    public override OperatorType OperatorType => OperatorType.FrameAveraging;

    public FrameAveragingOperator(ILogger<FrameAveragingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // ① 大小写无关输入键提取、小写 "image" 键原地规范化与权威图像契约前置校验（与 OperatorBase 标准键契约优先级一致）
        if (!FrameAveragingCore.TryGetInputEntryCaseInsensitive(
                inputs,
                "Image",
                out var matchedImageKey,
                out var hasImageValue,
                out var rawImagePayload,
                out var imageKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageKeyError));
        }

        if (hasImageValue && inputs != null && !inputs.ContainsKey("Image"))
        {
            inputs.Remove(matchedImageKey);
            inputs["Image"] = rawImagePayload!;
            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var contractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
            }
        }

        // ② 前置严格解析与边界校验（失败关闭，绝不触碰滑动窗口历史状态）
        if (!FrameAveragingCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!hasImageValue || inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        // ③ 位深/通道布局与浮点非有限值（NaN / ±Infinity）前置门禁（失败时不触碰既有滑窗历史帧）
        var depth = src.Depth();
        var channels = src.Channels();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        var isFloating = depth == MatType.CV_32F || depth == MatType.CV_64F;
        var hasNonFiniteInput = isFloating && !Cv2.CheckRange(src, quiet: true);
        if (!FrameAveragingCore.TryValidateImageLayout(
                depthName,
                channels,
                hasNonFiniteInput,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        var totalElements = (long)src.Rows * src.Cols * channels;
        if (totalElements <= 0 || totalElements > int.MaxValue)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image dimensions exceed supported buffer bounds."));
        }

        Mat? result = null;
        var previousToken = FrameAveragingCore.ActiveCancellationToken.Value;
        FrameAveragingCore.ActiveCancellationToken.Value = cancellationToken;
        try
        {
            var stateKey = ExecutionStateKey.ForOperator(@operator.Id);
            var nowUtc = DateTime.UtcNow;
            if (!TryFuseFrameWithWindow(
                    src,
                    depth,
                    channels,
                    stateKey,
                    parameters,
                    nowUtc,
                    out result,
                    out var bufferedFrameCount,
                    out var fusionError) ||
                result == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(fusionError));
            }

            // 后置有限值门禁：CV_32F / CV_64F 输出必须全部有限
            if (isFloating && !Cv2.CheckRange(result, quiet: true))
            {
                result.Dispose();
                result = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{FrameAveragingCore.FailureCodeNonFiniteOutput}: Temporal fusion {depthName} output contains NaN or Infinity values."));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = result;
            result = null;
            var output = new Dictionary<string, object>
            {
                { "FrameCount", bufferedFrameCount }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, output)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Frame averaging execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Frame averaging execution failed: {ex.Message}"));
        }
        finally
        {
            FrameAveragingCore.ActiveCancellationToken.Value = previousToken;
            result?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        FrameAveragingCore.ValidateParameters(@operator);

    public void Dispose()
    {
        _windowStore.Dispose();
    }

    private bool TryFuseFrameWithWindow(
        Mat src,
        MatType depth,
        int channels,
        ExecutionStateKey stateKey,
        FrameAveragingParameters parameters,
        DateTime nowUtc,
        out Mat? fusedMat,
        out int bufferedFrameCount,
        out string error)
    {
        fusedMat = null;
        bufferedFrameCount = 0;
        var width = src.Cols;
        var height = src.Rows;
        var matType = src.Type();

        if (depth == MatType.CV_8U)
        {
            var inputBuffer = ExtractManagedBuffer<byte>(src);
            if (!_windowStore.TryProcessFrameByte(
                    stateKey,
                    inputBuffer,
                    width,
                    height,
                    channels,
                    parameters,
                    nowUtc,
                    out var fusedBuffer,
                    out bufferedFrameCount,
                    out error))
            {
                return false;
            }

            fusedMat = CreateMatFromBuffer(fusedBuffer, height, width, matType);
            return true;
        }

        if (depth == MatType.CV_16U)
        {
            var inputBuffer = ExtractManagedBuffer<ushort>(src);
            if (!_windowStore.TryProcessFrameUInt16(
                    stateKey,
                    inputBuffer,
                    width,
                    height,
                    channels,
                    parameters,
                    nowUtc,
                    out var fusedBuffer,
                    out bufferedFrameCount,
                    out error))
            {
                return false;
            }

            fusedMat = CreateMatFromBuffer(fusedBuffer, height, width, matType);
            return true;
        }

        if (depth == MatType.CV_32F)
        {
            var inputBuffer = ExtractManagedBuffer<float>(src);
            if (!_windowStore.TryProcessFrameFloat32(
                    stateKey,
                    inputBuffer,
                    width,
                    height,
                    channels,
                    parameters,
                    nowUtc,
                    out var fusedBuffer,
                    out bufferedFrameCount,
                    out error))
            {
                return false;
            }

            fusedMat = CreateMatFromBuffer(fusedBuffer, height, width, matType);
            return true;
        }

        if (depth == MatType.CV_64F)
        {
            var inputBuffer = ExtractManagedBuffer<double>(src);
            if (!_windowStore.TryProcessFrameFloat64(
                    stateKey,
                    inputBuffer,
                    width,
                    height,
                    channels,
                    parameters,
                    nowUtc,
                    out var fusedBuffer,
                    out bufferedFrameCount,
                    out error))
            {
                return false;
            }

            fusedMat = CreateMatFromBuffer(fusedBuffer, height, width, matType);
            return true;
        }

        error = $"{FrameAveragingCore.FailureCodeDepthUnsupported}: Unsupported image depth '{depth}'.";
        return false;
    }

    private static unsafe T[] ExtractManagedBuffer<T>(Mat src)
        where T : unmanaged
    {
        var rows = src.Rows;
        var rowElements = checked(src.Cols * src.Channels());
        var totalElements = checked(rows * rowElements);
        var destination = new T[totalElements];
        var rowBytes = checked(rowElements * sizeof(T));
        var step = (long)src.Step();
        var basePtr = (byte*)src.DataPointer;

        fixed (T* dstBase = destination)
        {
            var dstBytes = (byte*)dstBase;
            if (src.IsContinuous() && step == rowBytes)
            {
                var totalBytes = (long)rows * rowBytes;
                Buffer.MemoryCopy(basePtr, dstBytes, totalBytes, totalBytes);
            }
            else
            {
                for (var r = 0; r < rows; r++)
                {
                    Buffer.MemoryCopy(
                        basePtr + (r * step),
                        dstBytes + ((long)r * rowBytes),
                        rowBytes,
                        rowBytes);
                }
            }
        }

        return destination;
    }

    private static unsafe Mat CreateMatFromBuffer<T>(T[] source, int rows, int cols, MatType matType)
        where T : unmanaged
    {
        var dst = new Mat(rows, cols, matType);
        try
        {
            var rowElements = checked(cols * dst.Channels());
            var rowBytes = checked(rowElements * sizeof(T));
            var step = (long)dst.Step();
            var dstBase = (byte*)dst.DataPointer;

            fixed (T* srcBase = source)
            {
                var srcBytes = (byte*)srcBase;
                if (dst.IsContinuous() && step == rowBytes)
                {
                    var totalBytes = (long)rows * rowBytes;
                    Buffer.MemoryCopy(srcBytes, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    for (var r = 0; r < rows; r++)
                    {
                        Buffer.MemoryCopy(
                            srcBytes + ((long)r * rowBytes),
                            dstBase + (r * step),
                            rowBytes,
                            rowBytes);
                    }
                }
            }

            return dst;
        }
        catch
        {
            dst.Dispose();
            throw;
        }
    }
}
