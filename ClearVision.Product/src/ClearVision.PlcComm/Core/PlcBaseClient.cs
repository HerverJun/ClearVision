// PlcBaseClient.cs
// PLC 客户端抽象基类（统一连接管理、半双工互斥、取消与故障断连重连、无锁事件回调）
// 作者：蘅芜君

using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.PlcComm.Core;

/// <summary>
/// PLC 客户端抽象基类
/// 封装连接管理、半双工串行访问、自动重连与超时/取消故障断连保护。
/// 锁顺序规范：始终先获取 _communicationLock，再获取 _connectLock，严禁反向加锁。
/// </summary>
public abstract class PlcBaseClient : IPlcClient
{
    protected const int DefaultIoTimeoutMs = 5000;

    // ─── 线程安全：单连接互斥锁 ────────────────────────────
    // PLC 协议为半双工，必须保证 Request-Response 串行。
    // 不在 Dispose() 主动销毁托管 SemaphoreSlim，避免并发线程在释放或等待时抛 ObjectDisposedException。
    protected readonly SemaphoreSlim _communicationLock = new(1, 1);
    protected readonly SemaphoreSlim _connectLock = new(1, 1);

    // ─── 网络连接 ──────────────────────────────────────────
    protected TcpClient? _tcpClient;
    protected NetworkStream? _networkStream;
    protected DateTime _lastCommunicationTime = DateTime.MinValue;
    private volatile bool _handshakeCompleted;
    private int _disposeState;
    private int _activeIoCount;
    private readonly AsyncLocal<bool> _holdsCommunicationLock = new();
    private IByteTransform _byteTransform = BigEndianTransform.Instance;
    private ReconnectPolicy _reconnectPolicy = new();

    // ─── 日志 ──────────────────────────────────────────────
    protected readonly ILogger _logger;

    // ─── 属性 ──────────────────────────────────────────────
    public string IpAddress { get; protected set; } = "192.168.0.1";
    public int Port { get; set; }
    public abstract int DefaultPort { get; }

    /// <summary>
    /// 是否由基类直接托管底层 TcpClient / NetworkStream（如原生 MC/FINS）。
    /// 使用外部协议连接封装的子类（如 S7NetPlus）可重写为 false。
    /// </summary>
    protected virtual bool UsesManagedTcpTransport => true;

    public virtual bool IsConnected
    {
        get
        {
            if (IsDisposed || !_handshakeCompleted)
                return false;

            var client = Volatile.Read(ref _tcpClient);
            if (client?.Connected != true)
                return false;

            // 正在执行 I/O 时不做无锁 Poll 探测，避免与流读取产生 TOCTOU 误判离线
            if (Volatile.Read(ref _activeIoCount) > 0)
                return true;

            // 当前异步流已持有 _communicationLock（如 ExecuteWithReconnectAsync / PingAsync 内部检测）时直接安全探测
            if (_holdsCommunicationLock.Value)
                return ProbeManagedSocketAlive();

            // 仅在空闲且非阻塞拿到通信锁时探测物理 Socket，彻底消除并发读期间 Poll&&Available==0 竞态
            if (!_communicationLock.Wait(0))
                return true;

            try
            {
                return ProbeManagedSocketAlive();
            }
            finally
            {
                _communicationLock.Release();
            }
        }
    }

    public int ConnectTimeout { get; set; } = 10000;
    public int ReadTimeout { get; set; } = DefaultIoTimeoutMs;
    public int WriteTimeout { get; set; } = DefaultIoTimeoutMs;
    public string? HeartbeatAddress { get; set; }

    public ReconnectPolicy ReconnectPolicy
    {
        get => _reconnectPolicy;
        set => _reconnectPolicy = value ?? new ReconnectPolicy { Enabled = false };
    }

    // ─── 字节序转换器（协议默认，支持按 Profile 自定义覆盖） ──
    public IByteTransform ByteTransform
    {
        get => Volatile.Read(ref _byteTransform);
        set => Volatile.Write(ref _byteTransform, value ?? throw new ArgumentNullException(nameof(value)));
    }

    // ─── 事件 ──────────────────────────────────────────────
    public event EventHandler<ConnectionEventArgs>? Connected;
    public event EventHandler<DisconnectionEventArgs>? Disconnected;
    public event EventHandler<PlcErrorEventArgs>? ErrorOccurred;

