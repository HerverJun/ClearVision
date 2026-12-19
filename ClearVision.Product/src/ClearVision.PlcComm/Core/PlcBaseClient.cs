// PlcBaseClient.cs
// PLC 客户端抽象基类（统一连接管理、半双工互斥、取消与故障断连重连）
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
/// </summary>
public abstract class PlcBaseClient : IPlcClient
{
    // ─── 线程安全：单连接互斥锁 ────────────────────────────
    // PLC 协议为半双工，必须保证 Request-Response 串行。
    // 注意：不在 Dispose() 主动销毁托管 SemaphoreSlim，避免并发线程在释放或等待时抛 ObjectDisposedException。
    protected readonly SemaphoreSlim _communicationLock = new(1, 1);
    protected readonly SemaphoreSlim _connectLock = new(1, 1);

    // ─── 网络连接 ──────────────────────────────────────────
    protected TcpClient? _tcpClient;
    protected NetworkStream? _networkStream;
    protected DateTime _lastCommunicationTime = DateTime.MinValue;
    protected bool _disposed;
    private volatile bool _handshakeCompleted;
    private int _disposeState;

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
            if (_disposed || !_handshakeCompleted)
                return false;

            var client = _tcpClient;
            if (client?.Connected != true)
                return false;

            try
            {
                var socket = client.Client;
                if (socket == null)
                    return false;

                // 非阻塞探测物理 Socket 是否已被对端优雅关闭或异常重置
                if (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0)
                {
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public int ConnectTimeout { get; set; } = 10000;
    public int ReadTimeout { get; set; } = 5000;
    public int WriteTimeout { get; set; } = 5000;
    public ReconnectPolicy ReconnectPolicy { get; set; } = new();

    // ─── 字节序转换器（子类注入） ──────────────────────────
    public IByteTransform ByteTransform { get; protected set; } = BigEndianTransform.Instance;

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

        await _connectLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (IsConnected)
            {
                _logger.LogDebug("[{ClientType}] 已经连接，跳过重复连接", GetType().Name);
                return true;
            }

            // 清理残留失效句柄，防止重连泄漏旧 TcpClient
            if (HasActiveConnectionResources())
            {
                await DisconnectInternalAsync(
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
                    _tcpClient = tcpClient;
                    if (IsDisposed)
                    {
                        await DisconnectInternalAsync(
                            DisconnectionReason.UserInitiated,
                            "Client disposed during connect");
                        throw new ObjectDisposedException(GetType().Name);
                    }

                    await tcpClient.ConnectAsync(IpAddress, Port, connectTimeoutCts.Token);
                    if (IsDisposed)
                    {
                        await DisconnectInternalAsync(
                            DisconnectionReason.UserInitiated,
                            "Client disposed during connect");
                        throw new ObjectDisposedException(GetType().Name);
                    }

                    _networkStream = tcpClient.GetStream();
                    _networkStream.ReadTimeout = ReadTimeout;
                    _networkStream.WriteTimeout = WriteTimeout;
                }

                // 协议特定握手必须受连接超时约束
                var result = await ConnectCoreAsync(connectTimeoutCts.Token);
                if (IsDisposed)
                {
                    await DisconnectInternalAsync(
                        DisconnectionReason.UserInitiated,
                        "Client disposed during connect");
                    throw new ObjectDisposedException(GetType().Name);
                }

                if (!result)
                {
                    await DisconnectInternalAsync(
                        DisconnectionReason.ProtocolError,
                        "协议握手失败，已关闭连接资源");
                    RaiseError(-1, "协议握手失败", "Connect");
                    return false;
                }

                _handshakeCompleted = true;
                _lastCommunicationTime = DateTime.Now;

                Connected?.Invoke(this, new ConnectionEventArgs
                {
                    IpAddress = IpAddress,
                    Port = Port,
                    Timestamp = DateTime.Now
                });

                _logger.LogInformation("[{ClientType}] 连接成功", GetType().Name);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await DisconnectInternalAsync(
                    DisconnectionReason.UserInitiated,
                    "连接已取消");
                throw;
            }
            catch (OperationCanceledException)
            {
                _logger.LogError("[{ClientType}] 连接超时 ({Timeout}ms): {Ip}:{Port}", GetType().Name, ConnectTimeout, IpAddress, Port);
                await DisconnectInternalAsync(
                    DisconnectionReason.NetworkError,
                    $"连接超时 ({ConnectTimeout}ms)");
                RaiseError(-1, $"连接超时 ({ConnectTimeout}ms)", "Connect");
                return false;
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{ClientType}] 连接失败: {Message}", GetType().Name, ex.Message);
                await DisconnectInternalAsync(
                    DisconnectionReason.NetworkError,
                    $"连接失败: {ex.Message}");
                RaiseError(-1, $"连接失败: {ex.Message}", "Connect");
                return false;
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        if (_disposed && !HasActiveConnectionResources())
            return;

        await _connectLock.WaitAsync();
        try
        {
            if (!HasActiveConnectionResources())
            {
                _logger.LogDebug("[{ClientType}] 已无活动连接，跳过重复断开", GetType().Name);
                return;
            }

            await DisconnectInternalAsync(
                DisconnectionReason.UserInitiated,
                "用户主动断开连接");
        }
        finally
        {
            _connectLock.Release();
        }
    }

    // ─── 读写操作 ───────────────────────────────────────────
    public async Task<OperateResult<byte[]>> ReadAsync(string address, ushort length, CancellationToken ct = default)
    {
        return await ExecuteWithReconnectAsync(async () =>
        {
            if (!IsConnected)
            {
                const string message = "PLC未连接";
                RaiseError(-1, message, "Read");
                return OperateResult<byte[]>.Failure(message);
            }

            var result = await ReadCoreAsync(address, length, ct);
            if (!result.IsSuccess)
                RaiseError(result, "Read");
            else
                _lastCommunicationTime = DateTime.Now;
            return result;
        }, ct);
    }

    public async Task<OperateResult> WriteAsync(string address, byte[] value, CancellationToken ct = default)
    {
        return await ExecuteWithReconnectAsync(async () =>
        {
            if (!IsConnected)
            {
                const string message = "PLC未连接";
                RaiseError(-1, message, "Write");
                return OperateResult.Failure(message);
            }

            var result = await WriteCoreAsync(address, value, ct);
            if (!result.IsSuccess)
                RaiseError(result, "Write");
            else
                _lastCommunicationTime = DateTime.Now;
            return result;
        }, ct);
    }

    public async Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default) where T : struct
    {
        try
        {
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

    public async Task<OperateResult<string>> ReadStringAsync(string address, ushort length, CancellationToken ct = default)
    {
        var result = await ReadAsync(address, length, ct);
        if (!result.IsSuccess)
            return OperateResult<string>.Failure(result.ErrorCode, result.Message);

        var buffer = result.Content!;
        var str = ByteTransform.ToString(buffer, 0, buffer.Length, Encoding.ASCII);
        return OperateResult<string>.Success(str);
    }

    protected virtual bool RequiresWordAlignedStringWrite(string address) => false;

    public async Task<OperateResult> WriteStringAsync(string address, string value, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(value))
        {
            return OperateResult.Failure("Write value cannot be empty.");
        }

        // 仅在字对齐协议（如 MC/FINS 字地址）下对奇数 ASCII 字符串补 '\0' 对齐到字边界，避免按字节直写协议（如 S7）覆写相邻字段
        var targetLength = RequiresWordAlignedStringWrite(address)
            ? ((value.Length + 1) & ~1)
            : value.Length;
        var bytes = ByteTransform.GetBytes(value, targetLength, Encoding.ASCII);
        return await WriteAsync(address, bytes, ct);
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return false;

        await _communicationLock.WaitAsync(ct);
        var enteredTransport = false;
        try
        {
            if (!IsConnected)
                return false;

            enteredTransport = true;
            return await PingCoreAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (enteredTransport)
            {
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    "心跳检测已取消，已关闭可能残留未收响应的连接");
            }

            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or SocketException)
        {
            if (enteredTransport)
            {
                await DisconnectSafeAfterFaultAsync(
                    DisconnectionReason.NetworkError,
                    $"心跳检测通信异常: {ex.Message}");
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            _communicationLock.Release();
        }
    }

    // ─── 自动重连与故障隔离模板方法 ──────────────────────────
    protected async Task<OperateResult> ExecuteWithReconnectAsync(
        Func<Task<OperateResult>> operation, CancellationToken ct)
    {
        var wrapped = await ExecuteWithReconnectAsync<object?>(async () =>
        {
            var inner = await operation();
            return inner.IsSuccess
                ? OperateResult<object?>.Success(null)
                : OperateResult<object?>.Failure(inner.ErrorCode, inner.Message);
        }, ct);

        return wrapped.IsSuccess
            ? OperateResult.Success()
            : OperateResult.Failure(wrapped.ErrorCode, wrapped.Message);
    }

    protected async Task<OperateResult<T>> ExecuteWithReconnectAsync<T>(
        Func<Task<OperateResult<T>>> operation, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!ReconnectPolicy.Enabled)
        {
            return await ExecuteOperationLockedAsync(operation, ct);
        }

        for (int retry = 0; retry <= ReconnectPolicy.MaxRetries; retry++)
        {
            ct.ThrowIfCancellationRequested();

            if (!IsConnected)
            {
                _logger.LogWarning("[{ClientType}] 连接断开，尝试重连... (第{Retry}次)", GetType().Name, retry + 1);
                var connected = await ConnectAsync(ct);
                if (!connected)
                {
                    if (retry < ReconnectPolicy.MaxRetries)
                    {
                        await Task.Delay(GetRetryDelay(retry), ct);
                        continue;
                    }

                    RaiseError(-1, "重连失败，超过最大重试次数", "Reconnect");
                    return OperateResult<T>.Failure("重连失败，超过最大重试次数");
                }
            }

            return await ExecuteOperationLockedAsync(operation, ct);
        }

        RaiseError(-1, "超过最大重试次数", "Reconnect");
        return OperateResult<T>.Failure("超过最大重试次数");
    }

