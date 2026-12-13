using ClearVision.PlcComm;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "三菱MC通信",
    Description = "三菱 MC 协议 PLC 读写通信。",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "mc-plc",
    Version = "1.1.0",
    Keywords = new[] { "PLC", "Mitsubishi", "MC", "Read", "Write" }
)]
[AlgorithmInfo(
    Name = "基于自研 PlcComm 协议栈与连接池租约的三菱 MC 协议 PLC 受控读写",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateMitsubishiMc + PlcCommunicationOperatorBase 连接池租约与互斥锁",
    ImplementationStrategy = "拒绝算子携带裸 IP/Port/DataType 参数，强制通过服务端 ProfileId 与软元件地址白名单解析目标端点、数据类型与最大字数配额；借助基类引用计数连接池租约与同连接操作串行锁复用 MitsubishiMcClient，支持单次读写与带超时条件评估的轮询等待读取。",
    TimeComplexity = "单次读写 O(N)，N 为读取软元件字/点数；轮询模式 O(K * N)，K 为超时内轮询次数",
    TypicalLatency = "局域网单次读写通常 2~15 ms（连接复用后）",
    SpaceComplexity = "O(N) 报文缓冲，全局连接池默认上限 32 条长连接",
    SuitableUseCases = new[] { "与三菱 Q/L/iQ-R/iQ-F(FX5U) 系列 PLC 通过 MC 协议读写 D/W/M/X/Y 等软元件。", "利用 WaitForValue 轮询模式等待 PLC 到位触发信号变位后再放行视觉采图流程。" },
    UnsuitableUseCases = new[] { "未在服务端登记 PLC Profile 及地址/操作授权白名单的临时裸 IP 直连访问。", "在并行 ForEach 子图中对同一连接高频并发轮询（同连接受操作锁串行化保护，应改用串行模式）。" },
    KnownLimitations = new[] { "显式传入 IpAddress、Port、UseGlobalFallback 或 DataType 等旧版裸参数将直接触发 PLC_RAW_TARGET_FORBIDDEN 拒绝执行。", "读取多字数据类型（如 32 位/64 位数值）时会自动按类型最小字长对齐读取长度，超出 Profile 授权的 MaxElementCount 将被拦截。" }
)]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcProfile, ReasonCode = "MITSUBISHI_PLC_PROFILE_REQUIRED")]
[OperatorParameterRule("Address", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcAddress, ReasonCode = "MITSUBISHI_PLC_ADDRESS_REQUIRED")]
[OperatorParameterRule("Operation", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "MITSUBISHI_PLC_OPERATION_REQUIRED")]
[OperatorParameterRule("Length", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "MITSUBISHI_READ_LENGTH_ONLY_FOR_READ")]
[OperatorParameterRule("WriteValue", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, EnabledWhenAll = new[] { "Operation==Write" }, HiddenWhenAll = new[] { "Operation!=Write" }, IgnoredWhenAll = new[] { "Operation!=Write" }, ReasonCode = "MITSUBISHI_WRITE_VALUE_ONLY_FOR_WRITE")]
[OperatorParameterRule("PollingMode", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "MITSUBISHI_POLLING_ONLY_FOR_READ")]
[OperatorParameterRule("PollingCondition", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "MITSUBISHI_POLLING_CONDITION_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingValue", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "MITSUBISHI_POLLING_VALUE_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingTimeout", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "MITSUBISHI_POLLING_TIMEOUT_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingInterval", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "MITSUBISHI_POLLING_INTERVAL_ONLY_WHEN_WAITING")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "写操作时可选的上游动态写入数据（按 JudgmentValue > Value > Data 优先级覆盖静态 WriteValue）。")]
[OutputPort("Response", "响应", PortDataType.String, Description = "读取操作解析后的软元件值字符串，或写入成功回显的写入值文本。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次三菱 MC 协议读写或轮询匹配操作是否成功完成。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的三菱 MC PLC 连接配置标识（必填，决定目标主机、端口及地址白名单）。")]
[OperatorParam("Address", "PLC Address", "string", DefaultValue = "D100", Description = "目标三菱 PLC 软元件起始地址（如 D100、M10、W0），须在所选 Profile 授权列表内。")]
[OperatorParam("Length", "Read Length", "int", DefaultValue = 1, Min = 1, Max = 999, Description = "Read 模式下请求的软元件字数或位数（范围 1~999，不得超过服务端 Profile 授权上限）。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = "Read", Options = new[] { "Read|读取", "Write|写入" }, Description = "PLC 访问操作方向：读取（Read）指定软元件或向指定软元件写入（Write）数据。")]
[OperatorParam("WriteValue", "Write Value", "string", DefaultValue = "", Description = "Write 模式下当上游未提供非空动态输入时写入 PLC 的静态值文本。")]
[OperatorParam("PollingMode", "Polling Mode", "enum", Description = "读取时是否启用轮询等待：None 单次立即读取，WaitForValue 循环读取直至满足条件或超时。", DefaultValue = "None", Options = new[] { "None|不等待", "WaitForValue|等待指定值" })]
[OperatorParam("PollingCondition", "Polling Condition", "enum", Description = "轮询等待模式下判定读取值是否命中的比较条件。", DefaultValue = "Equal", Options = new[] { "Equal|等于", "NotEqual|不等于", "GreaterThan|大于", "LessThan|小于", "GreaterOrEqual|大于等于", "LessOrEqual|小于等于" })]
[OperatorParam("PollingValue", "Polling Value", "string", Description = "轮询等待模式下期望匹配的软元件目标值（如到位触发信号 1）。", DefaultValue = "1")]
[OperatorParam("PollingTimeout", "Polling Timeout (ms)", "int", Description = "轮询等待模式允许的最长总等待超时时间（毫秒，范围 100~300000）。", DefaultValue = 30000, Min = 100, Max = 300000)]
[OperatorParam("PollingInterval", "Polling Interval (ms)", "int", Description = "轮询等待模式下相邻两次读取之间的休眠间隔时间（毫秒，范围 10~5000）。", DefaultValue = 50, Min = 10, Max = 5000)]
public sealed class MitsubishiMcCommunicationOperator : PlcCommunicationOperatorBase
{
    private readonly Func<string, int, IPlcClient> _clientFactory;

    public override OperatorType OperatorType => OperatorType.MitsubishiMcCommunication;

    public MitsubishiMcCommunicationOperator(ILogger<MitsubishiMcCommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, CreateClient)
    {
    }

    public MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : this(logger, executionResourceProfileResolver, CreateClient)
    {
    }

    internal MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        Func<string, int, IPlcClient> clientFactory)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, clientFactory)
    {
    }

    internal MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        Func<string, int, IPlcClient> clientFactory)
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
            "DataType");
        if (forbiddenRawTarget != null)
        {
            return CreateFailureOutput(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var requestedAddress = GetStringParam(@operator, "Address", "D100");
        var length = GetIntParam(@operator, "Length", 1, 1, 999);
        var operation = GetStringParam(@operator, "Operation", "Read");
        var pollingMode = GetStringParam(@operator, "PollingMode", "None");
        var pollingCondition = GetStringParam(@operator, "PollingCondition", "Equal");
        var pollingValue = GetStringParam(@operator, "PollingValue", "1");
        var pollingTimeout = GetIntParam(@operator, "PollingTimeout", 30000, 100, 300000);
        var pollingInterval = GetIntParam(@operator, "PollingInterval", 50, 10, 5000);
        var writeValue = ResolveWriteValue(@operator, inputs);

        if (OperatorParameterValueSemantics.IsMissing(requestedAddress))
        {
            return CreateFailureOutput("Address cannot be empty.");
        }

        if (!operation.Equals("Read", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("Write", StringComparison.OrdinalIgnoreCase))
        {
            return CreateFailureOutput("Operation must be Read or Write.");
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

        if (operation.Equals("Write", StringComparison.OrdinalIgnoreCase) &&
            OperatorParameterValueSemantics.IsMissing(writeValue))
        {
            return CreateFailureOutput("WriteValue cannot be empty.");
        }

        var logIp = "(unresolved)";
        var logPort = 0;

        try
        {
            var resolution = ResolveExecutionResource(
                profileId,
                ExecutionPlcProtocols.MitsubishiMc,
                requestedAddress,
                operation,
                operation.Equals("Read", StringComparison.OrdinalIgnoreCase) ? length : 1);
            if (!resolution.Resolved || resolution.Resource == null)
            {
                return CreateFailureOutput($"{resolution.Code}: {resolution.Message}");
            }

            var resource = resolution.Resource;
            var ipAddress = resource.Host;
            var port = resource.Port;
            var address = resource.Address;
            var dataType = resource.DataType;
            var effectiveReadLength = ResolveEffectiveReadLength(address, dataType, (ushort)length);
            if (operation.Equals("Read", StringComparison.OrdinalIgnoreCase) &&
                effectiveReadLength > resource.MaxElementCount)
            {
                return CreateFailureOutput(
                    $"RESOURCE_PLC_COUNT_NOT_AUTHORIZED: Reading {dataType} at '{address}' requires at least {effectiveReadLength} word(s), exceeding profile limit {resource.MaxElementCount}.");
            }

            logIp = ipAddress;
            logPort = port;

            var connectionKey = $"MC:{ipAddress}:{port}";
            await using var connectionLease = await AcquireConnectionLeaseAsync(
                connectionKey,
                () => _clientFactory(ipAddress, port),
                cancellationToken);
            var client = connectionLease.Client;

            if (operation.Equals("Read", StringComparison.OrdinalIgnoreCase))
            {
                if (pollingMode.Equals("WaitForValue", StringComparison.OrdinalIgnoreCase))
                {
                    var pollingReadOutput = await ExecuteWithConnectionOperationLockAsync(
                        connectionKey,
                        () => ExecuteReadWithPollingAsync(
                            client,
                            address,
                            dataType,
                            effectiveReadLength,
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
                    () => ExecuteReadAsync(client, address, dataType, effectiveReadLength, cancellationToken),
                    cancellationToken);
                AttachConnectionAuditInfo(readOutput, "ServerProfile");
                return readOutput;
            }

            var writeOutput = await ExecuteWithConnectionOperationLockAsync(
                connectionKey,
                () => ExecuteWriteAsync(client, address, dataType, writeValue, cancellationToken),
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
            Logger.LogError(ex, "[MitsubishiMC] Communication error: {IP}:{Port} - {Message}", logIp, logPort, ex.Message);
            return CreateFailureOutput($"MC communication error: {ex.Message}");
        }
    }

    private async Task<OperatorExecutionOutput> ExecuteReadAsync(
        IPlcClient client,
        string address,
        string dataType,
        ushort length,
        CancellationToken ct)
    {
        var result = await client.ReadAsync(address, length, ct);
        if (!result.IsSuccess)
        {
            return CreateFailureOutput($"Read failed: {result.Message}");
        }

        var value = ConvertBytesToValue(client, result.Content!, dataType);
        return CreateSuccessOutput(value, dataType);
    }

    private async Task<OperatorExecutionOutput> ExecuteWriteAsync(
        IPlcClient client,
        string address,
        string dataType,
        string writeValue,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(writeValue))
        {
            return CreateFailureOutput("WriteValue cannot be empty.");
        }

        var bytes = ConvertValueToBytes(client, writeValue, dataType);
        var result = await client.WriteAsync(address, bytes, ct);
        if (!result.IsSuccess)
        {
            return CreateFailureOutput($"Write failed: {result.Message}");
        }

        return CreateSuccessOutput(writeValue, dataType);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var forbiddenRawTarget = FindForbiddenRawTargetParameter(
            @operator,
            "IpAddress",
            "Port",
            "UseGlobalFallback",
            "DataType");
        if (forbiddenRawTarget != null)
        {
            return ValidationResult.Invalid(
                $"PLC_RAW_TARGET_FORBIDDEN: {forbiddenRawTarget} cannot grant execution authority; use ProfileId and an allow-listed Address/Operation binding.");
        }

        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var address = GetStringParam(@operator, "Address", string.Empty);
        var length = GetIntParam(@operator, "Length", 1);
        var pollingMode = GetStringParam(@operator, "PollingMode", "None");
        var pollingCondition = GetStringParam(@operator, "PollingCondition", "Equal");

        if (OperatorParameterValueSemantics.IsMissing(address))
        {
            return ValidationResult.Invalid("Address cannot be empty.");
        }

        var operation = GetStringParam(@operator, "Operation", "Read");
        if (!operation.Equals("Read", StringComparison.OrdinalIgnoreCase) &&
            !operation.Equals("Write", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Operation must be Read or Write.");
        }

        if (operation.Equals("Read", StringComparison.OrdinalIgnoreCase) &&
            (length < 1 || length > 999))
        {
            return ValidationResult.Invalid("Length must be within [1, 999].");
        }

        if (operation.Equals("Read", StringComparison.OrdinalIgnoreCase))
        {
            if (!PlcOperatorParameterContract.IsSupportedPollingMode(pollingMode))
            {
                return ValidationResult.Invalid("PLC_POLLING_MODE_INVALID: PollingMode must be None or WaitForValue.");
            }

            if (PlcOperatorParameterContract.IsWaitForValue(pollingMode) &&
                !PlcOperatorParameterContract.IsSupportedPollingCondition(pollingCondition))
            {
                return ValidationResult.Invalid(
                    $"PLC_POLLING_CONDITION_INVALID: PollingCondition must be one of: {string.Join(", ", PlcOperatorParameterContract.SupportedPollingConditions)}.");
            }
        }

        var resolution = ResolveExecutionResource(
            profileId,
            ExecutionPlcProtocols.MitsubishiMc,
            address,
            operation,
            operation.Equals("Read", StringComparison.OrdinalIgnoreCase) ? length : 1);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");
        }

        return ValidationResult.Valid();
    }

    private static ushort ResolveEffectiveReadLength(string address, string dataType, ushort requestedLength)
    {
        var parsed = new McAddressParser().Parse(address);
        if (parsed.IsSuccess && parsed.Content?.DataType == ClearVision.PlcComm.Core.PlcDataType.Bit)
        {
            return requestedLength;
        }

        return Math.Max(requestedLength, GetMinimumWordCountForDataType(dataType));
    }

    private static IPlcClient CreateClient(string ipAddress, int port)
    {
        var client = PlcClientFactory.CreateMitsubishiMc(ipAddress);
        if (client is MitsubishiMcClient typedClient)
        {
            typedClient.Port = port;
        }

        return client;
    }

    private async Task<OperatorExecutionOutput> ExecuteReadWithPollingAsync(
        IPlcClient client,
        string address,
        string dataType,
        ushort length,
        string pollingCondition,
        string pollingValue,
        int timeoutMs,
        int intervalMs,
        CancellationToken ct)
    {
        var startTime = DateTime.UtcNow;
        var readCount = 0;

        while (true)
        {
            var elapsedMs = (DateTime.UtcNow - startTime).TotalMilliseconds;
            if (elapsedMs > timeoutMs)
            {
                return CreateFailureOutput($"Polling timeout: waiting for {pollingCondition} {pollingValue} exceeded {timeoutMs}ms.");
            }

            ct.ThrowIfCancellationRequested();

            var result = await client.ReadAsync(address, length, ct);
            if (!result.IsSuccess)
            {
                await Task.Delay(Math.Min(intervalMs, 1000), ct);
                continue;
            }

            var currentValue = ConvertBytesToValue(client, result.Content!, dataType);
            readCount++;

            if (PlcOperatorParameterContract.EvaluatePollingCondition(currentValue, pollingCondition, pollingValue))
            {
                var output = CreateSuccessOutput(currentValue, dataType);
                output.OutputData ??= new Dictionary<string, object>();
                output.OutputData["PollingReadCount"] = readCount;
                output.OutputData["PollingElapsedMs"] = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                output.OutputData["PollingMatched"] = true;
                return output;
            }

            await Task.Delay(intervalMs, ct);
        }
    }

    private static string ResolveWriteValue(Operator @operator, Dictionary<string, object>? inputs)
    {
        var staticValue = @operator.Parameters.FirstOrDefault(p => p.Name.Equals("WriteValue", StringComparison.OrdinalIgnoreCase))?.Value?.ToString() ?? string.Empty;
        if (inputs == null || inputs.Count == 0)
        {
            return staticValue;
        }

        foreach (var key in new[] { "JudgmentValue", "Value", "Data" })
        {
            if (!inputs.TryGetValue(key, out var value) || value == null)
            {
                continue;
            }

            var parsed = value.ToString() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                return parsed;
            }
        }

        return staticValue;
    }
}
