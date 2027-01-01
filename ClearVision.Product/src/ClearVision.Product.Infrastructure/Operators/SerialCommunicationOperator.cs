// SerialCommunicationOperator.cs
// 串口通信算子 - RS-232/485 工业设备通信

using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 串口通信算子 - RS-232/485 串口数据收发
/// SerialCommunication = 46
/// </summary>
[OperatorMeta(
    DisplayName = "串口通信",
    Description = "RS-232/485 串口数据收发",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "serial",
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "基于 KeyedConnectionPool 独占租约与单调超时预算/定界符截断拼包的 RS-232/485 串口通信",
    CoreApi = "IExecutionResourceProfileResolver.ResolveSerial + KeyedConnectionPool<SerialPort> + ReadCompleteResponseAsync",
    ImplementationStrategy = "强制通过服务端 ProfileId 解析权威物理串口配置（禁止在节点中直填串口号、波特率、数据位、停止位、校验位），由共享 KeyedConnectionPool 按串口号维护独占串行 I/O 租约并在配置变更、读写超时或超帧长时自动安全关闭与退休重建；支持 SendAndReceive/SendOnly/ReceiveOnly 三种模式、Text(UTF8/ASCII/GBK) 与 Hex 编解码、\\r/\\n/\\t/\\\\ 转义及行尾追加，接收阶段基于单调时钟总预算、1MB 帧上限与多帧粘包首定界符截断留尾实现可靠防死锁防 OOM 收包。",
    TimeComplexity = "O(B)，B 为单次收发报文总字节数（受 1MB MaxFrameBytes 硬上限保护）",
    TypicalLatency = "通常 10~200 ms（取决于波特率、首字节等待及字节间静默窗口）",
    SpaceComplexity = "O(B) 有界 MemoryStream 拼包缓冲（上限 1MB），每物理串口在共享池中最多维持单一活跃实例",
    SuitableUseCases = new[] { "与光源控制器、扫码枪、电子秤、单片机下位机或激光测距仪进行 UTF-8/ASCII/GBK 文本或 HEX 二进制帧收发通信。", "分片到达或多帧粘包的 RS-232/485 串口设备可靠定界符截断与字节间静默拼包。" },
    UnsuitableUseCases = new[] { "标准 Modbus RTU 寄存器字典映射访问（需手动构造并校验 CRC16 HEX 报文，或改用以太网网关走 Modbus TCP）。", "超过 1MB 单帧载荷的高吞吐无界连续流传输。" },
    KnownLimitations = new[] { "运行时物理串口号、波特率、数据位、停止位和校验位均以服务端授权的 ProfileId 配置为唯一权威来源，传入旧裸连接参数将被参数校验直接拒绝。", "单帧接收硬上限为 1MB（1048576 字节），超限时将中止读取并强制重置串口连接以防内存溢出。" },
    Dependencies = new[] { "System.IO.Ports" }
)]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Operators/KeyedConnectionPool.cs")]
[InputPort("Data", "发送数据", PortDataType.Any, IsRequired = false, Description = "可选的上游动态发送内容（按 Data > JudgmentValue > Value 优先级读取，非空时覆盖静态 SendData；非字符串复合对象自动 JSON 序列化）。")]
[OutputPort("Response", "响应内容", PortDataType.String, Description = "接收到的串口响应内容（Text 模式按所选字符编码解码，Hex 模式输出连续大写十六进制字符串；仅发送模式为空字符串）。")]
[OutputPort("IsSuccess", "是否成功", PortDataType.Boolean, Description = "本次串口通信是否执行成功。")]
[OutputPort("BytesReceived", "接收字节数", PortDataType.Integer, Description = "本次操作实际接收的完整响应帧原始字节数（仅发送模式为 0）。")]
[OperatorParam("ProfileId", "串口 Profile", "string", DefaultValue = "", Description = "服务端预授权的串口资源 Profile 标识（必填，物理串口号、波特率、数据位、停止位与校验位均由该 Profile 权威决定）。")]
[OperatorParam("Operation", "操作类型", "enum", DefaultValue = "SendAndReceive", Options = new[] { "SendAndReceive|发送并接收", "SendOnly|仅发送", "ReceiveOnly|仅接收" }, Description = "串口通信操作模式：发送并接收、仅发送或仅接收。")]
[OperatorParam("SendData", "发送内容", "string", DefaultValue = "", Description = "未提供上游动态输入时发送的静态内容（文本模式支持 \\r、\\n、\\t、\\\\ 转义；十六进制模式填写偶数位十六进制字节串，支持空格、换行、制表符或连字符分隔）。")]
[OperatorParam("DataFormat", "数据格式", "enum", DefaultValue = "Text", Options = new[] { "Text|文本", "Hex|十六进制" }, Description = "收发数据格式：文本（按所选字符编码编解码）或十六进制（原始字节流，输出统一大写无空格 HEX）。")]
[OperatorParam("Encoding", "字符编码", "enum", DefaultValue = "UTF8", Options = new[] { "UTF8|UTF-8", "ASCII|ASCII", "GBK|GBK" }, Description = "文本数据格式下使用的字符编码（UTF-8、ASCII 或 GBK）。")]
[OperatorParam("LineEnding", "发送行尾", "enum", DefaultValue = "None", Options = new[] { "None|无", "CR|CR(\\r)", "LF|LF(\\n)", "CRLF|CRLF(\\r\\n)" }, Description = "文本发送时自动追加至发送内容末尾的行尾控制符。")]
[OperatorParam("FrameDelimiter", "接收结束符", "string", DefaultValue = "", Description = "接收响应帧的结束定界符（文本模式支持 \\r、\\n、\\t、\\\\ 转义；十六进制模式填偶数位十六进制字节序列）；命中首次出现位置即截断返回并保留多余尾部。")]
[OperatorParam("TimeoutMs", "总超时(ms)", "int", DefaultValue = 3000, Min = 100, Max = 60000, Description = "单次串口收发操作的单一总超时上限（毫秒，范围 100~60000）。")]
[OperatorParam("ResponseWaitMs", "首字节等待(ms)", "int", DefaultValue = 1000, Min = 50, Max = 60000, Description = "等待设备返回首个响应字节的最长时间（毫秒，范围 50~60000，受 TimeoutMs 总预算约束）。")]
[OperatorParam("InterCharacterTimeoutMs", "字节间静默(ms)", "int", DefaultValue = 30, Min = 0, Max = 5000, Description = "未配置接收结束符时，用于判定分片响应收齐的字节间最大静默间隔（毫秒，范围 0~5000）。")]
[OperatorParameterRule(
    "ProfileId",
    RequiredPolicy = OperatorParameterRequiredPolicy.Required,
    ResourceKind = OperatorResourceKind.SerialProfile,
    ReasonCode = "SERIAL_PROFILE_REQUIRED")]