    protected PlcBaseClient(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    protected bool IsDisposed => Volatile.Read(ref _disposeState) != 0;

    // ─── 生命周期 ───────────────────────────────────────────
    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        var (connected, connectedArgs, disconnectedArgs, errorToRaise) =
            await ConnectCoreLockedAsync(ct);

        DispatchEvents(connectedArgs, disconnectedArgs, errorToRaise);
        return connected;
    }

    public async Task DisconnectAsync()
    {
        if (IsDisposed && !HasActiveConnectionResources())
            return;

        DisconnectionEventArgs? disconnectedArgs = null;
        await _connectLock.WaitAsync();
        try
        {
            if (!HasActiveConnectionResources())
            {
                _logger.LogDebug("[{ClientType}] 已无活动连接，跳过重复断开", GetType().Name);
                return;
            }

            disconnectedArgs = await DisconnectInternalAsync(
                DisconnectionReason.UserInitiated,
                "用户主动断开连接");
        }
        finally
        {
            _connectLock.Release();
        }

        if (disconnectedArgs != null)
        {
            SafeInvokeDisconnected(disconnectedArgs);
        }
    }

    // ─── 读写操作 ───────────────────────────────────────────
    public Task<OperateResult<byte[]>> ReadAsync(string address, ushort length, CancellationToken ct = default) =>
        ExecuteWithReconnectAsync(() => ReadCoreAsync(address, length, ct), "Read", ct);

    public Task<OperateResult> WriteAsync(string address, byte[] value, CancellationToken ct = default) =>
        ExecuteWithReconnectAsync(() => WriteCoreAsync(address, value, ct), "Write", ct);

