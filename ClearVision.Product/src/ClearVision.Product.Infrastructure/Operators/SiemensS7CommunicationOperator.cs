// SiemensS7CommunicationOperator.cs
// 解析写入值：优先从上游输入获取，否则使用参数面板静态值
// 作者：蘅芜君

using ClearVision.PlcComm;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 西门子S7通信算子
/// 支持S7-200/300/400/1200/1500系列PLC读写操作
/// </summary>
[OperatorMeta(
    DisplayName = "西门子S7通信",
    Description = "西门子S7系列PLC读写通信（S7-200/300/400/1200/1500）",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "s7",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于自研 PlcComm 协议栈与连接池租约的西门子 S7 ISO-on-TCP 受控通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateSiemensS7 + S7AddressParser + 连接池租约锁",
    ImplementationStrategy = "拒绝携带裸 IP/Port/CpuType/Rack/Slot/DataType 参数，强制由服务端 ProfileId 授权解析 CPU 型号（S7-200/200Smart/300/400/1200/1500）、机架/插槽、DB 块地址及目标数据类型，经 S7AddressParser 自动换算读取字节/元素长度；依托基类引用计数连接池租约与操作互斥锁执行单次读写或轮询等待。",
    TimeComplexity = "单次读写 O(1)（按目标类型定长读取）；轮询等待模式 O(K)，K 为超时内轮询次数",
    TypicalLatency = "局域网连接复用后单次读写通常 2~12 ms",
    SpaceComplexity = "O(1) 单变量报文缓冲，共享基类上限 32 的长连接池",
    SuitableUseCases = new[] { "与西门子 S7-1200/1500/300/400/200Smart PLC 读写非优化 DB 块（如 DB1.DBW100、DB1.DBD0、DB1.DBX0.0）及 M/I/Q 区。", "配合 WaitForValue 轮询等待 PLC 握手标志位就绪后触发检测并回写 OK/NG 与坐标补偿。" },
    UnsuitableUseCases = new[] { "未在 TIA Portal 中关闭“优化的块访问”或未勾选“允许来自远程对象的 PUT/GET 通信访问”的 S7-1200/1500 DB 块。", "未在服务端注册 PLC Profile 授权的大块任意原始字节数组批量转储。" },
    KnownLimitations = new[] { "S7-1200/1500 目标 DB 块必须取消“优化的块访问”并在 CPU 防护与安全中开启 PUT/GET 访问权限。", "节点严禁直接传入 IpAddress、CpuType、Rack、Slot 等裸连接参数，否则触发 PLC_RAW_TARGET_FORBIDDEN。" }
)]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcProfile, ReasonCode = "SIEMENS_PLC_PROFILE_REQUIRED")]
[OperatorParameterRule("Address", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcAddress, ReasonCode = "SIEMENS_PLC_ADDRESS_REQUIRED")]
[OperatorParameterRule("Operation", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "SIEMENS_PLC_OPERATION_REQUIRED")]
[OperatorParameterRule("WriteValue", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, EnabledWhenAll = new[] { "Operation==Write" }, HiddenWhenAll = new[] { "Operation!=Write" }, IgnoredWhenAll = new[] { "Operation!=Write" }, ReasonCode = "SIEMENS_WRITE_VALUE_ONLY_FOR_WRITE")]
[OperatorParameterRule("PollingMode", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "SIEMENS_POLLING_ONLY_FOR_READ")]
[OperatorParameterRule("PollingCondition", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_CONDITION_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingValue", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_VALUE_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingTimeout", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_TIMEOUT_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingInterval", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_INTERVAL_ONLY_WHEN_WAITING")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "写操作时可选的上游动态写入值（按 JudgmentValue > Value > Data 优先级读取并覆盖静态写入值）。")]
[OutputPort("Response", "响应", PortDataType.String, Description = "从西门子 S7 PLC 读取并按授权类型转换后的数值/布尔/字符串，或写入成功的回显值。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次西门子 S7 读写或轮询条件等待操作是否成功完成。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的西门子 S7 PLC Profile 标识（必填，统一管控 IP、CPU 型号、机架槽号与地址权限）。")]
[OperatorParam("Address", "PLC地址", "string", DefaultValue = "DB1.DBW100", Description = "西门子 S7 软元件或 DB 块地址（如 DB1.DBW100、DB1.DBD104、DB1.DBX0.0、M10.0），须在白名单内。")]
[OperatorParam("Operation", "操作", "enum", DefaultValue = "Read", Options = new[] { "Read|读取", "Write|写入" }, Description = "S7 通信操作模式：Read 读取指定地址，Write 向指定地址写入数据。")]
[OperatorParam("WriteValue", "写入值", "string", DefaultValue = "", Description = "Write 模式下当上游未提供非空动态数据时写入 PLC 的静态值文本。")]
[OperatorParam("PollingMode", "轮询模式", "enum", Description = "读取时是否启用轮询等待", DefaultValue = "None", Options = new[] { "None|不等待", "WaitForValue|等待指定值" })]
[OperatorParam("PollingCondition", "等待条件", "enum", Description = "等待的条件类型", DefaultValue = "Equal", Options = new[] { "Equal|等于", "NotEqual|不等于", "GreaterThan|大于", "LessThan|小于", "GreaterOrEqual|大于等于", "LessOrEqual|小于等于" })]
[OperatorParam("PollingValue", "等待值", "string", Description = "等待的目标值（如触发信号值）", DefaultValue = "1")]
[OperatorParam("PollingTimeout", "等待超时(ms)", "int", Description = "最长等待时间（毫秒）", DefaultValue = 30000, Min = 100, Max = 300000)]
[OperatorParam("PollingInterval", "轮询间隔(ms)", "int", Description = "每次读取间隔（毫秒）", DefaultValue = 50, Min = 10, Max = 5000)]
public class SiemensS7CommunicationOperator : PlcCommunicationOperatorBase
{
    private readonly Func<string, int, SiemensCpuType, int, int, IPlcClient> _clientFactory;

