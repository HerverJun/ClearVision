// MitsubishiMcCommunicationOperator.cs
// 三菱 MC 协议 3E Binary PLC 通信算子

using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 三菱 MC 通信算子（支持 MELSEC Q / L / iQ-R / iQ-F 3E Binary 协议）。
/// </summary>
[OperatorMeta(
    DisplayName = "三菱MC通信",
    Description = "三菱 MC 协议 PLC 读写通信。",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "mc-plc",
    Version = "2.0.0",
    Keywords = new[] { "PLC", "Mitsubishi", "MC", "Read", "Write" }
)]
[AlgorithmInfo(
    Name = "基于自研 PlcComm 协议栈与统一连接池的三菱 MC 协议 PLC 受控读写",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateMitsubishiMc + McAddressParser + KeyedConnectionPool",
    ImplementationStrategy = "拒绝算子携带裸 IP/Port/DataType 参数，强制通过服务端 ProfileId 与软元件地址白名单解析目标端点、数据类型、字序与最大元素配额；支持超单帧自动分片、奇数 ASCII 字符串字对齐写入、多元素数组读取，以及休眠在锁外的轮询等待读取。",
    TimeComplexity = "单次读写 O(N)，N 为读取软元件字/点数；轮询模式 O(K * N)，K 为超时内轮询次数",
    TypicalLatency = "局域网单次读写通常 2~15 ms（连接复用后）",
    SpaceComplexity = "O(N) 报文缓冲，全局连接池默认上限 32 条长连接",
    SuitableUseCases = new[] { "与三菱 Q/L/iQ-R/iQ-F(FX5U) 系列 PLC 通过 MC 协议读写 D/W/M/X/Y 等软元件。", "利用 WaitForValue 轮询模式等待 PLC 到位触发信号变位后再放行视觉采图流程。" },
    UnsuitableUseCases = new[] { "未在服务端登记 PLC Profile 及地址/操作授权白名单的临时裸 IP 直连访问。", "对字软元件直接执行单字节/单布尔写入（应改用 Word/Int16 或位软元件）。" },
    KnownLimitations = new[] { "显式传入 IpAddress、Port、UseGlobalFallback 或 DataType 等旧版裸参数将直接触发 PLC_RAW_TARGET_FORBIDDEN 拒绝执行。", "读取多字数据类型（如 32 位/64 位数值）或多元素数组时会自动按元素字宽扩展，超出 Profile 授权的 MaxElementCount 将被拦截。" }
)]
[OperatorGenerationDependency(typeof(PlcCommunicationOperatorBase))]
[OperatorGenerationDependency(typeof(PlcOperatorParameterContract))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/MitsubishiMcClient.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/McAddressParser.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Mitsubishi/McFrameBuilder.cs")]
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
[OutputPort("Response", "响应", PortDataType.String, Description = "读取操作解析后的软元件标量/数组/字符串文本，或写入成功回显的写入值文本。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次三菱 MC 协议读写或轮询匹配操作是否成功完成。")]
[OutputPort("Value", "解析值", PortDataType.Any, Description = "读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的三菱 MC PLC 连接配置标识（必填，决定目标主机、端口及地址白名单）。")]
[OperatorParam("Address", "PLC地址", "string", DefaultValue = "D100", Description = "目标三菱 PLC 软元件起始地址（如 D100、M10、W0），须在所选 Profile 授权列表内。")]
[OperatorParam("Length", "读取长度", "int", DefaultValue = 1, Min = 1, Max = 999, Description = "Read 模式下连续读取的软元件元素数或字数（范围 1~999，不得超过服务端 Profile 授权上限）。")]
[OperatorParam("Operation", "操作", "enum", DefaultValue = "Read", Options = new[] { "Read|读取", "Write|写入" }, Description = "PLC 访问操作方向：读取（Read）指定软元件或向指定软元件写入（Write）数据。")]
[OperatorParam("WriteValue", "写入值", "string", DefaultValue = "", Description = "Write 模式下当上游未提供非空动态输入时写入 PLC 的静态值文本。")]
[OperatorParam("PollingMode", "轮询模式", "enum", Description = "读取时是否启用轮询等待：None 单次立即读取，WaitForValue 循环读取直至满足条件或超时。", DefaultValue = "None", Options = new[] { "None|不等待", "WaitForValue|等待指定值" })]
[OperatorParam("PollingCondition", "等待条件", "enum", Description = "轮询等待模式下判定读取值是否命中的比较条件。", DefaultValue = "Equal", Options = new[] { "Equal|等于", "NotEqual|不等于", "GreaterThan|大于", "LessThan|小于", "GreaterOrEqual|大于等于", "LessOrEqual|小于等于" })]
[OperatorParam("PollingValue", "等待值", "string", Description = "轮询等待模式下期望匹配的软元件目标值（如到位触发信号 1）。", DefaultValue = "1")]
[OperatorParam("PollingTimeout", "等待超时(ms)", "int", Description = "轮询等待模式允许的最长总等待超时时间（毫秒，范围 100~300000）。", DefaultValue = 30000, Min = 100, Max = 300000)]
[OperatorParam("PollingInterval", "轮询间隔(ms)", "int", Description = "轮询等待模式下相邻两次读取之间的休眠间隔时间（毫秒，范围 10~5000）。", DefaultValue = 50, Min = 10, Max = 5000)]
public sealed class MitsubishiMcCommunicationOperator : PlcCommunicationOperatorBase
{
    private static readonly McAddressParser AddressParser = new();
    private readonly Func<string, int, McAddressMode, IPlcClient> _clientFactory;
    private readonly IConfigurationService? _configurationService;

    public override OperatorType OperatorType => OperatorType.MitsubishiMcCommunication;

    public MitsubishiMcCommunicationOperator(ILogger<MitsubishiMcCommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, null, CreateClient)
    {
    }

    public MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : this(logger, executionResourceProfileResolver, null, CreateClient)
    {
    }

    public MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        IConfigurationService? configurationService)
        : this(logger, executionResourceProfileResolver, configurationService, CreateClient)
    {
    }

    internal MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        Func<string, int, IPlcClient> clientFactory)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, null, (ip, port, _) => clientFactory(ip, port))
    {
    }

    internal MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        Func<string, int, IPlcClient> clientFactory)
        : this(logger, executionResourceProfileResolver, null, (ip, port, _) => clientFactory(ip, port))
    {
    }

    internal MitsubishiMcCommunicationOperator(
        ILogger<MitsubishiMcCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        IConfigurationService? configurationService,
        Func<string, int, McAddressMode, IPlcClient> clientFactory)
        : base(logger, executionResourceProfileResolver)
    {
        _configurationService = configurationService;
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
    }

    protected override string ProtocolName => ExecutionPlcProtocols.MitsubishiMc;
    protected override string ProtocolLogTag => "MitsubishiMC";
    protected override string DefaultAddress => "D100";

    protected override IByteTransform GetDefaultByteTransform() => LittleEndianTransform.Instance;

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var baseValidation = base.ValidateParameters(@operator);
        if (!baseValidation.IsValid)
            return baseValidation;

        var profileParam = @operator.Parameters.FirstOrDefault(p =>
            p?.Name != null && string.Equals(p.Name, "ProfileId", StringComparison.OrdinalIgnoreCase));
        var addressParam = @operator.Parameters.FirstOrDefault(p =>
            p?.Name != null && string.Equals(p.Name, "Address", StringComparison.OrdinalIgnoreCase));
        var profileId = OperatorScalarInputHelper.UnwrapJsonScalar(profileParam?.Value)?.ToString()?.Trim() ?? string.Empty;
        var address = OperatorScalarInputHelper.UnwrapJsonScalar(addressParam?.Value)?.ToString()?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(profileId) && !string.IsNullOrWhiteSpace(address))
        {
            var mode = ResolveMcAddressMode(profileId);
            var parsed = AddressParser.Parse(address, mode);
            if (!parsed.IsSuccess)
                return ValidationResult.Invalid($"PLC_ADDRESS_INVALID: {parsed.Message}");
        }

        return ValidationResult.Valid();
    }

    protected override string BuildConnectionKey(ResolvedPlcExecutionResource resource)
    {
        var mode = ResolveMcAddressMode(resource.ProfileId);
        return $"MC:{resource.Host}:{resource.Port}:{mode}";
    }

    protected override IPlcClient CreateProtocolClient(ResolvedPlcExecutionResource resource)
    {
        var mode = ResolveMcAddressMode(resource.ProfileId);
        return _clientFactory(resource.Host, resource.Port, mode);
    }

    protected override bool IsBitAddress(string address) =>
        AddressParser.Parse(address) is { IsSuccess: true, Content.DataType: PlcDataType.Bit };

    protected override ushort ResolveProtocolReadUnits(string address, string normalizedDataType, int elementCount)
    {
        var count = Math.Max(1, elementCount);
        if (IsBitAddress(address))
            return checked((ushort)count);

        return checked((ushort)(count * GetMinimumWordCountForDataType(normalizedDataType)));
    }

    private McAddressMode ResolveMcAddressMode(string profileId)
    {
        if (_configurationService == null || string.IsNullOrWhiteSpace(profileId))
            return McAddressMode.Default;

        try
        {
            var config = _configurationService.GetCurrent();
            var matched = config?.ExecutionResources?.PlcProfiles?.FirstOrDefault(p =>
                p != null && string.Equals(p.Id?.Trim(), profileId.Trim(), StringComparison.OrdinalIgnoreCase));
            return matched != null && McAddressParser.TryParseAddressMode(matched.McAddressMode, out var mode)
                ? mode
                : McAddressMode.Default;
        }
        catch
        {
            return McAddressMode.Default;
        }
    }

    private static IPlcClient CreateClient(string ipAddress, int port, McAddressMode addressMode)
    {
        var client = PlcClientFactory.CreateMitsubishiMc(ipAddress, null, null, addressMode);
        if (client is MitsubishiMcClient typedClient)
            typedClient.Port = port;
        return client;
    }
}
