using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Interfaces;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using NModbus;
using NModbus.IO;

namespace ClearVision.Product.Infrastructure.Operators;

internal sealed class ModbusTcpConnection(TcpClient client, IModbusMaster master) : IDisposable
{
    private readonly TcpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private int _disposed;

    public IModbusMaster Master { get; } = master ?? throw new ArgumentNullException(nameof(master));

    public bool IsConnected
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0 || !_client.Connected) return false;
            try { var s = _client.Client; return s != null && !(s.Poll(0, SelectMode.SelectRead) && s.Available == 0); }
            catch { return false; }
        }
    }

    public void ApplyTimeouts(int timeoutMs)
    {
        _client.ReceiveTimeout = _client.SendTimeout = timeoutMs;
        if (Master.Transport == null) return;
        Master.Transport.ReadTimeout = Master.Transport.WriteTimeout = timeoutMs;
        if (Master.Transport is ModbusTransport t) { t.Retries = 0; t.SlaveBusyUsesRetryCount = true; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Master.Dispose(); } catch { }
        try { _client.Close(); _client.Dispose(); } catch { }
    }
}

[OperatorMeta(
    DisplayName = "Modbus TCP通信",
    Description = "通过受服务器 PLC Profile 管控的 Modbus TCP 异步读写线圈、离散输入与多类型寄存器。",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "modbus",
    Keywords = new[] { "Modbus", "PLC", "Communication", "Register", "TCP", "Industrial", "Modbus通信", "Modbus Communication" },
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "基于 KeyedConnectionPool 统一连接池与 IByteTransform 字节序编解码的异步 Modbus TCP 通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + KeyedConnectionPool<ModbusTcpConnection> + NModbus 异步主站 API + IByteTransform",
    ImplementationStrategy = "拦截裸 IpAddress/Port/SlaveId 与退役 RTU 参数，通过服务端 ProfileId 解析端点、UnitId、DataType 与 ByteOrder；依托大小写不敏感池键 MODBUS:{host}:{port} 的 KeyedConnectionPool 串行复用连接，对超过单帧协议上限（读 125 寄存器 / 2000 线圈，写 123 寄存器 / 1968 线圈）的批量请求自动分帧拆包收发并按完整数据体统一解码，单次链接超时令牌覆盖等锁/建连/异步收发并传播外部取消，从站 SlaveException 保留健康连接不退池。",
    TimeComplexity = "O(N)，N 为读写线圈或寄存器数量（超单帧自动分片）",
    TypicalLatency = "局域网连接复用后通常 1~10 ms",
    SpaceComplexity = "O(N) 帧载荷，共享上限 32 条连接并按 10 分钟空闲自动回收",
    SuitableUseCases = new[] { "与支持标准 Modbus TCP 的 PLC、IO 模块、温控器或智能仪表读写线圈、离散输入与 16/32/64 位寄存器。", "通过上游 JudgmentValue/Value/Data 动态回写检测判定、整数或 IEEE754 浮点数。" },
    UnsuitableUseCases = new[] { "串口 RS-485 Modbus RTU 通信（显式拒绝 RTU 并返回 MODBUS_RTU_UNSUPPORTED）。" },
    KnownLimitations = new[] { "单帧协议请求上限为读 2000 线圈 / 125 寄存器、写 1968 线圈 / 123 寄存器（超限时算子自动分帧拆包，总体受 Profile MaxElementCount 与 0..65535 地址边界约束）；WriteSingle 不支持多寄存器类型。", "网络 IO/Socket/超时故障自动退役连接，从站业务异常码 (SlaveException) 复用现有连接。" },
    Dependencies = new[] { "NModbus" }
)]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs")]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcProfile, ReasonCode = "MODBUS_PLC_PROFILE_REQUIRED")]
[OperatorParameterRule("RegisterAddress", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcAddress, ReasonCode = "MODBUS_REGISTER_ADDRESS_REQUIRED")]
[OperatorParameterRule("FunctionCode", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "MODBUS_FUNCTION_CODE_REQUIRED")]
[OperatorParameterRule("RegisterCount", EnabledWhenAny = new[] { "FunctionCode==ReadCoils", "FunctionCode==ReadDiscreteInputs", "FunctionCode==ReadHolding", "FunctionCode==ReadInputRegisters" }, HiddenWhenAny = new[] { "FunctionCode==WriteSingle", "FunctionCode==WriteMultiple" }, IgnoredWhenAny = new[] { "FunctionCode==WriteSingle", "FunctionCode==WriteMultiple" }, ReasonCode = "MODBUS_REGISTER_COUNT_ONLY_FOR_READ")]
[OperatorParameterRule("WriteValue", RequiredWhenAny = new[] { "FunctionCode==WriteSingle", "FunctionCode==WriteMultiple" }, EnabledWhenAny = new[] { "FunctionCode==WriteSingle", "FunctionCode==WriteMultiple" }, HiddenWhenAny = new[] { "FunctionCode==ReadCoils", "FunctionCode==ReadDiscreteInputs", "FunctionCode==ReadHolding", "FunctionCode==ReadInputRegisters" }, IgnoredWhenAny = new[] { "FunctionCode==ReadCoils", "FunctionCode==ReadDiscreteInputs", "FunctionCode==ReadHolding", "FunctionCode==ReadInputRegisters" }, ReasonCode = "MODBUS_WRITE_VALUE_ONLY_FOR_WRITE")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "写功能码下可选的上游动态写入值（按 JudgmentValue > Value > Data 顺序读取，非空时覆盖静态 WriteValue）。")]
[OutputPort("Response", "响应", PortDataType.String, Description = "读取功能码按 Profile DataType 与 ByteOrder 解码后的文本结果，或写入成功摘要文本。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次 Modbus TCP 事务执行成功时输出 true（失败时算子直接返回失败状态）。")]
[OutputPort("Value", "解析值", PortDataType.Any, Description = "读取功能码解码后的强类型值或数组；写入功能码下为写入后的值或数组。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的 Modbus TCP 设备 Profile 标识（必填，绑定目标 IP、端口、从站号、字节序及寄存器权限）。")]
[OperatorParam("RegisterAddress", "Register Address", "int", DefaultValue = 0, Min = 0, Max = 65535, Description = "零基起始线圈或寄存器地址（0~65535），须在所选 Profile 授权范围内。")]
[OperatorParam("RegisterCount", "Register Count", "int", DefaultValue = 1, Min = 1, Max = 65535, Description = "读功能码连续读取的元素数量（1~65535，超过单帧 2000 线圈 / 125 寄存器时自动分帧读取，且受 Profile MaxElementCount 与 65535 地址边界限制）。")]
[OperatorParam("FunctionCode", "Function Code", "enum", DefaultValue = "ReadHolding", Options = new[] { "ReadHolding|读取保持寄存器(03)", "ReadInputRegisters|读取输入寄存器(04)", "ReadCoils|读取线圈(01)", "ReadDiscreteInputs|读取离散输入(02)", "WriteSingle|写单个值(线圈05/寄存器06)", "WriteMultiple|写多个值(线圈15/寄存器16)" }, Description = "Modbus TCP 功能码操作类型：支持 01/02/03/04 读取及 05/06/15/16 写入。")]
[OperatorParam("WriteValue", "Write Value", "string", DefaultValue = "", Description = "写操作静态值；多值以英文逗号分隔，按绑定 DataType 与 Profile ByteOrder 编码。")]
[OperatorParam("TimeoutMs", "Timeout (ms)", "int", DefaultValue = 5000, Min = 100, Max = 60000, Description = "等锁、建连与单次 Modbus 事务的总超时时间（毫秒，范围 100~60000）。")]
public class ModbusCommunicationOperator : OperatorBase
{
    private const int DefaultTimeoutMs = 5000, MinTimeoutMs = 100, MaxTimeoutMs = 60000;
    private const int MaxReadRegisters = 125, MaxReadCoils = 2000, MaxWriteRegisters = 123, MaxWriteCoils = 1968;
    private static readonly IModbusFactory ModbusFactory = new ModbusFactory();

