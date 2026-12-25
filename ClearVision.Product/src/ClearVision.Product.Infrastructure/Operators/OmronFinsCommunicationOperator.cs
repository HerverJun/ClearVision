// OmronFinsCommunicationOperator.cs
// 欧姆龙 FINS/TCP 协议 PLC 通信算子
// 作者：蘅芜君

using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Omron;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 欧姆龙 FINS 通信算子（支持 FINS/TCP 协议，适用于 CP1H / CJ2M / CS1 / NJ / NX 系列 PLC）。
/// </summary>
[OperatorMeta(
    DisplayName = "欧姆龙FINS通信",
    Description = "欧姆龙FINS/TCP协议PLC读写通信（CP1H/CJ2M/NJ/NX）",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "fins",
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "基于自研 PlcComm 协议栈与统一连接池的欧姆龙 FINS/TCP 受控通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateOmronFins + FinsAddressParser + KeyedConnectionPool",
    ImplementationStrategy = "拦截裸 IP/Port/DataType 参数，经服务端 ProfileId 授权解析 FINS/TCP 目标地址、数据类型、字序与元素上限；支持 16B 握手拒绝速返、超单帧自动分片、奇数字符串字对齐写入、多元素数组读取，以及休眠在锁外的轮询等待读取。",
    TimeComplexity = "单次读写 O(N)，N 为读取通道字/位数；轮询模式 O(K * N)",
    TypicalLatency = "局域网单次读写通常 2~15 ms（FINS 握手复用后）",
    SpaceComplexity = "O(N) 报文缓冲，共享基类上限 32 的长连接池",
    SuitableUseCases = new[] { "与欧姆龙 CP1H、CJ2M、CS1、NJ/NX 系列 PLC 通过 FINS/TCP 读写 DM/CIO/WR/HR/EM 等存储区。", "在读操作下启用轮询等待模式同步监听欧姆龙 PLC 拍照请求寄存器。" },
    UnsuitableUseCases = new[] { "欧姆龙 FINS/UDP 无连接广播或未在服务端配置 Profile 授权白名单的裸端点访问。", "EtherNet/IP CIP 标签名原生符号寻址（本算子按 FINS 存储区地址寻址）。" },
    KnownLimitations = new[] { "禁止在节点参数中携带 IpAddress、Port、UseGlobalFallback 或 DataType，否则触发 PLC_RAW_TARGET_FORBIDDEN。", "轮询超时超过 PollingTimeout 时将直接返回 PLC_POLLING_TIMEOUT 失败状态。" }
)]
[OperatorGenerationDependency(typeof(PlcCommunicationOperatorBase))]
[OperatorGenerationDependency(typeof(PlcOperatorParameterContract))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Omron/OmronFinsClient.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Omron/FinsAddressParser.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Omron/FinsFrameBuilder.cs")]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcProfile, ReasonCode = "OMRON_PLC_PROFILE_REQUIRED")]
[OperatorParameterRule("Address", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcAddress, ReasonCode = "OMRON_PLC_ADDRESS_REQUIRED")]
[OperatorParameterRule("Operation", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "OMRON_PLC_OPERATION_REQUIRED")]
[OperatorParameterRule("Length", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "OMRON_READ_LENGTH_ONLY_FOR_READ")]
[OperatorParameterRule("WriteValue", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, EnabledWhenAll = new[] { "Operation==Write" }, HiddenWhenAll = new[] { "Operation!=Write" }, IgnoredWhenAll = new[] { "Operation!=Write" }, ReasonCode = "OMRON_WRITE_VALUE_ONLY_FOR_WRITE")]
[OperatorParameterRule("PollingMode", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "OMRON_POLLING_ONLY_FOR_READ")]
[OperatorParameterRule("PollingCondition", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "OMRON_POLLING_CONDITION_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingValue", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "OMRON_POLLING_VALUE_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingTimeout", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "OMRON_POLLING_TIMEOUT_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingInterval", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "OMRON_POLLING_INTERVAL_ONLY_WHEN_WAITING")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "写操作时可选的上游动态数据输入（按 JudgmentValue > Value > Data 优先级覆盖静态写入值）。")]
[OutputPort("Response", "响应", PortDataType.String, Description = "从欧姆龙 PLC 读取并按授权类型解码后的标量/数组/字符串文本，或写入成功回显的文本值。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次欧姆龙 FINS/TCP 读写或轮询等待是否成功完成。")]
[OutputPort("Value", "解析值", PortDataType.Any, Description = "读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的欧姆龙 FINS PLC Profile 标识（必填，决定连接参数、节点地址与数据类型绑定）。")]
[OperatorParam("Address", "PLC地址", "string", DefaultValue = "DM100", Description = "欧姆龙 FINS 存储区地址（如 DM100、CIO10.00、WR20、HR0），须在 Profile 白名单内。")]
[OperatorParam("Length", "读取长度", "int", DefaultValue = 1, Min = 1, Max = 999, Description = "Read 模式下连续读取的字或位元素长度（范围 1~999，受服务端 Profile 最大元素配额限制）。")]
[OperatorParam("Operation", "操作", "enum", DefaultValue = "Read", Options = new[] { "Read|读取", "Write|写入" }, Description = "FINS 通信操作类型：Read 读取存储区数据，Write 向存储区写入数据。")]
[OperatorParam("WriteValue", "写入值", "string", DefaultValue = "", Description = "Write 模式下当无上游动态输入时使用的静态待写入值文本（不可为空白）。")]
[OperatorParam("PollingMode", "轮询模式", "enum", Description = "读取时是否启用轮询等待", DefaultValue = "None", Options = new[] { "None|不等待", "WaitForValue|等待指定值" })]
[OperatorParam("PollingCondition", "等待条件", "enum", Description = "等待的条件类型", DefaultValue = "Equal", Options = new[] { "Equal|等于", "NotEqual|不等于", "GreaterThan|大于", "LessThan|小于", "GreaterOrEqual|大于等于", "LessOrEqual|小于等于" })]
[OperatorParam("PollingValue", "等待值", "string", Description = "等待的目标值（如触发信号值）", DefaultValue = "1")]
[OperatorParam("PollingTimeout", "等待超时(ms)", "int", Description = "最长等待时间（毫秒，范围 100~300000）", DefaultValue = 30000, Min = 100, Max = 300000)]
[OperatorParam("PollingInterval", "轮询间隔(ms)", "int", Description = "每次读取间隔（毫秒，范围 10~5000）", DefaultValue = 50, Min = 10, Max = 5000)]
public class OmronFinsCommunicationOperator : PlcCommunicationOperatorBase
{
    private static readonly FinsAddressParser AddressParser = new();
    private readonly Func<string, int, IPlcClient> _clientFactory;

