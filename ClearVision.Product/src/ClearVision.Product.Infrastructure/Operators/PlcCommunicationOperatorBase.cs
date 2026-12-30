// PlcCommunicationOperatorBase.cs
// PLC 通信算子公共基类（统一 KeyedConnectionPool、读写执行骨架、锁外轮询休眠与严格参数契约）

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// PLC 通信算子公共基类（S7 / MC / FINS 共享连接池、执行骨架、校验与轮询引擎）。
/// </summary>
public abstract class PlcCommunicationOperatorBase : OperatorBase
{
    private const int DefaultMaxPooledConnections = 32;
    private static readonly TimeSpan DefaultMaxIdleConnectionAge = TimeSpan.FromMinutes(10);
    private const int DefaultHeartbeatIntervalMs = 5000;
    private const int HeartbeatPingTimeoutMs = 2000;
    private const int MaxHeartbeatConcurrency = 4;

    private static readonly object PoolSwapGate = new();
    private static KeyedConnectionPool<IPlcClient> _pool = CreatePool(
        DefaultMaxPooledConnections,
        DefaultMaxIdleConnectionAge,
        TimeProvider.System);

    private static readonly object HeartbeatGate = new();
    private static readonly ConcurrentDictionary<string, HeartbeatSchedule> HeartbeatSchedules = new(StringComparer.OrdinalIgnoreCase);
    private static Task? _heartbeatTask;
    private static CancellationTokenSource? _heartbeatCts;
    private static ILogger? _heartbeatLogger;
    private static bool _heartbeatStarted;
    private static bool _processExitRegistered;

    private readonly IExecutionResourceProfileResolver _executionResourceProfileResolver;

    protected PlcCommunicationOperatorBase(ILogger logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance)
    {
    }

