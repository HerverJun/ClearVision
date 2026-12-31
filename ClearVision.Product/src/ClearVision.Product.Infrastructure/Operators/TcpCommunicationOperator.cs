// TcpCommunicationOperator.cs
// TCP/IP 通信算子 - 委托全局 TCP 设备管理器执行精简收发通信

using System.Globalization;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// TCP/IP 通信算子 - 仅引用服务端权威 TCP 通讯 Profile，提供纯粹的收发原语。
/// </summary>
[OperatorMeta(
    DisplayName = "TCP通信",
    Description = "基于服务端 TCP Profile 执行发送与接收通信",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "tcp",
    Keywords = new[] { "TCP", "网络", "Socket", "通信", "发送", "接收", "IP", "Communication" },
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "基于全局 TCP 设备管理器的 Profile 化收发通信",
    CoreApi = "ITcpDeviceManager.SendAsync",
    ImplementationStrategy = "仅引用服务端预配置的权威 TCP Profile，不做裸 IP/Port 连接与复杂内嵌协议解析；支持发送并接收、仅发送与仅接收三种操作模式，支持文本（UTF-8/ASCII/GBK 或跟随 Profile）与 HEX 数据格式，支持 Raw、按行、自定义分隔符与固定字节长度四种断帧方式及可选结束符剥离。",
    TimeComplexity = "O(L_req + L_resp)，L_req 与 L_resp 为发送与接收字节数",
    TypicalLatency = "局域网持久连接单次收发通常 1~20 ms（受对端处理时延与 TimeoutMs 约束）",
    SpaceComplexity = "O(L_req + L_resp)",
    SuitableUseCases = new[] { "与工业机器人、扫码器、激光打标机或上位机通过 TCP Client/Server 进行文本或 HEX 报文收发。", "结合下游字符串格式化、JSON 提取或条件判断算子实现可组合的协议编解码与流程分支。" },
    UnsuitableUseCases = new[] { "未在服务端通讯中心注册 Profile 的临时裸 IP:Port 直连。", "西门子 S7、三菱 MC、欧姆龙 FINS、Modbus TCP 等标准工业 PLC 寄存器协议（应使用对应专用算子）。" },
    KnownLimitations = new[] { "单帧最大接收长度为 1MB（1048576 字节），超限或半包提前断连会明确失败并断开连接。", "复杂响应字段提取与判定应交由下游字符串/JSON/比较算子完成，本算子仅负责可靠收发；TCP Server 模式下留空 TargetClientEndpoint 时默认投递至最新连接的客户端，多客户端场景建议显式指定 TargetClientEndpoint（IP:Port 或 IP）。" }
)]
[OperatorGenerationDependency(typeof(TcpDeviceManager))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Data", "发送数据", PortDataType.Any, IsRequired = false, Description = "可选的上游发送数据；非仅接收模式下非空时优先于静态 SendData 发送（字符串直发，非字符串 JSON 序列化）。")]
[OutputPort("Response", "响应内容", PortDataType.String, Description = "接收并解码后的响应字符串（仅发送模式为空字符串）。")]
[OutputPort("IsSuccess", "是否成功", PortDataType.Boolean, Description = "本次 TCP 通信操作是否成功完成。")]
[OutputPort("BytesReceived", "接收字节数", PortDataType.Integer, Description = "实际从对端接收到的原始字节数（仅发送模式为 0）。")]
[OperatorParam("ProfileId", "通讯 Profile", "string", DefaultValue = "", IsRequired = true, Description = "服务端预配置的权威 TCP 通讯 Profile 标识（必填）。")]
[OperatorParam("Operation", "操作类型", "enum", DefaultValue = "SendAndReceive", Options = new[] { "SendAndReceive|发送并接收", "SendOnly|仅发送", "ReceiveOnly|仅接收" }, Description = "选择 TCP 通信操作类型。")]
[OperatorParam("SendData", "发送内容", "string", DefaultValue = "", IsRequired = false, Description = "未提供上游 Data 输入时的静态发送内容（文本模式支持 \\r、\\n、\\t、\\\\ 转义）。")]
[OperatorParam("DataFormat", "数据格式", "enum", DefaultValue = "Text", Options = new[] { "Text|文本", "Hex|十六进制" }, Description = "收发报文的数据格式。")]
[OperatorParam("Encoding", "字符编码", "enum", DefaultValue = "Profile", Options = new[] { "Profile|跟随Profile", "UTF8|UTF-8", "ASCII|ASCII", "GBK|GBK" }, Description = "文本模式下的字符编码（Profile 表示跟随所选 TCP Profile 配置）。")]
[OperatorParam("ReceiveEndMode", "接收结束条件", "enum", DefaultValue = "Profile", Options = new[] { "Profile|跟随Profile", "Raw|自动断帧(Raw)", "Line|按行结束", "Delimiter|自定义分隔符", "FixedLength|固定字节长度" }, Description = "接收响应时的帧结束判定方式。")]
[OperatorParam("Delimiter", "结束分隔符", "string", DefaultValue = "\\r\\n", IsRequired = false, Description = "自定义分隔符模式下的帧结束标记（支持 \\r、\\n、\\t、\\\\ 转义）。")]
[OperatorParam("FixedLength", "固定接收长度", "int", DefaultValue = 0, Min = 0, Max = 1048576, IsRequired = false, Description = "固定字节长度模式下需接收的字节数（1~1048576）。")]
[OperatorParam("StripDelimiter", "移除结束符", "bool", DefaultValue = true, IsRequired = false, Description = "启用后自动移除按行或自定义分隔符响应末尾的结束符。")]
[OperatorParam("TimeoutMs", "超时时间(ms)", "int", DefaultValue = 0, Min = 0, Max = 600000, IsRequired = false, Description = "单次操作超时时间（毫秒）；0 表示跟随所选 TCP Profile 超时配置。")]
[OperatorParam("DrainBeforeReceive", "接收前清残留", "bool", DefaultValue = false, IsRequired = false, Description = "启用后在 ReceiveOnly 接收前清空旧缓冲，防止上一周期残留帧污染本次接收结果。")]
[OperatorParam("TargetClientEndpoint", "目标客户端(Server)", "string", DefaultValue = "", IsRequired = false, Description = "仅 TCP Server 模式有效；可指定目标客户端 IP:Port 或 IP，留空时默认投递至最新连接的客户端。")]
[OperatorParameterRule("ProfileId", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.TcpProfile, ReasonCode = "TCP_PROFILE_REQUIRED")]
[OperatorParameterRule("SendData", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, DisabledWhenAll = new[] { "Operation==ReceiveOnly" }, ReasonCode = "TCP_SEND_DATA_DISABLED_FOR_RECEIVE_ONLY")]
[OperatorParameterRule("Encoding", DisabledWhenAll = new[] { "DataFormat==Hex" }, ReasonCode = "TCP_ENCODING_DISABLED_FOR_HEX")]
[OperatorParameterRule("ReceiveEndMode", DisabledWhenAll = new[] { "Operation==SendOnly" }, ReasonCode = "TCP_RECEIVE_MODE_DISABLED_FOR_SEND_ONLY")]
[OperatorParameterRule("Delimiter", RequiredWhenAll = new[] { "Operation!=SendOnly", "ReceiveEndMode==Delimiter" }, EnabledWhenAll = new[] { "Operation!=SendOnly", "ReceiveEndMode==Delimiter" }, ReasonCode = "TCP_DELIMITER_REQUIRED_FOR_DELIMITER_MODE")]
[OperatorParameterRule("FixedLength", RequiredWhenAll = new[] { "Operation!=SendOnly", "ReceiveEndMode==FixedLength" }, EnabledWhenAll = new[] { "Operation!=SendOnly", "ReceiveEndMode==FixedLength" }, ReasonCode = "TCP_FIXED_LENGTH_REQUIRED_FOR_FIXED_LENGTH_MODE")]
[OperatorParameterRule("StripDelimiter", DisabledWhenAny = new[] { "Operation==SendOnly", "ReceiveEndMode==Profile" }, ReasonCode = "TCP_STRIP_DELIMITER_DISABLED_FOR_SEND_ONLY_OR_PROFILE")]
[OperatorParameterRule("DrainBeforeReceive", DisabledWhenAll = new[] { "Operation==SendOnly" }, ReasonCode = "TCP_DRAIN_DISABLED_FOR_SEND_ONLY")]
public class TcpCommunicationOperator : OperatorBase
{
    private static readonly string[] DeclaredInputPorts = ["Data"];
    private static readonly string[] ValidOperations = ["SendAndReceive", "SendOnly", "ReceiveOnly"];
    private static readonly string[] ValidDataFormats = ["Text", "Hex"];
    private static readonly string[] ValidEncodings = ["Profile", "UTF8", "ASCII", "GBK"];
    private static readonly string[] ValidReceiveEndModes = ["Profile", "Raw", "Line", "Delimiter", "FixedLength"];

    private readonly ITcpDeviceManager _tcpDeviceManager;
    private readonly IExecutionResourceProfileResolver? _profileResolver;

    public override OperatorType OperatorType => OperatorType.TcpCommunication;

    public TcpCommunicationOperator(ILogger<TcpCommunicationOperator> logger, ITcpDeviceManager tcpDeviceManager)
        : base(logger)
    {
        _tcpDeviceManager = tcpDeviceManager ?? throw new ArgumentNullException(nameof(tcpDeviceManager));
        _profileResolver = null;
    }

    public TcpCommunicationOperator(
        ILogger<TcpCommunicationOperator> logger,
        ITcpDeviceManager tcpDeviceManager,
        IExecutionResourceProfileResolver executionResourceProfileResolver)
        : base(logger)
    {
        _tcpDeviceManager = tcpDeviceManager ?? throw new ArgumentNullException(nameof(tcpDeviceManager));
        _profileResolver = executionResourceProfileResolver ?? throw new ArgumentNullException(nameof(executionResourceProfileResolver));
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputPorts, out var portError))
            return OperatorExecutionOutput.Failure(portError);

        if (!TryParseParameters(@operator, out var parsed, out var paramError))
            return OperatorExecutionOutput.Failure(paramError);

        if (_profileResolver != null)
        {
            var resolution = _profileResolver.ResolveTcp(parsed.ProfileId, parsed.Operation);
            if (!resolution.Resolved || resolution.Resource == null)
                return OperatorExecutionOutput.Failure($"{resolution.Code}: {resolution.Message}");
        }

        var isHex = parsed.DataFormat == "Hex";
        string payload;
        if (parsed.Operation == "ReceiveOnly")
        {
            payload = string.Empty;
        }
        else if (!TryResolvePayload(inputs, parsed.SendData, isHex, out payload, out var payloadError))
        {
            return OperatorExecutionOutput.Failure(payloadError);
        }

        var request = new TcpDeviceSendRequest(
            Payload: payload,
            IsHex: isHex,
            WaitResponse: parsed.Operation != "SendOnly",
            ResponseTimeoutMs: parsed.TimeoutMs > 0 ? parsed.TimeoutMs : null,
            Operation: parsed.Operation,
            EncodingOverride: !isHex && parsed.Encoding != "Profile" ? parsed.Encoding : null,
            ReceiveEndModeOverride: parsed.Operation != "SendOnly" && parsed.ReceiveEndMode != "Profile" ? parsed.ReceiveEndMode : null,
            DelimiterOverride: parsed.Operation != "SendOnly" && parsed.ReceiveEndMode == "Delimiter" ? parsed.DecodedDelimiter : null,
            FixedLengthOverride: parsed.Operation != "SendOnly" && parsed.ReceiveEndMode == "FixedLength" ? parsed.FixedLength : null,
            StripDelimiter: parsed.Operation != "SendOnly" && parsed.StripDelimiter);

        TcpDeviceSendResult result;
        try
        {
            var needsAdvanced = parsed.DrainBeforeReceive || !string.IsNullOrWhiteSpace(parsed.TargetClientEndpoint);
            result = needsAdvanced && _tcpDeviceManager is TcpDeviceManager concreteManager
                ? await concreteManager.SendAsync(
                    parsed.ProfileId,
                    request,
                    new TcpSendAdvancedOptions(parsed.DrainBeforeReceive, parsed.TargetClientEndpoint),
                    cancellationToken)
                : await _tcpDeviceManager.SendAsync(parsed.ProfileId, request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }

        if (!result.Success)
            return OperatorExecutionOutput.Failure(string.IsNullOrWhiteSpace(result.Message) ? "TCP 通信失败。" : result.Message);

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Response"] = result.Response ?? string.Empty,
            ["IsSuccess"] = true,
            ["BytesReceived"] = result.BytesReceived
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!TryParseParameters(@operator, out var parsed, out var error))
            return ValidationResult.Invalid(error);

        if (_profileResolver != null)
        {
            var resolution = _profileResolver.ResolveTcp(parsed.ProfileId, parsed.Operation);
            if (!resolution.Resolved || resolution.Resource == null)
                return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");
        }

        return ValidationResult.Valid();
    }

    private static readonly JsonSerializerOptions StrictPayloadJsonOptions = new();

    private static bool TryResolvePayload(
        Dictionary<string, object>? inputs,
        string sendData,
        bool isHex,
        out string payload,
        out string error)
    {
        error = string.Empty;
        if (inputs != null && inputs.TryGetValue("Data", out var rawInput))
        {
            var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawInput);
            if (unwrapped is not null)
            {
                if ((unwrapped is double d && !double.IsFinite(d)) ||
                    (unwrapped is float f && !float.IsFinite(f)))
                {
                    payload = string.Empty;
                    error = "TCP_PAYLOAD_NONFINITE: 发送载荷包含非有限浮点数值 (NaN/Infinity)。";
                    return false;
                }

                try
                {
                    payload = unwrapped is string text
                        ? text
                        : JsonSerializer.Serialize(unwrapped, StrictPayloadJsonOptions);
                    return true;
                }
                catch (ArgumentException ex)
                {
                    payload = string.Empty;
                    error = $"TCP_PAYLOAD_NONFINITE: 发送载荷包含非有限浮点数值或非法 JSON 数值: {ex.Message}";
                    return false;
                }
                catch (Exception ex) when (ex is NotSupportedException or JsonException)
                {
                    payload = string.Empty;
                    error = $"TCP_PAYLOAD_SERIALIZATION_FAILED: 无法序列化发送载荷: {ex.Message}";
                    return false;
                }
            }
        }

        payload = isHex ? sendData : UnescapeControlSequences(sendData);
        return true;
    }

    private static bool TryParseParameters(Operator? @operator, out ParsedTcpParameters parsed, out string error)
    {
        parsed = default;
        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seenParams.Add(param.Name))
            {
                error = $"TCP_DUPLICATE_PARAMETER_CONFLICT: 参数名 '{param.Name}' 存在大小写重复冲突。";
                return false;
            }
        }

        if (@operator.Parameters.Any(p =>
                string.Equals(p.Name, "IpAddress", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, "Port", StringComparison.OrdinalIgnoreCase)))
        {
            error = "TCP_RAW_ENDPOINT_FORBIDDEN: 禁止在节点参数中直填 IpAddress/Port，请改用服务端 ProfileId。";
            return false;
        }

        if (!TryReadString(@operator, "ProfileId", string.Empty, out var rawProfileId, out error))
            return false;

        var profileId = rawProfileId.Trim();
        if (OperatorParameterValueSemantics.IsMissing(profileId))
        {
            error = "TCP_PROFILE_REQUIRED: TCP 通信必须指定服务端 ProfileId。";
            return false;
        }

        if (!TryReadEnum(@operator, "Operation", "SendAndReceive", ValidOperations, out var operation, out error) ||
            !TryReadString(@operator, "SendData", string.Empty, out var sendData, out error) ||
            !TryReadEnum(@operator, "DataFormat", "Text", ValidDataFormats, out var dataFormat, out error) ||
            !TryReadEnum(@operator, "Encoding", "Profile", ValidEncodings, out var encoding, out error) ||
            !TryReadEnum(@operator, "ReceiveEndMode", "Profile", ValidReceiveEndModes, out var receiveEndMode, out error) ||
            !TryReadString(@operator, "Delimiter", "\\r\\n", out var rawDelimiter, out error) ||
            !TryReadStrictInt(@operator, "FixedLength", 0, out var fixedLength, out error) ||
            !TryReadBool(@operator, "StripDelimiter", true, out var stripDelimiter, out error) ||
            !TryReadStrictInt(@operator, "TimeoutMs", 0, out var timeoutMs, out error) ||
            !TryReadBool(@operator, "DrainBeforeReceive", false, out var drainBeforeReceive, out error) ||
            !TryReadString(@operator, "TargetClientEndpoint", string.Empty, out var targetClientEndpoint, out error))
            return false;

        if (fixedLength is < 0 or > TcpCommunicationProfile.MaxFrameBytes)
        {
            error = $"参数 'FixedLength' 必须在 0-{TcpCommunicationProfile.MaxFrameBytes} 之间（当前值：{fixedLength}）。";
            return false;
        }

        if (timeoutMs is < 0 or > TcpCommunicationProfile.MaxTimeoutMs)
        {
            error = $"参数 'TimeoutMs' 必须在 0-{TcpCommunicationProfile.MaxTimeoutMs} 之间（当前值：{timeoutMs}）。";
            return false;
        }

        var decodedDelimiter = string.Empty;
        if (operation != "SendOnly" && receiveEndMode == "Delimiter")
        {
            if (string.IsNullOrEmpty(rawDelimiter) || OperatorParameterValueSemantics.IsPendingSentinel(rawDelimiter))
            {
                error = "自定义分隔符模式下必须指定非空结束分隔符 Delimiter。";
                return false;
            }

            if (dataFormat == "Hex")
            {
                var compact = new string(rawDelimiter.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
                if (compact.Length == 0 || compact.Length % 2 != 0)
                {
                    error = "HEX 模式下结束分隔符 Delimiter 必须为非空偶数位十六进制字节串。";
                    return false;
                }

                try
                {
                    _ = Convert.FromHexString(compact);
                }
                catch (FormatException)
                {
                    error = "HEX 模式下结束分隔符 Delimiter 包含非法字符。";
                    return false;
                }

                decodedDelimiter = rawDelimiter.Trim();
            }
            else
            {
                decodedDelimiter = UnescapeControlSequences(rawDelimiter);
                if (string.IsNullOrEmpty(decodedDelimiter))
                {
                    error = "结束分隔符 Delimiter 不能为空。";
                    return false;
                }
            }
        }

        if (operation != "SendOnly" && receiveEndMode == "FixedLength" && fixedLength < 1)
        {
            error = $"固定字节长度模式下 FixedLength 必须在 1-{TcpCommunicationProfile.MaxFrameBytes} 之间（当前值：{fixedLength}）。";
            return false;
        }

        parsed = new ParsedTcpParameters(
            profileId,
            operation,
            OperatorParameterValueSemantics.IsPendingSentinel(sendData) ? string.Empty : sendData,
            dataFormat,
            encoding,
            receiveEndMode,
            decodedDelimiter,
            fixedLength,
            stripDelimiter,
            timeoutMs,
            drainBeforeReceive,
            targetClientEndpoint.Trim());
        error = string.Empty;
        return true;
    }

    private static object? FindRawParamValue(Operator @operator, string name)
    {
        var param = @operator.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return param is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(param.GetValue());
    }

    private static bool TryReadString(Operator @operator, string name, string defaultValue, out string value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        var raw = FindRawParamValue(@operator, name);
        if (raw is null) return true;
        if (raw is string text) { value = text; return true; }
        error = $"参数 '{name}' 必须为字符串类型（实际类型：{raw.GetType().Name}）。";
        return false;
    }

    private static bool TryReadEnum(Operator @operator, string name, string defaultValue, string[] allowed, out string value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        var raw = FindRawParamValue(@operator, name);
        if (raw is null) return true;
        if (raw is not string rawText)
        {
            error = $"参数 '{name}' 必须为有效枚举字符串（允许值：{string.Join(", ", allowed)}）。";
            return false;
        }

        var candidate = rawText.Trim();
        var sep = candidate.IndexOf('|', StringComparison.Ordinal);
        if (sep >= 0) candidate = candidate[..sep].Trim();

        foreach (var item in allowed)
        {
            if (string.Equals(candidate, item, StringComparison.OrdinalIgnoreCase))
            {
                value = item;
                return true;
            }
        }

        error = $"参数 '{name}' 的值 '{rawText}' 不受支持（允许值：{string.Join(", ", allowed)}）。";
        return false;
    }

    private static bool TryReadBool(Operator @operator, string name, bool defaultValue, out bool value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        var raw = FindRawParamValue(@operator, name);
        if (raw is null) return true;
        if (raw is bool b) { value = b; return true; }
        if (raw is string s && bool.TryParse(s.Trim(), out var parsed)) { value = parsed; return true; }
        error = $"参数 '{name}' 必须为布尔值（当前值：{raw}）。";
        return false;
    }

    private static bool TryReadStrictInt(Operator @operator, string name, int defaultValue, out int value, out string error)
    {
        value = defaultValue;
        error = string.Empty;
        var raw = FindRawParamValue(@operator, name);
        if (raw is null) return true;

        switch (raw)
        {
            case byte or sbyte or short or ushort or int:
                value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string text when !string.IsNullOrWhiteSpace(text) &&
                                  int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            default:
                error = $"参数 '{name}' 无法严格解析为整数（当前值：{raw}）。";
                return false;
        }
    }

    private static string UnescapeControlSequences(string input)
    {
        if (string.IsNullOrEmpty(input) || !input.Contains('\\', StringComparison.Ordinal))
            return input;

        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            if (input[i] == '\\' && i + 1 < input.Length)
            {
                var replacement = input[i + 1] switch
                {
                    'r' => '\r',
                    'n' => '\n',
                    't' => '\t',
                    '\\' => '\\',
                    _ => '\0'
                };
                if (replacement != '\0') { sb.Append(replacement); i++; continue; }
            }

            sb.Append(input[i]);
        }

        return sb.ToString();
    }

    private readonly record struct ParsedTcpParameters(
        string ProfileId,
        string Operation,
        string SendData,
        string DataFormat,
        string Encoding,
        string ReceiveEndMode,
        string DecodedDelimiter,
        int FixedLength,
        bool StripDelimiter,
        int TimeoutMs,
        bool DrainBeforeReceive,
        string TargetClientEndpoint);
}
