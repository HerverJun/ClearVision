// SerialCommunicationOperator.cs
// 串口通信算子 - RS-232// 功能实现485 PLC 通信
// 作者：蘅芜君

using System.Collections.Concurrent;
using System.IO.Ports;
using System.Text;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 串口通信算子 - RS-232/485 PLC 通信
/// SerialCommunication = 46
/// </summary>
[OperatorMeta(
    DisplayName = "串口通信",
    Description = "RS-232/485 串口数据收发",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "serial",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于共享串口池租约与定界符/字节间静默防截断拼包的 RS-232/485 通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolveSerial + SharedPortPool(System.IO.Ports.SerialPort) + ReadCompleteResponseAsync",
    ImplementationStrategy = "通过服务端 ProfileId 解析权威物理串口参数（串口号、波特率、数据位、停止位、校验位），从引用计数与独占信号量保护的 SharedPortPool 获取长驻打开的串口租约，发送前清空残留接收缓冲，再结合首包等待（ResponseWaitMs）、帧尾定界符（FrameDelimiter）与字节间静默窗口（InterCharacterTimeoutMs）循环拼包直至完整帧收齐或总超时。",
    TimeComplexity = "O(B)，B 为收发报文总字节数，延迟主要由串口波特率传输时间与设备响应延迟决定",
    TypicalLatency = "通常 10~200 ms（取决于波特率、ResponseWaitMs 及字节间静默等待）",
    SpaceComplexity = "O(B) MemoryStream 拼包缓冲，每物理端口在共享池中仅维持单一实例",
    SuitableUseCases = new[] { "与光源控制器、扫码枪、电子秤、单片机下位机或激光测距仪进行 ASCII/UTF-8 指令或 HEX 二进制帧问答通信。", "分片到达的低速 RS-232/485 串口设备完整响应帧可靠拼包（避免首字节到达即半包截断）。" },
    UnsuitableUseCases = new[] { "标准 Modbus RTU 寄存器字典映射访问（需手动构造并校验 CRC16 HEX 报文，或改用以太网网关走 Modbus TCP）。", "无主从问答节拍、由外部设备全双工高频异步主动推送的无界连续字节流监听。" },
    KnownLimitations = new[] { "运行时物理串口号、波特率、数据位、停止位和校验位均以服务端授权的 ProfileId 配置为唯一权威来源，忽略节点本地同名静态字段。", "在 HEX 编码模式下，因原始字节流不可按文本编码解析，FrameDelimiter 帧尾定界符不生效，将自动依赖 InterCharacterTimeoutMs 字节间静默超时收齐报文。" },
    Dependencies = new[] { "System.IO.Ports" }
)]
[InputPort("Data", "发送数据", PortDataType.Any, IsRequired = false, Description = "可选的上游动态发送内容（按 Data > JudgmentValue > Value 优先级读取，非空时覆盖静态 SendData）。")]
[OutputPort("Response", "接收数据", PortDataType.Any, Description = "解码后的串口响应字符串（HEX 模式下输出以空格分隔的大写十六进制字节串，无回包时为空字符串）。")]
[OperatorParam("ProfileId", "串口Profile", "string", DefaultValue = "", Description = "服务端预授权的串口资源 Profile 标识（必填，运行时以此配置的物理端口与串口通信参数为准）。")]
[OperatorParam("PortName", "串口号", "string", DefaultValue = "COM1", Description = "串口设备名称（如 Windows 下 COM1 或 Linux 下 /dev/ttyUSB0，受服务端串口 Profile 绑定管控）。")]
[OperatorParam("BaudRate", "波特率", "enum", DefaultValue = "9600", Options = new[] { "9600|9600波特", "19200|19200波特", "38400|38400波特", "57600|57600波特", "115200|115200波特" }, Description = "串口通信每秒传输符号速率（bps，需与下位机硬件设置一致，运行时由所选 Profile 权威决定）。")]
[OperatorParam("DataBits", "数据位", "int", DefaultValue = 8, Min = 5, Max = 8, Description = "每个串口字符帧包含的数据位长度（范围 5~8 位，常规工业设备为 8 位）。")]
[OperatorParam("StopBits", "停止位", "enum", DefaultValue = "One", Options = new[] { "One|1", "OnePointFive|1.5", "Two|2" }, Description = "串口帧尾停止位位数（1 位、1.5 位或 2 位，运行时由所选串口 Profile 权威决定）。")]
[OperatorParam("Parity", "校验位", "enum", DefaultValue = "None", Options = new[] { "None|无", "Odd|奇校验", "Even|偶校验" }, Description = "串口单字节奇偶校验方式（无校验、奇校验或偶校验，运行时由所选串口 Profile 权威决定）。")]
[OperatorParam("SendData", "发送内容", "string", DefaultValue = "", Description = "未提供上游动态输入时发送的静态报文（HEX 模式下填偶数位十六进制字节串，支持空格或连字符分隔）。")]
[OperatorParam("Encoding", "编码", "enum", DefaultValue = "UTF8", Options = new[] { "UTF8|UTF-8编码", "ASCII|ASCII编码", "HEX|十六进制(HEX)" }, Description = "收发报文的字节编解码格式：UTF-8 文本、ASCII 文本或原始十六进制（HEX）字节流。")]
[OperatorParam("TimeoutMs", "超时(毫秒)", "int", DefaultValue = 3000, Min = 100, Max = 30000, Description = "串口底层读写及单次完整响应帧拼包的最大总超时上限（毫秒，范围 100~30000）。")]
[OperatorParam("ResponseWaitMs", "响应等待(毫秒)", "int", DefaultValue = 100, Min = 0, Max = 30000, Description = "发送完成后等待下位机返回首个响应字节的最长等待时间（毫秒，0~30000，运行时自动钳制不超过 TimeoutMs）。")]
[OperatorParam("FrameDelimiter", "帧尾定界符", "string", DefaultValue = "", Description = "文本编码模式下的完整响应帧结束标记（支持 \\r、\\n、\\t 转义），命中后缀即刻结束读取返回；HEX 模式下无效。")]
[OperatorParam("InterCharacterTimeoutMs", "字节间超时(毫秒)", "int", DefaultValue = 15, Min = 0, Max = 1000, Description = "未配置帧尾定界符（或处于 HEX 模式）时判定分片报文收齐的字节间最大静默间隔（毫秒，范围 0~1000）。")]
public class SerialCommunicationOperator : OperatorBase
{
    internal const string InvalidStopBitsCode = "SERIAL_STOP_BITS_INVALID";
    internal const string InvalidParityCode = "SERIAL_PARITY_INVALID";
    internal const string InvalidEncodingCode = "SERIAL_ENCODING_INVALID";
    internal const string InvalidHexCode = "SERIAL_HEX_PAYLOAD_INVALID";