    public override OperatorType OperatorType => OperatorType.SiemensS7Communication;

    public SiemensS7CommunicationOperator(ILogger<SiemensS7CommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, CreateClient)
    {
    }

    public SiemensS7CommunicationOperator(
        ILogger<SiemensS7CommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : this(logger, executionResourceProfileResolver, CreateClient)
    {
    }

    internal SiemensS7CommunicationOperator(
        ILogger<SiemensS7CommunicationOperator> logger,
        Func<string, int, SiemensCpuType, int, int, IPlcClient> clientFactory)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, clientFactory)
    {
    }

    internal SiemensS7CommunicationOperator(
        ILogger<SiemensS7CommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        Func<string, int, SiemensCpuType, int, int, IPlcClient> clientFactory)
        : base(logger, executionResourceProfileResolver)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var forbiddenRawTarget = FindForbiddenRawTargetParameter(
            @operator,
            "IpAddress",
            "Port",
            "UseGlobalFallback",
            "CpuType",
            "Rack",
            "Slot",
            "DataType");
        if (forbiddenRawTarget != null)
        {
            return CreateFailureOutput(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var requestedAddress = GetStringParam(@operator, "Address", "DB1.DBW100");
        var operation = GetStringParam(@operator, "Operation", "Read");

        // 【第二优先级】轮询等待模式参数
        var pollingMode = GetStringParam(@operator, "PollingMode", "None"); // None / WaitForValue
        var pollingCondition = GetStringParam(@operator, "PollingCondition", "Equal"); // Equal / NotEqual / GreaterThan / LessThan
        var pollingValue = GetStringParam(@operator, "PollingValue", "1");
        var pollingTimeout = GetIntParam(@operator, "PollingTimeout", 30000, 100, 300000); // 100ms - 5min
        var pollingInterval = GetIntParam(@operator, "PollingInterval", 50, 10, 5000); // 10ms - 5s

        if (!PlcOperatorParameterContract.IsSupportedOperation(operation))
        {
            return CreateFailureOutput("PLC_OPERATION_INVALID: Operation must be Read or Write.");
        }

        if (PlcOperatorParameterContract.IsRead(operation) &&
            !PlcOperatorParameterContract.IsSupportedPollingMode(pollingMode))
        {
            return CreateFailureOutput("PLC_POLLING_MODE_INVALID: PollingMode must be None or WaitForValue.");
        }

        if (PlcOperatorParameterContract.IsRead(operation) &&
            PlcOperatorParameterContract.IsWaitForValue(pollingMode) &&
            !PlcOperatorParameterContract.IsSupportedPollingCondition(pollingCondition))
        {
            return CreateFailureOutput(
                $"PLC_POLLING_CONDITION_INVALID: PollingCondition must be one of: {string.Join(", ", PlcOperatorParameterContract.SupportedPollingConditions)}.");
        }

        var logIp = "(unresolved)";
        var logPort = 0;

        try
        {
            var resolution = ResolveExecutionResource(
                profileId,
                ExecutionPlcProtocols.SiemensS7,
                requestedAddress,
                operation);
            if (!resolution.Resolved || resolution.Resource == null)
            {
                return CreateFailureOutput($"{resolution.Code}: {resolution.Message}");
            }

            var resource = resolution.Resource;
            var ipAddress = resource.Host;
            var port = resource.Port;
            var rack = resource.Rack;
            var slot = resource.Slot;
            var address = resource.Address;
            var dataType = resource.DataType;
            var cpuType = resource.CpuType.ToUpperInvariant() switch
            {
                "S7200" => SiemensCpuType.S7200,
                "S7200SMART" => SiemensCpuType.S7200Smart,
                "S7300" => SiemensCpuType.S7300,
                "S7400" => SiemensCpuType.S7400,
                "S71200" => SiemensCpuType.S71200,
                "S71500" => SiemensCpuType.S71500,
                _ => throw new InvalidOperationException("RESOURCE_PLC_PROFILE_INVALID: Unsupported S7 CPU type.")
            };
            logIp = ipAddress;
            logPort = port;

            // 构建连接键
            var connectionKey = $"S7:{ipAddress}:{port}:{cpuType}:{rack}:{slot}";

            // 获取带生命周期保护的池连接；最后一个 lease 释放后才物理关闭。
            await using var connectionLease = await AcquireConnectionLeaseAsync(
                connectionKey,
                () => _clientFactory(ipAddress, port, cpuType, rack, slot),
                cancellationToken);
            var client = connectionLease.Client;

            if (PlcOperatorParameterContract.IsRead(operation))
            {
                // 【第二优先级】支持轮询等待模式
                if (PlcOperatorParameterContract.IsWaitForValue(pollingMode))
                {
                    var pollingReadOutput = await ExecuteWithConnectionOperationLockAsync(
                        connectionKey,
                        () => ExecuteReadWithPollingAsync(
                            client,
                            address,
                            dataType,
                            pollingCondition,
                            pollingValue,
                            pollingTimeout,
                            pollingInterval,
                            cancellationToken),
                        cancellationToken);
                    AttachConnectionAuditInfo(pollingReadOutput, "ServerProfile");
                    return pollingReadOutput;
                }

                var readOutput = await ExecuteWithConnectionOperationLockAsync(
                    connectionKey,
                    () => ExecuteReadAsync(client, address, dataType, cancellationToken),
                    cancellationToken);
                AttachConnectionAuditInfo(readOutput, "ServerProfile");
                return readOutput;
            }

            if (PlcOperatorParameterContract.IsWrite(operation))
            {
                var writeValue = ResolveWriteValue(@operator, inputs);
                var writeOutput = await ExecuteWithConnectionOperationLockAsync(
                    connectionKey,
                    () => ExecuteWriteAsync(client, address, dataType, writeValue, cancellationToken),
                    cancellationToken);
                AttachConnectionAuditInfo(writeOutput, "ServerProfile");
                return writeOutput;
            }

            return CreateFailureOutput("PLC_OPERATION_INVALID: Operation must be Read or Write.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[SiemensS7] 通信错误: {IP}:{Port} - {Message}", logIp, logPort, ex.Message);
            return CreateFailureOutput($"S7通信错误: {ex.Message}");
        }
    }

    private ushort ResolveReadLength(string address, string dataType)
    {
        var parsed = new S7AddressParser().Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null || parsed.Content.DataType == ClearVision.PlcComm.Core.PlcDataType.Bit)
        {
            return GetReadElementCount(dataType);
        }

        var elementBytes = parsed.Content.DataType switch
        {
            ClearVision.PlcComm.Core.PlcDataType.Byte => 1,
            ClearVision.PlcComm.Core.PlcDataType.Word or ClearVision.PlcComm.Core.PlcDataType.Int16 => 2,
            ClearVision.PlcComm.Core.PlcDataType.DWord or ClearVision.PlcComm.Core.PlcDataType.Int32 or ClearVision.PlcComm.Core.PlcDataType.Float => 4,
            ClearVision.PlcComm.Core.PlcDataType.LWord or ClearVision.PlcComm.Core.PlcDataType.Double => 8,
            _ => 2
        };
        var requiredBytes = GetRequiredByteCountForDataType(dataType);
        return (ushort)Math.Max(1, (requiredBytes + elementBytes - 1) / elementBytes);
    }

