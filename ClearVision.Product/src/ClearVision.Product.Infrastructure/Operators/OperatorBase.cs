// OperatorBase.cs
// 算子执行器抽象基类 - 提供统一的参数获取、输入检查、日志记录和执行计时功能

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 算子执行器抽象基类
/// 提供统一的参数获取、输入检查、日志记录和执行计时功能
/// </summary>
public abstract class OperatorBase : IOperatorExecutor
{
    private sealed record ParameterLookupCache(DateTime? ModifiedAt, int ParameterCount, Dictionary<string, Parameter> Lookup);
    private static readonly ConditionalWeakTable<Operator, ParameterLookupCache> ParameterLookupCaches = new();
    private static readonly ConcurrentDictionary<Type, OperatorParameterRuleAttribute[]> ParameterRuleCaches = new();

    /// <summary>
    /// 日志记录器
    /// </summary>
    protected readonly ILogger Logger;

    /// <summary>
    /// 算子类型
    /// </summary>
    public abstract OperatorType OperatorType { get; }

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="logger">日志记录器</param>
    protected OperatorBase(ILogger logger)
    {
        Logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 执行算子并应用统一的生命周期处理
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="inputs">输入数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>执行结果</returns>
    public async Task<OperatorExecutionOutput> ExecuteAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default)
    {
        // 统一入口委托给生命周期包装方法，保证异常、计时和输入释放一致。
        return await ExecuteWithLifecycleAsync(@operator, inputs, cancellationToken);
    }

    /// <summary>
    /// 执行核心逻辑并统一管理计时、日志、取消和 ImageWrapper 输入引用释放。
    /// 
    /// Manages ImageWrapper reference counts automatically:
    /// 1. Before execution, upstream inputs have already called AddRef.
    /// 2. After execution, input references are released for ImageWrapper values.
    /// 
    /// Operator development contract: framework-level code review enforces lifecycle rules.
    ///
    /// Read-only example: use image.MatReadOnly; clone or pool only when mutation is needed.
    ///
    /// Writable example: var dst = image.GetWritableMat(); // copy-on-write pool buffer.
    ///          Cv2.SomeFilter(dst, dst, ...);    // Write into dst.
    ///          return new ImageWrapper(dst);     // Output with reference count reset to 1.
    ///          // If not returned as output, return dst to MatPool.Shared.
    ///
    /// Do not call AddRef() / Release() manually inside operators.
    /// Do not call mat.Dispose() directly inside operators.
    /// </summary>
    public async Task<OperatorExecutionOutput> ExecuteWithLifecycleAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        OperatorExecutionOutput? executionOutput = null;
        Logger.LogDebug("[{OperatorType}] 开始执行, 算子ID={OperatorId}, 名称={OperatorName}",
            OperatorType, @operator.Id, @operator.Name);