    protected PlcCommunicationOperatorBase(
        ILogger logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : base(logger)
    {
        _executionResourceProfileResolver = executionResourceProfileResolver ??
            throw new ArgumentNullException(nameof(executionResourceProfileResolver));
    }

    // ─── 子类协议差异契约 ────────────────────────────────────
    protected virtual string ProtocolName => throw new NotSupportedException();
    protected virtual string ProtocolLogTag => OperatorType.ToString();
    protected virtual string DefaultAddress => string.Empty;
    protected virtual string[] ForbiddenRawTargetParameters => ["IpAddress", "Port", "UseGlobalFallback", "DataType"];
    protected virtual bool UsesS7StringHeader => false;
    protected virtual bool AllowsSingleByteWriteOnNonBitAddress => false;
    protected virtual int NonBitBoolDecodeByteStride => 2;

    protected virtual IByteTransform GetDefaultByteTransform() => throw new NotSupportedException();
    protected virtual string BuildConnectionKey(ResolvedPlcExecutionResource resource) => throw new NotSupportedException();
    protected virtual IPlcClient CreateProtocolClient(ResolvedPlcExecutionResource resource) => throw new NotSupportedException();
    protected virtual bool IsBitAddress(string address) => false;
    protected virtual ushort ResolveProtocolReadUnits(string address, string normalizedDataType, int elementCount) =>
        (ushort)Math.Max(1, elementCount);

    // ─── 统一连接池生命周期公开接口 ──────────────────────────

    /// <summary>
    /// 非阻塞失效全部池化 PLC 连接（配置保存时调用，绝不挂死 HTTP 请求）。
    /// </summary>
    public static void InvalidateConnectionPool()
    {
        HeartbeatSchedules.Clear();
        Volatile.Read(ref _pool).InvalidateAll();
    }

    /// <summary>
    /// 重置运行态配置并失效连接池。
    /// </summary>
    public static Task ResetRuntimeConfigurationAsync()
    {
        InvalidateConnectionPool();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 获取当前连接池中活跃连接状态快照。
    /// </summary>
    public static IReadOnlyDictionary<string, bool> GetConnectionStateSnapshot() =>
        Volatile.Read(ref _pool).GetConnectionStateSnapshot();

    /// <summary>
    /// 启动可选后台心跳与空闲清扫任务。
    /// </summary>
    public static void StartHeartbeat() => StartHeartbeat(null);

    private static void StartHeartbeat(ILogger? logger)
    {
        lock (HeartbeatGate)
        {
            if (_heartbeatStarted)
                return;

            if (logger != null)
                _heartbeatLogger = logger;

            _heartbeatCts = new CancellationTokenSource();
            _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(_heartbeatCts.Token));
            _heartbeatStarted = true;

            if (!_processExitRegistered)
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) => StopHeartbeat();
                _processExitRegistered = true;
            }
        }
    }

    /// <summary>
    /// 优雅停止后台心跳定时任务。
    /// </summary>
    public static void StopHeartbeat()
    {
        Task? heartbeatTask;
        CancellationTokenSource? heartbeatCts;

        lock (HeartbeatGate)
        {
            if (!_heartbeatStarted)
                return;

            heartbeatTask = _heartbeatTask;
            heartbeatCts = _heartbeatCts;
            _heartbeatTask = null;
            _heartbeatCts = null;
            _heartbeatStarted = false;
        }

        heartbeatCts?.Cancel();
        if (heartbeatTask != null)
        {
            var finished = false;
            try
            {
                finished = heartbeatTask.Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException)
            {
                finished = true;
            }

            if (finished)
            {
                heartbeatCts?.Dispose();
            }
            else if (heartbeatCts != null)
            {
                _ = heartbeatTask.ContinueWith(
                    static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                    heartbeatCts,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        else
        {
            heartbeatCts?.Dispose();
        }
    }

    // ─── 内部测试钩子 ────────────────────────────────────────
    internal static void ConfigureConnectionPoolForTesting(
        int maxConnections,
        TimeSpan maxIdleAge,
        TimeProvider? timeProvider = null)
    {
        KeyedConnectionPool<IPlcClient> previous;
        lock (PoolSwapGate)
        {
            previous = _pool;
            _pool = CreatePool(maxConnections, maxIdleAge, timeProvider ?? TimeProvider.System);
        }

        previous.InvalidateAll();
    }

    internal static void ResetConnectionPoolForTesting()
    {
        ConfigureConnectionPoolForTesting(
            DefaultMaxPooledConnections,
            DefaultMaxIdleConnectionAge,
            TimeProvider.System);
    }

    internal static void SweepIdleForTesting() => Volatile.Read(ref _pool).SweepIdle();

    internal static int GetActivePoolCountForTesting() => Volatile.Read(ref _pool).ActiveCount;

    internal static Task RunHeartbeatProbeOnceForTestingAsync(CancellationToken ct) =>
        ProbePooledConnectionsOnceAsync(ct);

    // ─── 统一执行与校验模板 ──────────────────────────────────
    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        // 1. 声明输入端口原位归一化与重键冲突拦截（保留未声明框架注入键 JudgmentValue/Value）
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, ["Data"], out var portError))
            return CreateFailureOutput($"PLC_INPUT_PORT_CONFLICT: {portError}");

        // 2. 拦截裸目标参数
        var forbiddenRawTarget = FindForbiddenRawTargetParameter(@operator, ForbiddenRawTargetParameters);
        if (forbiddenRawTarget != null)
        {
            return CreateFailureOutput(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        // 3. 严格解析与校验基础业务参数（绝不静默夹紧）
        if (!TryParseValidatedParameters(@operator, out var parsed, out var paramError))
            return CreateFailureOutput(paramError);

        var logHost = "(unresolved)";
        var logPort = 0;

        try
        {
            // 4. 经服务端 ProfileId 授权解析端点、数据类型与元素配额
            var resolution = ResolveExecutionResource(
                parsed.ProfileId,
                ProtocolName,
                parsed.Address,
                parsed.Operation,
                parsed.IsRead ? parsed.Length : 1);
            if (!resolution.Resolved || resolution.Resource == null)
                return CreateFailureOutput($"{resolution.Code}: {resolution.Message}");

            var resource = resolution.Resource;
            var normalizedDataType = PlcExecutionResourceBinding.NormalizeDataType(resource.DataType);
            logHost = resource.Host;
            logPort = resource.Port;

            var connectionKey = BuildConnectionKey(resource);
            if (resource.HeartbeatIntervalMs > 0 && !string.IsNullOrWhiteSpace(resource.HeartbeatAddress))
            {
                StartHeartbeat(Logger);
            }

            if (parsed.IsRead)
            {
                if (!TryResolveAndAuthorizeReadUnits(resource, normalizedDataType, parsed.Length, out var readUnits, out var readUnitError))
                    return CreateFailureOutput(readUnitError);

                OperatorExecutionOutput readOutput;
                if (parsed.IsWaitForValue)
                {
                    readOutput = await ExecuteReadWithPollingAsync(
                        connectionKey,
                        resource,
                        normalizedDataType,
                        parsed.Length,
                        readUnits,
                        parsed.PollingCondition,
                        parsed.PollingValue,
                        parsed.PollingTimeoutMs,
                        parsed.PollingIntervalMs,
                        cancellationToken);
                }
                else
                {
                    var attempt = await ExecutePooledAsync(
                        connectionKey,
                        resource,
                        (client, ct) => ReadSingleAttemptAsync(
                            client,
                            resource.Address,
                            normalizedDataType,
                            parsed.Length,
                            readUnits,
                            ct),
                        cancellationToken);

                    readOutput = attempt.IsSuccess
                        ? CreateSuccessOutput(attempt.Value!, normalizedDataType)
                        : CreateFailureOutput(attempt.ErrorMessage!);
                }

                AttachConnectionAuditInfo(readOutput, "ServerProfile");
                return readOutput;
            }

            // 写路径：仅在所有参数与权限校验通过后才解析上游/静态写入值
            var rawWriteValue = ResolveWriteValue(@operator, inputs);
            if (!TryValidateAndPrepareWrite(
                    resource,
                    normalizedDataType,
                    rawWriteValue,
                    out var displayWriteValue,
                    out var writeError))
            {
                return CreateFailureOutput(writeError);
            }

            var writeOutput = await ExecutePooledAsync(
                connectionKey,
                resource,
                (client, ct) => ExecuteWriteOnClientAsync(
                    client,
                    resource.Address,
                    normalizedDataType,
                    rawWriteValue!,
                    displayWriteValue,
                    ct),
                cancellationToken);

            AttachConnectionAuditInfo(writeOutput, "ServerProfile");
            return writeOutput;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[{Protocol}] 通信错误: {Host}:{Port} - {Message}", ProtocolLogTag, logHost, logPort, ex.Message);
            return CreateFailureOutput($"{ProtocolLogTag}通信错误: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var forbiddenRawTarget = FindForbiddenRawTargetParameter(@operator, ForbiddenRawTargetParameters);
        if (forbiddenRawTarget != null)
        {
            return ValidationResult.Invalid(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        if (!TryParseValidatedParameters(@operator, out var parsed, out var paramError))
            return ValidationResult.Invalid(paramError);

        var resolution = ResolveExecutionResource(
            parsed.ProfileId,
            ProtocolName,
            parsed.Address,
            parsed.Operation,
            parsed.IsRead ? parsed.Length : 1);
        if (!resolution.Resolved || resolution.Resource == null)
            return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");

        if (parsed.IsRead)
        {
            var normalizedDataType = PlcExecutionResourceBinding.NormalizeDataType(resolution.Resource.DataType);
            if (!TryResolveAndAuthorizeReadUnits(
                    resolution.Resource,
                    normalizedDataType,
                    parsed.Length,
                    out _,
                    out var readUnitError))
            {
                return ValidationResult.Invalid(readUnitError);
            }
        }

        return ValidationResult.Valid();
    }

    // ─── 受保护池访问与工具方法 ──────────────────────────────
    protected ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolveExecutionResource(
        string profileId,
        string protocol,
        string address,
        string operation,
        int elementCount = 1) =>
        _executionResourceProfileResolver.ResolvePlc(
            profileId,
            new PlcExecutionResourceRequest(protocol, address, operation, elementCount));

    protected static string? FindForbiddenRawTargetParameter(
        Operator @operator,
        params string[] parameterNames)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return @operator.Parameters
            .FirstOrDefault(parameter => parameterNames.Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))
            ?.Name;
    }

    protected Task<KeyedConnectionPool<IPlcClient>.ConnectionLease> AcquireConnectionLeaseAsync(
        string connectionKey,
        Func<IPlcClient> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return Volatile.Read(ref _pool).AcquireLeaseAsync(
            connectionKey,
            ct => ConnectNewClientAsync(connectionKey, factory, ct),
            cancellationToken);
    }

    protected Task<TResult> ExecuteExclusivePooledAsync<TResult>(
        string connectionKey,
        Func<IPlcClient> factory,
        Func<IPlcClient, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(operation);
        return Volatile.Read(ref _pool).ExecuteExclusiveAsync(
            connectionKey,
            ct => ConnectNewClientAsync(connectionKey, factory, ct),
            operation,
            IsTransportFaultException,
            cancellationToken);
    }

    protected ushort GetReadElementCount(string dataType) => 1;

    protected static ushort GetMinimumWordCountForDataType(string dataType) =>
        PlcOperatorParameterContract.GetMinimumWordCountForDataType(dataType);

    protected static ushort GetRequiredByteCountForDataType(string dataType) =>
        PlcOperatorParameterContract.GetRequiredByteCountForDataType(dataType);

    protected object ConvertBytesToValue(
        IPlcClient client,
        byte[] data,
        string dataType,
        int elementCount = 1,
        int boolByteStride = 1) =>
        PlcOperatorParameterContract.DecodeBytes(client.ByteTransform, data, dataType, elementCount, boolByteStride);

    protected byte[] ConvertValueToBytes(IPlcClient client, object value, string dataType) =>
        PlcOperatorParameterContract.EncodeValue(client.ByteTransform, value, dataType);

    protected OperatorExecutionOutput CreateSuccessOutput(object value, string dataType)
    {
        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Response"] = PlcOperatorParameterContract.FormatResponseValue(value),
            ["Value"] = value,
            ["DataType"] = dataType,
            ["Status"] = true,
            ["Timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
        });
    }

    protected static void AttachConnectionAuditInfo(OperatorExecutionOutput output, string connectionSource)
    {
        if (!output.IsSuccess)
            return;

        output.OutputData ??= new Dictionary<string, object>();
        output.OutputData["ConnectionSource"] = connectionSource;
    }

    protected OperatorExecutionOutput CreateFailureOutput(string errorMessage) =>
        OperatorExecutionOutput.Failure(errorMessage);

    // ─── 核心私有实现 ────────────────────────────────────────
    private async Task<TResult> ExecutePooledAsync<TResult>(
        string connectionKey,
        ResolvedPlcExecutionResource resource,
        Func<IPlcClient, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        var pool = Volatile.Read(ref _pool);
        return await pool.ExecuteExclusiveAsync(
            connectionKey,
            ct => ConnectNewClientAsync(
                connectionKey,
                () =>
                {
                    var client = CreateProtocolClient(resource);
                    ApplyProfileSettings(connectionKey, client, resource);
                    return client;
                },
                ct),
            async (client, ct) =>
            {
                ApplyProfileSettings(connectionKey, client, resource);
                var result = await operation(client, ct);
                if (!client.IsConnected)
                {
                    pool.Retire(connectionKey);
                }

                return result;
            },
            IsTransportFaultException,
            cancellationToken);
    }

    private async Task<ReadAttemptResult> ReadSingleAttemptAsync(
        IPlcClient client,
        string address,
        string normalizedDataType,
        int requestedLength,
        ushort protocolReadUnits,
        CancellationToken ct)
    {
        if (normalizedDataType == "String")
        {
            var stringResult = await client.ReadStringAsync(address, protocolReadUnits, ct);
            if (!stringResult.IsSuccess)
                return ReadAttemptResult.Failure($"读取失败: {stringResult.Message}");

            return ReadAttemptResult.Success(stringResult.Content ?? string.Empty);
        }

        var result = await client.ReadAsync(address, protocolReadUnits, ct);
        if (!result.IsSuccess || result.Content == null)
            return ReadAttemptResult.Failure($"读取失败: {result.Message}");

        var stride = IsBitAddress(address) ? 1 : NonBitBoolDecodeByteStride;
        var value = ConvertBytesToValue(client, result.Content, normalizedDataType, requestedLength, stride);
        return ReadAttemptResult.Success(value);
    }

    private async Task<OperatorExecutionOutput> ExecuteReadWithPollingAsync(
        string connectionKey,
        ResolvedPlcExecutionResource resource,
        string normalizedDataType,
        int requestedLength,
        ushort protocolReadUnits,
        string pollingCondition,
        string pollingValue,
        int timeoutMs,
        int intervalMs,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var readCount = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attemptRemainingMs = timeoutMs - (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue);
            if (attemptRemainingMs <= 0)
            {
                return CreateFailureOutput(
                    $"PLC_POLLING_TIMEOUT: 轮询等待超时，地址 '{resource.Address}' 在 {timeoutMs}ms 内未满足条件 ({pollingCondition} {pollingValue})。");
            }

            // 仅在真正读取 PLC 时短暂获取独占操作锁，并严格以剩余 PollingTimeout 预算约束单次读取
            ReadAttemptResult attempt;
            using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                attemptCts.CancelAfter(attemptRemainingMs);
                try
                {
                    attempt = await ExecutePooledAsync(
                        connectionKey,
                        resource,
                        (client, ct) => ReadSingleAttemptAsync(
                            client,
                            resource.Address,
                            normalizedDataType,
                            requestedLength,
                            protocolReadUnits,
                            ct),
                        attemptCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return CreateFailureOutput(
                        $"PLC_POLLING_TIMEOUT: 轮询等待超时，地址 '{resource.Address}' 在 {timeoutMs}ms 内未满足条件 ({pollingCondition} {pollingValue})。");
                }
            }

            if (attempt.IsSuccess)
            {
                readCount++;
                if (PlcOperatorParameterContract.EvaluatePollingCondition(
                        attempt.Value,
                        pollingCondition,
                        pollingValue))
                {
                    var output = CreateSuccessOutput(attempt.Value!, normalizedDataType);
                    output.OutputData ??= new Dictionary<string, object>();
                    output.OutputData["PollingReadCount"] = readCount;
                    output.OutputData["PollingElapsedMs"] = (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue);
                    output.OutputData["PollingMatched"] = true;
                    return output;
                }
            }
            else
            {
                Logger.LogWarning(
                    "[{Protocol}] 轮询读取失败 ({Address}): {Error}",
                    ProtocolLogTag, resource.Address, attempt.ErrorMessage);
            }

            var remainingMs = timeoutMs - (int)Math.Min(stopwatch.ElapsedMilliseconds, int.MaxValue);
            if (remainingMs <= 0)
            {
                return CreateFailureOutput(
                    $"PLC_POLLING_TIMEOUT: 轮询等待超时，地址 '{resource.Address}' 在 {timeoutMs}ms 内未满足条件 ({pollingCondition} {pollingValue})。");
            }

            // 休眠完全在连接操作锁外部执行，绝不饿死同 PLC 的并发读写与心跳
            await Task.Delay(Math.Min(intervalMs, remainingMs), cancellationToken);
        }
    }

    private async Task<OperatorExecutionOutput> ExecuteWriteOnClientAsync(
        IPlcClient client,
        string address,
        string normalizedDataType,
        object rawWriteValue,
        string displayWriteValue,
        CancellationToken ct)
    {
        if (normalizedDataType == "String")
        {
            var stringWriteResult = await client.WriteStringAsync(address, displayWriteValue, ct);
            if (!stringWriteResult.IsSuccess)
                return CreateFailureOutput($"写入失败: {stringWriteResult.Message}");

            return CreateSuccessOutput(displayWriteValue, normalizedDataType);
        }

        var bytes = ConvertValueToBytes(client, rawWriteValue, normalizedDataType);
        var result = await client.WriteAsync(address, bytes, ct);
        if (!result.IsSuccess)
            return CreateFailureOutput($"写入失败: {result.Message}");

        return CreateSuccessOutput(displayWriteValue, normalizedDataType);
    }

    private bool TryParseValidatedParameters(
        Operator @operator,
        out ParsedPlcParameters parsed,
        out string error)
    {
        parsed = default;

        if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
        {
            error = $"PLC_DUPLICATE_PARAMETER_CONFLICT: 参数名 '{duplicateParam}' 存在大小写重复冲突。";
            return false;
        }

        var profileId = GetCaseInsensitiveStringParam(@operator, "ProfileId", string.Empty);
        var address = GetCaseInsensitiveStringParam(@operator, "Address", string.Empty);
        var operationRaw = GetCaseInsensitiveStringParam(@operator, "Operation", "Read");

        if (!PlcOperatorParameterContract.TryNormalizeOperation(operationRaw, out var operation))
        {
            error = "PLC_OPERATION_INVALID: Operation must be Read or Write.";
            return false;
        }

        if (OperatorParameterValueSemantics.IsMissing(address))
        {
            error = "PLC_ADDRESS_REQUIRED: PLC地址不能为空。";
            return false;
        }

        var isRead = operation == "Read";
        var length = 1;
        var pollingMode = "None";
        var pollingCondition = "Equal";
        var pollingValue = "1";
        var pollingTimeoutMs = 30000;
        var pollingIntervalMs = 50;

        if (isRead)
        {
            if (!TryGetStrictIntParameter(
                    @operator,
                    "Length",
                    defaultValue: 1,
                    PlcOperatorParameterContract.MinReadLength,
                    PlcOperatorParameterContract.MaxReadLength,
                    out length,
                    out var lengthError))
            {
                error = $"PLC_LENGTH_INVALID: {lengthError}";
                return false;
            }

            var pollingModeRaw = GetCaseInsensitiveStringParam(@operator, "PollingMode", "None");
            if (!PlcOperatorParameterContract.TryNormalizePollingMode(pollingModeRaw, out pollingMode))
            {
                error = "PLC_POLLING_MODE_INVALID: PollingMode must be None or WaitForValue.";
                return false;
            }

            if (pollingMode == "WaitForValue")
            {
                var pollingConditionRaw = GetCaseInsensitiveStringParam(@operator, "PollingCondition", "Equal");
                if (!PlcOperatorParameterContract.TryNormalizePollingCondition(pollingConditionRaw, out pollingCondition))
                {
                    error = $"PLC_POLLING_CONDITION_INVALID: PollingCondition must be one of: {string.Join(", ", PlcOperatorParameterContract.SupportedPollingConditions)}.";
                    return false;
                }

                pollingValue = GetCaseInsensitiveStringParam(@operator, "PollingValue", "1");

                if (!TryGetStrictIntParameter(
                        @operator,
                        "PollingTimeout",
                        defaultValue: 30000,
                        PlcOperatorParameterContract.MinPollingTimeoutMs,
                        PlcOperatorParameterContract.MaxPollingTimeoutMs,
                        out pollingTimeoutMs,
                        out var timeoutError))
                {
                    error = $"PLC_POLLING_TIMEOUT_INVALID: {timeoutError}";
                    return false;
                }

                if (!TryGetStrictIntParameter(
                        @operator,
                        "PollingInterval",
                        defaultValue: 50,
                        PlcOperatorParameterContract.MinPollingIntervalMs,
                        PlcOperatorParameterContract.MaxPollingIntervalMs,
                        out pollingIntervalMs,
                        out var intervalError))
                {
                    error = $"PLC_POLLING_INTERVAL_INVALID: {intervalError}";
                    return false;
                }
            }
        }

        parsed = new ParsedPlcParameters(
            profileId,
            address.Trim(),
            operation,
            length,
            pollingMode,
            pollingCondition,
            pollingValue,
            pollingTimeoutMs,
            pollingIntervalMs);
        error = string.Empty;
        return true;
    }

    private static bool HasDuplicateCaseInsensitiveParameter(Operator @operator, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seen.Add(param.Name))
            {
                duplicateName = param.Name;
                return true;
            }
        }

        duplicateName = string.Empty;
        return false;
    }

    private static string GetCaseInsensitiveStringParam(Operator @operator, string name, string defaultValue)
    {
        var param = @operator.Parameters.FirstOrDefault(
            p => p?.Name != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value is null)
        {
            return defaultValue;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(param.Value);
        return unwrapped?.ToString() ?? defaultValue;
    }

    private bool TryResolveAndAuthorizeReadUnits(
        ResolvedPlcExecutionResource resource,
        string normalizedDataType,
        int requestedLength,
        out ushort protocolReadUnits,
        out string error)
    {
        protocolReadUnits = 0;

        if (normalizedDataType == "String")
        {
            if (IsBitAddress(resource.Address))
            {
                error = $"PLC_DATA_TYPE_MISMATCH: 位地址 '{resource.Address}' 不支持 String 读取。";
                return false;
            }

            if (UsesS7StringHeader && requestedLength > SiemensS7Client.MaxS7StringLength)
            {
                error = $"PLC_LENGTH_INVALID: S7 STRING 读取长度不能超过 {SiemensS7Client.MaxS7StringLength} 字节，实际值: {requestedLength}。";
                return false;
            }

            protocolReadUnits = (ushort)requestedLength;
        }
        else
        {
            if (IsBitAddress(resource.Address) && normalizedDataType is not ("Bit" or "Bool"))
            {
                error = $"PLC_DATA_TYPE_MISMATCH: 位地址 '{resource.Address}' 仅支持 Bit/Bool 类型读取，当前配置类型为 {normalizedDataType}。";
                return false;
            }

            protocolReadUnits = ResolveProtocolReadUnits(resource.Address, normalizedDataType, requestedLength);
        }

        var authorizedReadUnits = normalizedDataType == "String" && UsesS7StringHeader
            ? protocolReadUnits + 2
            : protocolReadUnits;
        if (authorizedReadUnits > resource.MaxElementCount)
        {
            error = $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 读取 '{resource.Address}' ({normalizedDataType} × {requestedLength}) 需要 {authorizedReadUnits} 个协议元素，超出 Profile 授权上限 {resource.MaxElementCount}。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private bool TryValidateAndPrepareWrite(
        ResolvedPlcExecutionResource resource,
        string normalizedDataType,
        object? rawWriteValue,
        out string displayWriteValue,
        out string error)
    {
        displayWriteValue = string.Empty;
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawWriteValue);
        if (unwrapped is null || (unwrapped is string s && OperatorParameterValueSemantics.IsMissing(s)))
        {
            error = "PLC_WRITE_VALUE_REQUIRED: 写入值不能为空。";
            return false;
        }

        var isBitAddress = IsBitAddress(resource.Address);
        if (isBitAddress && normalizedDataType is not ("Bit" or "Bool"))
        {
            error = $"PLC_DATA_TYPE_MISMATCH: 位地址 '{resource.Address}' 仅支持 Bit/Bool 写入，拒绝 {normalizedDataType}。";
            return false;
        }

        if (!isBitAddress && !AllowsSingleByteWriteOnNonBitAddress && normalizedDataType is "Bit" or "Bool" or "Byte")
        {
            error = $"PLC_DATA_TYPE_MISMATCH: 字地址 '{resource.Address}' 不支持直接写入单字节类型 {normalizedDataType}，请使用 Word/Int16 或位地址。";
            return false;
        }

        if (!isBitAddress && AllowsSingleByteWriteOnNonBitAddress && normalizedDataType is "Bit" or "Bool")
        {
            error = $"PLC_DATA_TYPE_MISMATCH: 非位地址 '{resource.Address}' 不支持直接写入 {normalizedDataType}，请使用带位偏移的地址。";
            return false;
        }

        if (normalizedDataType == "String")
        {
            displayWriteValue = PlcOperatorParameterContract.FormatScalarToString(unwrapped);
            if (OperatorParameterValueSemantics.IsMissing(displayWriteValue))
            {
                error = "PLC_WRITE_VALUE_REQUIRED: 写入值不能为空。";
                return false;
            }

            var asciiByteLen = Encoding.ASCII.GetByteCount(displayWriteValue);
            if (displayWriteValue.Any(static ch => ch > 0x7F))
            {
                error = "PLC_WRITE_VALUE_INVALID: PLC STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。";
                return false;
            }

            if (UsesS7StringHeader && asciiByteLen > SiemensS7Client.MaxS7StringLength)
            {
                error = $"PLC_WRITE_VALUE_INVALID: S7 STRING 写入长度不能超过 {SiemensS7Client.MaxS7StringLength} 字节，实际 {asciiByteLen} 字节。";
                return false;
            }

            // S7 STRING 在协议线上包含 2 字节头（MaxLength + CurrentLength）
            var requiredUnits = UsesS7StringHeader
                ? asciiByteLen + 2
                : Math.Max(1, (asciiByteLen + 1) / 2);
            if (requiredUnits > resource.MaxElementCount)
            {
                error = $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 写入字符串需要 {requiredUnits} 个元素，超出 Profile 授权上限 {resource.MaxElementCount}。";
                return false;
            }

            error = string.Empty;
            return true;
        }

        // 在建连前完成严格数值编码与范围/NaN/bool 校验，确保非法值零设备 IO 直接失败
        byte[] encodedPreview;
        try
        {
            var previewTransform = PlcClientFactory.ResolveByteTransform(resource.ByteOrder) ?? GetDefaultByteTransform();
            encodedPreview = PlcOperatorParameterContract.EncodeValue(previewTransform, unwrapped, normalizedDataType);
        }
        catch (Exception ex)
        {
            error = $"PLC_WRITE_VALUE_INVALID: {ex.Message}";
            return false;
        }

        var requiredWriteUnits = ResolveProtocolReadUnits(resource.Address, normalizedDataType, 1);
        if (requiredWriteUnits > resource.MaxElementCount || (!isBitAddress && encodedPreview.Length == 0))
        {
            error = $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: 写入 '{resource.Address}' ({normalizedDataType}) 需要 {requiredWriteUnits} 个元素，超出 Profile 授权上限 {resource.MaxElementCount}。";
            return false;
        }

        displayWriteValue = PlcOperatorParameterContract.FormatScalarToString(unwrapped);
        error = string.Empty;
        return true;
    }

    private object? ResolveWriteValue(Operator @operator, Dictionary<string, object>? inputs)
    {
        if (inputs is { Count: > 0 })
        {
            foreach (var key in new[] { "JudgmentValue", "Value", "Data" })
            {
                if (!inputs.TryGetValue(key, out var candidate) || candidate is null)
                    continue;

                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(candidate);
                if (unwrapped is null)
                    continue;

                if (unwrapped is string str && string.IsNullOrWhiteSpace(str))
                    continue;

                Logger.LogDebug("[{Protocol}] 从上游获取动态写入值: Key={Key}", ProtocolLogTag, key);
                return unwrapped;
            }
        }

        var staticParam = @operator.Parameters.FirstOrDefault(p => p.Name.Equals("WriteValue", StringComparison.OrdinalIgnoreCase));
        var staticRaw = staticParam?.GetValue() ?? staticParam?.Value;
        return staticRaw is null
            ? string.Empty
            : OperatorScalarInputHelper.UnwrapJsonScalar(staticRaw);
    }

    private static bool TryGetStrictIntParameter(
        Operator @operator,
        string parameterName,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string error)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(parameterName, StringComparison.OrdinalIgnoreCase));
        var rawParamValue = param?.GetValue() ?? param?.Value;
        if (rawParamValue is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawParamValue);
        if (unwrapped is null || (unwrapped is string s && string.IsNullOrWhiteSpace(s)))
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        return PlcOperatorParameterContract.TryParseStrictInt(unwrapped, parameterName, min, max, out value, out error);
    }

    private void ApplyProfileSettings(string connectionKey, IPlcClient client, ResolvedPlcExecutionResource resource)
    {
        client.ByteTransform = PlcClientFactory.ResolveByteTransform(resource.ByteOrder) ?? GetDefaultByteTransform();
        client.HeartbeatAddress = string.IsNullOrWhiteSpace(resource.HeartbeatAddress)
            ? null
            : resource.HeartbeatAddress.Trim();

        var intervalMs = resource.HeartbeatIntervalMs > 0
            ? Math.Clamp(resource.HeartbeatIntervalMs, 1000, 600000)
            : 0;
        HeartbeatSchedules.AddOrUpdate(
            connectionKey,
            _ => new HeartbeatSchedule(intervalMs, Environment.TickCount64),
            (_, existing) => existing with { IntervalMs = intervalMs });
    }

    private static async Task<IPlcClient> ConnectNewClientAsync(
        string connectionKey,
        Func<IPlcClient> factory,
        CancellationToken ct)
    {
        var client = factory();
        try
        {
            var connected = await client.ConnectAsync(ct);
            if (!connected)
            {
                throw new InvalidOperationException($"无法连接到PLC: {connectionKey}");
            }

            return client;
        }
        catch
        {
            await DisposeClientAsync(client);
            throw;
        }
    }

    private static KeyedConnectionPool<IPlcClient> CreatePool(
        int maxConnections,
        TimeSpan maxIdleAge,
        TimeProvider timeProvider) =>
        new(
            isAlive: static client => client.IsConnected,
            disposeConnection: DisposeClientAsync,
            maxConnections: maxConnections,
            maxIdleAge: maxIdleAge,
            timeProvider: timeProvider);

    private static async ValueTask DisposeClientAsync(IPlcClient client)
    {
        try
        {
            await client.DisconnectAsync();
        }
        catch
        {
        }

        try
        {
            client.Dispose();
        }
        catch
        {
        }
    }

    private static bool IsTransportFaultException(Exception ex) =>
        ex is IOException or SocketException or TimeoutException or OperationCanceledException;

    private static async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        _heartbeatLogger?.LogInformation("[Heartbeat] PLC 后台心跳巡检已启动");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ComputeNextHeartbeatDelayMs(), ct);
                await ProbePooledConnectionsOnceAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeatLogger?.LogError(ex, "[Heartbeat] PLC 心跳巡检异常");
            }
        }

        _heartbeatLogger?.LogInformation("[Heartbeat] PLC 后台心跳巡检已停止");
    }

    internal static int ComputeNextHeartbeatDelayMs()
    {
        const int minDelayMs = 250;
        var nowTicks = Environment.TickCount64;
        var nextDelayMs = DefaultHeartbeatIntervalMs;
        foreach (var schedule in HeartbeatSchedules.Values)
        {
            if (schedule.IntervalMs <= 0)
            {
                continue;
            }

            var remainingMs = schedule.IntervalMs - (nowTicks - schedule.LastProbeTickMs);
            var boundedRemaining = (int)Math.Clamp(remainingMs, minDelayMs, DefaultHeartbeatIntervalMs);
            if (boundedRemaining < nextDelayMs)
            {
                nextDelayMs = boundedRemaining;
            }
        }

        return nextDelayMs;
    }

    private static async Task ProbePooledConnectionsOnceAsync(CancellationToken ct)
    {
        var pool = Volatile.Read(ref _pool);
        pool.SweepIdle();
        var activeKeys = pool.GetActiveKeys();
        if (activeKeys.Count == 0)
            return;

        await Parallel.ForEachAsync(
            activeKeys,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxHeartbeatConcurrency,
                CancellationToken = ct
            },
            async (key, token) =>
            {
                var nowTicks = Environment.TickCount64;
                if (HeartbeatSchedules.TryGetValue(key, out var schedule))
                {
                    if (schedule.IntervalMs <= 0 || nowTicks - schedule.LastProbeTickMs < schedule.IntervalMs)
                    {
                        return;
                    }

                    HeartbeatSchedules[key] = schedule with { LastProbeTickMs = nowTicks };
                }

                try
                {
                    await pool.TryExecuteExclusiveIfPresentAsync(
                        key,
                        async (client, innerCt) =>
                        {
                            using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(innerCt);
                            pingCts.CancelAfter(HeartbeatPingTimeoutMs);
                            bool alive;
                            try
                            {
                                alive = await client.PingAsync(pingCts.Token);
                            }
                            catch (OperationCanceledException) when (!innerCt.IsCancellationRequested)
                            {
                                // PingAsync 超时可能导致底层物理连接已断开，按真实连接状态决定是否退池
                                alive = client.IsConnected;
                            }
                            catch
                            {
                                alive = false;
                            }

                            if (!alive || !client.IsConnected)
                            {
                                pool.Retire(key);
                            }
                        },
                        TimeSpan.FromMilliseconds(200),
                        token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _heartbeatLogger?.LogDebug(ex, "[Heartbeat] 探测连接 {Key} 失败", key);
                }
            });
    }

    private readonly record struct ParsedPlcParameters(
        string ProfileId,
        string Address,
        string Operation,
        int Length,
        string PollingMode,
        string PollingCondition,
        string PollingValue,
        int PollingTimeoutMs,
        int PollingIntervalMs)
    {
        public bool IsRead => Operation == "Read";
        public bool IsWaitForValue => PollingMode == "WaitForValue";
    }

    private readonly record struct HeartbeatSchedule(int IntervalMs, long LastProbeTickMs);

    private readonly record struct ReadAttemptResult(bool IsSuccess, object? Value, string? ErrorMessage)
    {
        public static ReadAttemptResult Success(object value) => new(true, value, null);
        public static ReadAttemptResult Failure(string error) => new(false, null, error);
    }
}