    private const int DefaultResponseWaitMs = 100;
    private const int ResponsePollIntervalMs = 10;
    private const int DefaultInterCharacterQuietMs = 15;

    private static readonly ConcurrentDictionary<string, PooledSerialPortEntry> SharedPortPool = new(StringComparer.OrdinalIgnoreCase);

    private readonly IExecutionResourceProfileResolver _resourceProfileResolver;
    private readonly Func<SerialPortConnectionSettings, ISerialPortConnection> _connectionFactory;
    private readonly bool _usesPooledHardwareConnections;

    public override OperatorType OperatorType => OperatorType.SerialCommunication;

    public SerialCommunicationOperator(ILogger<SerialCommunicationOperator> logger)
        : this(
            logger,
            DenyAllExecutionResourceProfileResolver.Instance,
            AcquirePooledConnection,
            usesPooledHardwareConnections: true)
    {
    }

    public SerialCommunicationOperator(
        ILogger<SerialCommunicationOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver)
        : this(logger, resourceProfileResolver, AcquirePooledConnection, usesPooledHardwareConnections: true)
    {
    }

    internal SerialCommunicationOperator(
        ILogger<SerialCommunicationOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver,
        Func<SerialPortConnectionSettings, ISerialPortConnection> connectionFactory,
        bool usesPooledHardwareConnections = false)
        : base(logger)
    {
        _resourceProfileResolver = resourceProfileResolver ??
            throw new ArgumentNullException(nameof(resourceProfileResolver));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _usesPooledHardwareConnections = usesPooledHardwareConnections;
    }

    public static void ClearSharedPortPool()
    {
        foreach (var key in SharedPortPool.Keys.ToArray())
        {
            if (SharedPortPool.TryRemove(key, out var entry))
            {
                entry.MarkDisposedAndReleasePoolReference();
            }
        }
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var resolution = _resourceProfileResolver.ResolveSerial(profileId);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return OperatorExecutionOutput.Failure($"{resolution.Code}: {resolution.Message}");
        }