    public override OperatorType OperatorType => OperatorType.OmronFinsCommunication;

    public OmronFinsCommunicationOperator(ILogger<OmronFinsCommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, CreateClient)
    {
    }

    public OmronFinsCommunicationOperator(
        ILogger<OmronFinsCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : this(logger, executionResourceProfileResolver, CreateClient)
    {
    }

    internal OmronFinsCommunicationOperator(
        ILogger<OmronFinsCommunicationOperator> logger,
        Func<string, int, IPlcClient> clientFactory)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance, clientFactory)
    {
    }

    internal OmronFinsCommunicationOperator(
        ILogger<OmronFinsCommunicationOperator> logger,
        IExecutionResourceProfileResolver executionResourceProfileResolver,
        Func<string, int, IPlcClient> clientFactory)
        : base(logger, executionResourceProfileResolver)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
    }

    protected override string ProtocolName => ExecutionPlcProtocols.OmronFins;
    protected override string ProtocolLogTag => "OmronFINS";
    protected override string DefaultAddress => "DM100";

    protected override IByteTransform GetDefaultByteTransform() => WordSwappedBigEndianTransform.Instance;

    protected override string BuildConnectionKey(ResolvedPlcExecutionResource resource) =>
        $"FINS:{resource.Host}:{resource.Port}";

    protected override IPlcClient CreateProtocolClient(ResolvedPlcExecutionResource resource) =>
        _clientFactory(resource.Host, resource.Port);

    protected override bool IsBitAddress(string address) =>
        AddressParser.Parse(address) is { IsSuccess: true, Content.DataType: PlcDataType.Bit };

    protected override ushort ResolveProtocolReadUnits(string address, string normalizedDataType, int elementCount)
    {
        var count = Math.Max(1, elementCount);
        if (IsBitAddress(address))
            return checked((ushort)count);

        return checked((ushort)(count * GetMinimumWordCountForDataType(normalizedDataType)));
    }

    private static IPlcClient CreateClient(string ipAddress, int port)
    {
        var client = PlcClientFactory.CreateOmronFins(ipAddress);
        if (client is OmronFinsClient typedClient)
            typedClient.Port = port;
        return client;
    }
}