    private static readonly KeyedConnectionPool<ModbusTcpConnection> SharedConnectionPool = new(
        static conn => conn.IsConnected,
        static conn => { conn.Dispose(); return ValueTask.CompletedTask; },
        maxConnections: 32,
        maxIdleAge: TimeSpan.FromMinutes(10));

    private static readonly string[] ModbusReadFunctions = ["ReadHolding", "ReadInputRegisters", "ReadCoils", "ReadDiscreteInputs"];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ModbusHeartbeatSchedule> HeartbeatSchedules =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly object HeartbeatGate = new();
    private static CancellationTokenSource? _heartbeatCts;
    private static Task? _heartbeatTask;
    private static ILogger? _heartbeatLogger;

    private static readonly Timer IdleSweepTimer = CreateIdleSweepTimer();

    private readonly IExecutionResourceProfileResolver _resolver;
    private readonly Func<ModbusDispatchRequest, CancellationToken, Task<ModbusExecutionResult>>? _dispatchOverride;
    private readonly KeyedConnectionPool<ModbusTcpConnection> _connectionPool;

    public ModbusCommunicationOperator(ILogger<ModbusCommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance) { }

    public ModbusCommunicationOperator(ILogger<ModbusCommunicationOperator> logger, IExecutionResourceProfileResolver executionResourceProfileResolver)
        : this(logger, executionResourceProfileResolver, null, null) { }

    internal ModbusCommunicationOperator(
        ILogger<ModbusCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        Func<ModbusDispatchRequest, CancellationToken, Task<ModbusExecutionResult>>? dispatchOverride = null,
        KeyedConnectionPool<ModbusTcpConnection>? connectionPoolOverride = null)
        : base(logger)
    {
        _resolver = executionResourceProfileResolver ?? throw new ArgumentNullException(nameof(executionResourceProfileResolver));
        _dispatchOverride = dispatchOverride;
        _connectionPool = connectionPoolOverride ?? SharedConnectionPool;
    }