        var resource = resolution.Resource;
        var portName = resource.PortName;
        var baudRate = resource.BaudRate;
        var dataBits = resource.DataBits;
        var stopBitsStr = resource.StopBits;
        var parityStr = resource.Parity;
        var timeoutMs = GetIntParam(@operator, "TimeoutMs", 3000);
        var responseWaitMs = Math.Clamp(GetIntParam(@operator, "ResponseWaitMs", DefaultResponseWaitMs), 0, timeoutMs);
        // 优先使用上游连线到 "发送数据" 端口的动态值，否则回退到参数面板中的静态内容。
        var sendData = ResolveSendData(@operator, inputs);
        var encoding = GetStringParam(@operator, "Encoding", "UTF8");

        if (!TryParseStopBits(stopBitsStr, out var stopBits))
        {
            return OperatorExecutionOutput.Failure(
                $"{InvalidStopBitsCode}: StopBits must be One, OnePointFive, or Two.");
        }

        if (!TryParseParity(parityStr, out var parity))
        {
            return OperatorExecutionOutput.Failure(
                $"{InvalidParityCode}: Parity must be None, Odd, or Even.");
        }

        if (!TryResolveEncoding(encoding, out var textEncoding))
        {
            return OperatorExecutionOutput.Failure(
                $"{InvalidEncodingCode}: Encoding must be UTF8, ASCII, or HEX.");
        }

        // 验证数据位范围
        if (dataBits < 5 || dataBits > 8)
        {
            return OperatorExecutionOutput.Failure("数据位必须在 5-8 之间");
        }

        byte[]? bytesToSend = null;
        if (!string.IsNullOrEmpty(sendData))
        {
            if (encoding == "HEX")
            {
                if (!TryParseHexPayload(sendData, out bytesToSend, out var hexError))
                {
                    return OperatorExecutionOutput.Failure(hexError);
                }
            }
            else
            {
                bytesToSend = textEncoding!.GetBytes(sendData);
            }
        }

        using var port = _connectionFactory(new SerialPortConnectionSettings(
            portName,
            baudRate,
            parity,
            dataBits,
            stopBits,
            timeoutMs));

