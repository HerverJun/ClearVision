using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// ForEach 算子纯托管核心（零 OpenCvSharp 依赖）。
/// 统一输入端口原位归一化与严格参数解析校验，供 ExecuteCoreAsync 与 ValidateParameters 共享。
/// </summary>
public static class ForEachCore
{
    public const string ItemsPortName = "Items";
    public const string IoModeParamName = "IoMode";
    public const string MaxParallelismParamName = "MaxParallelism";
    public const string TimeoutParamName = "Timeout";
    public const string TimeoutMsParamName = "TimeoutMs";
    public const string FailFastParamName = "FailFast";
    public const string OrderResultsParamName = "OrderResults";

    public const string DefaultIoMode = "Parallel";
    public const string ParallelMode = "Parallel";
    public const string SequentialMode = "Sequential";

    public const int MinMaxParallelism = 1;
    public const int MaxMaxParallelism = 64;

    public const int DefaultTimeoutMs = 30000;
    public const int MinTimeoutMs = 1000;
    public const int MaxTimeoutMs = 300000;

    /// <summary>
    /// CancellationTokenSource.CancelAfter(TimeSpan) 在 .NET 8 中允许的最大正毫秒数（uint.MaxValue - 1，约 49.7 天）。
    /// </summary>
    public const long MaxCancellationDelayMs = uint.MaxValue - 1L;

    /// <summary>
    /// 计算 Parallel 模式批次总超时，避免 int * int 溢出成负数以及超过 CancelAfter 上限抛 ArgumentOutOfRangeException。
    /// </summary>
    public static TimeSpan ComputeParallelBatchTimeout(int timeoutMs, int itemCount)
    {
        if (timeoutMs <= 0 || itemCount <= 0)
        {
            return TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs));
        }

        var totalMs = (long)timeoutMs * itemCount;
        var clampedMs = Math.Min(totalMs, MaxCancellationDelayMs);
        return TimeSpan.FromMilliseconds(clampedMs);
    }

    public const bool DefaultFailFast = true;
    public const bool DefaultOrderResults = true;

    /// <summary>
    /// 仅对声明的输入端口（Items）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容框架参数注入），不克隆新字典。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, ItemsPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{ItemsPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, ItemsPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[ItemsPortName] = matchedValue!;
        }

        return true;
    }

    /// <summary>
    /// 严格校验并解析 ForEach 算子参数（拒绝 null、非整数、千分位字符串、非法枚举及越界值，禁止静默钳制）。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out ForEachParameters parameters,
        out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        // 1. IoMode
        if (!TryParseIoMode(@operator, out var ioMode, out error))
        {
            return false;
        }

        // 2. MaxParallelism
        var defaultMaxParallelism = Math.Clamp(Environment.ProcessorCount, MinMaxParallelism, MaxMaxParallelism);
        if (!TryParseStrictIntParam(
                @operator,
                MaxParallelismParamName,
                defaultMaxParallelism,
                MinMaxParallelism,
                MaxMaxParallelism,
                out var maxParallelism,
                out error))
        {
            return false;
        }

        // 3. TimeoutMs / Timeout（保持现有 TimeoutMs 优先语义）
        var timeoutParamName = @operator.Parameters.Any(parameter =>
            string.Equals(parameter.Name, TimeoutMsParamName, StringComparison.OrdinalIgnoreCase))
            ? TimeoutMsParamName
            : TimeoutParamName;
        if (!TryParseStrictIntParam(
                @operator,
                timeoutParamName,
                DefaultTimeoutMs,
                MinTimeoutMs,
                MaxTimeoutMs,
                out var timeoutMs,
                out error))
        {
            return false;
        }

        // 4. FailFast
        if (!TryParseStrictBoolParam(@operator, FailFastParamName, DefaultFailFast, out var failFast, out error))
        {
            return false;
        }

        // 5. OrderResults
        if (!TryParseStrictBoolParam(@operator, OrderResultsParamName, DefaultOrderResults, out var orderResults, out error))
        {
            return false;
        }

        parameters = new ForEachParameters(ioMode, maxParallelism, timeoutMs, failFast, orderResults);
        return true;
    }

    /// <summary>
    /// 与 ExecuteCoreAsync 共享同一套严格校验逻辑的 ValidateParameters 入口。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private static bool TryParseIoMode(Operator @operator, out string ioMode, out string error)
    {
        ioMode = DefaultIoMode;
        error = string.Empty;

        var param = FindParameter(@operator, IoModeParamName);
        if (param is null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (raw is not string rawString || string.IsNullOrWhiteSpace(rawString))
        {
            error = "IoMode 必须是 'Parallel' 或 'Sequential'";
            return false;
        }

        if (string.Equals(rawString, ParallelMode, StringComparison.OrdinalIgnoreCase))
        {
            ioMode = ParallelMode;
            return true;
        }

        if (string.Equals(rawString, SequentialMode, StringComparison.OrdinalIgnoreCase))
        {
            ioMode = SequentialMode;
            return true;
        }

        error = "IoMode 必须是 'Parallel' 或 'Sequential'";
        return false;
    }

    private static bool TryParseStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int minValue,
        int maxValue,
        out int result,
        out string error)
    {
        result = defaultValue;
        error = string.Empty;

        var param = FindParameter(@operator, paramName);
        if (param is null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (!TryConvertToStrictInt(raw, out var value))
        {
            error = $"{paramName} 必须是有效整数（{minValue}-{maxValue}）";
            return false;
        }

        if (value < minValue || value > maxValue)
        {
            error = $"{paramName} 必须在 {minValue}-{maxValue} 之间";
            return false;
        }

        result = value;
        return true;
    }

    private static bool TryParseStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool result,
        out string error)
    {
        result = defaultValue;
        error = string.Empty;

        var param = FindParameter(@operator, paramName);
        if (param is null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (raw is bool b)
        {
            result = b;
            return true;
        }

        if (raw is string s && bool.TryParse(s, out var parsed))
        {
            result = parsed;
            return true;
        }

        error = $"{paramName} 必须是布尔值（true 或 false）";
        return false;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName)
    {
        return @operator.Parameters.FirstOrDefault(
            parameter => string.Equals(parameter.Name, paramName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryConvertToStrictInt(object? raw, out int value)
    {
        value = default;

        switch (raw)
        {
            case null:
                return false;
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string str:
                return int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    /// <summary>
    /// 经严格校验解析后的 ForEach 运行时参数快照。
    /// </summary>
    public readonly record struct ForEachParameters(
        string IoMode,
        int MaxParallelism,
        int TimeoutMs,
        bool FailFast,
        bool OrderResults);
}