        try
        {
            // Check cancellation before executing core logic.
            cancellationToken.ThrowIfCancellationRequested();

            if (!ImageInputRuntimeContractEvaluator.TryValidate(
                    GetType(),
                    OperatorType,
                    @operator,
                    inputs,
                    out var imageContractError))
            {
                stopwatch.Stop();
                var failure = OperatorExecutionOutput.Failure(imageContractError);
                failure.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
                return failure;
            }

            // 执行核心逻辑
            var result = await ExecuteCoreAsync(@operator, inputs, cancellationToken);
            executionOutput = result;
            stopwatch.Stop();

            // 设置执行时间
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;

            if (result.IsSuccess)
            {
                Logger.LogDebug(
                    "[{OperatorType}] 执行完成, 算子ID={OperatorId}, 耗时={ElapsedMs}ms, 成功={IsSuccess}",
                    OperatorType, @operator.Id, stopwatch.ElapsedMilliseconds, true);
            }
            else
            {
                Logger.LogWarning(
                    "[{OperatorType}] 执行失败, 算子ID={OperatorId}, 耗时={ElapsedMs}ms, 错误={ErrorMessage}",
                    OperatorType, @operator.Id, stopwatch.ElapsedMilliseconds, result.ErrorMessage);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            Logger.LogDebug(
                "[{OperatorType}] 执行被取消, 算子ID={OperatorId}, 耗时={ElapsedMs}ms",
                OperatorType, @operator.Id, stopwatch.ElapsedMilliseconds);
            throw;
        }
        catch (OpenCVException ex)
        {
            stopwatch.Stop();
            Logger.LogError(ex,
                "[{OperatorType}] OpenCV execution failure, 算子ID={OperatorId}, 耗时={ElapsedMs}ms",
                OperatorType, @operator.Id, stopwatch.ElapsedMilliseconds);

            return OperatorExecutionOutput.Failure(FormatOpenCvRuntimeFailure(OperatorType, ex));
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            Logger.LogError(ex,
                "[{OperatorType}] 执行异常, 算子ID={OperatorId}, 耗时={ElapsedMs}ms, 错误={ErrorMessage}",
                OperatorType, @operator.Id, stopwatch.ElapsedMilliseconds, ex.Message);

            return OperatorExecutionOutput.Failure($"执行失败: {ex.Message}");
        }
        finally
        {
            // Sprint 1 Task 1.1: 释放输入中的 ImageWrapper 引用
            if (inputs != null)
            {
                HashSet<ImageWrapper>? outputWrappers = null;
                if (executionOutput?.OutputData != null)
                {
                    foreach (var outVal in executionOutput.OutputData.Values)
                    {
                        if (outVal is ImageWrapper outImg)
                        {
                            outputWrappers ??= new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
                            outputWrappers.Add(outImg);
                        }
                    }
                }

                // 同一个 ImageWrapper 可能被多个输入键引用，只释放一次。
                var releasedImages = new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
                foreach (var value in inputs.Values)
                {
                    if (value is ImageWrapper img && releasedImages.Add(img))
                    {
                        if (outputWrappers != null)
                        {
                            foreach (var outImg in outputWrappers)
                            {
                                img.DetachOrIsolateSharedMat(outImg);
                            }
                        }

                        img.Release();
                    }
                }
            }
        }
    }

    internal static string FormatOpenCvRuntimeFailure(OperatorType operatorType, OpenCVException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var sanitizedMessage = SanitizeOpenCvExceptionMessage(ex.Message);
        return $"IMAGE_RUNTIME_FAILURE: OperatorType={operatorType}; ExceptionType={ex.GetType().Name}; " +
               $"Message={sanitizedMessage}; " +
               "Diagnostic=OpenCV rejected an input combination that was not admitted by the product contract.";
    }

    private static string SanitizeOpenCvExceptionMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "OpenCV runtime error without detail message.";
        }

        var builder = new System.Text.StringBuilder(message.Length);
        var previousWasSpace = false;
        foreach (var ch in message.AsSpan().Trim())
        {
            if (char.IsWhiteSpace(ch) || ch is '\r' or '\n' or '\t')
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
        }

        return builder.Length > 0
            ? builder.ToString()
            : "OpenCV runtime error without detail message.";
    }

    /// <summary>
    /// 执行算子核心逻辑（子类实现）
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="inputs">输入数据</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>执行结果</returns>
    protected abstract Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken);

    /// <summary>
    /// 验证算子参数（子类实现）
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <returns>验证结果</returns>
    public abstract ValidationResult ValidateParameters(Operator @operator);

    #region 参数获取方法

    /// <summary>
    /// 获取指定参数，缺失或转换失败时返回默认值
    /// </summary>
    /// <typeparam name="T">目标类型</typeparam>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <returns>参数值</returns>
    protected T GetParam<T>(Operator @operator, string paramName, T defaultValue)
    {
        var param = ResolveParameter(@operator, paramName);
        var rawValue = param?.Value;
        if (rawValue == null)
        {
            return defaultValue;
        }

        try
        {
            // 处理 System.Text.Json 反序列化的 JsonElement
            if (rawValue is System.Text.Json.JsonElement jsonElement)
            {
                var converted = ConvertJsonElement<T>(jsonElement, defaultValue);
                return converted is null ? defaultValue : converted;
            }

            if (rawValue is string rawText &&
                TryParseInvariantStringScalar(rawText, typeof(T), out var parsedScalar))
            {
                return (T)parsedScalar!;
            }

            if (rawValue is string && IsNumericTargetType(typeof(T)))
            {
                return defaultValue;
            }

            return (T)Convert.ChangeType(rawValue, typeof(T), CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex,
                "[{OperatorType}] 参数转换失败: {ParamName}, 值={Value}, 目标类型={TargetType}",
                OperatorType, paramName, rawValue, typeof(T).Name);
            return defaultValue;
        }
    }

    /// <summary>
    /// 获取可空值类型参数，缺失或转换失败时返回 null
    /// </summary>
    /// <typeparam name="T">参数值类型</typeparam>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <returns>参数值；参数不存在或转换失败时返回 null。</returns>
    protected T? GetParamOrNull<T>(Operator @operator, string paramName) where T : struct
    {
        var param = ResolveParameter(@operator, paramName);
        var rawValue = param?.Value;
        if (rawValue == null)
        {
            return null;
        }

        try
        {
            if (rawValue is System.Text.Json.JsonElement jsonElement)
            {
                return ConvertJsonElement<T?>(jsonElement, null);
            }

            if (rawValue is string rawText &&
                TryParseInvariantStringScalar(rawText, typeof(T), out var parsedScalar))
            {
                return (T)parsedScalar!;
            }

            if (rawValue is string && IsNumericTargetType(typeof(T)))
            {
                return null;
            }

            return (T)Convert.ChangeType(rawValue, typeof(T), CultureInfo.InvariantCulture);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 获取字符串参数
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <returns>参数值</returns>
    protected string GetStringParam(Operator @operator, string paramName, string defaultValue = "")
    {
        return GetParam(@operator, paramName, defaultValue);
    }

    /// <summary>
    /// 获取整型参数
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <param name="min">最小值约束</param>
    /// <param name="max">最大值约束</param>
    /// <returns>参数值</returns>
    protected int GetIntParam(Operator @operator, string paramName, int defaultValue, int? min = null, int? max = null)
    {
        var value = GetParam(@operator, paramName, defaultValue);

        if (min.HasValue && value < min.Value)
            value = min.Value;
        if (max.HasValue && value > max.Value)
            value = max.Value;

        return value;
    }

    /// <summary>
    /// 获取双精度浮点参数
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <param name="min">最小值约束</param>
    /// <param name="max">最大值约束</param>
    /// <returns>参数值</returns>
    protected double GetDoubleParam(Operator @operator, string paramName, double defaultValue, double? min = null, double? max = null)
    {
        var value = GetParam(@operator, paramName, defaultValue);

        if (min.HasValue && value < min.Value)
            value = min.Value;
        if (max.HasValue && value > max.Value)
            value = max.Value;

        return value;
    }

    /// <summary>
    /// 获取单精度浮点参数
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <param name="min">最小值约束</param>
    /// <param name="max">最大值约束</param>
    /// <returns>参数值</returns>
    protected float GetFloatParam(Operator @operator, string paramName, float defaultValue, float? min = null, float? max = null)
    {
        var value = GetParam(@operator, paramName, defaultValue);

        if (min.HasValue && value < min.Value)
            value = min.Value;
        if (max.HasValue && value > max.Value)
            value = max.Value;

        return value;
    }

    /// <summary>
    /// 获取布尔参数
    /// </summary>
    /// <param name="operator">算子实体</param>
    /// <param name="paramName">参数名</param>
    /// <param name="defaultValue">默认值</param>
    /// <returns>参数值</returns>
    protected bool GetBoolParam(Operator @operator, string paramName, bool defaultValue)
    {
        return GetParam(@operator, paramName, defaultValue);
    }

    #endregion

    #region 输入处理方法

    /// <summary>
    /// 按键名获取图像输入，必要时把兼容输入包装为 ImageWrapper
    /// </summary>
    /// <param name="inputs">输入字典</param>
    /// <param name="key">图像键名，默认为 "Image"</param>
    /// <param name="image">输出图像包装器</param>
    /// <returns>是否成功获取</returns>
    internal static bool TryLookupInputCaseInsensitive(
        IReadOnlyDictionary<string, object>? inputs,
        string key,
        out string matchedKey,
        out object? value,
        out bool hasConflict,
        out string conflictKeys)
    {
        matchedKey = string.Empty;
        value = null;
        hasConflict = false;
        conflictKeys = string.Empty;

        if (inputs == null || inputs.Count == 0 || string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (inputs is Dictionary<string, object> dict && ReferenceEquals(dict.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            if (dict.TryGetValue(key, out value))
            {
                matchedKey = key;
                return true;
            }

            return false;
        }

        List<string>? conflicts = null;
        var found = false;
        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!found)
            {
                matchedKey = kvp.Key;
                value = kvp.Value;
                found = true;
            }
            else
            {
                conflicts ??= [matchedKey];
                conflicts.Add(kvp.Key);
            }
        }

        if (conflicts != null)
        {
            hasConflict = true;
            conflictKeys = string.Join(", ", conflicts.Select(static k => $"'{k}'"));
            matchedKey = string.Empty;
            value = null;
            return false;
        }

        return found;
    }

    protected bool TryGetInputImage(Dictionary<string, object>? inputs, string key, out ImageWrapper? image)
    {
        image = null;

        if (inputs == null)
        {
            Logger.LogDebug("[{OperatorType}] 输入字典为空", OperatorType);
            return false;
        }

        if (!TryLookupInputCaseInsensitive(inputs, key, out var matchedKey, out var value, out var hasConflict, out var conflictKeys))
        {
            if (hasConflict)
            {
                Logger.LogWarning("[{OperatorType}] 图像输入键存在大小写冲突: {Key} -> {ConflictKeys}", OperatorType, key, conflictKeys);
            }
            else
            {
                Logger.LogDebug("[{OperatorType}] 未找到图像输入键: {Key}", OperatorType, key);
            }

            return false;
        }

        if (ImageWrapper.TryGetFromObject(value, out image, out var ownsCreatedWrapper))
        {
            if (ownsCreatedWrapper && image != null)
            {
                inputs[matchedKey] = image;
            }

            Logger.LogDebug("[{OperatorType}] 成功获取图像: {Key}, 类型={Type}",
                OperatorType, matchedKey, value?.GetType().Name ?? "null");
            return true;
        }

        Logger.LogWarning("[{OperatorType}] 图像类型不支持: {Key}, 类型={Type}",
            OperatorType, matchedKey, value?.GetType().Name ?? "null");
        return false;
    }

    /// <summary>
    /// 从默认 Image 键获取图像输入
    /// </summary>
    /// <param name="inputs">输入字典</param>
    /// <param name="image">输出图像包装器</param>
    /// <returns>是否成功获取</returns>
    protected bool TryGetInputImage(Dictionary<string, object>? inputs, out ImageWrapper? image)
    {
        return TryGetInputImage(inputs, "Image", out image);
    }

    /// <summary>
    /// 获取输入值
    /// </summary>
    /// <typeparam name="T">目标类型</typeparam>
    /// <param name="inputs">输入字典</param>
    /// <param name="key">键名</param>
    /// <param name="value">输出值</param>
    /// <returns>是否成功获取</returns>
    private static readonly JsonSerializerOptions InputValueJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        IncludeFields = true
    };

    protected bool TryGetInputValue<T>(Dictionary<string, object>? inputs, string key, out T? value)
    {
        value = default;

        if (!TryLookupInputCaseInsensitive(inputs, key, out _, out var obj, out var hasConflict, out var conflictKeys))
        {
            if (hasConflict)
            {
                Logger.LogWarning("[{OperatorType}] 输入键存在大小写冲突: {Key} -> {ConflictKeys}", OperatorType, key, conflictKeys);
            }

            return false;
        }

        if (obj == null)
        {
            return false;
        }

        try
        {
            if (obj is T typed)
            {
                value = typed;
                return true;
            }

            var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            if (obj is JsonElement jsonElement)
            {
                return TryConvertJsonElementInput(jsonElement, targetType, out value);
            }

            if (IsIntegralTargetType(targetType))
            {
                if (obj is float f && (!float.IsFinite(f) || Math.Truncate(f) != f))
                {
                    return false;
                }

                if (obj is double d && (!double.IsFinite(d) || Math.Truncate(d) != d))
                {
                    return false;
                }

                if (obj is decimal m && decimal.Truncate(m) != m)
                {
                    return false;
                }
            }

            if (targetType.IsEnum)
            {
                if (obj is string enumText && Enum.TryParse(targetType, enumText.Trim(), ignoreCase: true, out var parsedEnum))
                {
                    value = (T)parsedEnum;
                    return true;
                }
            }

            if (obj is string rawText && IsNumericTargetType(targetType))
            {
                if (TryParseInvariantStringScalar(rawText, targetType, out var parsedScalar))
                {
                    value = (T)parsedScalar!;
                    return true;
                }

                return false;
            }

            var converted = Convert.ChangeType(obj, targetType, CultureInfo.InvariantCulture);
            if (converted == null)
            {
                return false;
            }

            value = (T)converted;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsIntegralTargetType(Type type) =>
        type == typeof(byte) ||
        type == typeof(sbyte) ||
        type == typeof(short) ||
        type == typeof(ushort) ||
        type == typeof(int) ||
        type == typeof(uint) ||
        type == typeof(long) ||
        type == typeof(ulong);

    private static bool TryConvertJsonElementInput<T>(JsonElement element, Type targetType, out T? value)
    {
        value = default;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (targetType == typeof(string))
        {
            var str = element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
            if (str == null)
            {
                return false;
            }

            value = (T)(object)str;
            return true;
        }

        if (targetType == typeof(bool))
        {
            if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = (T)(object)element.GetBoolean();
                return true;
            }

            if (element.ValueKind == JsonValueKind.String && bool.TryParse(element.GetString(), out var parsedBool))
            {
                value = (T)(object)parsedBool;
                return true;
            }

            return false;
        }

        if (IsIntegralTargetType(targetType))
        {
            if (element.ValueKind == JsonValueKind.Number)
            {
                if (element.TryGetInt64(out var i64))
                {
                    value = (T)Convert.ChangeType(i64, targetType, CultureInfo.InvariantCulture);
                    return true;
                }

                if (element.TryGetUInt64(out var u64))
                {
                    value = (T)Convert.ChangeType(u64, targetType, CultureInfo.InvariantCulture);
                    return true;
                }

                if (element.TryGetDouble(out var d) && double.IsFinite(d) && Math.Truncate(d) == d)
                {
                    value = (T)Convert.ChangeType(d, targetType, CultureInfo.InvariantCulture);
                    return true;
                }
            }
            else if (element.ValueKind == JsonValueKind.String &&
                     long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
            {
                value = (T)Convert.ChangeType(parsedLong, targetType, CultureInfo.InvariantCulture);
                return true;
            }

            return false;
        }

        if (targetType == typeof(double) || targetType == typeof(float) || targetType == typeof(decimal))
        {
            if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var num) && double.IsFinite(num))
            {
                value = (T)Convert.ChangeType(num, targetType, CultureInfo.InvariantCulture);
                return true;
            }

            if (element.ValueKind == JsonValueKind.String &&
                double.TryParse(element.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble) &&
                double.IsFinite(parsedDouble))
            {
                value = (T)Convert.ChangeType(parsedDouble, targetType, CultureInfo.InvariantCulture);
                return true;
            }

            return false;
        }

        var deserialized = JsonSerializer.Deserialize<T>(element.GetRawText(), InputValueJsonOptions);
        if (deserialized == null)
        {
            return false;
        }

        value = deserialized;
        return true;
    }

    #endregion

    #region 输出处理方法 (P0: ImageWrapper 零拷贝输出)

    /// <summary>
    /// 创建以 ImageWrapper 承载图像的输出字典
    /// </summary>
    /// <param name="mat">输出图像Mat</param>
    /// <param name="additionalData">附加数据</param>
    /// <returns>输出字典，包含ImageWrapper</returns>
    protected Dictionary<string, object> CreateImageOutput(Mat mat, Dictionary<string, object>? additionalData = null)
    {
        var output = new Dictionary<string, object>
        {
            { "Image", new ImageWrapper(mat) },
            { "Width", mat.Width },
            { "Height", mat.Height }
        };

        if (additionalData != null)
        {
            foreach (var kvp in additionalData)
            {
                if (!output.ContainsKey(kvp.Key))
                {
                    output[kvp.Key] = kvp.Value;
                }
            }
        }

        return output;
    }

    /// <summary>
    /// Creates an image output dictionary with explicitly named image size keys.
    /// Use this when business outputs already need keys like Width/Height.
    /// </summary>
    protected Dictionary<string, object> CreateImageOutput(
        Mat mat,
        string imageWidthKey,
        string imageHeightKey,
        Dictionary<string, object>? additionalData = null)
    {
        var output = new Dictionary<string, object>
        {
            { "Image", new ImageWrapper(mat) },
            { imageWidthKey, mat.Width },
            { imageHeightKey, mat.Height }
        };

        if (additionalData != null)
        {
            foreach (var kvp in additionalData)
            {
                if (!output.ContainsKey(kvp.Key))
                {
                    output[kvp.Key] = kvp.Value;
                }
            }
        }

        return output;
    }

    /// <summary>
    /// 创建图像输出，可在 ImageWrapper 零拷贝和 PNG byte[] 兼容格式之间选择
    /// </summary>
    /// <param name="mat">输出图像Mat</param>
    /// <param name="useZeroCopy">是否使用 ImageWrapper 零拷贝输出</param>
    /// <param name="additionalData">附加数据</param>
    /// <returns>输出字典</returns>
    protected Dictionary<string, object> CreateImageOutput(Mat mat, bool useZeroCopy, Dictionary<string, object>? additionalData = null)
    {
        var output = new Dictionary<string, object>();

        if (useZeroCopy)
        {
            output["Image"] = new ImageWrapper(mat);
        }
        else
        {
            // 兼容模式：编码为byte[]
            output["Image"] = mat.ToBytes(".png");
        }

        output["Width"] = mat.Width;
        output["Height"] = mat.Height;

        if (additionalData != null)
        {
            foreach (var kvp in additionalData)
            {
                if (!output.ContainsKey(kvp.Key))
                {
                    output[kvp.Key] = kvp.Value;
                }
            }
        }

        return output;
    }

    #endregion

    #region 辅助方法

    protected static object PreserveFlowValue(object? value)
    {
        if (value is ImageWrapper wrapper)
        {
            return wrapper.AddRef();
        }

        return value!;
    }

    protected static Position CreatePosition(double x, double y)
    {
        return new Position(x, y);
    }

    protected static Dictionary<string, object> CreatePointData(
        string pointKey,
        Position position,
        string? xKey = "X",
        string? yKey = "Y")
    {
        var data = new Dictionary<string, object>
        {
            [pointKey] = position
        };

        if (!string.IsNullOrWhiteSpace(xKey))
        {
            data[xKey] = position.X;
        }

        if (!string.IsNullOrWhiteSpace(yKey))
        {
            data[yKey] = position.Y;
        }

        return data;
    }

    protected static Dictionary<string, object> MergeData(params IDictionary<string, object>?[] fragments)
    {
        var merged = new Dictionary<string, object>();
        foreach (var fragment in fragments)
        {
            if (fragment == null)
            {
                continue;
            }

            foreach (var (key, value) in fragment)
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    /// <summary>
    /// 转换 JsonElement 为目标类型
    /// </summary>
    private Parameter? ResolveParameter(Operator @operator, string paramName)
    {
        var canonical = FindParameter(@operator, paramName);
        var aliases = ParameterRuleCaches
            .GetOrAdd(
                GetType(),
                static type => type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false).ToArray())
            .Where(rule =>
                !string.IsNullOrWhiteSpace(rule.AliasFor) &&
                rule.AliasFor.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (aliases.Length == 0)
        {
            return canonical;
        }

        var configuredAliases = aliases
            .Select(alias => (Rule: alias, Parameter: FindParameter(@operator, alias.Parameter)))
            .Where(item => item.Parameter != null)
            .ToArray();
        if (canonical != null)
        {
            foreach (var alias in configuredAliases.Where(alias =>
                         !ParameterValuesEqual(canonical!.Value, alias.Parameter!.Value)))
            {
                Logger.LogWarning(
                    "[{OperatorType}] {CanonicalParameter} overrides conflicting alias {AliasParameter}.",
                    OperatorType,
                    paramName,
                    alias.Rule.Parameter);
            }

            return canonical;
        }

        return configuredAliases.FirstOrDefault().Parameter ?? canonical;
    }

    private static bool ParameterValuesEqual(object? left, object? right)
    {
        if (Equals(left, right))
        {
            return true;
        }

        return string.Equals(
            left?.ToString()?.Trim(),
            right?.ToString()?.Trim(),
            StringComparison.OrdinalIgnoreCase);
    }

    private static Parameter? FindParameter(Operator @operator, string paramName)
    {
        if (string.IsNullOrWhiteSpace(paramName) || @operator.Parameters.Count == 0)
        {
            return null;
        }

        if (@operator.Parameters.Count == 1)
        {
            var single = @operator.Parameters[0];
            return single.Name == paramName ? single : null;
        }

        if (ParameterLookupCaches.TryGetValue(@operator, out var cache) &&
            cache.ModifiedAt == @operator.ModifiedAt &&
            cache.ParameterCount == @operator.Parameters.Count)
        {
            cache.Lookup.TryGetValue(paramName, out var cachedParam);
            return cachedParam;
        }

        var lookup = new Dictionary<string, Parameter>(@operator.Parameters.Count, StringComparer.Ordinal);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter?.Name == null || lookup.ContainsKey(parameter.Name))
            {
                continue;
            }

            lookup[parameter.Name] = parameter;
        }

        var newCache = new ParameterLookupCache(@operator.ModifiedAt, @operator.Parameters.Count, lookup);
        lock (ParameterLookupCaches)
        {
            ParameterLookupCaches.Remove(@operator);
            ParameterLookupCaches.Add(@operator, newCache);
        }

        lookup.TryGetValue(paramName, out var param);
        return param;
    }

    private static T? ConvertJsonElement<T>(System.Text.Json.JsonElement element, T? defaultValue)
    {
        try
        {
            var targetType = typeof(T);

            if (targetType == typeof(string))
                return (T?)(object?)(element.ToString() ?? string.Empty);
            if (targetType == typeof(int) || targetType == typeof(int?))
                return (T?)(object)element.GetInt32();
            if (targetType == typeof(double) || targetType == typeof(double?))
                return (T?)(object)element.GetDouble();
            if (targetType == typeof(float) || targetType == typeof(float?))
                return (T?)(object)element.GetSingle();
            if (targetType == typeof(bool) || targetType == typeof(bool?))
                return (T?)(object)element.GetBoolean();
            if (targetType == typeof(long) || targetType == typeof(long?))
                return (T?)(object)element.GetInt64();

            // 其他简单类型回退到字符串转换。
            var text = element.ToString();
            if (IsNumericTargetType(targetType))
            {
                return TryParseInvariantStringScalar(text, targetType, out var parsedScalar)
                    ? (T?)parsedScalar
                    : defaultValue;
            }

            return (T?)Convert.ChangeType(text, targetType, CultureInfo.InvariantCulture);
        }
        catch
        {
            return defaultValue;
        }
    }

    private static bool IsNumericTargetType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return IsIntegralTargetType(underlying) ||
               underlying == typeof(double) ||
               underlying == typeof(float) ||
               underlying == typeof(decimal);
    }

    private static bool TryParseInvariantStringScalar(string? rawText, Type targetType, out object? parsedValue)
    {
        parsedValue = null;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        var trimmed = rawText.Trim();
        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (underlying == typeof(double))
        {
            if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            {
                parsedValue = d;
                return true;
            }

            return false;
        }

        if (underlying == typeof(float))
        {
            if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f))
            {
                parsedValue = f;
                return true;
            }

            return false;
        }

        if (underlying == typeof(decimal))
        {
            if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var m))
            {
                parsedValue = m;
                return true;
            }

            return false;
        }

        if (underlying == typeof(int))
        {
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
            {
                parsedValue = i;
                return true;
            }

            return false;
        }

        if (underlying == typeof(long))
        {
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                parsedValue = l;
                return true;
            }

            return false;
        }

        if (IsIntegralTargetType(underlying))
        {
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            {
                try
                {
                    parsedValue = Convert.ChangeType(l, underlying, CultureInfo.InvariantCulture);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        return false;
    }

    /// <summary>
    /// Runs CPU-bound work on a background thread.
    /// </summary>
    /// <typeparam name="T">Return value type</typeparam>
    /// <param name="action">CPU-bound action</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Action result</returns>
    protected Task<T> RunCpuBoundWork<T>(Func<T> action, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return action();
        }, cancellationToken);
    }

    /// <summary>
    /// Runs CPU-bound work on a background thread without a return value.
    /// </summary>
    /// <param name="action">CPU-bound action</param>
    /// <param name="cancellationToken">Cancellation token</param>
    protected Task RunCpuBoundWork(Action action, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
        }, cancellationToken);
    }

    #endregion
}