        try
        {
            await port.OpenAsync(cancellationToken);

            // 发送数据
            if (bytesToSend is not null)
            {
                await port.WriteAsync(bytesToSend, cancellationToken);
                Logger.LogInformation("[SerialCommunication] 已发送 {Bytes} 字节到 {Port}", bytesToSend.Length, portName);
            }

            // 接收完整响应帧（支持分片到达拼包、帧尾定界符与字节间静默超时，杜绝首字节半包截断）
            var frameDelimiter = GetStringParam(@operator, "FrameDelimiter", string.Empty);
            var interCharacterQuietMs = Math.Clamp(
                GetIntParam(@operator, "InterCharacterTimeoutMs", _usesPooledHardwareConnections ? DefaultInterCharacterQuietMs : 5),
                0,
                1000);
            byte[]? delimiterBytes = !string.IsNullOrEmpty(frameDelimiter) && textEncoding != null
                ? textEncoding.GetBytes(UnescapeControlSequences(frameDelimiter))
                : null;

            var receivedPayload = await ReadCompleteResponseAsync(
                port,
                responseWaitMs,
                timeoutMs,
                interCharacterQuietMs,
                delimiterBytes,
                cancellationToken);
            var bytesReceived = receivedPayload.Length;
            string response = "";
            if (bytesReceived > 0)
            {
                response = encoding == "HEX"
                    ? BitConverter.ToString(receivedPayload).Replace("-", " ")
                    : textEncoding!.GetString(receivedPayload);

                Logger.LogDebug("[SerialCommunication] 从 {Port} 接收 {Bytes} 字节", portName, bytesReceived);
            }

            var output = new Dictionary<string, object>
            {
                { "Response", response },
                { "BytesReceived", bytesReceived },
                { "Port", portName },
                { "BaudRate", baudRate },
                { "Success", true }
            };

            return OperatorExecutionOutput.Success(output);
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} 访问被拒绝", portName);
            return OperatorExecutionOutput.Failure($"串口 {portName} 访问被拒绝，请检查串口是否被其他程序占用");
        }
        catch (IOException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} IO 错误", portName);
            return OperatorExecutionOutput.Failure($"串口 {portName} IO 错误: {ex.Message}");
        }
        catch (TimeoutException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} 操作超时", portName);
            return OperatorExecutionOutput.Failure($"串口 {portName} 操作超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口通信失败: {Port}", portName);
            return OperatorExecutionOutput.Failure($"串口通信失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 解析实际要发送的数据：优先读取上游连线（"Data" 端口，以及展平合并进 inputs 的常见结果键），
    /// 无连线时回退到参数面板中的静态 <c>SendData</c>。这样视觉结果才能真正通过画布连线发往串口设备。
    /// </summary>
    private string ResolveSendData(Operator @operator, Dictionary<string, object>? inputs)
    {
        var staticValue = GetStringParam(@operator, "SendData", "");

        if (inputs == null || inputs.Count == 0)
        {
            return staticValue;
        }

        // 优先级：显式 "Data" 端口 > 判断结果 > 通用 Value。与 PLC 算子的 ResolveWriteValue 保持一致。
        foreach (var key in new[] { "Data", "JudgmentValue", "Value" })
        {
            if (inputs.TryGetValue(key, out var value) && value != null)
            {
                var stringValue = value.ToString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(stringValue))
                {
                    Logger.LogDebug("[SerialCommunication] 使用上游动态发送数据: Key={Key}", key);
                    return stringValue;
                }
            }
        }

        return staticValue;
    }

    private static async Task<byte[]> ReadCompleteResponseAsync(
        ISerialPortConnection port,
        int responseWaitMs,
        int totalTimeoutMs,
        int interCharacterQuietMs,
        byte[]? delimiterBytes,
        CancellationToken cancellationToken)
    {
        var available = await WaitForAvailableBytesAsync(port, responseWaitMs, cancellationToken);
        if (available <= 0)
        {
            return [];
        }

        using var accumulator = new MemoryStream(Math.Max(available, 64));
        var totalDeadline = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(responseWaitMs, totalTimeoutMs));

        while (true)
        {
            while (available > 0)
            {
                var chunk = new byte[available];
                var read = await port.ReadAsync(chunk, cancellationToken);
                if (read <= 0)
                {
                    break;
                }

                accumulator.Write(chunk, 0, read);
                if (delimiterBytes is { Length: > 0 } && EndsWithSequence(accumulator, delimiterBytes))
                {
                    return accumulator.ToArray();
                }

                available = port.BytesToRead;
            }

            var hasDelimiter = delimiterBytes is { Length: > 0 };
            if ((!hasDelimiter && interCharacterQuietMs <= 0) || DateTimeOffset.UtcNow >= totalDeadline)
            {
                break;
            }

            var remainingTotalMs = (int)Math.Max(0, (totalDeadline - DateTimeOffset.UtcNow).TotalMilliseconds);
            var waitBudgetMs = hasDelimiter
                ? remainingTotalMs
                : Math.Min(interCharacterQuietMs, remainingTotalMs);
            if (waitBudgetMs <= 0)
            {
                break;
            }

            available = await WaitForAvailableBytesAsync(port, waitBudgetMs, cancellationToken);
            if (available <= 0)
            {
                break;
            }
        }

        return accumulator.ToArray();
    }

    private static bool EndsWithSequence(MemoryStream stream, byte[] suffix)
    {
        if (stream.Length < suffix.Length)
        {
            return false;
        }

        var buffer = stream.GetBuffer();
        var start = (int)stream.Length - suffix.Length;
        for (var i = 0; i < suffix.Length; i++)
        {
            if (buffer[start + i] != suffix[i])
            {
                return false;
            }
        }

        return true;
    }

    private static string UnescapeControlSequences(string raw)
    {
        return raw.Replace("\\r", "\r", StringComparison.Ordinal)
                  .Replace("\\n", "\n", StringComparison.Ordinal)
                  .Replace("\\t", "\t", StringComparison.Ordinal);
    }

    private static async Task<int> WaitForAvailableBytesAsync(
        ISerialPortConnection port,
        int responseWaitMs,
        CancellationToken cancellationToken)
    {
        var available = port.BytesToRead;
        if (available > 0 || responseWaitMs <= 0)
        {
            return available;
        }

        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(responseWaitMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var remainingMs = (int)Math.Max(0, (deadline - DateTimeOffset.UtcNow).TotalMilliseconds);
            if (remainingMs == 0)
            {
                break;
            }

            await Task.Delay(Math.Min(ResponsePollIntervalMs, remainingMs), cancellationToken);
            available = port.BytesToRead;
            if (available > 0)
            {
                return available;
            }
        }

        return port.BytesToRead;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var profileId = GetStringParam(@operator, "ProfileId", string.Empty);
        var resolution = _resourceProfileResolver.ResolveSerial(profileId);
        if (!resolution.Resolved || resolution.Resource == null)
        {
            return ValidationResult.Invalid($"{resolution.Code}: {resolution.Message}");
        }

        var resource = resolution.Resource;
        var portName = resource.PortName;
        var baudRate = resource.BaudRate;
        var dataBits = resource.DataBits;
        var stopBits = resource.StopBits;
        var parity = resource.Parity;
        var encoding = GetStringParam(@operator, "Encoding", "UTF8");
        var sendData = GetStringParam(@operator, "SendData", string.Empty);

        if (string.IsNullOrWhiteSpace(portName))
        {
            return ValidationResult.Invalid("串口号不能为空");
        }

        if (baudRate <= 0)
        {
            return ValidationResult.Invalid("波特率必须大于 0");
        }

        if (dataBits < 5 || dataBits > 8)
        {
            return ValidationResult.Invalid("数据位必须在 5-8 之间");
        }

        if (!TryParseStopBits(stopBits, out _))
        {
            return ValidationResult.Invalid(
                $"{InvalidStopBitsCode}: StopBits must be One, OnePointFive, or Two.");
        }

        if (!TryParseParity(parity, out _))
        {
            return ValidationResult.Invalid(
                $"{InvalidParityCode}: Parity must be None, Odd, or Even.");
        }

        if (!TryResolveEncoding(encoding, out _))
        {
            return ValidationResult.Invalid(
                $"{InvalidEncodingCode}: Encoding must be UTF8, ASCII, or HEX.");
        }

        if (encoding == "HEX" &&
            !string.IsNullOrEmpty(sendData) &&
            !TryParseHexPayload(sendData, out _, out var hexError))
        {
            return ValidationResult.Invalid(hexError);
        }

        return ValidationResult.Valid();
    }

    private static bool TryParseStopBits(string value, out StopBits stopBits)
    {
        stopBits = value switch
        {
            "One" => StopBits.One,
            "OnePointFive" => StopBits.OnePointFive,
            "Two" => StopBits.Two,
            _ => default
        };
        return value is "One" or "OnePointFive" or "Two";
    }

    private static bool TryParseParity(string value, out Parity parity)
    {
        parity = value switch
        {
            "None" => Parity.None,
            "Odd" => Parity.Odd,
            "Even" => Parity.Even,
            _ => default
        };
        return value is "None" or "Odd" or "Even";
    }

    private static bool TryResolveEncoding(string value, out Encoding? encoding)
    {
        encoding = value switch
        {
            "UTF8" => Encoding.UTF8,
            "ASCII" => Encoding.ASCII,
            "HEX" => null,
            _ => null
        };
        return value is "UTF8" or "ASCII" or "HEX";
    }

    internal static bool TryParseHexPayload(
        string payload,
        out byte[] bytes,
        out string error)
    {
        var normalized = payload.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);
        bytes = [];

        if (normalized.Length % 2 != 0)
        {
            error = $"{InvalidHexCode}: HEX payload must contain an even number of hexadecimal characters.";
            return false;
        }

        if (normalized.Any(character =>
                character is not (>= '0' and <= '9') and
                not (>= 'A' and <= 'F') and
                not (>= 'a' and <= 'f')))
        {
            error = $"{InvalidHexCode}: HEX payload contains an invalid byte token.";
            return false;
        }

        bytes = new byte[normalized.Length / 2];
        for (var index = 0; index < normalized.Length; index += 2)
        {
            bytes[index / 2] = Convert.ToByte(normalized.Substring(index, 2), 16);
        }

        error = string.Empty;
        return true;
    }

    internal readonly record struct SerialPortConnectionSettings(
        string PortName,
        int BaudRate,
        Parity Parity,
        int DataBits,
        StopBits StopBits,
        int TimeoutMs);

    internal interface ISerialPortConnection : IDisposable
    {
        int BytesToRead { get; }

        Task OpenAsync(CancellationToken cancellationToken);

        Task WriteAsync(byte[] bytes, CancellationToken cancellationToken);

        Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken);
    }

    private static ISerialPortConnection AcquirePooledConnection(SerialPortConnectionSettings settings)
    {
        while (true)
        {
            var entry = SharedPortPool.GetOrAdd(settings.PortName, portName => new PooledSerialPortEntry(portName));
            if (entry.TryRetain())
            {
                return new PooledSerialPortLease(entry, settings);
            }

            // Entry was concurrently removed & retired by ClearSharedPortPool; drop stale mapping if still present and retry.
            SharedPortPool.TryRemove(new KeyValuePair<string, PooledSerialPortEntry>(settings.PortName, entry));
        }
    }

    private sealed class PooledSerialPortEntry
    {
        private readonly SemaphoreSlim _exclusiveLock = new(1, 1);
        private SerialPort? _port;
        private SerialPortConnectionSettings _activeSettings;
        private int _refCount = 1; // 1 owned by SharedPortPool until removed
        private volatile bool _disposed;

        public PooledSerialPortEntry(string portName)
        {
            PortName = portName;
        }

        public string PortName { get; }

        public bool TryRetain()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current <= 0 || _disposed)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public void ReleaseReference()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                CloseCurrentPortSafe();
                _exclusiveLock.Dispose();
            }
        }

        public void MarkDisposedAndReleasePoolReference()
        {
            _disposed = true;
            ReleaseReference();
        }

        public async Task<SerialPort> AcquireOpenPortAsync(SerialPortConnectionSettings settings, CancellationToken cancellationToken)
        {
            await _exclusiveLock.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var needsRecreate = _port == null ||
                                    _activeSettings.BaudRate != settings.BaudRate ||
                                    _activeSettings.Parity != settings.Parity ||
                                    _activeSettings.DataBits != settings.DataBits ||
                                    _activeSettings.StopBits != settings.StopBits;

                if (needsRecreate)
                {
                    CloseCurrentPortSafe();
                    _port = new SerialPort(
                        settings.PortName,
                        settings.BaudRate,
                        settings.Parity,
                        settings.DataBits,
                        settings.StopBits);
                    _activeSettings = settings;
                }

                _port!.ReadTimeout = settings.TimeoutMs;
                _port.WriteTimeout = settings.TimeoutMs;

                if (!_port.IsOpen)
                {
                    await Task.Run(_port.Open, cancellationToken);
                }

                return _port;
            }
            catch
            {
                CloseCurrentPortSafe();
                _exclusiveLock.Release();
                throw;
            }
        }

        public void ReleaseLease(bool faulted)
        {
            if (faulted || _disposed)
            {
                CloseCurrentPortSafe();
            }

            _exclusiveLock.Release();
        }

        private void CloseCurrentPortSafe()
        {
            try
            {
                _port?.Dispose();
            }
            catch
            {
                // Ignore hardware teardown errors during fault recovery.
            }
            finally
            {
                _port = null;
            }
        }
    }

    private sealed class PooledSerialPortLease : ISerialPortConnection
    {
        private readonly PooledSerialPortEntry _entry;
        private readonly SerialPortConnectionSettings _settings;
        private SerialPort? _acquiredPort;
        private int _referenceReleased;
        private bool _faulted;

        public PooledSerialPortLease(PooledSerialPortEntry entry, SerialPortConnectionSettings settings)
        {
            _entry = entry;
            _settings = settings;
        }

        public int BytesToRead => _acquiredPort?.IsOpen == true ? _acquiredPort.BytesToRead : 0;

        public async Task OpenAsync(CancellationToken cancellationToken)
        {
            _acquiredPort = await _entry.AcquireOpenPortAsync(_settings, cancellationToken);
        }

        public async Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            if (_acquiredPort == null)
            {
                throw new InvalidOperationException("Serial port lease is not open.");
            }

            try
            {
                _acquiredPort.DiscardInBuffer();
                await _acquiredPort.BaseStream.WriteAsync(bytes.AsMemory(0, bytes.Length), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
            {
                _faulted = true;
                throw;
            }
        }

        public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            if (_acquiredPort == null)
            {
                throw new InvalidOperationException("Serial port lease is not open.");
            }

            try
            {
                return await _acquiredPort.BaseStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
            {
                _faulted = true;
                throw;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _acquiredPort, null) != null)
            {
                _entry.ReleaseLease(_faulted);
            }

            if (Interlocked.Exchange(ref _referenceReleased, 1) == 0)
            {
                _entry.ReleaseReference();
            }
        }
    }
}