[OperatorParameterRule(
    "SendData",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Operation==ReceiveOnly" },
    HiddenWhenAll = new[] { "Operation==ReceiveOnly" },
    IgnoredWhenAll = new[] { "Operation==ReceiveOnly" },
    SatisfiedByInputPorts = new[] { "Data" },
    ReasonCode = "SERIAL_SEND_DATA_DISABLED_IN_RECEIVE_ONLY")]
[OperatorParameterRule(
    "Encoding",
    DisabledWhenAll = new[] { "DataFormat==Hex" },
    HiddenWhenAll = new[] { "DataFormat==Hex" },
    IgnoredWhenAll = new[] { "DataFormat==Hex" },
    ReasonCode = "SERIAL_ENCODING_DISABLED_IN_HEX_FORMAT")]
[OperatorParameterRule(
    "LineEnding",
    DisabledWhenAny = new[] { "Operation==ReceiveOnly", "DataFormat==Hex" },
    HiddenWhenAny = new[] { "Operation==ReceiveOnly", "DataFormat==Hex" },
    IgnoredWhenAny = new[] { "Operation==ReceiveOnly", "DataFormat==Hex" },
    ReasonCode = "SERIAL_LINE_ENDING_ONLY_FOR_TEXT_SEND")]
[OperatorParameterRule(
    "FrameDelimiter",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Operation==SendOnly" },
    HiddenWhenAll = new[] { "Operation==SendOnly" },
    IgnoredWhenAll = new[] { "Operation==SendOnly" },
    ReasonCode = "SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY")]
[OperatorParameterRule(
    "ResponseWaitMs",
    DisabledWhenAll = new[] { "Operation==SendOnly" },
    HiddenWhenAll = new[] { "Operation==SendOnly" },
    IgnoredWhenAll = new[] { "Operation==SendOnly" },
    ReasonCode = "SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY")]
[OperatorParameterRule(
    "InterCharacterTimeoutMs",
    DisabledWhenAll = new[] { "Operation==SendOnly" },
    HiddenWhenAll = new[] { "Operation==SendOnly" },
    IgnoredWhenAll = new[] { "Operation==SendOnly" },
    ReasonCode = "SERIAL_RECEIVE_PARAM_DISABLED_IN_SEND_ONLY")]
public class SerialCommunicationOperator : OperatorBase
{
    internal const string ProfileRequiredCode = "SERIAL_PROFILE_REQUIRED";
    internal const string ForbiddenRawConnectionParamCode = "SERIAL_RAW_CONNECTION_PARAM_FORBIDDEN";
    internal const string InvalidOperationCode = "SERIAL_OPERATION_INVALID";
    internal const string InvalidDataFormatCode = "SERIAL_DATA_FORMAT_INVALID";
    internal const string InvalidStopBitsCode = "SERIAL_STOP_BITS_INVALID";
    internal const string InvalidParityCode = "SERIAL_PARITY_INVALID";
    internal const string InvalidEncodingCode = "SERIAL_ENCODING_INVALID";
    internal const string InvalidLineEndingCode = "SERIAL_LINE_ENDING_INVALID";
    internal const string InvalidTimeoutCode = "SERIAL_TIMEOUT_INVALID";
    internal const string InvalidResponseWaitCode = "SERIAL_RESPONSE_WAIT_INVALID";
    internal const string InvalidInterCharTimeoutCode = "SERIAL_INTER_CHAR_TIMEOUT_INVALID";
    internal const string InvalidHexCode = "SERIAL_HEX_PAYLOAD_INVALID";

    internal const int MaxFrameBytes = 1024 * 1024;
    private const int MaxReadChunkBytes = 8192;
    private const int DefaultTimeoutMs = 3000;
    private const int MinTimeoutMs = 100;
    private const int MaxTimeoutMs = 60000;
    private const int DefaultResponseWaitMs = 1000;
    private const int MinResponseWaitMs = 50;
    private const int MaxResponseWaitMs = 60000;
    private const int DefaultInterCharacterTimeoutMs = 30;
    private const int MinInterCharacterTimeoutMs = 0;
    private const int MaxInterCharacterTimeoutMs = 5000;
    private const int ResponsePollIntervalMs = 10;

