using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

namespace ClearVision.Product.Infrastructure.AI.Runtime;

public enum OnnxExecutionProviderMode
{
    Cpu = 0,
    Auto = 1,
    CudaWithFallback = 2,
    ForceCuda = 3
}

public readonly record struct OnnxSessionCreationResult(
    InferenceSession Session,
    string EffectiveProvider,
    bool FellBackToCpu,
    string? FallbackReason);

/// <summary>
/// 统一管理 ONNX Runtime 会话的 CUDA/TensorRT 初始化与 CPU 平滑降级逻辑。
/// 仅当显式指定 <see cref="OnnxExecutionProviderMode.ForceCuda"/> 且 CUDA 不可用或初始化失败时抛异常；
/// 其余 GPU/Auto 模式在 CUDA 不可用或加载失败时记录告警并自动回退 CPU。
/// </summary>
public static class OnnxSessionProviderHelper
{
    public static OnnxExecutionProviderMode ParseMode(string? executionProvider, bool useGpu = true)
    {
        var normalized = executionProvider?.Trim().ToLowerInvariant() ?? "auto";
        return normalized switch
        {
            "cpu" => OnnxExecutionProviderMode.Cpu,
            "cuda" => OnnxExecutionProviderMode.CudaWithFallback,
            "forcecuda" or "force_cuda" => OnnxExecutionProviderMode.ForceCuda,
            "auto" => useGpu ? OnnxExecutionProviderMode.Auto : OnnxExecutionProviderMode.Cpu,
            _ => useGpu ? OnnxExecutionProviderMode.Auto : OnnxExecutionProviderMode.Cpu
        };
    }

    public static OnnxSessionCreationResult CreateSession(
        byte[] modelBytes,
        OnnxExecutionProviderMode mode,
        int gpuDeviceId = 0,
        ILogger? logger = null,
        Func<SessionOptions>? createBaseOptions = null,
        Func<byte[], SessionOptions, InferenceSession>? sessionFactory = null,
        Func<bool>? isCudaAvailable = null,
        Action<SessionOptions, int>? appendCuda = null,
        Func<SessionOptions, int, bool>? tryAppendTensorRt = null)
    {
        ArgumentNullException.ThrowIfNull(modelBytes);

        var optionsFactory = createBaseOptions ?? CreateDefaultSessionOptions;
        var createSession = sessionFactory ?? ((bytes, opts) => new InferenceSession(bytes, opts));
        var checkCuda = isCudaAvailable ?? (() => GpuAvailabilityChecker.IsCudaAvailable);
        var enableCuda = appendCuda ?? ((opts, id) => opts.AppendExecutionProvider_CUDA(id));

        if (mode == OnnxExecutionProviderMode.Cpu)
        {
            using var cpuOptions = optionsFactory();
            logger?.LogDebug("[OnnxSessionProvider] 使用 CPU 执行后端");
            return new OnnxSessionCreationResult(createSession(modelBytes, cpuOptions), "CPU", false, null);
        }

        if (mode == OnnxExecutionProviderMode.ForceCuda)
        {
            if (!checkCuda())
            {
                throw new InvalidOperationException(
                    "已显式指定 ForceCuda 执行后端，但当前运行环境未检测到可用的 CUDA 运行时。");
            }

            using var forcedOptions = optionsFactory();
            enableCuda(forcedOptions, gpuDeviceId);
            var forcedSession = createSession(modelBytes, forcedOptions);
            logger?.LogInformation("[OnnxSessionProvider] ForceCuda 已启用 CUDA 后端, DeviceId={DeviceId}", gpuDeviceId);
            return new OnnxSessionCreationResult(forcedSession, "CUDA", false, null);
        }

        // Auto / CudaWithFallback
        if (!checkCuda())
        {
            const string reason = "当前主机未检测到可用 CUDA 运行时";
            if (mode == OnnxExecutionProviderMode.CudaWithFallback)
            {
                logger?.LogWarning("[OnnxSessionProvider] {Reason}，已平滑降级为 CPU 执行", reason);
            }
            else
            {
                logger?.LogInformation("[OnnxSessionProvider] {Reason}，Auto 模式将使用 CPU 执行", reason);
            }

            using var fallbackOptions = optionsFactory();
            return new OnnxSessionCreationResult(
                createSession(modelBytes, fallbackOptions),
                "CPU",
                FellBackToCpu: mode == OnnxExecutionProviderMode.CudaWithFallback,
                FallbackReason: reason);
        }

        try
        {
            using var gpuOptions = optionsFactory();
            var activeProvider = "CUDA";
            if (tryAppendTensorRt is not null && tryAppendTensorRt(gpuOptions, gpuDeviceId))
            {
                activeProvider = "TensorRT";
                logger?.LogInformation("[OnnxSessionProvider] TensorRT 执行后端已启用, DeviceId={DeviceId}", gpuDeviceId);
            }
            else
            {
                enableCuda(gpuOptions, gpuDeviceId);
                logger?.LogInformation("[OnnxSessionProvider] CUDA 执行后端已启用, DeviceId={DeviceId}", gpuDeviceId);
            }

            var gpuSession = createSession(modelBytes, gpuOptions);
            return new OnnxSessionCreationResult(gpuSession, activeProvider, false, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(
                ex,
                "[OnnxSessionProvider] GPU/CUDA 执行后端初始化失败（DeviceId={DeviceId}），正在平滑降级为 CPU 执行",
                gpuDeviceId);

            using var cpuFallbackOptions = optionsFactory();
            var cpuSession = createSession(modelBytes, cpuFallbackOptions);
            return new OnnxSessionCreationResult(cpuSession, "CPU", true, ex.Message);
        }
    }

    private static SessionOptions CreateDefaultSessionOptions() => new()
    {
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
    };
}