    public override OperatorType OperatorType => OperatorType.ModbusCommunication;
    public static void ClearConnectionPool()
    {
        HeartbeatSchedules.Clear();
        StopHeartbeat();
        SharedConnectionPool.InvalidateAll();
    }
    public static IReadOnlyDictionary<string, bool> GetConnectionStateSnapshot() => SharedConnectionPool.GetConnectionStateSnapshot();
    internal static string BuildConnectionKey(string host, int port) => $"MODBUS:{host.Trim().ToLowerInvariant()}:{port}";

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, ["Data"], out var portError))
            return OperatorExecutionOutput.Failure(portError);
        if (!TryResolvePlan(@operator, inputs, requireWriteValue: true, out var plan, out var error))
            return OperatorExecutionOutput.Failure(error);

        if (_dispatchOverride != null)
        {
            var overridden = await _dispatchOverride(
                new ModbusDispatchRequest(plan!.Host, plan.Port, plan.UnitId, plan.FunctionCode, plan.StartAddress,
                    plan.RequestedCount, plan.DataType, plan.ByteOrder, plan.WriteInput, plan.TimeoutMs),
                cancellationToken);
            return CreateSuccessOutput(overridden);
        }

        var key = BuildConnectionKey(plan!.Host, plan.Port);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(plan.TimeoutMs);

        try
        {
            var result = await _connectionPool.ExecuteExclusiveAsync(
                key,
                ct => CreateTcpConnectionAsync(plan.Host, plan.Port, plan.TimeoutMs, ct),
                (conn, ct) => ExecuteModbusAsync(conn, plan, ct),
                ShouldRetireOnException,
                timeoutCts.Token);
            if (ReferenceEquals(_connectionPool, SharedConnectionPool) &&
                plan.HeartbeatIntervalMs > 0 &&
                plan.HeartbeatFunctionCode != null)
            {
                RegisterHeartbeat(key, plan);
            }

            return CreateSuccessOutput(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return OperatorExecutionOutput.Failure($"MODBUS_TIMEOUT: Modbus TCP operation timed out after {plan.TimeoutMs}ms."); }
        catch (Exception ex) when (IsTimeoutException(ex))
        {
            Logger.LogWarning(ex, "Modbus TCP operation timed out on {Key} after {TimeoutMs}ms", key, plan.TimeoutMs);
            return OperatorExecutionOutput.Failure($"MODBUS_TIMEOUT: Modbus TCP operation timed out after {plan.TimeoutMs}ms.");
        }
        catch (SlaveException ex)
        {
            Logger.LogWarning(ex, "Modbus slave exception on {Key} (UnitId={UnitId}, Code=0x{Code:X2})", key, plan.UnitId, ex.SlaveExceptionCode);
            return OperatorExecutionOutput.Failure($"MODBUS_SLAVE_EXCEPTION: Slave {plan.UnitId} returned exception 0x{ex.SlaveExceptionCode:X2} for function 0x{ex.FunctionCode:X2}: {ex.Message}");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Modbus TCP communication failed on {Key}", key);
            return OperatorExecutionOutput.Failure($"MODBUS_COMMUNICATION_FAILED: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        TryResolvePlan(@operator, null, false, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    private static OperatorExecutionOutput CreateSuccessOutput(ModbusExecutionResult result) =>
        OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Response"] = result.Response, ["Status"] = true, ["Value"] = result.Value });

    private static async Task<ModbusExecutionResult> ExecuteModbusAsync(ModbusTcpConnection conn, ExecutionPlan plan, CancellationToken ct)
    {
        conn.ApplyTimeouts(plan.TimeoutMs);
        var (m, uid) = (conn.Master, (byte)plan.UnitId);
        return plan.FunctionCode switch
        {
            "ReadCoils" => FormatCoils(await ReadCoilsChunkedAsync(m, uid, plan.StartAddress, plan.ReadPointCount, isDiscreteInput: false, ct)),
            "ReadDiscreteInputs" => FormatCoils(await ReadCoilsChunkedAsync(m, uid, plan.StartAddress, plan.ReadPointCount, isDiscreteInput: true, ct)),
            "ReadHolding" => DecodeRegisters(await ReadRegistersChunkedAsync(m, uid, plan.StartAddress, plan.ReadPointCount, isInputRegister: false, ct), plan.DataType, plan.ByteOrder),
            "ReadInputRegisters" => DecodeRegisters(await ReadRegistersChunkedAsync(m, uid, plan.StartAddress, plan.ReadPointCount, isInputRegister: true, ct), plan.DataType, plan.ByteOrder),
            "WriteSingle" => await WriteAsync(m, uid, plan.StartAddress, plan.WritePayload!, true, ct),
            "WriteMultiple" => await WriteAsync(m, uid, plan.StartAddress, plan.WritePayload!, false, ct),
            _ => throw new InvalidOperationException($"Unsupported Modbus function code: {plan.FunctionCode}")
        };
    }

    private static async Task<bool[]> ReadCoilsChunkedAsync(
        IModbusMaster master,
        byte unitId,
        ushort startAddress,
        ushort totalCount,
        bool isDiscreteInput,
        CancellationToken ct)
    {
        if (totalCount <= MaxReadCoils)
        {
            return isDiscreteInput
                ? await AwaitWithObservedCancellationAsync(master.ReadInputsAsync(unitId, startAddress, totalCount), ct)
                : await AwaitWithObservedCancellationAsync(master.ReadCoilsAsync(unitId, startAddress, totalCount), ct);
        }

        var result = new bool[totalCount];
        var offset = 0;
        while (offset < totalCount)
        {
            ct.ThrowIfCancellationRequested();
            var chunkCount = (ushort)Math.Min(MaxReadCoils, totalCount - offset);
            var chunkAddress = checked((ushort)(startAddress + offset));
            var chunk = isDiscreteInput
                ? await AwaitWithObservedCancellationAsync(master.ReadInputsAsync(unitId, chunkAddress, chunkCount), ct)
                : await AwaitWithObservedCancellationAsync(master.ReadCoilsAsync(unitId, chunkAddress, chunkCount), ct);
            Array.Copy(chunk, 0, result, offset, chunkCount);
            offset += chunkCount;
        }

        return result;
    }

    private static async Task<ushort[]> ReadRegistersChunkedAsync(
        IModbusMaster master,
        byte unitId,
        ushort startAddress,
        ushort totalCount,
        bool isInputRegister,
        CancellationToken ct)
    {
        if (totalCount <= MaxReadRegisters)
        {
            return isInputRegister
                ? await AwaitWithObservedCancellationAsync(master.ReadInputRegistersAsync(unitId, startAddress, totalCount), ct)
                : await AwaitWithObservedCancellationAsync(master.ReadHoldingRegistersAsync(unitId, startAddress, totalCount), ct);
        }

        var result = new ushort[totalCount];
        var offset = 0;
        while (offset < totalCount)
        {
            ct.ThrowIfCancellationRequested();
            var chunkCount = (ushort)Math.Min(MaxReadRegisters, totalCount - offset);
            var chunkAddress = checked((ushort)(startAddress + offset));
            var chunk = isInputRegister
                ? await AwaitWithObservedCancellationAsync(master.ReadInputRegistersAsync(unitId, chunkAddress, chunkCount), ct)
                : await AwaitWithObservedCancellationAsync(master.ReadHoldingRegistersAsync(unitId, chunkAddress, chunkCount), ct);
            Array.Copy(chunk, 0, result, offset, chunkCount);
            offset += chunkCount;
        }

        return result;
    }

    private static async Task<T> AwaitWithObservedCancellationAsync<T>(Task<T> task, CancellationToken ct)
    {
        try
        {
            return await task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
    }

    private static async Task AwaitWithObservedCancellationAsync(Task task, CancellationToken ct)
    {
        try
        {
            await task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
    }

    private static ModbusExecutionResult FormatCoils(bool[] bits) => new(string.Join(", ", bits), bits.Length == 1 ? bits[0] : bits);

    private static async Task<ModbusExecutionResult> WriteAsync(IModbusMaster m, byte uid, ushort addr, WritePayload p, bool isSingle, CancellationToken ct)
    {
        if (isSingle && p.Coils != null)
        {
            await AwaitWithObservedCancellationAsync(m.WriteSingleCoilAsync(uid, addr, p.Coils[0]), ct);
        }
        else if (isSingle)
        {
            await AwaitWithObservedCancellationAsync(m.WriteSingleRegisterAsync(uid, addr, p.Registers![0]), ct);
        }
        else if (p.Coils != null)
        {
            var offset = 0;
            while (offset < p.Coils.Length)
            {
                ct.ThrowIfCancellationRequested();
                var chunkCount = Math.Min(MaxWriteCoils, p.Coils.Length - offset);
                var chunk = chunkCount == p.Coils.Length && offset == 0
                    ? p.Coils
                    : p.Coils.AsSpan(offset, chunkCount).ToArray();
                await AwaitWithObservedCancellationAsync(
                    m.WriteMultipleCoilsAsync(uid, checked((ushort)(addr + offset)), chunk),
                    ct);
                offset += chunkCount;
            }
        }
        else
        {
            var regs = p.Registers!;
            var offset = 0;
            while (offset < regs.Length)
            {
                ct.ThrowIfCancellationRequested();
                var chunkCount = Math.Min(MaxWriteRegisters, regs.Length - offset);
                var chunk = chunkCount == regs.Length && offset == 0
                    ? regs
                    : regs.AsSpan(offset, chunkCount).ToArray();
                await AwaitWithObservedCancellationAsync(
                    m.WriteMultipleRegistersAsync(uid, checked((ushort)(addr + offset)), chunk),
                    ct);
                offset += chunkCount;
            }
        }

        return new(p.Summary, p.Value);
    }

    private static async Task<ModbusTcpConnection> CreateTcpConnectionAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true, ReceiveTimeout = timeoutMs, SendTimeout = timeoutMs };
        try
        {
            await client.ConnectAsync(host, port, ct);
            var conn = new ModbusTcpConnection(client, ModbusFactory.CreateMaster(client));
            conn.ApplyTimeouts(timeoutMs);
            return conn;
        }
        catch { client.Dispose(); throw; }
    }

    private static bool ShouldRetireOnException(Exception ex) => ex switch
    {
        SlaveException => false,
        IOException or SocketException or ObjectDisposedException or TimeoutException or OperationCanceledException => true,
        _ when ex.InnerException is IOException or SocketException or ObjectDisposedException or TimeoutException or OperationCanceledException => true,
        _ => IsTimeoutException(ex)
    };

    private static bool IsTimeoutException(Exception? ex)
    {
        while (ex != null)
        {
            if (ex is TimeoutException)
            {
                return true;
            }

            if (ex is SocketException socketEx && socketEx.SocketErrorCode == SocketError.TimedOut)
            {
                return true;
            }

            if (ex is AggregateException aggregateEx)
            {
                foreach (var inner in aggregateEx.InnerExceptions)
                {
                    if (IsTimeoutException(inner))
                    {
                        return true;
                    }
                }

                return false;
            }

            ex = ex.InnerException;
        }

        return false;
    }

    private bool TryResolvePlan(Operator @operator, Dictionary<string, object>? inputs, bool requireWriteValue, out ExecutionPlan? plan, out string error)
    {
        plan = null;
        error = string.Empty;

        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(p?.Name) && !seenParams.Add(p.Name))
            {
                return Fail(out error, $"MODBUS_DUPLICATE_PARAMETER_CONFLICT: Duplicate case-insensitive parameter '{p.Name}'.");
            }
        }

        var protocol = OperatorEnumOptionHelper.StripLabel(GetCaseInsensitiveStringParam(@operator, "Protocol", "TCP"));
        if (!protocol.Equals("TCP", StringComparison.OrdinalIgnoreCase))
            return Fail(out error, protocol.Equals("RTU", StringComparison.OrdinalIgnoreCase)
                ? "MODBUS_RTU_UNSUPPORTED: Modbus RTU is not supported by this package operator."
                : "MODBUS_PROTOCOL_UNSUPPORTED: ModbusCommunication only supports TCP.");

        var forbidden = @operator.Parameters.FirstOrDefault(p =>
            p.Name.Equals("IpAddress", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("Port", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("SlaveId", StringComparison.OrdinalIgnoreCase))?.Name;
        if (forbidden != null) return Fail(out error, $"PLC_RAW_TARGET_FORBIDDEN: {forbidden} cannot grant execution authority; use ProfileId and an allow-listed RegisterAddress/FunctionCode binding.");

        var rawFc = GetCaseInsensitiveStringParam(@operator, "FunctionCode", "ReadHolding");
        var fc = OperatorEnumOptionHelper.StripLabel(rawFc).ToUpperInvariant() switch
        {
            "READCOILS" => "ReadCoils", "READDISCRETEINPUTS" => "ReadDiscreteInputs", "READHOLDING" => "ReadHolding",
            "READINPUTREGISTERS" => "ReadInputRegisters", "WRITESINGLE" => "WriteSingle", "WRITEMULTIPLE" => "WriteMultiple",
            _ => string.Empty
        };
        if (fc.Length == 0) return Fail(out error, $"MODBUS_FUNCTION_CODE_INVALID: Unsupported FunctionCode '{rawFc}'.");
        if (!TryReadStrictIntParameter(@operator, "RegisterAddress", 0, out var address, out error)) return false;
        if (address is < 0 or > ushort.MaxValue) return Fail(out error, $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: RegisterAddress must be between 0 and 65535 (actual: {address}).");
        if (!TryReadStrictIntParameter(@operator, "TimeoutMs", DefaultTimeoutMs, out var timeoutMs, out error)) return false;
        if (timeoutMs is < MinTimeoutMs or > MaxTimeoutMs) return Fail(out error, $"MODBUS_TIMEOUT_OUT_OF_RANGE: TimeoutMs must be between {MinTimeoutMs} and {MaxTimeoutMs} (actual: {timeoutMs}).");

        var isWrite = fc is "WriteSingle" or "WriteMultiple";
        var isBitRead = fc is "ReadCoils" or "ReadDiscreteInputs";
        var requestedCount = 1;
        object? writeInput = isWrite ? ResolveWriteInput(@operator, inputs) : null;
        int authCount;
        if (isWrite)
        {
            if (writeInput == null && requireWriteValue) return Fail(out error, "MODBUS_WRITE_VALUE_REQUIRED: WriteValue or upstream JudgmentValue/Value/Data is required.");
            // 先按最小 1 元素解析 Profile 以获知真实 DataType（支持含逗号的 String 载荷不被误拆）
            authCount = 1;
        }
        else
        {
            if (!TryReadStrictIntParameter(@operator, "RegisterCount", 1, out requestedCount, out error)) return false;
            var maxCount = ushort.MaxValue;
            if (requestedCount < 1 || requestedCount > maxCount) return Fail(out error, $"MODBUS_REGISTER_COUNT_OUT_OF_RANGE: RegisterCount for {fc} must be between 1 and {maxCount} (actual: {requestedCount}).");
            authCount = requestedCount;
        }

        var profileId = GetCaseInsensitiveStringParam(@operator, "ProfileId", string.Empty);
        var resolution = _resolver.ResolvePlc(profileId,
            new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, address.ToString(CultureInfo.InvariantCulture), fc, authCount));
        if (!resolution.Resolved || resolution.Resource == null) return Fail(out error, $"{resolution.Code}: {resolution.Message}");

        var res = resolution.Resource;
        if (isWrite && fc == "WriteMultiple" && writeInput != null && res.DataType != "String")
        {
            var writeElemCount = EstimateWriteElementCount(writeInput);
            if (writeElemCount < 1) return Fail(out error, "MODBUS_WRITE_VALUE_REQUIRED: WriteMultiple requires at least one value.");
            var writeResolution = _resolver.ResolvePlc(profileId,
                new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, address.ToString(CultureInfo.InvariantCulture), fc, writeElemCount));
            if (!writeResolution.Resolved || writeResolution.Resource == null) return Fail(out error, $"{writeResolution.Code}: {writeResolution.Message}");
            res = writeResolution.Resource;
        }

        var startAddress = ushort.Parse(res.Address, CultureInfo.InvariantCulture);
        ushort readPoints = 0;
        WritePayload? writePayload = null;
        if (isWrite)
        {
            if (writeInput != null && !TryBuildWritePayload(res.Operation, startAddress, res.DataType, res.ByteOrder, res.MaxElementCount, writeInput, out writePayload, out error)) return false;
        }
        else
        {
            var totalPoints = isBitRead ? (long)requestedCount : (long)requestedCount * GetRegistersPerElement(res.DataType);
            if (totalPoints > res.MaxElementCount)
                return Fail(out error, $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: Reading {requestedCount} element(s) of {res.DataType} requires {totalPoints} point(s), exceeding MaxElementCount {res.MaxElementCount}.");
            if (totalPoints < 1 || totalPoints > ushort.MaxValue) return Fail(out error, $"MODBUS_REGISTER_COUNT_OUT_OF_RANGE: Reading {requestedCount} element(s) of {res.DataType} requires {totalPoints} point(s), exceeding limit {ushort.MaxValue}.");
            if (startAddress + totalPoints > 65536) return Fail(out error, $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: Address {startAddress} + {totalPoints} exceeds 65535.");
            readPoints = (ushort)totalPoints;
        }

        ushort? heartbeatAddress = null;
        string? heartbeatFunctionCode = null;
        var heartbeatIntervalMs = 0;
        if (ReferenceEquals(_connectionPool, SharedConnectionPool) &&
            res.HeartbeatIntervalMs > 0 &&
            !string.IsNullOrWhiteSpace(res.HeartbeatAddress) &&
            ushort.TryParse(res.HeartbeatAddress.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedHbAddr))
        {
            var hbAddrText = parsedHbAddr.ToString(CultureInfo.InvariantCulture);
            foreach (var candidateFc in ModbusReadFunctions)
            {
                var hbResolution = _resolver.ResolvePlc(
                    profileId,
                    new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, hbAddrText, candidateFc, 1));
                if (hbResolution.Resolved && hbResolution.Resource != null)
                {
                    heartbeatAddress = parsedHbAddr;
                    heartbeatFunctionCode = candidateFc;
                    heartbeatIntervalMs = Math.Clamp(res.HeartbeatIntervalMs, 1000, 600000);
                    break;
                }
            }
        }

        plan = new(res.Host, res.Port, res.UnitId, res.Operation, startAddress, requestedCount, readPoints, res.DataType, res.ByteOrder, timeoutMs, writeInput, writePayload, heartbeatAddress, heartbeatFunctionCode, heartbeatIntervalMs);
        return true;
    }

    private object? ResolveWriteInput(Operator @operator, Dictionary<string, object>? inputs)
    {
        if (inputs is { Count: > 0 })
        {
            foreach (var key in new[] { "JudgmentValue", "Value", "Data" })
            {
                if (!inputs.TryGetValue(key, out var raw) || raw == null) continue;
                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
                if (unwrapped == null || (unwrapped is string s && string.IsNullOrWhiteSpace(s))) continue;
                Logger.LogDebug("Modbus using upstream dynamic write value: Key={Key}", key);
                return unwrapped;
            }
        }
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals("WriteValue", StringComparison.OrdinalIgnoreCase));
        var staticVal = param?.Value != null ? OperatorScalarInputHelper.UnwrapJsonScalar(param.Value) : null;
        return staticVal is string text && string.IsNullOrWhiteSpace(text) ? null : staticVal;
    }

    private static int EstimateWriteElementCount(object writeInput) => writeInput switch
    {
        string s => string.IsNullOrWhiteSpace(s) ? 0 : s.Split(',', StringSplitOptions.TrimEntries).Length,
        IEnumerable list => list.Cast<object?>().Count(),
        _ => 1
    };

    private static IByteTransform ResolveByteTransform(string byteOrder) => (byteOrder ?? string.Empty).Trim().ToUpperInvariant() switch
    {
        "BADC" => WordSwappedLittleEndianTransform.Instance,
        "CDAB" => WordSwappedBigEndianTransform.Instance,
        "DCBA" or "LITTLEENDIAN" => LittleEndianTransform.Instance,
        _ => BigEndianTransform.Instance
    };

    private static int GetRegistersPerElement(string dataType) => dataType switch
    {
        "DWord" or "Int32" or "Float" => 2,
        "LWord" or "Int64" or "Double" => 4,
        _ => 1
    };

    private static ModbusExecutionResult DecodeRegisters(ushort[] registers, string dataType, string byteOrder)
    {
        var raw = new byte[registers.Length * 2];
        for (var i = 0; i < registers.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(i * 2, 2), registers[i]);

        var t = ResolveByteTransform(byteOrder);
        return dataType switch
        {
            "Bool" or "Bit" => FormatRead(registers.Select(r => r != 0).ToArray(), static v => v.ToString()),
            "Byte" => FormatRead(registers.Select(r => (byte)(r & 0xFF)).ToArray(), static v => v.ToString(CultureInfo.InvariantCulture)),
            "Int16" => FormatRead(DecodeSlice(raw, 2, t.ToInt16), static v => v.ToString(CultureInfo.InvariantCulture)),
            "DWord" => FormatRead(DecodeSlice(raw, 4, t.ToUInt32), static v => v.ToString(CultureInfo.InvariantCulture)),
            "Int32" => FormatRead(DecodeSlice(raw, 4, t.ToInt32), static v => v.ToString(CultureInfo.InvariantCulture)),
            "Float" => FormatRead(DecodeSlice(raw, 4, t.ToFloat), static v => v.ToString(CultureInfo.InvariantCulture)),
            "LWord" => FormatRead(DecodeSlice(raw, 8, t.ToUInt64), static v => v.ToString(CultureInfo.InvariantCulture)),
            "Int64" => FormatRead(DecodeSlice(raw, 8, t.ToInt64), static v => v.ToString(CultureInfo.InvariantCulture)),
            "Double" => FormatRead(DecodeSlice(raw, 8, t.ToDouble), static v => v.ToString(CultureInfo.InvariantCulture)),
            "String" => DecodeText(t.ToString(raw, 0, raw.Length, Encoding.ASCII)),
            _ => FormatRead(DecodeSlice(raw, 2, t.ToUInt16), static v => v.ToString(CultureInfo.InvariantCulture))
        };
    }

    private static ModbusExecutionResult DecodeText(string s) => new(s, s);
    private static ModbusExecutionResult FormatRead<T>(T[] values, Func<T, string> fmt) => new(string.Join(", ", values.Select(fmt)), values.Length == 1 ? values[0]! : values);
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

    private static T[] DecodeSlice<T>(byte[] raw, int stride, Func<byte[], int, T> reader)
    {
        if (raw.Length == 0 || raw.Length % stride != 0)
        {
            throw new InvalidDataException($"MODBUS_SHORT_FRAME: Expected byte length to be a non-zero multiple of {stride}, got {raw.Length} bytes.");
        }

        var arr = new T[raw.Length / stride];
        for (var i = 0; i < arr.Length; i++) arr[i] = reader(raw, i * stride);
        return arr;
    }

    private static bool TryBuildWritePayload(
        string fc, ushort startAddress, string dataType, string byteOrder,
        int maxElementCount, object writeInput, out WritePayload? payload, out string error)
    {
        payload = null;
        error = string.Empty;
        var isSingle = fc == "WriteSingle";
        var t = ResolveByteTransform(byteOrder);

        if (isSingle && dataType is not ("Bool" or "Bit" or "Byte" or "Word" or "Int16"))
            return Fail(out error, $"MODBUS_INVALID_WRITE_DATA: FunctionCode 'WriteSingle' cannot write multi-register DataType '{dataType}'; use 'WriteMultiple'.");

        if (dataType == "String")
        {
            if (writeInput is not string text || string.IsNullOrEmpty(text)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: String DataType requires non-empty text.");
            if (text.Any(static ch => ch > 0x7F)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Modbus STRING 仅支持 ASCII 字符（检测到非 ASCII 字符，已拒绝写入以防静默替换为 '?'）。");
            var ascii = Encoding.ASCII.GetBytes(text);
            var padded = new byte[(ascii.Length + 1) / 2 * 2];
            Buffer.BlockCopy(ascii, 0, padded, 0, ascii.Length);
            var regs = BytesToRegisters(padded);
            if (!ValidateWriteBounds(startAddress, regs.Length, MaxWriteRegisters, maxElementCount, "registers", out error)) return false;
            payload = new(null, regs, $"Write succeeded: {regs.Length} registers", text);
            return true;
        }

        List<object> items;
        if (isSingle) items = [writeInput];
        else if (!TrySplitWriteElements(writeInput, out items, out error)) return false;

        if (dataType is "Bool" or "Bit")
        {
            if (!isSingle && !ValidateWriteBounds(startAddress, items.Count, MaxWriteCoils, maxElementCount, "coils", out error)) return false;
            var coils = new bool[items.Count];
            for (var i = 0; i < items.Count; i++)
                if (!TryParseStrictBool(items[i], out coils[i])) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: WriteValue must be a valid boolean (true/false/1/0).");
            payload = new(coils, null, isSingle ? $"Write succeeded: {coils[0]}" : $"Write succeeded: {coils.Length} coils", coils.Length == 1 ? coils[0] : coils);
            return true;
        }

        var allRegs = new List<ushort>(items.Count * GetRegistersPerElement(dataType));
        var typed = new object[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (!TryEncodeElement(items[i], dataType, t, out var regs, out var val, out error)) return false;
            allRegs.AddRange(regs);
            typed[i] = val;
        }
        if (!isSingle && !ValidateWriteBounds(startAddress, allRegs.Count, MaxWriteRegisters, maxElementCount, "registers", out error)) return false;
        var regArray = allRegs.ToArray();
        payload = new(null, regArray, isSingle ? $"Write succeeded: {Convert.ToString(typed[0], CultureInfo.InvariantCulture)}" : $"Write succeeded: {regArray.Length} registers", typed.Length == 1 ? typed[0] : typed);
        return true;
    }

    private static bool ValidateWriteBounds(ushort start, int wireCount, int protocolMax, int profileMax, string unit, out string error)
    {
        _ = protocolMax;
        if (wireCount > profileMax) return Fail(out error, $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: Writing requires {wireCount} {unit}, exceeding MaxElementCount {profileMax}.");
        if (start + wireCount > 65536) return Fail(out error, $"MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE: Address {start} + {wireCount} exceeds 65535.");
        error = string.Empty;
        return true;
    }

    private static bool TrySplitWriteElements(object writeInput, out List<object> items, out string error)
    {
        items = new List<object>();
        error = string.Empty;
        if (writeInput is string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Fail(out error, "MODBUS_WRITE_VALUE_REQUIRED: WriteValue cannot be empty.");
            foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
            {
                if (string.IsNullOrEmpty(part)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: WriteValue contains an empty comma-separated element.");
                items.Add(part);
            }
            return items.Count > 0;
        }
        if (writeInput is IEnumerable enumerable)
        {
            foreach (var rawItem in enumerable)
            {
                var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawItem);
                if (unwrapped == null) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Write array contains a null element.");
                items.Add(unwrapped);
            }
            return items.Count > 0 || Fail(out error, "MODBUS_WRITE_VALUE_REQUIRED: Write array cannot be empty.");
        }
        items.Add(writeInput);
        return true;
    }

    private static bool TryEncodeElement(object raw, string dataType, IByteTransform t, out ushort[] registers, out object typedValue, out string error)
    {
        registers = [];
        typedValue = 0;
        if (dataType is "Float" or "Double")
        {
            if (!TryParseStrictDouble(raw, out var d, out error)) return false;
            if (dataType == "Float")
            {
                var f = (float)d;
                if (!float.IsFinite(f)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Floating-point value overflows 32-bit float.");
                (registers, typedValue) = (BytesToRegisters(t.GetBytes(f)), f);
                return true;
            }
            (registers, typedValue) = (BytesToRegisters(t.GetBytes(d)), d);
            return true;
        }

        if (!TryParseStrictInteger(raw, out var n, out error))
            return Fail(out error, string.IsNullOrEmpty(error) ? $"MODBUS_INVALID_WRITE_DATA: Value '{raw}' is not a valid {dataType} integer." : error);

        (ushort[] Regs, object Typed) encoded = dataType switch
        {
            "Byte" when n is >= byte.MinValue and <= byte.MaxValue => (new ushort[] { (byte)n }, (object)(byte)n),
            "Word" when n is >= ushort.MinValue and <= ushort.MaxValue => (BytesToRegisters(t.GetBytes((ushort)n)), (object)(ushort)n),
            "Int16" when n is >= short.MinValue and <= short.MaxValue => (BytesToRegisters(t.GetBytes((short)n)), (object)(short)n),
            "DWord" when n is >= uint.MinValue and <= uint.MaxValue => (BytesToRegisters(t.GetBytes((uint)n)), (object)(uint)n),
            "Int32" when n is >= int.MinValue and <= int.MaxValue => (BytesToRegisters(t.GetBytes((int)n)), (object)(int)n),
            "LWord" when n is >= ulong.MinValue and <= ulong.MaxValue => (BytesToRegisters(t.GetBytes((ulong)n)), (object)(ulong)n),
            "Int64" when n is >= long.MinValue and <= long.MaxValue => (BytesToRegisters(t.GetBytes((long)n)), (object)(long)n),
            _ => (Array.Empty<ushort>(), (object)0)
        };
        if (encoded.Regs.Length == 0) return Fail(out error, $"MODBUS_INVALID_WRITE_DATA: Value '{n}' is out of range for DataType '{dataType}'.");
        (registers, typedValue) = encoded;
        return true;
    }

    private static ushort[] BytesToRegisters(byte[] bytes)
    {
        var regs = new ushort[bytes.Length / 2];
        for (var i = 0; i < regs.Length; i++) regs[i] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i * 2, 2));
        return regs;
    }

    private static bool TryReadStrictIntParameter(Operator @operator, string name, int fallback, out int value, out string error)
    {
        error = string.Empty;
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var unwrapped = param?.Value != null ? OperatorScalarInputHelper.UnwrapJsonScalar(param.Value) : null;
        if (unwrapped == null) { value = fallback; return true; }
        if (TryParseStrictInteger(unwrapped, out var dec, out _) && dec is >= int.MinValue and <= int.MaxValue) { value = (int)dec; return true; }
        value = default;
        return Fail(out error, $"MODBUS_INVALID_PARAMETER: Parameter '{name}' must be a valid integer.");
    }

    private static bool TryParseStrictInteger(object raw, out decimal value, out string error)
    {
        value = 0m;
        error = string.Empty;
        if (raw is bool) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Boolean value cannot be written to numeric register.");
        if (raw is byte or sbyte or short or ushort or int or uint or long or ulong) { value = Convert.ToDecimal(raw, CultureInfo.InvariantCulture); return true; }
        if (raw is decimal m) { if (decimal.Truncate(m) != m) return false; value = m; return true; }
        if (raw is float or double)
        {
            var d = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            if (!double.IsFinite(d)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Non-finite floating-point value (NaN/Infinity) is not allowed.");
            if (Math.Truncate(d) == d && d >= (double)long.MinValue && d <= (double)ulong.MaxValue) { value = (decimal)d; return decimal.Truncate(value) == value; }
            return false;
        }
        if (raw is string s)
        {
            var t = s.Trim();
            if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i64)) { value = i64; return true; }
            if (ulong.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u64)) { value = u64; return true; }
        }
        return false;
    }

    private static bool TryParseStrictDouble(object raw, out double value, out string error)
    {
        value = 0d;
        error = string.Empty;
        if (raw is bool) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Boolean value cannot be written to floating-point register.");
        double parsed;
        if (raw is float or double or decimal or byte or sbyte or short or ushort or int or uint or long or ulong)
            parsed = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
        else if (raw is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) { }
        else return Fail(out error, $"MODBUS_INVALID_WRITE_DATA: Value '{raw}' is not a valid finite number.");
        if (!double.IsFinite(parsed)) return Fail(out error, "MODBUS_INVALID_WRITE_DATA: Non-finite floating-point value (NaN/Infinity) is not allowed.");
        value = parsed;
        return true;
    }

    private static bool TryParseStrictBool(object raw, out bool value)
    {
        value = false;
        if (raw is bool b) { value = b; return true; }
        if (raw is string s)
        {
            var t = s.Trim();
            if (t.Equals("true", StringComparison.OrdinalIgnoreCase) || t == "1") { value = true; return true; }
            if (t.Equals("false", StringComparison.OrdinalIgnoreCase) || t == "0") { value = false; return true; }
            return false;
        }
        if (raw is byte or sbyte or short or ushort or int or uint or long or ulong)
        {
            var num = Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
            if (num is 0m or 1m) { value = num == 1m; return true; }
        }
        return false;
    }

    private static bool Fail(out string error, string message) { error = message; return false; }

    private void RegisterHeartbeat(string key, ExecutionPlan plan)
    {
        if (!plan.HeartbeatAddress.HasValue || plan.HeartbeatFunctionCode == null || plan.HeartbeatIntervalMs <= 0)
            return;

        HeartbeatSchedules.AddOrUpdate(
            key,
            _ => new ModbusHeartbeatSchedule(
                plan.UnitId,
                plan.HeartbeatAddress.Value,
                plan.HeartbeatFunctionCode,
                Math.Min(plan.TimeoutMs, 2000),
                plan.HeartbeatIntervalMs,
                Environment.TickCount64),
            (_, existing) => existing with
            {
                UnitId = plan.UnitId,
                Address = plan.HeartbeatAddress.Value,
                FunctionCode = plan.HeartbeatFunctionCode,
                TimeoutMs = Math.Min(plan.TimeoutMs, 2000),
                IntervalMs = plan.HeartbeatIntervalMs
            });

        lock (HeartbeatGate)
        {
            if (_heartbeatCts != null)
                return;

            _heartbeatLogger ??= Logger;
            _heartbeatCts = new CancellationTokenSource();
            var ct = _heartbeatCts.Token;
            _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(ct));
        }
    }

    public static void StopHeartbeat()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (HeartbeatGate)
        {
            cts = _heartbeatCts;
            task = _heartbeatTask;
            _heartbeatCts = null;
            _heartbeatTask = null;
        }

        if (cts == null)
            return;

        cts.Cancel();
        if (task != null)
        {
            var finished = false;
            try { finished = task.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { finished = true; }
            if (finished) cts.Dispose();
            else _ = task.ContinueWith(static (_, s) => ((CancellationTokenSource)s!).Dispose(), cts, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else
        {
            cts.Dispose();
        }
    }

    private static async Task HeartbeatLoopAsync(CancellationToken ct)
    {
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
                _heartbeatLogger?.LogError(ex, "[Heartbeat] Modbus TCP 心跳巡检异常");
            }
        }
    }

    private static int ComputeNextHeartbeatDelayMs()
    {
        const int minDelayMs = 250;
        const int maxDelayMs = 5000;
        var nowTicks = Environment.TickCount64;
        var nextDelayMs = maxDelayMs;
        foreach (var schedule in HeartbeatSchedules.Values)
        {
            if (schedule.IntervalMs <= 0) continue;
            var remainingMs = schedule.IntervalMs - (nowTicks - schedule.LastProbeTickMs);
            var bounded = (int)Math.Clamp(remainingMs, minDelayMs, maxDelayMs);
            if (bounded < nextDelayMs) nextDelayMs = bounded;
        }

        return nextDelayMs;
    }

    private static async Task ProbePooledConnectionsOnceAsync(CancellationToken ct)
    {
        foreach (var (key, schedule) in HeartbeatSchedules.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var nowTicks = Environment.TickCount64;
            if (schedule.IntervalMs <= 0 || nowTicks - schedule.LastProbeTickMs < schedule.IntervalMs)
                continue;

            HeartbeatSchedules[key] = schedule with { LastProbeTickMs = nowTicks };
            try
            {
                await SharedConnectionPool.TryExecuteExclusiveIfPresentAsync(
                    key,
                    async (conn, innerCt) =>
                    {
                        using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(innerCt);
                        pingCts.CancelAfter(Math.Clamp(schedule.TimeoutMs, 200, 2000));
                        conn.ApplyTimeouts(Math.Clamp(schedule.TimeoutMs, 200, 2000));
                        var uid = (byte)schedule.UnitId;
                        try
                        {
                            switch (schedule.FunctionCode)
                            {
                                case "ReadCoils":
                                    await AwaitWithObservedCancellationAsync(conn.Master.ReadCoilsAsync(uid, schedule.Address, 1), pingCts.Token);
                                    break;
                                case "ReadDiscreteInputs":
                                    await AwaitWithObservedCancellationAsync(conn.Master.ReadInputsAsync(uid, schedule.Address, 1), pingCts.Token);
                                    break;
                                case "ReadInputRegisters":
                                    await AwaitWithObservedCancellationAsync(conn.Master.ReadInputRegistersAsync(uid, schedule.Address, 1), pingCts.Token);
                                    break;
                                default:
                                    await AwaitWithObservedCancellationAsync(conn.Master.ReadHoldingRegistersAsync(uid, schedule.Address, 1), pingCts.Token);
                                    break;
                            }
                        }
                        catch (SlaveException)
                        {
                            // 从站业务异常码不代表 TCP 传输中断，保留健康连接。
                        }
                        catch
                        {
                            SharedConnectionPool.Retire(key);
                        }
                    },
                    TimeSpan.FromMilliseconds(200),
                    ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _heartbeatLogger?.LogDebug(ex, "[Heartbeat] Modbus TCP 探测 {Key} 失败", key);
            }
        }
    }

    private static Timer CreateIdleSweepTimer()
    {
        var timer = new Timer(static _ => SharedConnectionPool.SweepIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { timer.Dispose(); } catch { } StopHeartbeat(); SharedConnectionPool.InvalidateAll(); };
        return timer;
    }

    private sealed record ModbusHeartbeatSchedule(int UnitId, ushort Address, string FunctionCode, int TimeoutMs, int IntervalMs, long LastProbeTickMs);
    private sealed record WritePayload(bool[]? Coils, ushort[]? Registers, string Summary, object Value);
    private sealed record ExecutionPlan(string Host, int Port, int UnitId, string FunctionCode, ushort StartAddress, int RequestedCount, ushort ReadPointCount, string DataType, string ByteOrder, int TimeoutMs, object? WriteInput, WritePayload? WritePayload, ushort? HeartbeatAddress = null, string? HeartbeatFunctionCode = null, int HeartbeatIntervalMs = 0);
    internal sealed record ModbusDispatchRequest(string Host, int Port, int UnitId, string FunctionCode, int RegisterAddress, int RegisterCount, string DataType, string ByteOrder, object? WriteInput, int TimeoutMs);
    internal sealed record ModbusExecutionResult(string Response, object Value);
}
