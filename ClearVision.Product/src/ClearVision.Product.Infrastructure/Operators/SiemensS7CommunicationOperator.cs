// SiemensS7CommunicationOperator.cs
// 西门子 S7 系列 PLC 通信算子

using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 西门子 S7 通信算子（支持 S7-200 / S7-200 Smart / S7-300 / S7-400 / S7-1200 / S7-1500）。
/// </summary>
[OperatorMeta(
    DisplayName = "西门子S7通信",
    Description = "西门子S7系列PLC读写通信（S7-200/300/400/1200/1500）",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "s7",
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "基于自研 PlcComm 协议栈与统一连接池的西门子 S7 ISO-on-TCP 受控通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolvePlc + PlcClientFactory.CreateSiemensS7 + S7AddressParser + KeyedConnectionPool",
    ImplementationStrategy = "拒绝携带裸 IP/Port/CpuType/Rack/Slot/DataType 参数，强制由服务端 ProfileId 授权解析 CPU 型号、机架/插槽、DB 块地址、数据类型与字序；支持 S7 STRING[n] 2B 长度头保护读写、多元素数组读取，以及休眠在锁外的轮询等待读取。",
    TimeComplexity = "单次读写 O(N)，N 为读取元素个数；轮询等待模式 O(K * N)，K 为超时内轮询次数",
    TypicalLatency = "局域网连接复用后单次读写通常 2~12 ms",
    SpaceComplexity = "O(N) 报文缓冲，共享基类上限 32 的长连接池",
    SuitableUseCases = new[] { "与西门子 S7-1200/1500/300/400/200Smart PLC 读写非优化 DB 块（如 DB1.DBW100、DB1.DBD0、DB1.DBX0.0、S7 STRING）、S7-200/Smart V 区（V0.0、VB10、VW100、VD200）及 M/I/Q 区。", "配合 WaitForValue 轮询等待 PLC 握手标志位就绪后触发检测并回写 OK/NG 与坐标补偿。" },
    UnsuitableUseCases = new[] { "未在 TIA Portal 中关闭“优化的块访问”或未勾选“允许来自远程对象的 PUT/GET 通信访问”的 S7-1200/1500 DB 块。", "未在服务端注册 PLC Profile 授权的大块任意原始字节数组批量转储。" },
    KnownLimitations = new[] { "S7-1200/1500 目标 DB 块必须取消“优化的块访问”并在 CPU 防护与安全中开启 PUT/GET 访问权限。", "节点严禁直接传入 IpAddress、Port、CpuType、Rack、Slot、DataType 等裸连接参数，否则触发 PLC_RAW_TARGET_FORBIDDEN。" }
)]
[OperatorGenerationDependency(typeof(PlcCommunicationOperatorBase))]
[OperatorGenerationDependency(typeof(PlcOperatorParameterContract))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Siemens/SiemensS7Client.cs")]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.PlcComm/Siemens/S7AddressParser.cs")]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcProfile, ReasonCode = "SIEMENS_PLC_PROFILE_REQUIRED")]
[OperatorParameterRule("Address", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.PlcAddress, ReasonCode = "SIEMENS_PLC_ADDRESS_REQUIRED")]
[OperatorParameterRule("Operation", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "SIEMENS_PLC_OPERATION_REQUIRED")]
[OperatorParameterRule("Length", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "SIEMENS_READ_LENGTH_ONLY_FOR_READ")]
[OperatorParameterRule("WriteValue", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, EnabledWhenAll = new[] { "Operation==Write" }, HiddenWhenAll = new[] { "Operation!=Write" }, IgnoredWhenAll = new[] { "Operation!=Write" }, ReasonCode = "SIEMENS_WRITE_VALUE_ONLY_FOR_WRITE")]
[OperatorParameterRule("PollingMode", EnabledWhenAll = new[] { "Operation==Read" }, HiddenWhenAll = new[] { "Operation!=Read" }, IgnoredWhenAll = new[] { "Operation!=Read" }, ReasonCode = "SIEMENS_POLLING_ONLY_FOR_READ")]
[OperatorParameterRule("PollingCondition", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_CONDITION_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingValue", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_VALUE_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingTimeout", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_TIMEOUT_ONLY_WHEN_WAITING")]
[OperatorParameterRule("PollingInterval", EnabledWhenAll = new[] { "Operation==Read", "PollingMode==WaitForValue" }, HiddenWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, IgnoredWhenAny = new[] { "Operation!=Read", "PollingMode!=WaitForValue" }, ReasonCode = "SIEMENS_POLLING_INTERVAL_ONLY_WHEN_WAITING")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "写操作时可选的上游动态写入值（按 JudgmentValue > Value > Data 优先级读取并覆盖静态写入值）。")]
[OutputPort("Response", "响应", PortDataType.String, Description = "从西门子 S7 PLC 读取并按授权类型转换后的数值/数组/布尔/字符串，或写入成功的回显值。")]
[OutputPort("Status", "状态", PortDataType.Boolean, Description = "本次西门子 S7 读写或轮询条件等待操作是否成功完成。")]
[OutputPort("Value", "解析值", PortDataType.Any, Description = "读取操作解码后的强类型标量/数组/字符串，或写入操作回显的值。")]
[OperatorParam("ProfileId", "PLC Profile", "string", DefaultValue = "", Description = "服务端预授权的西门子 S7 PLC Profile 标识（必填，统一管控 IP、CPU 型号、机架槽号与地址权限）。")]
[OperatorParam("Address", "PLC地址", "string", DefaultValue = "DB1.DBW100", Description = "西门子 S7 软元件或 DB/V 区地址（如 DB1.DBW100、DB1.DBD104、DB1.DBX0.0、VW100、V0.0、M10.0），须在白名单内。")]
[OperatorParam("Length", "读取长度", "int", DefaultValue = 1, Min = 1, Max = 999, Description = "Read 模式下连续读取的元素个数或 S7 STRING 最大字符数（范围 1~999，String 上限 254，不得超过服务端 Profile 授权上限）。")]
[OperatorParam("Operation", "操作", "enum", DefaultValue = "Read", Options = new[] { "Read|读取", "Write|写入" }, Description = "S7 通信操作模式：Read 读取指定地址，Write 向指定地址写入数据。")]
[OperatorParam("WriteValue", "写入值", "string", DefaultValue = "", Description = "Write 模式下当上游未提供非空动态数据时写入 PLC 的静态值文本。")]
[OperatorParam("PollingMode", "轮询模式", "enum", Description = "读取时是否启用轮询等待", DefaultValue = "None", Options = new[] { "None|不等待", "WaitForValue|等待指定值" })]
[OperatorParam("PollingCondition", "等待条件", "enum", Description = "等待的条件类型", DefaultValue = "Equal", Options = new[] { "Equal|等于", "NotEqual|不等于", "GreaterThan|大于", "LessThan|小于", "GreaterOrEqual|大于等于", "LessOrEqual|小于等于" })]
[OperatorParam("PollingValue", "等待值", "string", Description = "等待的目标值（如触发信号值）", DefaultValue = "1")]
[OperatorParam("PollingTimeout", "等待超时(ms)", "int", Description = "最长等待时间（毫秒，范围 100~300000）", DefaultValue = 30000, Min = 100, Max = 300000)]
[OperatorParam("PollingInterval", "轮询间隔(ms)", "int", Description = "每次读取间隔（毫秒，范围 10~5000）", DefaultValue = 50, Min = 10, Max = 5000)]
public class SiemensS7CommunicationOperator : PlcCommunicationOperatorBase
{
    private static readonly S7AddressParser AddressParser = new();
    private static readonly string[] S7ForbiddenParameters =
        ["IpAddress", "Port", "UseGlobalFallback", "CpuType", "Rack", "Slot", "DataType"];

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

    protected override string ProtocolName => ExecutionPlcProtocols.SiemensS7;
    protected override string ProtocolLogTag => "SiemensS7";
    protected override string DefaultAddress => "DB1.DBW100";
    protected override string[] ForbiddenRawTargetParameters => S7ForbiddenParameters;
    protected override bool UsesS7StringHeader => true;
    protected override bool AllowsSingleByteWriteOnNonBitAddress => true;
    protected override int NonBitBoolDecodeByteStride => 1;

    protected override IByteTransform GetDefaultByteTransform() => BigEndianTransform.Instance;

    protected override string BuildConnectionKey(ResolvedPlcExecutionResource resource)
    {
        var cpuType = ParseCpuType(resource.CpuType);
        return $"S7:{resource.Host}:{resource.Port}:{cpuType}:{resource.Rack}:{resource.Slot}";
    }

    protected override IPlcClient CreateProtocolClient(ResolvedPlcExecutionResource resource)
    {
        var cpuType = ParseCpuType(resource.CpuType);
        return _clientFactory(resource.Host, resource.Port, cpuType, resource.Rack, resource.Slot);
    }

    protected override bool IsBitAddress(string address) =>
        AddressParser.Parse(address) is { IsSuccess: true, Content.DataType: PlcDataType.Bit };

    protected override ushort ResolveProtocolReadUnits(string address, string normalizedDataType, int elementCount)
    {
        var parsed = AddressParser.Parse(address);
        if (!parsed.IsSuccess || parsed.Content == null || parsed.Content.DataType == PlcDataType.Bit)
            return checked((ushort)Math.Max(1, elementCount));

        var addressElementBytes = SiemensS7Client.GetElementByteSize(parsed.Content.DataType);
        var requiredBytes = checked(GetRequiredByteCountForDataType(normalizedDataType) * Math.Max(1, elementCount));
        return checked((ushort)Math.Max(1, (requiredBytes + addressElementBytes - 1) / addressElementBytes));
    }

    private static SiemensCpuType ParseCpuType(string cpuType) =>
        (cpuType ?? string.Empty).Trim().Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "S7200" => SiemensCpuType.S7200,
            "S7200SMART" => SiemensCpuType.S7200Smart,
            "S7300" => SiemensCpuType.S7300,
            "S7400" => SiemensCpuType.S7400,
            "S71200" => SiemensCpuType.S71200,
            "S71500" => SiemensCpuType.S71500,
            _ => throw new InvalidOperationException("RESOURCE_PLC_PROFILE_INVALID: Unsupported S7 CPU type.")
        };

    private static IPlcClient CreateClient(string ipAddress, int port, SiemensCpuType cpuType, int rack, int slot)
    {
        var client = PlcClientFactory.CreateSiemensS7(ipAddress, cpuType, rack, slot);
        if (client is SiemensS7Client typedClient)
            typedClient.Port = port;
        return client;
    }
}