    public async Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default) where T : struct
    {
        try
        {
            var validation = ValidateTypedAccess<T>(address, isWrite: false);
            if (!validation.IsSuccess)
            {
                RaiseError(validation.ErrorCode, validation.Message, "ReadTyped");
                return OperateResult<T>.Failure(validation.ErrorCode, validation.Message);
            }

            var (_, dataType) = GetTypeInfo<T>();
            var length = GetReadLengthForType<T>(address);

            var result = await ReadAsync(address, length, ct);
            if (!result.IsSuccess)
                return OperateResult<T>.Failure(result.ErrorCode, result.Message);

            var value = ConvertBytesToType<T>(result.Content!, dataType);
            return OperateResult<T>.Success(value);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RaiseError(-1, $"读取类型数据失败: {ex.Message}", "ReadTyped");
            return OperateResult<T>.Failure($"读取类型数据失败: {ex.Message}");
        }
    }

    public async Task<OperateResult> WriteAsync<T>(string address, T value, CancellationToken ct = default) where T : struct
    {
        try
        {
            var validation = ValidateTypedAccess<T>(address, isWrite: true);
            if (!validation.IsSuccess)
            {
                RaiseError(validation.ErrorCode, validation.Message, "WriteTyped");
                return validation;
            }

            var bytes = ConvertTypeToBytes(value);
            return await WriteAsync(address, bytes, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RaiseError(-1, $"写入类型数据失败: {ex.Message}", "WriteTyped");
            return OperateResult.Failure($"写入类型数据失败: {ex.Message}");
        }
    }

    public async Task<OperateResult<Dictionary<string, byte[]>>> ReadBatchAsync(
        string[] addresses, ushort[] lengths, CancellationToken ct = default)
    {
        if (addresses == null || lengths == null || addresses.Length != lengths.Length)
            return OperateResult<Dictionary<string, byte[]>>.Failure("地址数组和长度数组长度不匹配");

        var results = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < addresses.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var result = await ReadAsync(addresses[i], lengths[i], ct);
            if (!result.IsSuccess)
                return OperateResult<Dictionary<string, byte[]>>.Failure(result.ErrorCode, result.Message);

            results[addresses[i]] = result.Content!;
        }

        return OperateResult<Dictionary<string, byte[]>>.Success(results);
    }

    public virtual async Task<OperateResult<string>> ReadStringAsync(string address, ushort length, CancellationToken ct = default)
    {
        var validation = ValidateStringAccess(address, isWrite: false);
        if (!validation.IsSuccess)
            return OperateResult<string>.Failure(validation.ErrorCode, validation.Message);

        var result = await ReadAsync(address, length, ct);
        if (!result.IsSuccess)
            return OperateResult<string>.Failure(result.ErrorCode, result.Message);

        var buffer = result.Content!;
        var str = ByteTransform.ToString(buffer, 0, buffer.Length, Encoding.ASCII);
        return OperateResult<string>.Success(str);
    }

    protected virtual bool RequiresWordAlignedStringWrite(string address) => false;

    protected virtual OperateResult ValidateStringAccess(string address, bool isWrite) => OperateResult.Success();

    protected virtual OperateResult ValidateTypedAccess<T>(string address, bool isWrite) where T : struct =>
        OperateResult.Success();

    public virtual async Task<OperateResult> WriteStringAsync(string address, string value, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(value))
            return OperateResult.Failure("Write value cannot be empty.");

        var validation = ValidateStringAccess(address, isWrite: true);
        if (!validation.IsSuccess)
            return validation;

        var rawByteCount = Encoding.ASCII.GetByteCount(value);
        // 仅在字对齐协议（如 MC/FINS 字地址）下对奇数 ASCII 字符串补 '\0' 对齐到 2 字节字边界
        var targetLength = RequiresWordAlignedStringWrite(address)
            ? ((rawByteCount + 1) & ~1)
            : rawByteCount;
        var bytes = ByteTransform.GetBytes(value, targetLength, Encoding.ASCII);
        return await WriteAsync(address, bytes, ct);
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        if (IsDisposed || !IsConnected)
            return false;

        List<DisconnectionEventArgs>? pendingDisconnects = null;
        await _communicationLock.WaitAsync(ct);
        var enteredTransport = false;
        _holdsCommunicationLock.Value = true;
        try
        {
            if (IsDisposed || !IsConnected)
                return false;

            enteredTransport = true;
            Interlocked.Increment(ref _activeIoCount);
            try
            {
                return await PingCoreAsync(ct);
            }
            finally
            {
                Interlocked.Decrement(ref _activeIoCount);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (enteredTransport)
            {
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    "心跳检测已取消，已关闭可能残留未收响应的连接",
                    pendingDisconnects ??= new List<DisconnectionEventArgs>(1));
            }

            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or SocketException)
        {
            if (enteredTransport)
            {
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    $"心跳检测通信异常: {ex.Message}",
                    pendingDisconnects ??= new List<DisconnectionEventArgs>(1));
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            _holdsCommunicationLock.Value = false;
            _communicationLock.Release();
            if (pendingDisconnects != null)
            {
                foreach (var args in pendingDisconnects)
                {
                    SafeInvokeDisconnected(args);
                }
            }
        }
    }

    // ─── 自动重连与故障隔离模板方法 ──────────────────────────
    protected async Task<OperateResult> ExecuteWithReconnectAsync(
        Func<Task<OperateResult>> operation,
        CancellationToken ct) =>
        await ExecuteWithReconnectAsync(operation, "Operation", ct);

    protected async Task<OperateResult> ExecuteWithReconnectAsync(
        Func<Task<OperateResult>> operation,
        string operationName,
        CancellationToken ct)
    {
        var wrapped = await ExecuteWithReconnectAsync<object?>(async () =>
        {
            var inner = await operation();
            return inner.IsSuccess
                ? OperateResult<object?>.Success(null)
                : OperateResult<object?>.Failure(inner.ErrorCode, inner.Message);
        }, operationName, ct);

        return wrapped.IsSuccess
            ? OperateResult.Success()
            : OperateResult.Failure(wrapped.ErrorCode, wrapped.Message);
    }

    protected Task<OperateResult<T>> ExecuteWithReconnectAsync<T>(
        Func<Task<OperateResult<T>>> operation,
        CancellationToken ct) =>
        ExecuteWithReconnectAsync(operation, "Operation", ct);

    protected async Task<OperateResult<T>> ExecuteWithReconnectAsync<T>(
        Func<Task<OperateResult<T>>> operation,
        string operationName,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        ConnectionEventArgs? pendingConnect = null;
        List<DisconnectionEventArgs>? pendingDisconnects = null;
        List<(int ErrorCode, string Message, string OperationType)>? pendingErrors = null;

        await _communicationLock.WaitAsync(ct);
        _holdsCommunicationLock.Value = true;
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (!IsConnected)
            {
                var policy = ReconnectPolicy;
                if (!policy.Enabled)
                {
                    const string notConnectedMsg = "PLC未连接";
                    (pendingErrors ??= new()).Add((-1, notConnectedMsg, operationName));
                    return OperateResult<T>.Failure(notConnectedMsg);
                }

                var maxRetries = Math.Max(0, policy.MaxRetries);
                var reconnected = false;
                for (int retry = 0; retry <= maxRetries; retry++)
                {
                    ct.ThrowIfCancellationRequested();
                    _logger.LogWarning("[{ClientType}] 连接断开，尝试重连... (第{Retry}次)", GetType().Name, retry + 1);

                    var (connected, connArgs, discArgs, err) = await ConnectCoreLockedAsync(ct);
                    if (discArgs != null)
                        (pendingDisconnects ??= new()).Add(discArgs);
                    if (err.HasValue)
                        (pendingErrors ??= new()).Add(err.Value);
                    if (connected)
                    {
                        pendingConnect = connArgs;
                        reconnected = true;
                        break;
                    }

                    if (retry < maxRetries)
                    {
                        var delay = GetRetryDelay(retry);
                        if (delay > TimeSpan.Zero)
                        {
                            await Task.Delay(delay, ct);
                        }
                    }
                }

                if (!reconnected)
                {
                    const string reconnectFailed = "重连失败，超过最大重试次数";
                    (pendingErrors ??= new()).Add((-1, reconnectFailed, "Reconnect"));
                    return OperateResult<T>.Failure(reconnectFailed);
                }
            }

            Interlocked.Increment(ref _activeIoCount);
            try
            {
                var result = await operation();
                if (!result.IsSuccess)
                {
                    (pendingErrors ??= new()).Add((result.ErrorCode, result.Message, operationName));
                }
                else
                {
                    _lastCommunicationTime = DateTime.Now;
                }

                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 取消中断正在进行的请求-响应时，先物理断连避免残留半包导致下次请求帧失步
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    "操作被取消，已关闭失效连接",
                    pendingDisconnects ??= new());
                throw;
            }
            catch (TimeoutException ex)
            {
                _logger.LogWarning(ex, "[{ClientType}] 通信超时，断开连接以防止帧错位", GetType().Name);
                var message = $"通信超时: {ex.Message}";
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    message,
                    pendingDisconnects ??= new());
                (pendingErrors ??= new()).Add((-1, message, "Communication"));
                return OperateResult<T>.Failure(message);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                // 工业安全契约：单次读写在网络 I/O 或帧错位异常时不静默重试，先完成物理断连再触发错误事件
                _logger.LogWarning(ex, "[{ClientType}] 通信IO异常，已断开连接", GetType().Name);
                var message = $"通信IO异常: {ex.Message}";
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    message,
                    pendingDisconnects ??= new());
                (pendingErrors ??= new()).Add((-1, message, "Communication"));
                return OperateResult<T>.Failure(message);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{ClientType}] 执行操作异常", GetType().Name);
                var message = $"执行失败: {ex.Message}";
                (pendingErrors ??= new()).Add((-1, message, "Operation"));
                return OperateResult<T>.Failure(message);
            }
            finally
            {
                Interlocked.Decrement(ref _activeIoCount);
            }
        }
        finally
        {
            _holdsCommunicationLock.Value = false;
            _communicationLock.Release();

            // 所有事件回调严格在锁外且物理断连之后执行，确保订阅者异常或重入永不破坏连接与锁状态
            if (pendingConnect != null)
                SafeInvokeConnected(pendingConnect);
            if (pendingDisconnects != null)
            {
                foreach (var disc in pendingDisconnects)
                    SafeInvokeDisconnected(disc);
            }
            if (pendingErrors != null)
            {
                foreach (var (code, msg, op) in pendingErrors)
                    RaiseError(code, msg, op);
            }
        }
    }

    private async Task<(bool Connected, ConnectionEventArgs? ConnectedArgs, DisconnectionEventArgs? DisconnectedArgs, (int Code, string Message, string Op)? Error)>
        ConnectCoreLockedAsync(CancellationToken ct)
    {
        ConnectionEventArgs? connectedArgs = null;
        DisconnectionEventArgs? disconnectedArgs = null;
        (int Code, string Message, string Op)? errorToRaise = null;

        await _connectLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (IsConnected)
            {
                _logger.LogDebug("[{ClientType}] 已经连接，跳过重复连接", GetType().Name);
                return (true, null, null, null);
            }

            if (HasActiveConnectionResources())
            {
                disconnectedArgs = await DisconnectInternalAsync(
                    DisconnectionReason.NetworkError,
                    "重连前清理残留断开句柄");
            }

            if (Port == 0)
                Port = DefaultPort;

            _logger.LogInformation("[{ClientType}] 正在连接 {Ip}:{Port}...", GetType().Name, IpAddress, Port);

            using var connectTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (ConnectTimeout > 0)
            {
                connectTimeoutCts.CancelAfter(ConnectTimeout);
            }

            try
            {
                _handshakeCompleted = false;
                if (UsesManagedTcpTransport)
                {
                    var tcpClient = new TcpClient { NoDelay = true };
                    Volatile.Write(ref _tcpClient, tcpClient);
                    if (IsDisposed)
                    {
                        disconnectedArgs = await DisconnectInternalAsync(
                            DisconnectionReason.UserInitiated,
                            "Client disposed during connect");
                        throw new ObjectDisposedException(GetType().Name);
                    }

                    await tcpClient.ConnectAsync(IpAddress, Port, connectTimeoutCts.Token);
                    if (IsDisposed)
                    {
                        disconnectedArgs = await DisconnectInternalAsync(
                            DisconnectionReason.UserInitiated,
                            "Client disposed during connect");
                        throw new ObjectDisposedException(GetType().Name);
                    }

                    var stream = tcpClient.GetStream();
                    stream.ReadTimeout = NormalizeStreamTimeout(ReadTimeout);
                    stream.WriteTimeout = NormalizeStreamTimeout(WriteTimeout);
                    Volatile.Write(ref _networkStream, stream);
                }

                var result = await ConnectCoreAsync(connectTimeoutCts.Token);
                if (IsDisposed)
                {
                    disconnectedArgs = await DisconnectInternalAsync(
                        DisconnectionReason.UserInitiated,
                        "Client disposed during connect");
                    throw new ObjectDisposedException(GetType().Name);
                }

                if (!result)
                {
                    disconnectedArgs = await DisconnectInternalAsync(
                        DisconnectionReason.ProtocolError,
                        "协议握手失败，已关闭连接资源");
                    errorToRaise = (-1, "协议握手失败", "Connect");
                    return (false, null, disconnectedArgs, errorToRaise);
                }

                _handshakeCompleted = true;
                _lastCommunicationTime = DateTime.Now;
                connectedArgs = new ConnectionEventArgs
                {
                    IpAddress = IpAddress,
                    Port = Port,
                    Timestamp = DateTime.Now
                };

                _logger.LogInformation("[{ClientType}] 连接成功", GetType().Name);
                return (true, connectedArgs, disconnectedArgs, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                disconnectedArgs = await DisconnectInternalAsync(
                    DisconnectionReason.UserInitiated,
                    "连接已取消");
                throw;
            }
            catch (OperationCanceledException)
            {
                _logger.LogError("[{ClientType}] 连接超时 ({Timeout}ms): {Ip}:{Port}", GetType().Name, ConnectTimeout, IpAddress, Port);
                disconnectedArgs = await DisconnectInternalAsync(
                    DisconnectionReason.NetworkError,
                    $"连接超时 ({ConnectTimeout}ms)");
                errorToRaise = (-1, $"连接超时 ({ConnectTimeout}ms)", "Connect");
                return (false, null, disconnectedArgs, errorToRaise);
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{ClientType}] 连接失败: {Message}", GetType().Name, ex.Message);
                disconnectedArgs = await DisconnectInternalAsync(
                    DisconnectionReason.NetworkError,
                    $"连接失败: {ex.Message}");
                errorToRaise = (-1, $"连接失败: {ex.Message}", "Connect");
                return (false, null, disconnectedArgs, errorToRaise);
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task DisconnectSafeAfterFaultAsync(
        DisconnectionReason reason,
        string message,
        List<DisconnectionEventArgs> pendingDisconnects)
    {
        try
        {
            if (HasActiveConnectionResources())
            {
                await _connectLock.WaitAsync(CancellationToken.None);
                try
                {
                    if (HasActiveConnectionResources())
                    {
                        var args = await DisconnectInternalAsync(reason, message);
                        if (args != null)
                        {
                            pendingDisconnects.Add(args);
                        }
                    }
                }
                finally
                {
                    _connectLock.Release();
                }
            }
        }
        catch
        {
            ForcePhysicalClose();
        }
    }

    protected async Task<byte[]> SendAndReceiveAsync(
        byte[] request,
        Func<Stream, CancellationToken, Task<byte[]>> responseReader,
        CancellationToken ct)
    {
        var stream = Volatile.Read(ref _networkStream) ?? throw new IOException("网络流未初始化或已关闭");
        var effectiveWriteTimeout = NormalizeOperationTimeoutMs(WriteTimeout);
        var effectiveReadTimeout = NormalizeOperationTimeoutMs(ReadTimeout);

        LogFrame("TX", request);

        using (var writeTimeoutCts = CreateOperationTimeoutCts(effectiveWriteTimeout, ct))
        {
            try
            {
                await stream.WriteAsync(request, writeTimeoutCts.Token);
                await stream.FlushAsync(writeTimeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"写入超时 ({effectiveWriteTimeout}ms)");
            }
        }

        using var readTimeoutCts = CreateOperationTimeoutCts(effectiveReadTimeout, ct);
        try
        {
            var response = await responseReader(stream, readTimeoutCts.Token);
            LogFrame("RX", response);
            return response;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"读取超时 ({effectiveReadTimeout}ms)");
        }
    }

    protected static int NormalizeStreamTimeout(int timeoutMs) =>
        timeoutMs switch
        {
            > 0 => timeoutMs,
            Timeout.Infinite => Timeout.Infinite,
            _ => DefaultIoTimeoutMs
        };

    protected static int NormalizeOperationTimeoutMs(int timeoutMs) =>
        timeoutMs switch
        {
            > 0 => timeoutMs,
            Timeout.Infinite => Timeout.Infinite,
            _ => DefaultIoTimeoutMs
        };

    protected static CancellationTokenSource CreateOperationTimeoutCts(int timeoutMs, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var normalized = NormalizeOperationTimeoutMs(timeoutMs);
        if (normalized > 0)
        {
            cts.CancelAfter(normalized);
        }

        return cts;
    }

    protected static async Task<bool> ReadExactAsync(
        Stream stream,
        byte[] buffer,
        int offset,
        int count,
        CancellationToken ct)
    {
        var totalRead = 0;
        while (totalRead < count)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset + totalRead, count - totalRead), ct);
            if (read == 0)
                return false;

            totalRead += read;
        }

        return true;
    }

    // ─── 报文日志 ──────────────────────────────────────────
    protected void LogFrame(string direction, byte[] data)
    {
        if (data == null || data.Length == 0 || !_logger.IsEnabled(LogLevel.Debug))
            return;

        var hexString = BitConverter.ToString(data).Replace("-", " ");
        _logger.LogDebug("[{ClientType}] [{Direction}] {Hex}", GetType().Name, direction, hexString);
    }

    // ─── 事件安全派发 ──────────────────────────────────────
    private void DispatchEvents(
        ConnectionEventArgs? connectedArgs,
        DisconnectionEventArgs? disconnectedArgs,
        (int Code, string Message, string Op)? errorToRaise)
    {
        if (disconnectedArgs != null)
            SafeInvokeDisconnected(disconnectedArgs);
        if (errorToRaise.HasValue)
            RaiseError(errorToRaise.Value.Code, errorToRaise.Value.Message, errorToRaise.Value.Op);
        if (connectedArgs != null)
            SafeInvokeConnected(connectedArgs);
    }

    private void SafeInvokeConnected(ConnectionEventArgs args)
    {
        try
        {
            Connected?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] Connected 事件回调异常", GetType().Name);
        }
    }

    private void SafeInvokeDisconnected(DisconnectionEventArgs args)
    {
        try
        {
            Disconnected?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] Disconnected 事件回调异常", GetType().Name);
        }
    }

    protected void RaiseError(OperateResult result, string operationType)
    {
        if (!result.IsSuccess)
            RaiseError(result.ErrorCode, result.Message, operationType);
    }

    protected void RaiseError(int errorCode, string message, string operationType)
    {
        try
        {
            ErrorOccurred?.Invoke(this, new PlcErrorEventArgs
            {
                Timestamp = DateTime.Now,
                ErrorCode = errorCode,
                Message = message,
                OperationType = operationType
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] ErrorOccurred 事件回调异常", GetType().Name);
        }
    }

    private TimeSpan GetRetryDelay(int retry)
    {
        var policy = ReconnectPolicy;
        var baseInterval = policy.RetryInterval < TimeSpan.Zero ? TimeSpan.Zero : policy.RetryInterval;
        var maxInterval = policy.MaxRetryInterval < TimeSpan.Zero ? TimeSpan.Zero : policy.MaxRetryInterval;
        if (baseInterval == TimeSpan.Zero || maxInterval == TimeSpan.Zero)
            return TimeSpan.Zero;

        if (!policy.ExponentialBackoff)
            return baseInterval <= maxInterval ? baseInterval : maxInterval;

        var clampedRetry = Math.Clamp(retry, 0, 30);
        var multiplier = 1L << clampedRetry;
        var maxTicks = maxInterval.Ticks;
        if (baseInterval.Ticks >= maxTicks || baseInterval.Ticks > maxTicks / multiplier)
            return maxInterval;

        return TimeSpan.FromTicks(Math.Min(baseInterval.Ticks * multiplier, maxTicks));
    }

    protected bool ProbeManagedSocketAlive()
    {
        if (IsDisposed || !_handshakeCompleted)
            return false;

        var client = Volatile.Read(ref _tcpClient);
        if (client?.Connected != true)
            return false;

        try
        {
            var socket = client.Client;
            if (socket == null)
                return false;

            if (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0)
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    protected virtual bool HasActiveConnectionResources() =>
        Volatile.Read(ref _tcpClient) != null || Volatile.Read(ref _networkStream) != null;

    private async Task<DisconnectionEventArgs> DisconnectInternalAsync(DisconnectionReason reason, string message)
    {
        _logger.LogInformation("[{ClientType}] 正在断开连接...", GetType().Name);

        _handshakeCompleted = false;
        try
        {
            await DisconnectCoreAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] 协议层断开连接异常: {Message}", GetType().Name, ex.Message);
        }

        var stream = Interlocked.Exchange(ref _networkStream, null);
        if (stream != null)
        {
            try
            {
                stream.Close();
                stream.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{ClientType}] 关闭网络流异常: {Message}", GetType().Name, ex.Message);
            }
        }

        var tcpClient = Interlocked.Exchange(ref _tcpClient, null);
        if (tcpClient != null)
        {
            try
            {
                tcpClient.Close();
                tcpClient.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{ClientType}] 关闭TCP连接异常: {Message}", GetType().Name, ex.Message);
            }
        }

        _logger.LogInformation("[{ClientType}] 已断开连接", GetType().Name);

        return new DisconnectionEventArgs
        {
            Timestamp = DateTime.Now,
            Reason = reason,
            Message = message,
            LastSuccessfulCommunication = _lastCommunicationTime == DateTime.MinValue ? null : _lastCommunicationTime
        };
    }

    protected virtual ushort GetReadLengthForType<T>(string address) where T : struct
    {
        var (length, _) = GetTypeInfo<T>();
        return length;
    }

    protected static (ushort byteLength, PlcDataType dataType) GetTypeInfo<T>()
    {
        var type = typeof(T);
        return type.Name switch
        {
            "Boolean" => (1, PlcDataType.Bit),
            "Byte" => (1, PlcDataType.Byte),
            "Int16" or "UInt16" => (2, PlcDataType.Word),
            "Int32" or "UInt32" => (4, PlcDataType.DWord),
            "Single" => (4, PlcDataType.Float),
            "Double" => (8, PlcDataType.Double),
            "Int64" or "UInt64" => (8, PlcDataType.LWord),
            _ => throw new NotSupportedException($"不支持的数据类型: {type.Name}")
        };
    }

    private T ConvertBytesToType<T>(byte[] buffer, PlcDataType dataType) where T : struct
    {
        var transform = ByteTransform;
        var type = typeof(T);
        object value = type.Name switch
        {
            "Boolean" => buffer.Length > 0 && buffer.Any(b => b != 0),
            "Byte" => buffer.Length > 0 ? buffer[0] : throw new ArgumentOutOfRangeException(nameof(buffer), "Buffer is empty."),
            "Int16" => transform.ToInt16(buffer, 0),
            "UInt16" => transform.ToUInt16(buffer, 0),
            "Int32" => transform.ToInt32(buffer, 0),
            "UInt32" => transform.ToUInt32(buffer, 0),
            "Single" => transform.ToFloat(buffer, 0),
            "Double" => transform.ToDouble(buffer, 0),
            "Int64" => transform.ToInt64(buffer, 0),
            "UInt64" => transform.ToUInt64(buffer, 0),
            _ => throw new NotSupportedException($"不支持的数据类型: {type.Name}")
        };
        return (T)value;
    }

    private byte[] ConvertTypeToBytes<T>(T value) where T : struct
    {
        var transform = ByteTransform;
        var type = typeof(T);
        return type.Name switch
        {
            "Boolean" => transform.GetBytes(Convert.ToBoolean(value, CultureInfo.InvariantCulture)),
            "Byte" => new byte[] { Convert.ToByte(value, CultureInfo.InvariantCulture) },
            "Int16" => transform.GetBytes(Convert.ToInt16(value, CultureInfo.InvariantCulture)),
            "UInt16" => transform.GetBytes(Convert.ToUInt16(value, CultureInfo.InvariantCulture)),
            "Int32" => transform.GetBytes(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            "UInt32" => transform.GetBytes(Convert.ToUInt32(value, CultureInfo.InvariantCulture)),
            "Single" => transform.GetBytes(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
            "Double" => transform.GetBytes(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            "Int64" => transform.GetBytes(Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            "UInt64" => transform.GetBytes(Convert.ToUInt64(value, CultureInfo.InvariantCulture)),
            _ => throw new NotSupportedException($"不支持的数据类型: {type.Name}")
        };
    }

    // ─── 子类必须实现的抽象方法 ────────────────────────────
    protected abstract Task<bool> ConnectCoreAsync(CancellationToken ct);
    protected abstract Task DisconnectCoreAsync();
    protected abstract Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct);
    protected abstract Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct);

    /// <summary>
    /// 默认心跳探测：仅当显式配置了白名单 HeartbeatAddress 时才读 PLC；否则只验证传输连接存活。
    /// </summary>
    protected virtual async Task<bool> PingCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var heartbeatAddress = HeartbeatAddress?.Trim();
        if (string.IsNullOrWhiteSpace(heartbeatAddress))
        {
            return IsConnected;
        }

        var result = await ReadCoreAsync(heartbeatAddress, 1, ct);
        return result.IsSuccess;
    }

    protected virtual void ForcePhysicalClose()
    {
        _handshakeCompleted = false;
        try
        {
            Interlocked.Exchange(ref _networkStream, null)?.Close();
            Interlocked.Exchange(ref _tcpClient, null)?.Close();
        }
        catch
        {
        }
    }

    // ─── IDisposable ───────────────────────────────────────
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
            return;

        _handshakeCompleted = false;
        var hasResources = HasActiveConnectionResources();

        try
        {
            if (hasResources)
            {
                try
                {
                    var disconnectTask = DisconnectCoreAsync();
                    if (disconnectTask.IsCompleted)
                    {
                        disconnectTask.GetAwaiter().GetResult();
                    }
                    else
                    {
                        _ = Task.Run(async () =>
                        {
                            try { await disconnectTask; } catch { }
                        });
                    }
                }
                catch
                {
                }
            }

            try
            {
                var stream = Interlocked.Exchange(ref _networkStream, null);
                stream?.Close();
                stream?.Dispose();

                var tcpClient = Interlocked.Exchange(ref _tcpClient, null);
                tcpClient?.Close();
                tcpClient?.Dispose();
            }
            catch
            {
            }

            if (hasResources)
            {
                SafeInvokeDisconnected(new DisconnectionEventArgs
                {
                    Timestamp = DateTime.Now,
                    Reason = DisconnectionReason.UserInitiated,
                    Message = "Client disposed"
                });
            }
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }
}