    private async Task<OperateResult<T>> ExecuteOperationLockedAsync<T>(
        Func<Task<OperateResult<T>>> operation,
        CancellationToken ct)
    {
        await _communicationLock.WaitAsync(ct);
        var enteredTransport = false;
        try
        {
            enteredTransport = true;
            return await operation();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 取消中断正在进行的请求-响应时，立即物理断连避免残留半包导致下次请求 framing desync
            if (enteredTransport)
            {
                await DisconnectSafeAfterFaultAsync(DisconnectionReason.NetworkError, "操作被取消，已关闭失效连接");
            }

            throw;
        }
        catch (TimeoutException ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] 通信超时，断开连接以防止帧错位", GetType().Name);
            var message = $"通信超时: {ex.Message}";
            RaiseError(-1, message, "Communication");
            await DisconnectSafeAfterFaultAsync(DisconnectionReason.NetworkError, message);
            return OperateResult<T>.Failure(message);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            // 工业安全契约：单次读写在网络 I/O 异常时不静默重试，先断开连接交由下次调用重连
            _logger.LogWarning(ex, "[{ClientType}] 通信IO异常，已断开连接", GetType().Name);
            var message = $"通信IO异常: {ex.Message}";
            RaiseError(-1, message, "Communication");
            await DisconnectSafeAfterFaultAsync(DisconnectionReason.NetworkError, message);
            return OperateResult<T>.Failure(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{ClientType}] 执行操作异常", GetType().Name);
            RaiseError(-1, $"执行失败: {ex.Message}", "Operation");
            return OperateResult<T>.Failure($"执行失败: {ex.Message}");
        }
        finally
        {
            _communicationLock.Release();
        }
    }

    private async Task DisconnectSafeAfterFaultAsync(DisconnectionReason reason, string message)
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
                        await DisconnectInternalAsync(reason, message);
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
        var stream = _networkStream ?? throw new IOException("网络流未初始化或已关闭");

        LogFrame("TX", request);

        using (var writeTimeoutCts = CreateOperationTimeoutCts(WriteTimeout, ct))
        {
            try
            {
                await stream.WriteAsync(request, writeTimeoutCts.Token);
                await stream.FlushAsync(writeTimeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"写入超时 ({WriteTimeout}ms)");
            }
        }

        using var readTimeoutCts = CreateOperationTimeoutCts(ReadTimeout, ct);
        try
        {
            var response = await responseReader(stream, readTimeoutCts.Token);
            LogFrame("RX", response);
            return response;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"读取超时 ({ReadTimeout}ms)");
        }
    }

    protected static CancellationTokenSource CreateOperationTimeoutCts(int timeoutMs, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutMs > 0)
        {
            cts.CancelAfter(timeoutMs);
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

    // ─── 辅助方法 ──────────────────────────────────────────
    protected void RaiseError(OperateResult result, string operationType)
    {
        if (!result.IsSuccess)
            RaiseError(result.ErrorCode, result.Message, operationType);
    }

    protected void RaiseError(int errorCode, string message, string operationType)
    {
        ErrorOccurred?.Invoke(this, new PlcErrorEventArgs
        {
            Timestamp = DateTime.Now,
            ErrorCode = errorCode,
            Message = message,
            OperationType = operationType
        });
    }

    private TimeSpan GetRetryDelay(int retry)
    {
        var calculatedDelay = ReconnectPolicy.ExponentialBackoff
            ? TimeSpan.FromSeconds(Math.Pow(2, retry))
            : ReconnectPolicy.RetryInterval;

        return calculatedDelay <= ReconnectPolicy.MaxRetryInterval
            ? calculatedDelay
            : ReconnectPolicy.MaxRetryInterval;
    }

    protected virtual bool HasActiveConnectionResources()
    {
        return _tcpClient != null || _networkStream != null;
    }

    private async Task DisconnectInternalAsync(DisconnectionReason reason, string message)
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
            RaiseError(-1, $"协议层断开连接异常: {ex.Message}", "Disconnect");
        }

        try
        {
            _networkStream?.Close();
            _networkStream?.Dispose();
            _networkStream = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] 关闭网络流异常: {Message}", GetType().Name, ex.Message);
            RaiseError(-1, $"关闭网络流异常: {ex.Message}", "Disconnect");
        }

        try
        {
            _tcpClient?.Close();
            _tcpClient?.Dispose();
            _tcpClient = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{ClientType}] 关闭TCP连接异常: {Message}", GetType().Name, ex.Message);
            RaiseError(-1, $"关闭TCP连接异常: {ex.Message}", "Disconnect");
        }

        Disconnected?.Invoke(this, new DisconnectionEventArgs
        {
            Timestamp = DateTime.Now,
            Reason = reason,
            Message = message
        });

        _logger.LogInformation("[{ClientType}] 已断开连接", GetType().Name);
    }

    /// <summary>
    /// 计算泛型读取 <see cref="ReadAsync{T}(string, CancellationToken)"/> 应传入 <see cref="ReadAsync(string, ushort, CancellationToken)"/> 的长度。
    /// 子类按自身协议寻址单位（如 16 位 Word 数或元素数）重写。
    /// </summary>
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
        var type = typeof(T);
        object value = type.Name switch
        {
            "Boolean" => buffer.Length > 0 && buffer.Any(b => b != 0),
            "Byte" => buffer.Length > 0 ? buffer[0] : throw new ArgumentOutOfRangeException(nameof(buffer), "Buffer is empty."),
            "Int16" => ByteTransform.ToInt16(buffer, 0),
            "UInt16" => ByteTransform.ToUInt16(buffer, 0),
            "Int32" => ByteTransform.ToInt32(buffer, 0),
            "UInt32" => ByteTransform.ToUInt32(buffer, 0),
            "Single" => ByteTransform.ToFloat(buffer, 0),
            "Double" => ByteTransform.ToDouble(buffer, 0),
            "Int64" => ByteTransform.ToInt64(buffer, 0),
            "UInt64" => ByteTransform.ToUInt64(buffer, 0),
            _ => throw new NotSupportedException($"不支持的数据类型: {type.Name}")
        };
        return (T)value;
    }

    private byte[] ConvertTypeToBytes<T>(T value) where T : struct
    {
        var type = typeof(T);
        return type.Name switch
        {
            "Boolean" => ByteTransform.GetBytes(Convert.ToBoolean(value, CultureInfo.InvariantCulture)),
            "Byte" => new byte[] { Convert.ToByte(value, CultureInfo.InvariantCulture) },
            "Int16" => ByteTransform.GetBytes(Convert.ToInt16(value, CultureInfo.InvariantCulture)),
            "UInt16" => ByteTransform.GetBytes(Convert.ToUInt16(value, CultureInfo.InvariantCulture)),
            "Int32" => ByteTransform.GetBytes(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            "UInt32" => ByteTransform.GetBytes(Convert.ToUInt32(value, CultureInfo.InvariantCulture)),
            "Single" => ByteTransform.GetBytes(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
            "Double" => ByteTransform.GetBytes(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            "Int64" => ByteTransform.GetBytes(Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            "UInt64" => ByteTransform.GetBytes(Convert.ToUInt64(value, CultureInfo.InvariantCulture)),
            _ => throw new NotSupportedException($"不支持的数据类型: {type.Name}")
        };
    }

    // ─── 子类必须实现的抽象方法 ────────────────────────────
    protected abstract Task<bool> ConnectCoreAsync(CancellationToken ct);
    protected abstract Task DisconnectCoreAsync();
    protected abstract Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct);
    protected abstract Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct);
    protected virtual Task<bool> PingCoreAsync(CancellationToken ct) => Task.FromResult(IsConnected);

    protected virtual void ForcePhysicalClose()
    {
        _handshakeCompleted = false;
        try
        {
            _networkStream?.Close();
            _tcpClient?.Close();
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

        _disposed = true;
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
                            try
                            {
                                await disconnectTask;
                            }
                            catch
                            {
                            }
                        });
                    }
                }
                catch
                {
                    // 忽略协议层断开异常
                }
            }

            try
            {
                _networkStream?.Close();
                _networkStream?.Dispose();
                _networkStream = null;

                _tcpClient?.Close();
                _tcpClient?.Dispose();
                _tcpClient = null;
            }
            catch
            {
                // 忽略物理连接释放过程中的异常
            }

            if (hasResources)
            {
                try
                {
                    Disconnected?.Invoke(this, new DisconnectionEventArgs
                    {
                        Timestamp = DateTime.Now,
                        Reason = DisconnectionReason.UserInitiated,
                        Message = "Client disposed"
                    });
                }
                catch
                {
                }
            }
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }
}