    private static readonly HashSet<string> ForbiddenRawConnectionParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "PortName",
        "BaudRate",
        "DataBits",
        "StopBits",
        "Parity"
    };

    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly KeyedConnectionPool<PooledSerialConnection> SharedPortPool = CreateConnectionPool();
    private static readonly Timer SharedPortIdleSweepTimer = CreateIdleSweepTimer();

    private readonly IExecutionResourceProfileResolver _resourceProfileResolver;
    private readonly Func<SerialPortConnectionSettings, ISerialPortConnection> _connectionFactory;
    private readonly KeyedConnectionPool<PooledSerialConnection> _connectionPool;

    static SerialCommunicationOperator()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public override OperatorType OperatorType => OperatorType.SerialCommunication;

    public SerialCommunicationOperator(ILogger<SerialCommunicationOperator> logger)
        : this(logger, DenyAllExecutionResourceProfileResolver.Instance)
    {
    }

    public SerialCommunicationOperator(
        ILogger<SerialCommunicationOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver)
        : base(logger)
    {
        _resourceProfileResolver = resourceProfileResolver ??
            throw new ArgumentNullException(nameof(resourceProfileResolver));
        _connectionFactory = static settings => new PhysicalSerialPortConnection(settings);
        _connectionPool = SharedPortPool;
    }

    internal SerialCommunicationOperator(
        ILogger<SerialCommunicationOperator> logger,
        IExecutionResourceProfileResolver resourceProfileResolver,
        Func<SerialPortConnectionSettings, ISerialPortConnection> connectionFactory)
        : base(logger)
    {
        _resourceProfileResolver = resourceProfileResolver ??
            throw new ArgumentNullException(nameof(resourceProfileResolver));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _connectionPool = CreateConnectionPool();
    }

    public static void ClearSharedPortPool()
    {
        SharedPortPool.InvalidateAll();
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TryResolveExecutionPlan(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, ["Data"], out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!TryResolveExecutionPlan(@operator, out var plan, out var validationError))
        {
            return OperatorExecutionOutput.Failure(validationError);
        }

        byte[]? bytesToSend = null;
        if (plan.Operation != SerialOperation.ReceiveOnly)
        {
            if (!TryBuildPayloadBytes(plan, inputs, out bytesToSend, out var payloadError))
            {
                return OperatorExecutionOutput.Failure(payloadError);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            return await ExecuteWithPooledConnectionAsync(plan, bytesToSend, stopwatch, cancellationToken);
        }
        catch (SerialFrameTooLargeException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} 接收数据超过单帧上限", plan.Settings.PortName);
            return OperatorExecutionOutput.Failure(ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} 访问被拒绝", plan.Settings.PortName);
            return OperatorExecutionOutput.Failure($"串口 {plan.Settings.PortName} 访问被拒绝，请检查串口是否被其他程序占用");
        }
        catch (IOException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} IO 错误", plan.Settings.PortName);
            return OperatorExecutionOutput.Failure($"串口 {plan.Settings.PortName} IO 错误: {ex.Message}");
        }
        catch (TimeoutException ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口 {Port} 操作超时", plan.Settings.PortName);
            return OperatorExecutionOutput.Failure(
                string.IsNullOrWhiteSpace(ex.Message)
                    ? $"串口 {plan.Settings.PortName} 操作超时 ({plan.TimeoutMs}ms)"
                    : ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            Logger.LogError("[SerialCommunication] 串口 {Port} 等待独占租约或操作超时 ({TimeoutMs}ms)", plan.Settings.PortName, plan.TimeoutMs);
            return OperatorExecutionOutput.Failure($"串口 {plan.Settings.PortName} 操作超时 ({plan.TimeoutMs}ms)");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[SerialCommunication] 串口通信失败: {Port}", plan.Settings.PortName);
            return OperatorExecutionOutput.Failure($"串口通信失败: {ex.Message}");
        }
    }

    private async Task<OperatorExecutionOutput> ExecuteWithPooledConnectionAsync(
        SerialExecutionPlan plan,
        byte[]? bytesToSend,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var remainingBudgetMs = GetRemainingBudgetMs(stopwatch, plan.TimeoutMs);
            if (remainingBudgetMs <= 0)
            {
                throw new TimeoutException($"串口 {plan.Settings.PortName} 操作超时 ({plan.TimeoutMs}ms)");
            }

            using var acquireCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            acquireCts.CancelAfter(remainingBudgetMs);

            try
            {
                return await _connectionPool.ExecuteExclusiveAsync(
                    plan.Settings.PortName,
                    async ct =>
                    {
                        var openRemainingMs = GetRemainingBudgetMs(stopwatch, plan.TimeoutMs);
                        if (openRemainingMs <= 0)
                        {
                            throw new TimeoutException($"打开串口 {plan.Settings.PortName} 超时 ({plan.TimeoutMs}ms)");
                        }

                        var rawConnection = _connectionFactory(plan.Settings);
                        var pooled = new PooledSerialConnection(rawConnection, plan.Settings);
                        try
                        {
                            await ExecuteWithStepTimeoutAsync(
                                openCt => rawConnection.OpenAsync(openCt),
                                openRemainingMs,
                                $"打开串口 {plan.Settings.PortName} 超时 ({plan.TimeoutMs}ms)",
                                cancellationToken);
                            return pooled;
                        }
                        catch
                        {
                            pooled.MarkFaultedAndClose();
                            throw;
                        }
                    },
                    async (pooled, _) =>
                    {
                        if (!pooled.MatchesSettings(plan.Settings))
                        {
                            // 在持有端口独占锁期间同步释放旧串口句柄，避免后台 Dispose 与紧随重建的 Open 竞争 OS 句柄。
                            pooled.MarkFaultedAndClose();
                            throw new SerialSettingsMismatchException();
                        }

                        pooled.Inner.UpdateTimeout(plan.TimeoutMs);
                        try
                        {
                            return await ExecuteSingleTransactionAsync(
                                pooled,
                                plan,
                                bytesToSend,
                                stopwatch,
                                cancellationToken);
                        }
                        catch
                        {
                            pooled.MarkFaultedAndClose();
                            throw;
                        }
                    },
                    shouldRetireOnException: static _ => true,
                    cancellationToken: acquireCts.Token);
            }
            catch (SerialSettingsMismatchException) when (attempt == 0)
            {
                Logger.LogInformation(
                    "[SerialCommunication] 串口 {Port} Profile 参数已变更，正在重置串口连接",
                    plan.Settings.PortName);
            }
        }

        return OperatorExecutionOutput.Failure($"串口 {plan.Settings.PortName} 配置切换后重建连接失败");
    }

    private async Task<OperatorExecutionOutput> ExecuteSingleTransactionAsync(
        PooledSerialConnection pooled,
        SerialExecutionPlan plan,
        byte[]? bytesToSend,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var port = pooled.Inner;

        if (plan.Operation != SerialOperation.ReceiveOnly)
        {
            pooled.DiscardLeftover();
            port.DiscardInBuffer();

            if (bytesToSend is { Length: > 0 })
            {
                var writeRemainingMs = GetRemainingBudgetMs(stopwatch, plan.TimeoutMs);
                if (writeRemainingMs <= 0)
                {
                    throw new TimeoutException($"串口 {plan.Settings.PortName} 写入超时 ({plan.TimeoutMs}ms)");
                }

                await ExecuteWithStepTimeoutAsync(
                    writeCt => port.WriteAsync(bytesToSend, writeCt),
                    writeRemainingMs,
                    $"串口 {plan.Settings.PortName} 写入超时 ({plan.TimeoutMs}ms)",
                    cancellationToken);

                Logger.LogInformation(
                    "[SerialCommunication] 已发送 {Bytes} 字节到 {Port}",
                    bytesToSend.Length,
                    plan.Settings.PortName);
            }
        }

        if (plan.Operation == SerialOperation.SendOnly)
        {
            return BuildSuccessOutput(string.Empty, 0);
        }

        var readOutcome = await ReadCompleteResponseAsync(
            pooled,
            plan.ResponseWaitMs,
            plan.TimeoutMs,
            plan.InterCharacterTimeoutMs,
            plan.DelimiterBytes,
            stopwatch,
            cancellationToken);

        if (readOutcome.Status == SerialReadStatus.TimedOutNoData)
        {
            if (plan.Operation != SerialOperation.ReceiveOnly)
            {
                pooled.DiscardLeftover();
                port.DiscardInBuffer();
            }

            return OperatorExecutionOutput.Failure("串口等待响应超时，未收到数据");
        }

        if (readOutcome.Status == SerialReadStatus.TimedOutIncompleteDelimiter)
        {
            if (plan.Operation == SerialOperation.ReceiveOnly && readOutcome.Payload.Length > 0)
            {
                // Preserve the incomplete prefix so a subsequent ReceiveOnly assembles the full frame
                // instead of misinterpreting the remaining suffix as a standalone message.
                pooled.AppendLeftover(readOutcome.Payload);
            }
            else
            {
                pooled.DiscardLeftover();
                port.DiscardInBuffer();
                pooled.MarkFaultedAndClose();
            }

            return OperatorExecutionOutput.Failure(
                $"串口等待接收结束符超时，未收到完整响应帧（已接收 {readOutcome.Payload.Length} 字节）");
        }

        if (readOutcome.Status == SerialReadStatus.TimedOutContinuousStream)
        {
            pooled.DiscardLeftover();
            port.DiscardInBuffer();
            pooled.MarkFaultedAndClose();
            return OperatorExecutionOutput.Failure(
                $"串口读取响应超时，连续字节流未在 {plan.TimeoutMs}ms 内结束（已接收 {readOutcome.Payload.Length} 字节）");
        }

        var receivedPayload = readOutcome.Payload;
        var response = plan.DataFormat == SerialDataFormat.Hex
            ? Convert.ToHexString(receivedPayload)
            : plan.TextEncoding!.GetString(receivedPayload);

        Logger.LogDebug(
            "[SerialCommunication] 从 {Port} 接收 {Bytes} 字节",
            plan.Settings.PortName,
            receivedPayload.Length);

        return BuildSuccessOutput(response, receivedPayload.Length);
    }

    private static Dictionary<string, object> CreateOutputDictionary(string response, int bytesReceived) =>
        new()
        {
            ["Response"] = response,
            ["IsSuccess"] = true,
            ["BytesReceived"] = bytesReceived
        };

    private static OperatorExecutionOutput BuildSuccessOutput(string response, int bytesReceived) =>
        OperatorExecutionOutput.Success(CreateOutputDictionary(response, bytesReceived));

    private static async Task<SerialReadOutcome> ReadCompleteResponseAsync(
        PooledSerialConnection pooled,
        int responseWaitMs,
        int totalTimeoutMs,
        int interCharacterQuietMs,
        byte[]? delimiterBytes,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var port = pooled.Inner;
        var hasDelimiter = delimiterBytes is { Length: > 0 };
        using var accumulator = new MemoryStream(256);

        var leftover = pooled.DrainLeftover();
        if (leftover.Length > 0)
        {
            if (leftover.Length > MaxFrameBytes)
            {
                throw new SerialFrameTooLargeException(MaxFrameBytes);
            }

            accumulator.Write(leftover, 0, leftover.Length);
            if (hasDelimiter && TryExtractDelimitedFrame(accumulator, delimiterBytes!, pooled, out var cachedFrame))
            {
                return SerialReadOutcome.Complete(cachedFrame);
            }
        }

        int available;
        if (accumulator.Length == 0)
        {
            var firstWaitBudgetMs = Math.Min(responseWaitMs, GetRemainingBudgetMs(stopwatch, totalTimeoutMs));
            available = await WaitForAvailableBytesAsync(port, firstWaitBudgetMs, cancellationToken);
            if (available <= 0)
            {
                return SerialReadOutcome.NoData();
            }
        }
        else
        {
            available = port.BytesToRead;
        }

        while (true)
        {
            while (available > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var remainingTotalMs = GetRemainingBudgetMs(stopwatch, totalTimeoutMs);
                var timedOutBeforeRead = remainingTotalMs <= 0;

                if (accumulator.Length >= MaxFrameBytes)
                {
                    throw new SerialFrameTooLargeException(MaxFrameBytes);
                }

                var remainingCapacity = MaxFrameBytes - (int)accumulator.Length;
                var toRead = Math.Min(available, Math.Min(MaxReadChunkBytes, remainingCapacity + 1));
                var chunk = new byte[toRead];
                // 即使在线程调度抖动后预算刚耗尽，若缓冲区中已有就绪字节，仍以最小 1ms 窗口优先消费已到达帧以避免误丢完整包。
                var read = await ExecuteWithStepTimeoutAsync(
                    readCt => port.ReadAsync(chunk, readCt),
                    Math.Max(1, remainingTotalMs),
                    $"串口读取超时 ({totalTimeoutMs}ms)",
                    cancellationToken);
                if (read <= 0)
                {
                    break;
                }

                accumulator.Write(chunk, 0, read);

                if (hasDelimiter && TryExtractDelimitedFrame(accumulator, delimiterBytes!, pooled, out var frame))
                {
                    if (frame.Length > MaxFrameBytes)
                    {
                        throw new SerialFrameTooLargeException(MaxFrameBytes);
                    }

                    return SerialReadOutcome.Complete(frame);
                }

                if (accumulator.Length > MaxFrameBytes || (hasDelimiter && accumulator.Length >= MaxFrameBytes))
                {
                    throw new SerialFrameTooLargeException(MaxFrameBytes);
                }

                if (timedOutBeforeRead)
                {
                    return hasDelimiter
                        ? SerialReadOutcome.IncompleteDelimiter(accumulator.ToArray())
                        : SerialReadOutcome.ContinuousStream(accumulator.ToArray());
                }

                available = port.BytesToRead;
            }

            if (!hasDelimiter && interCharacterQuietMs <= 0)
            {
                break;
            }

            var remainingAfterReadMs = GetRemainingBudgetMs(stopwatch, totalTimeoutMs);
            if (remainingAfterReadMs <= 0)
            {
                // 预算耗尽前最后检查一次是否已有就绪字节（抵御并发负载下的线程调度抖动）
                available = port.BytesToRead;
                if (available > 0)
                {
                    continue;
                }

                return hasDelimiter
                    ? SerialReadOutcome.IncompleteDelimiter(accumulator.ToArray())
                    : SerialReadOutcome.ContinuousStream(accumulator.ToArray());
            }

            var waitBudgetMs = hasDelimiter
                ? remainingAfterReadMs
                : Math.Min(interCharacterQuietMs, remainingAfterReadMs);

            available = await WaitForAvailableBytesAsync(port, waitBudgetMs, cancellationToken);
            if (available <= 0)
            {
                if (hasDelimiter)
                {
                    return SerialReadOutcome.IncompleteDelimiter(accumulator.ToArray());
                }

                break;
            }
        }

        return accumulator.Length == 0
            ? SerialReadOutcome.NoData()
            : SerialReadOutcome.Complete(accumulator.ToArray());
    }

    private static bool TryExtractDelimitedFrame(
        MemoryStream accumulator,
        byte[] delimiterBytes,
        PooledSerialConnection pooled,
        out byte[] frame)
    {
        frame = [];
        var totalLength = (int)accumulator.Length;
        if (totalLength < delimiterBytes.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> span = accumulator.GetBuffer().AsSpan(0, totalLength);
        var delimiterIndex = span.IndexOf(delimiterBytes.AsSpan());
        if (delimiterIndex < 0)
        {
            return false;
        }

        var frameLength = delimiterIndex + delimiterBytes.Length;
        frame = span[..frameLength].ToArray();

        var tailLength = totalLength - frameLength;
        if (tailLength > 0)
        {
            pooled.AppendLeftover(span.Slice(frameLength, tailLength));
        }

        return true;
    }

    private static async Task<int> WaitForAvailableBytesAsync(
        ISerialPortConnection port,
        int waitBudgetMs,
        CancellationToken cancellationToken)
    {
        var available = port.BytesToRead;
        if (available > 0 || waitBudgetMs <= 0)
        {
            return available;
        }

        var waitSw = Stopwatch.StartNew();
        while (true)
        {
            var remainingMs = (int)Math.Max(0, waitBudgetMs - waitSw.ElapsedMilliseconds);
            if (remainingMs <= 0)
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

    private bool TryBuildPayloadBytes(
        SerialExecutionPlan plan,
        Dictionary<string, object>? inputs,
        out byte[]? bytesToSend,
        out string error)
    {
        bytesToSend = null;
        error = string.Empty;

        var (payloadText, isFromStaticParam) = ResolveSendData(plan.StaticSendData, inputs);

        if (plan.DataFormat == SerialDataFormat.Hex)
        {
            if (string.IsNullOrEmpty(payloadText))
            {
                return true;
            }

            if (!TryParseHexPayload(payloadText, out var hexBytes, out error))
            {
                return false;
            }

            bytesToSend = hexBytes;
            return true;
        }

        var decodedText = isFromStaticParam
            ? UnescapeControlSequences(payloadText)
            : payloadText;
        var finalText = decodedText + plan.LineEndingSuffix;
        if (finalText.Length == 0)
        {
            return true;
        }

        bytesToSend = plan.TextEncoding!.GetBytes(finalText);
        return true;
    }

    /// <summary>
    /// 解析实际要发送的文本：优先读取上游动态输入（Data > JudgmentValue > Value），
    /// 非字符串复合对象使用 JSON 序列化，无有效动态输入时回退到静态 SendData。
    /// </summary>
    private (string Payload, bool IsFromStaticParam) ResolveSendData(
        string staticSendData,
        Dictionary<string, object>? inputs)
    {
        if (inputs is { Count: > 0 })
        {
            foreach (var key in new[] { "Data", "JudgmentValue", "Value" })
            {
                if (!inputs.TryGetValue(key, out var raw) || raw is null)
                {
                    continue;
                }

                var serialized = FormatDynamicPayload(raw);
                if (!string.IsNullOrWhiteSpace(serialized))
                {
                    Logger.LogDebug("[SerialCommunication] 使用上游动态发送数据: Key={Key}", key);
                    return (serialized, false);
                }
            }
        }

        return (staticSendData, true);
    }

    private static string FormatDynamicPayload(object raw)
    {
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        return unwrapped switch
        {
            null => string.Empty,
            string text => text,
            bool boolean => boolean.ToString(),
            char ch => ch.ToString(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            JsonElement element => element.GetRawText(),
            JsonNode node => node.ToJsonString(PayloadJsonOptions),
            _ => JsonSerializer.Serialize(unwrapped, PayloadJsonOptions)
        };
    }

    private bool TryResolveExecutionPlan(
        Operator? @operator,
        out SerialExecutionPlan plan,
        out string error)
    {
        plan = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var profileId = ReadStringParameter(@operator, "ProfileId", string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(profileId))
        {
            error = $"{ProfileRequiredCode}: 串口通信必须指定服务端预授权的 ProfileId。";
            return false;
        }

        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seenParams.Add(param.Name))
            {
                error = $"SERIAL_DUPLICATE_PARAMETER_CONFLICT: 串口参数名 '{param.Name}' 存在大小写重复冲突。";
                return false;
            }
        }

        var forbidden = @operator.Parameters
            .Where(p => p?.Name is not null && ForbiddenRawConnectionParams.Contains(p.Name))
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (forbidden.Length > 0)
        {
            error = $"{ForbiddenRawConnectionParamCode}: 禁止在算子参数中直接配置串口物理连接参数 ({string.Join(", ", forbidden)})，请通过 ProfileId 引用服务端串口 Profile。";
            return false;
        }

        var operationRaw = ReadStringParameter(@operator, "Operation", "SendAndReceive");
        if (!TryParseOperation(operationRaw, out var operation))
        {
            error = $"{InvalidOperationCode}: Operation 必须为 SendAndReceive、SendOnly 或 ReceiveOnly。";
            return false;
        }

        var dataFormatRaw = ReadStringParameter(@operator, "DataFormat", "Text");
        if (!TryParseDataFormat(dataFormatRaw, out var dataFormat))
        {
            error = $"{InvalidDataFormatCode}: DataFormat 必须为 Text 或 Hex。";
            return false;
        }

        Encoding? textEncoding = null;
        if (dataFormat == SerialDataFormat.Text)
        {
            var encodingRaw = ReadStringParameter(@operator, "Encoding", "UTF8");
            if (!TryResolveEncoding(encodingRaw, out textEncoding))
            {
                error = $"{InvalidEncodingCode}: Encoding 必须为 UTF8、ASCII 或 GBK。";
                return false;
            }
        }

        var lineEndingRaw = ReadStringParameter(@operator, "LineEnding", "None");
        if (!TryParseLineEnding(lineEndingRaw, out var lineEndingSuffix))
        {
            error = $"{InvalidLineEndingCode}: LineEnding 必须为 None、CR、LF 或 CRLF。";
            return false;
        }

        if (!TryReadStrictIntParameter(@operator, "TimeoutMs", DefaultTimeoutMs, MinTimeoutMs, MaxTimeoutMs, InvalidTimeoutCode, out var timeoutMs, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParameter(@operator, "ResponseWaitMs", DefaultResponseWaitMs, MinResponseWaitMs, MaxResponseWaitMs, InvalidResponseWaitCode, out var responseWaitMs, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParameter(@operator, "InterCharacterTimeoutMs", DefaultInterCharacterTimeoutMs, MinInterCharacterTimeoutMs, MaxInterCharacterTimeoutMs, InvalidInterCharTimeoutCode, out var interCharTimeoutMs, out error))
        {
            return false;
        }

        var sendData = ReadStringParameter(@operator, "SendData", string.Empty);
        if (operation != SerialOperation.ReceiveOnly &&
            dataFormat == SerialDataFormat.Hex &&
            !string.IsNullOrEmpty(sendData) &&
            !TryParseHexPayload(sendData, out _, out error))
        {
            return false;
        }

        byte[]? delimiterBytes = null;
        var frameDelimiter = ReadStringParameter(@operator, "FrameDelimiter", string.Empty);
        if (operation != SerialOperation.SendOnly && !string.IsNullOrEmpty(frameDelimiter))
        {
            if (dataFormat == SerialDataFormat.Hex)
            {
                if (!TryParseHexPayload(frameDelimiter, out delimiterBytes, out error))
                {
                    return false;
                }
            }
            else
            {
                delimiterBytes = textEncoding!.GetBytes(UnescapeControlSequences(frameDelimiter));
            }
        }

        var resolution = _resourceProfileResolver.ResolveSerial(profileId);
        if (!resolution.Resolved || resolution.Resource is null)
        {
            error = $"{resolution.Code}: {resolution.Message}";
            return false;
        }

        var resource = resolution.Resource;
        if (string.IsNullOrWhiteSpace(resource.PortName))
        {
            error = "串口号不能为空";
            return false;
        }

        if (resource.BaudRate <= 0)
        {
            error = "波特率必须大于 0";
            return false;
        }

        if (resource.DataBits is < 5 or > 8)
        {
            error = "数据位必须在 5-8 之间";
            return false;
        }

        if (!TryParseStopBits(resource.StopBits, out var stopBits))
        {
            error = $"{InvalidStopBitsCode}: StopBits must be One, OnePointFive, or Two.";
            return false;
        }

        if (!TryParseParity(resource.Parity, out var parity))
        {
            error = $"{InvalidParityCode}: Parity must be None, Odd, or Even.";
            return false;
        }

        var settings = new SerialPortConnectionSettings(
            resource.PortName.Trim(),
            resource.BaudRate,
            parity,
            resource.DataBits,
            stopBits,
            timeoutMs);

        plan = new SerialExecutionPlan(
            settings,
            operation,
            dataFormat,
            textEncoding,
            lineEndingSuffix,
            sendData,
            delimiterBytes,
            timeoutMs,
            responseWaitMs,
            interCharTimeoutMs);

        return true;
    }

    private static Parameter? FindParameterIgnoreCase(Operator @operator, string name)
    {
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter?.Name is not null &&
                string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return parameter;
            }
        }

        return null;
    }

    private static string ReadStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = FindParameterIgnoreCase(@operator, name);
        if (parameter is null)
        {
            return defaultValue;
        }

        var raw = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            string text => text,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? defaultValue,
            _ => raw.ToString() ?? defaultValue
        };
    }

    private static bool TryReadStrictIntParameter(
        Operator @operator,
        string name,
        int defaultValue,
        int min,
        int max,
        string errorCode,
        out int value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        var parameter = FindParameterIgnoreCase(@operator, name);
        if (parameter is null)
        {
            return true;
        }

        var raw = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (raw is null)
        {
            return true;
        }

        if (!TryConvertStrictInt(raw, out var parsed))
        {
            error = $"{errorCode}: 参数 {name} 必须为整数（范围 {min}~{max}）。";
            return false;
        }

        if (parsed < min || parsed > max)
        {
            error = $"{errorCode}: 参数 {name} 超出允许范围 {min}~{max}，当前值为 {parsed}。";
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryConvertStrictInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string str:
                return int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    private static bool TryParseOperation(string value, out SerialOperation operation)
    {
        var resolved = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "SENDANDRECEIVE" => (SerialOperation?)SerialOperation.SendAndReceive,
            "SENDONLY" => SerialOperation.SendOnly,
            "RECEIVEONLY" => SerialOperation.ReceiveOnly,
            _ => null
        };
        operation = resolved ?? default;
        return resolved.HasValue;
    }

    private static bool TryParseDataFormat(string value, out SerialDataFormat dataFormat)
    {
        var resolved = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "TEXT" => (SerialDataFormat?)SerialDataFormat.Text,
            "HEX" => SerialDataFormat.Hex,
            _ => null
        };
        dataFormat = resolved ?? default;
        return resolved.HasValue;
    }

    private static bool TryResolveEncoding(string value, out Encoding? encoding)
    {
        encoding = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "UTF8" => Encoding.UTF8,
            "ASCII" => Encoding.ASCII,
            "GBK" => Encoding.GetEncoding(936),
            _ => null
        };
        return encoding is not null;
    }

    private static bool TryParseLineEnding(string value, out string suffix)
    {
        var resolved = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "NONE" => string.Empty,
            "CR" => "\r",
            "LF" => "\n",
            "CRLF" => "\r\n",
            _ => null
        };
        suffix = resolved ?? string.Empty;
        return resolved is not null;
    }

    private static bool TryParseStopBits(string? value, out StopBits stopBits)
    {
        var resolved = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "ONE" => (StopBits?)StopBits.One,
            "ONEPOINTFIVE" => StopBits.OnePointFive,
            "TWO" => StopBits.Two,
            _ => null
        };
        stopBits = resolved ?? default;
        return resolved.HasValue;
    }

    private static bool TryParseParity(string? value, out Parity parity)
    {
        var resolved = OperatorEnumOptionHelper.StripLabel(value).ToUpperInvariant() switch
        {
            "NONE" => (Parity?)Parity.None,
            "ODD" => Parity.Odd,
            "EVEN" => Parity.Even,
            _ => null
        };
        parity = resolved ?? default;
        return resolved.HasValue;
    }

    internal static string UnescapeControlSequences(string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.IndexOf('\\') < 0)
        {
            return raw;
        }

        var builder = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                switch (raw[i + 1])
                {
                    case 'r':
                        builder.Append('\r');
                        i++;
                        continue;
                    case 'n':
                        builder.Append('\n');
                        i++;
                        continue;
                    case 't':
                        builder.Append('\t');
                        i++;
                        continue;
                    case '\\':
                        builder.Append('\\');
                        i++;
                        continue;
                }
            }

            builder.Append(raw[i]);
        }

        return builder.ToString();
    }

    internal static bool TryParseHexPayload(
        string payload,
        out byte[] bytes,
        out string error)
    {
        bytes = [];
        error = string.Empty;

        var compact = new StringBuilder(payload.Length);
        foreach (var ch in payload)
        {
            if (ch is ' ' or '\r' or '\n' or '\t' or '-')
            {
                continue;
            }

            if (ch is not ((>= '0' and <= '9') or (>= 'A' and <= 'F') or (>= 'a' and <= 'f')))
            {
                error = $"{InvalidHexCode}: HEX payload contains an invalid byte token.";
                return false;
            }

            compact.Append(ch);
        }

        if (compact.Length % 2 != 0)
        {
            error = $"{InvalidHexCode}: HEX payload must contain an even number of hexadecimal characters.";
            return false;
        }

        bytes = compact.Length == 0
            ? []
            : Convert.FromHexString(compact.ToString());
        return true;
    }

    private static int GetRemainingBudgetMs(Stopwatch stopwatch, int totalTimeoutMs) =>
        (int)Math.Max(0, totalTimeoutMs - stopwatch.ElapsedMilliseconds);

    private static Task ExecuteWithStepTimeoutAsync(
        Func<CancellationToken, Task> action,
        int timeoutMs,
        string timeoutMessage,
        CancellationToken cancellationToken) =>
        ExecuteWithStepTimeoutAsync<int>(
            async ct =>
            {
                await action(ct);
                return 0;
            },
            timeoutMs,
            timeoutMessage,
            cancellationToken);

    private static async Task<T> ExecuteWithStepTimeoutAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int timeoutMs,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stepCts.CancelAfter(timeoutMs);
        Task<T>? pendingTask = null;
        try
        {
            pendingTask = action(stepCts.Token);
            return await pendingTask.WaitAsync(stepCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (pendingTask is not null)
            {
                ObserveFaultedTask(pendingTask);
            }

            throw new TimeoutException(timeoutMessage);
        }
    }

    private static void ObserveFaultedTask(Task task)
    {
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static KeyedConnectionPool<PooledSerialConnection> CreateConnectionPool() =>
        new(
            isAlive: static connection => connection.IsAlive,
            disposeConnection: static connection =>
            {
                connection.Dispose();
                return ValueTask.CompletedTask;
            },
            maxConnections: 32,
            maxIdleAge: TimeSpan.FromMinutes(10));

    private static Timer CreateIdleSweepTimer() =>
        new(
            static _ =>
            {
                try
                {
                    SharedPortPool.SweepIdle();
                }
                catch
                {
                    // Ignore background sweep errors.
                }
            },
            null,
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(2));

    private enum SerialOperation
    {
        SendAndReceive,
        SendOnly,
        ReceiveOnly
    }

    private enum SerialDataFormat
    {
        Text,
        Hex
    }

    private enum SerialReadStatus
    {
        Complete,
        TimedOutNoData,
        TimedOutIncompleteDelimiter,
        TimedOutContinuousStream
    }

    private readonly record struct SerialReadOutcome(SerialReadStatus Status, byte[] Payload)
    {
        public static SerialReadOutcome Complete(byte[] payload) => new(SerialReadStatus.Complete, payload);
        public static SerialReadOutcome NoData() => new(SerialReadStatus.TimedOutNoData, []);
        public static SerialReadOutcome IncompleteDelimiter(byte[] payload) => new(SerialReadStatus.TimedOutIncompleteDelimiter, payload);
        public static SerialReadOutcome ContinuousStream(byte[] payload) => new(SerialReadStatus.TimedOutContinuousStream, payload);
    }

    private readonly record struct SerialExecutionPlan(
        SerialPortConnectionSettings Settings,
        SerialOperation Operation,
        SerialDataFormat DataFormat,
        Encoding? TextEncoding,
        string LineEndingSuffix,
        string StaticSendData,
        byte[]? DelimiterBytes,
        int TimeoutMs,
        int ResponseWaitMs,
        int InterCharacterTimeoutMs);

    private sealed class SerialSettingsMismatchException : Exception
    {
    }

    private sealed class SerialFrameTooLargeException : Exception
    {
        public SerialFrameTooLargeException(int maxBytes)
            : base($"串口接收数据超过最大单帧限制 ({maxBytes} 字节)，已中止读取并重置串口连接。")
        {
        }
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

        bool IsOpen => true;

        Task OpenAsync(CancellationToken cancellationToken);

        Task WriteAsync(byte[] bytes, CancellationToken cancellationToken);

        Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken);

        void DiscardInBuffer()
        {
        }

        void UpdateTimeout(int timeoutMs)
        {
        }
    }

    private sealed class PooledSerialConnection : IDisposable
    {
        private readonly List<byte> _leftoverBuffer = new();
        private int _disposed;

        public PooledSerialConnection(ISerialPortConnection inner, SerialPortConnectionSettings settings)
        {
            Inner = inner;
            Settings = settings;
        }

        public ISerialPortConnection Inner { get; }
        public SerialPortConnectionSettings Settings { get; }
        public bool IsFaulted { get; private set; }
        public bool IsAlive => Volatile.Read(ref _disposed) == 0 && !IsFaulted && Inner.IsOpen;

        public bool MatchesSettings(SerialPortConnectionSettings other) =>
            string.Equals(
                Settings.PortName,
                other.PortName,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
            Settings.BaudRate == other.BaudRate &&
            Settings.Parity == other.Parity &&
            Settings.DataBits == other.DataBits &&
            Settings.StopBits == other.StopBits;

        public void DiscardLeftover() => _leftoverBuffer.Clear();

        public void AppendLeftover(ReadOnlySpan<byte> tail)
        {
            if (tail.Length == 0)
            {
                return;
            }

            _leftoverBuffer.EnsureCapacity(_leftoverBuffer.Count + tail.Length);
            for (var i = 0; i < tail.Length; i++)
            {
                _leftoverBuffer.Add(tail[i]);
            }
        }

        public byte[] DrainLeftover()
        {
            if (_leftoverBuffer.Count == 0)
            {
                return [];
            }

            var result = _leftoverBuffer.ToArray();
            _leftoverBuffer.Clear();
            return result;
        }

        public void MarkFaultedAndClose()
        {
            IsFaulted = true;
            Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try
                {
                    Inner.Dispose();
                }
                catch
                {
                    // Ignore hardware teardown errors during fault recovery.
                }
            }
        }
    }

    private sealed class PhysicalSerialPortConnection : ISerialPortConnection
    {
        private readonly SerialPortConnectionSettings _settings;
        private readonly object _sync = new();
        private SerialPort? _port;
        private int _timeoutMs;
        private int _disposed;
        private volatile bool _faulted;

        public PhysicalSerialPortConnection(SerialPortConnectionSettings settings)
        {
            _settings = settings;
            _timeoutMs = settings.TimeoutMs;
        }

        public bool IsOpen
        {
            get
            {
                if (Volatile.Read(ref _disposed) != 0 || _faulted)
                {
                    return false;
                }

                lock (_sync)
                {
                    return _port is { IsOpen: true };
                }
            }
        }

        public int BytesToRead
        {
            get
            {
                lock (_sync)
                {
                    return _port is { IsOpen: true } ? _port.BytesToRead : 0;
                }
            }
        }

        public void UpdateTimeout(int timeoutMs)
        {
            _timeoutMs = timeoutMs;
            lock (_sync)
            {
                if (_port is not null)
                {
                    _port.ReadTimeout = timeoutMs;
                    _port.WriteTimeout = timeoutMs;
                }
            }
        }

        public void DiscardInBuffer()
        {
            lock (_sync)
            {
                if (_port is { IsOpen: true })
                {
                    _port.DiscardInBuffer();
                }
            }
        }

        public async Task OpenAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var port = new SerialPort(
                _settings.PortName,
                _settings.BaudRate,
                _settings.Parity,
                _settings.DataBits,
                _settings.StopBits)
            {
                ReadTimeout = _timeoutMs,
                WriteTimeout = _timeoutMs
            };

            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    TryCloseAndDisposePort(port);
                    throw new ObjectDisposedException(nameof(PhysicalSerialPortConnection));
                }

                _port = port;
            }

            using var opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            opCts.CancelAfter(_timeoutMs);

            var openInProgress = 1;
            Task? openTask = null;
            try
            {
                Interlocked.Exchange(ref _openInProgress, 1);
                openTask = Task.Run(() =>
                {
                    try
                    {
                        port.Open();
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _openInProgress, 0);
                        if (Volatile.Read(ref _disposed) != 0)
                        {
                            SerialPort? toClose = null;
                            lock (_sync)
                            {
                                if (_port is not null)
                                {
                                    toClose = _port;
                                    _port = null;
                                }
                            }

                            TryCloseAndDisposePort(toClose ?? port);
                        }
                    }
                }, CancellationToken.None);

                await openTask.WaitAsync(opCts.Token);
                openInProgress = 0;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (openTask is not null)
                {
                    ObserveFaultedTask(openTask);
                }

                MarkFaultedAndDispose();
                throw new TimeoutException($"打开串口 {_settings.PortName} 超时 ({_timeoutMs}ms)");
            }
            catch
            {
                if (openTask is not null)
                {
                    ObserveFaultedTask(openTask);
                }

                if (openInProgress != 0)
                {
                    MarkFaultedAndDispose();
                }

                throw;
            }
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) =>
            RunTimedIoAsync(
                (port, ct) => port.BaseStream.WriteAsync(bytes.AsMemory(0, bytes.Length), ct).AsTask(),
                "写入",
                cancellationToken);

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken) =>
            RunTimedIoAsync(
                (port, ct) => port.BaseStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).AsTask(),
                "读取",
                cancellationToken);

        private async Task RunTimedIoAsync(
            Func<SerialPort, CancellationToken, Task> ioAction,
            string actionLabel,
            CancellationToken cancellationToken)
        {
            await RunTimedIoAsync<int>(
                async (port, ct) =>
                {
                    await ioAction(port, ct);
                    return 0;
                },
                actionLabel,
                cancellationToken);
        }

        private async Task<T> RunTimedIoAsync<T>(
            Func<SerialPort, CancellationToken, Task<T>> ioAction,
            string actionLabel,
            CancellationToken cancellationToken)
        {
            var port = GetOpenPortOrThrow();
            using var opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            opCts.CancelAfter(_timeoutMs);

            Task<T>? pendingTask = null;
            try
            {
                pendingTask = ioAction(port, opCts.Token);
                return await pendingTask.WaitAsync(opCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (pendingTask is not null)
                {
                    ObserveFaultedTask(pendingTask);
                }

                MarkFaultedAndDispose();
                throw new TimeoutException($"串口 {_settings.PortName} {actionLabel}超时 ({_timeoutMs}ms)");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or ObjectDisposedException or OperationCanceledException)
            {
                if (pendingTask is not null)
                {
                    ObserveFaultedTask(pendingTask);
                }

                MarkFaultedAndDispose();
                throw;
            }
        }

        private int _openInProgress;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // 若后台 Open() 仍在执行中，交由其 finally 安全关停，避免并发 Open/Dispose 同一 SerialPort 竞态
            if (Volatile.Read(ref _openInProgress) != 0)
            {
                return;
            }

            SerialPort? port;
            lock (_sync)
            {
                port = _port;
                _port = null;
            }

            if (port is not null)
            {
                TryCloseAndDisposePort(port);
            }
        }

        private SerialPort GetOpenPortOrThrow()
        {
            lock (_sync)
            {
                if (Volatile.Read(ref _disposed) != 0 || _faulted || _port is not { IsOpen: true })
                {
                    throw new InvalidOperationException($"Serial port {_settings.PortName} is not open.");
                }

                return _port;
            }
        }

        private void MarkFaultedAndDispose()
        {
            _faulted = true;
            Dispose();
        }

        private static void TryCloseAndDisposePort(SerialPort port)
        {
            try
            {
                if (port.IsOpen)
                {
                    port.Close();
                }
            }
            catch
            {
                // Ignore driver close errors during teardown.
            }

            try
            {
                port.Dispose();
            }
            catch
            {
                // Ignore driver dispose errors during teardown.
            }
        }
    }
}