    private async Task<OperatorExecutionOutput> ExecuteReadAsync(
        IPlcClient client, string address, string dataType, CancellationToken ct)
    {
        var length = ResolveReadLength(address, dataType);
        var result = await client.ReadAsync(address, length, ct);

        if (!result.IsSuccess)
            return CreateFailureOutput($"读取失败: {result.Message}");

        var value = ConvertBytesToValue(client, result.Content!, dataType);
        Logger.LogInformation("[SiemensS7] 读取成功: {Address} = {Value}", address, value);
        return CreateSuccessOutput(value, dataType);
    }

    private async Task<OperatorExecutionOutput> ExecuteWriteAsync(
        IPlcClient client, string address, string dataType, string writeValue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(writeValue))
            return CreateFailureOutput("写入值不能为空");

        var bytes = ConvertValueToBytes(client, writeValue, dataType);
        var result = await client.WriteAsync(address, bytes, ct);

        if (!result.IsSuccess)
            return CreateFailureOutput($"写入失败: {result.Message}");

        Logger.LogInformation("[SiemensS7] 写入成功: {Address} = {Value}", address, writeValue);
        return CreateSuccessOutput(writeValue, dataType);
    }

    /// <summary>
    /// 执行带轮询等待的读取操作
    /// </summary>
    private async Task<OperatorExecutionOutput> ExecuteReadWithPollingAsync(
        IPlcClient client, string address, string dataType,
        string pollingCondition, string pollingValue, int timeoutMs, int intervalMs, CancellationToken ct)
    {
        var startTime = DateTime.UtcNow;
        int readCount = 0;

        Logger.LogInformation("[SiemensS7] 开始轮询等待: Address={Address}, Condition={Condition}, TargetValue={Target}, Timeout={Timeout}ms",
            address, pollingCondition, pollingValue, timeoutMs);

        while (true)
        {
            // 检查是否超时
            var elapsed = (DateTime.UtcNow - startTime).TotalMilliseconds;
            if (elapsed > timeoutMs)
            {
                Logger.LogWarning("[SiemensS7] 轮询等待超时: Address={Address}, 已等待{Elapsed}ms", address, (int)elapsed);
                return CreateFailureOutput($"轮询等待超时: 等待{pollingCondition} {pollingValue}超过{timeoutMs}ms");
            }

            // 检查取消令牌
            ct.ThrowIfCancellationRequested();

            // 读取当前值
            var length = ResolveReadLength(address, dataType);
            var result = await client.ReadAsync(address, length, ct);

            if (!result.IsSuccess)
            {
                Logger.LogWarning("[SiemensS7] 轮询读取失败: {Message}", result.Message);
                await Task.Delay(Math.Min(intervalMs, 1000), ct); // 读取失败时延长等待
                continue;
            }

            var currentValue = ConvertBytesToValue(client, result.Content!, dataType);
            readCount++;

            // 检查是否满足条件
            if (PlcOperatorParameterContract.EvaluatePollingCondition(currentValue, pollingCondition, pollingValue))
            {
                var totalElapsed = (DateTime.UtcNow - startTime).TotalMilliseconds;
                Logger.LogInformation("[SiemensS7] 轮询等待完成: Address={Address}, Value={Value}, 读取{Count}次, 耗时{Elapsed}ms",
                    address, currentValue, readCount, (int)totalElapsed);

                // 返回成功的输出，附加轮询信息
                var output = CreateSuccessOutput(currentValue, dataType);
                output.OutputData ??= new Dictionary<string, object>();
                output.OutputData["PollingReadCount"] = readCount;
                output.OutputData["PollingElapsedMs"] = (int)totalElapsed;
                output.OutputData["PollingMatched"] = true;
                return output;
            }

            // 等待下次轮询
            await Task.Delay(intervalMs, ct);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var forbiddenRawTarget = FindForbiddenRawTargetParameter(
            @operator,
            "IpAddress",
            "Port",
            "UseGlobalFallback",
            "CpuType",
            "Rack",
            "Slot",
            "DataType");
        if (forbiddenRawTarget != null)
        {
            return ValidationResult.Invalid(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var address = GetStringParam(@operator, "Address", "");
        var operation = GetStringParam(@operator, "Operation", "Read");
        var pollingMode = GetStringParam(@operator, "PollingMode", "None");
        var pollingCondition = GetStringParam(@operator, "PollingCondition", "Equal");

        if (!PlcOperatorParameterContract.IsSupportedOperation(operation))
        {
            return ValidationResult.Invalid("PLC_OPERATION_INVALID: Operation must be Read or Write.");
        }

        if (PlcOperatorParameterContract.IsRead(operation) &&
            !PlcOperatorParameterContract.IsSupportedPollingMode(pollingMode))
        {
            return ValidationResult.Invalid("PLC_POLLING_MODE_INVALID: PollingMode must be None or WaitForValue.");
        }

        if (PlcOperatorParameterContract.IsRead(operation) &&
            PlcOperatorParameterContract.IsWaitForValue(pollingMode) &&
            !PlcOperatorParameterContract.IsSupportedPollingCondition(pollingCondition))
        {
            return ValidationResult.Invalid(
                $"PLC_POLLING_CONDITION_INVALID: PollingCondition must be one of: {string.Join(", ", PlcOperatorParameterContract.SupportedPollingConditions)}.");
        }

        var resolution = ResolveExecutionResource(
            profileId,
            ExecutionPlcProtocols.SiemensS7,
            address,
            operation);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");
        }

        return ValidationResult.Valid();
    }

    private static IPlcClient CreateClient(
        string ipAddress,
        int port,
        SiemensCpuType cpuType,
        int rack,
        int slot)
    {
        var client = PlcClientFactory.CreateSiemensS7(ipAddress, cpuType, rack, slot);
        if (client is SiemensS7Client typedClient)
        {
            typedClient.Port = port;
        }

        return client;
    }

    /// <summary>
    /// 解析写入值：优先从上游输入获取，否则使用参数面板静态值
    /// </summary>
    private string ResolveWriteValue(Operator @operator, Dictionary<string, object>? inputs)
    {
        // 获取参数面板中的静态值（作为fallback）
        var staticValue = GetStringParam(@operator, "WriteValue", "");

        if (inputs == null || inputs.Count == 0)
            return staticValue;

        // 按优先级顺序尝试从inputs获取动态值
        // 优先级：JudgmentValue > Value > Data > 静态值
        var priorityKeys = new[] { "JudgmentValue", "Value", "Data" };

        foreach (var key in priorityKeys)
        {
            if (inputs.TryGetValue(key, out var value) && value != null)
            {
                var stringValue = value.ToString() ?? "";
                if (!string.IsNullOrWhiteSpace(stringValue))
                {
                    Logger.LogDebug("[SiemensS7] 从上游获取动态值: Key={Key}, Value={Value}", key, stringValue);
                    return stringValue;
                }
            }
        }

        return staticValue;
    }
}
