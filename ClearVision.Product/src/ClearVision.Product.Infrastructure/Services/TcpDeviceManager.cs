// TcpDeviceManager.cs
// 全局 TCP 设备管理器 - 管理持久 Client 连接、Server 监听会话、帧收发与配置同步

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Infrastructure.Services;

public sealed record TcpSendAdvancedOptions(
    bool DrainBeforeReceive = false,
    string? TargetClientEndpoint = null);

public sealed class TcpDeviceManager : ITcpDeviceManager
{
    private const int MaxFrameBytes = TcpCommunicationProfile.MaxFrameBytes;
    private const int MaxFramesPerProfile = 300;
    private const int DefaultReadBufferSize = 4096;
    private const int DefaultRawIdleGapMs = 20;
    private const int MaxServerClients = 64;
    private const int ServerIncomingQueueCapacity = 64;

    static TcpDeviceManager() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly IConfigurationService? _configurationService;
    private readonly ILogger<TcpDeviceManager> _logger;
    private readonly ConcurrentDictionary<string, ClientSession> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ServerSession> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _profileLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<TcpFrameLogEntry>> _frames = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TcpProfileStatus> _statuses = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

    public TcpDeviceManager(IConfigurationService? configurationService, ILogger<TcpDeviceManager> logger)
    {
        _configurationService = configurationService;
        _logger = logger ?? NullLogger<TcpDeviceManager>.Instance;
    }

    public async Task<TcpDeviceOperationResult> ConnectAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

        var resolved = await ResolveProfileAsync(NormalizeProfileId(profileId), cancellationToken);
        return resolved.Success
            ? await ConnectClientAsync(resolved.Profile!, cancellationToken)
            : TcpDeviceOperationResult.Fail(resolved.Message, errors: resolved.Errors);
    }

    public async Task<TcpDeviceOperationResult> DisconnectAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

        var id = NormalizeProfileId(profileId);
        if (string.IsNullOrWhiteSpace(id)) return TcpDeviceOperationResult.Fail("TCP ProfileId 不能为空。");

        if (!_clients.ContainsKey(id) && !_statuses.ContainsKey(id))
        {
            var mode = await ResolveConfiguredModeAsync(id, TcpCommunicationProfile.ModeClient, cancellationToken);
            return TcpDeviceOperationResult.Ok("TCP 客户端未连接。", CreateStatus(id, mode!));
        }

        var gate = GetProfileLock(id);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_clients.TryRemove(id, out var session)) await session.DisposeAsync();
            var status = _statuses.ContainsKey(id)
                ? UpdateStatus(id, TcpCommunicationProfile.ModeClient, c => c with
                {
                    Mode = TcpCommunicationProfile.ModeClient,
                    IsConnected = false,
                    LocalEndpoint = null,
                    RemoteEndpoint = null,
                    LastError = string.Empty
                })
                : CreateStatus(id, TcpCommunicationProfile.ModeClient);
            return TcpDeviceOperationResult.Ok("TCP 客户端连接已断开。", status);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<TcpDeviceSendResult> SendAsync(string profileId, TcpDeviceSendRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(profileId, request, advancedOptions: null, cancellationToken);

    public async Task<TcpDeviceSendResult> SendAsync(
        string profileId,
        TcpDeviceSendRequest request,
        TcpSendAdvancedOptions? advancedOptions,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) return TcpDeviceSendResult.Fail("TCP 设备管理器已释放。");

        var resolved = await ResolveProfileAsync(NormalizeProfileId(profileId), cancellationToken);
        if (!resolved.Success) return TcpDeviceSendResult.Fail(resolved.Message, errors: resolved.Errors);

        var profile = resolved.Profile!;
        var validation = TcpCommunicationConfigValidator.ValidateProfileForOperation(profile);
        if (!validation.IsValid)
            return TcpDeviceSendResult.Fail("TCP Profile 校验失败。", await GetStatusAsync(profile.Id, cancellationToken), validation.Errors);

        request ??= new TcpDeviceSendRequest();
        if (!TryBuildEffectiveOptions(profile, request, advancedOptions, out var options, out var optionError))
            return TcpDeviceSendResult.Fail(optionError, await GetStatusAsync(profile.Id, cancellationToken));

        var effectiveOperation = options.Operation switch
        {
            TcpOperationMode.SendOnly => TcpCommunicationProfile.OperationSendOnly,
            TcpOperationMode.ReceiveOnly => TcpCommunicationProfile.OperationReceiveOnly,
            _ => TcpCommunicationProfile.OperationSendAndReceive
        };
        if (!profile.IsOperationAllowed(effectiveOperation))
        {
            return TcpDeviceSendResult.Fail(
                $"RESOURCE_TCP_OPERATION_NOT_AUTHORIZED: TCP Profile '{profile.Id}' 未授权执行 '{effectiveOperation}' 操作。",
                await GetStatusAsync(profile.Id, cancellationToken));
        }

        var payloadBytes = Array.Empty<byte>();
        if (options.Operation != TcpOperationMode.ReceiveOnly &&
            !TryBuildPayloadBytes(profile, request.Payload, options, out payloadBytes, out var payloadError))
            return TcpDeviceSendResult.Fail(payloadError, await GetStatusAsync(profile.Id, cancellationToken));

        return profile.Mode == TcpCommunicationProfile.ModeServer
            ? await SendServerAsync(profile, options, payloadBytes, cancellationToken)
            : await SendClientAsync(profile, options, payloadBytes, cancellationToken);
    }

    public async Task<TcpDeviceOperationResult> StartServerAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

        var resolved = await ResolveProfileAsync(NormalizeProfileId(profileId), cancellationToken);
        if (!resolved.Success) return TcpDeviceOperationResult.Fail(resolved.Message, errors: resolved.Errors);

        var profile = resolved.Profile!;
        if (profile.Mode != TcpCommunicationProfile.ModeServer)
            return TcpDeviceOperationResult.Fail("当前 Profile 是 Client 模式，请使用连接操作。");

        var validation = TcpCommunicationConfigValidator.ValidateProfileForOperation(profile);
        if (!validation.IsValid) return TcpDeviceOperationResult.Fail("TCP Profile 校验失败。", errors: validation.Errors);

        var gate = GetProfileLock(profile.Id);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

            if (_servers.TryGetValue(profile.Id, out var existing))
            {
                if (existing.IsListening && existing.Profile.EndpointEquals(profile))
                    return TcpDeviceOperationResult.Ok("TCP Server 已在监听。", BuildServerStatus(profile, existing));

                if (_servers.TryRemove(profile.Id, out existing)) await existing.DisposeAsync();
            }

            var listener = new TcpListener(ResolveListenAddress(profile.LocalHost), profile.LocalPort);
            try
            {
                listener.Start();
            }
            catch (SocketException ex)
            {
                DisposeListenerSafe(listener);
                var status = UpdateStatus(profile.Id, profile.Mode, c => c with
                {
                    Mode = profile.Mode,
                    IsListening = false,
                    IsConnected = false,
                    ConnectedClients = 0,
                    LocalEndpoint = null,
                    RemoteEndpoint = null,
                    LastError = $"监听失败: {ex.Message}"
                });
                return TcpDeviceOperationResult.Fail($"监听失败: {ex.Message}", status);
            }

            var session = new ServerSession(profile.CloneNormalized(), listener);
            _servers[profile.Id] = session;
            session.AcceptLoopTask = Task.Run(() => AcceptLoopAsync(session), CancellationToken.None);

            var started = BuildServerStatus(profile, session) with { LastError = string.Empty };
            _statuses[profile.Id] = started;
            return TcpDeviceOperationResult.Ok("TCP Server 监听已启动。", started);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<TcpDeviceOperationResult> StopServerAsync(string profileId, CancellationToken cancellationToken = default)
    {
        if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

        var id = NormalizeProfileId(profileId);
        if (string.IsNullOrWhiteSpace(id)) return TcpDeviceOperationResult.Fail("TCP ProfileId 不能为空。");

        if (!_servers.ContainsKey(id) && !_statuses.ContainsKey(id))
        {
            var mode = await ResolveConfiguredModeAsync(id, TcpCommunicationProfile.ModeServer, cancellationToken);
            return TcpDeviceOperationResult.Ok("TCP Server 未监听。", CreateStatus(id, mode!));
        }

        var gate = GetProfileLock(id);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_servers.TryRemove(id, out var session)) await session.DisposeAsync();
            var status = _statuses.ContainsKey(id)
                ? UpdateStatus(id, TcpCommunicationProfile.ModeServer, c => c with
                {
                    Mode = TcpCommunicationProfile.ModeServer,
                    IsConnected = false,
                    IsListening = false,
                    ConnectedClients = 0,
                    LocalEndpoint = null,
                    RemoteEndpoint = null,
                    LastError = string.Empty
                })
                : CreateStatus(id, TcpCommunicationProfile.ModeServer);
            return TcpDeviceOperationResult.Ok("TCP Server 监听已停止。", status);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<TcpProfileStatus> GetStatusAsync(string profileId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = NormalizeProfileId(profileId);
        if (string.IsNullOrWhiteSpace(id)) return CreateStatus(string.Empty, TcpCommunicationProfile.ModeClient);

        if (_clients.TryGetValue(id, out var clientSession)) return BuildClientStatus(clientSession.Profile, clientSession);
        if (_servers.TryGetValue(id, out var serverSession)) return BuildServerStatus(serverSession.Profile, serverSession);

        var configuredMode = await ResolveConfiguredModeAsync(id, null, cancellationToken);
        if (_statuses.TryGetValue(id, out var cached))
        {
            return configuredMode != null && !string.Equals(cached.Mode, configuredMode, StringComparison.OrdinalIgnoreCase)
                ? cached with { Mode = configuredMode }
                : cached;
        }

        return CreateStatus(id, configuredMode ?? TcpCommunicationProfile.ModeClient);
    }

    public Task<IReadOnlyList<TcpFrameLogEntry>> GetFramesAsync(string profileId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = NormalizeProfileId(profileId);
        return string.IsNullOrWhiteSpace(id) || !_frames.TryGetValue(id, out var queue)
            ? Task.FromResult<IReadOnlyList<TcpFrameLogEntry>>(Array.Empty<TcpFrameLogEntry>())
            : Task.FromResult<IReadOnlyList<TcpFrameLogEntry>>(queue.ToArray());
    }

    public Task ClearFramesAsync(string profileId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = NormalizeProfileId(profileId);
        if (!string.IsNullOrWhiteSpace(id) && _frames.TryGetValue(id, out var queue))
        {
            while (queue.TryDequeue(out _)) { }
        }

        return Task.CompletedTask;
    }

    public async Task ReconcileProfilesAsync(IReadOnlyList<TcpCommunicationProfile> currentProfiles, CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        var activeById = new Dictionary<string, TcpCommunicationProfile>(StringComparer.OrdinalIgnoreCase);
        if (currentProfiles != null)
        {
            foreach (var raw in currentProfiles.Where(p => p != null))
            {
                var normalized = raw.CloneNormalized();
                if (!string.IsNullOrWhiteSpace(normalized.Id)) activeById[normalized.Id] = normalized;
            }
        }

        var trackedIds = _clients.Keys.Concat(_servers.Keys).Concat(_statuses.Keys).Concat(_frames.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var id in trackedIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exists = activeById.TryGetValue(id, out var target);
            var needClientReset = _clients.TryGetValue(id, out var cs) &&
                (!exists || !target!.Enabled || target.Mode != TcpCommunicationProfile.ModeClient || !cs.Profile.EndpointEquals(target));
            var needServerReset = _servers.TryGetValue(id, out var ss) &&
                (!exists || !target!.Enabled || target.Mode != TcpCommunicationProfile.ModeServer || !ss.Profile.EndpointEquals(target));

            if (!exists || !target!.Enabled || needClientReset || needServerReset)
            {
                var gate = GetProfileLock(id);
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var closedAny = false;
                    if (_clients.TryGetValue(id, out var curClient) &&
                        (!exists || !target!.Enabled || target.Mode != TcpCommunicationProfile.ModeClient || !curClient.Profile.EndpointEquals(target)) &&
                        _clients.TryRemove(new KeyValuePair<string, ClientSession>(id, curClient)))
                    {
                        await curClient.DisposeAsync();
                        closedAny = true;
                    }

                    if (_servers.TryGetValue(id, out var curServer) &&
                        (!exists || !target!.Enabled || target.Mode != TcpCommunicationProfile.ModeServer || !curServer.Profile.EndpointEquals(target)) &&
                        _servers.TryRemove(new KeyValuePair<string, ServerSession>(id, curServer)))
                    {
                        await curServer.DisposeAsync();
                        closedAny = true;
                    }

                    if (!exists)
                    {
                        _statuses.TryRemove(id, out _);
                        _frames.TryRemove(id, out _);
                    }
                    else if (!target!.Enabled || closedAny)
                    {
                        _statuses[id] = CreateStatus(target.Id, target.Mode);
                        _frames.TryRemove(id, out _);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }
            else if (_statuses.TryGetValue(id, out var existingStatus) &&
                     !string.Equals(existingStatus.Mode, target!.Mode, StringComparison.OrdinalIgnoreCase))
            {
                _statuses[id] = existingStatus with { Mode = target!.Mode };
            }
        }
    }

    public async Task StartAutoConnectProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        IReadOnlyList<TcpCommunicationProfile> profiles;
        try
        {
            profiles = await LoadProfilesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load TCP profiles for startup auto-connect.");
            return;
        }

        foreach (var raw in profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || raw == null || !raw.Enabled || !raw.ConnectOnStartup) continue;

            var profile = raw.CloneNormalized();
            try
            {
                var result = profile.Mode == TcpCommunicationProfile.ModeServer
                    ? await StartServerAsync(profile.Id, cancellationToken)
                    : await ConnectAsync(profile.Id, cancellationToken);
                if (!result.Success)
                    _logger.LogWarning("Startup auto-connect failed for TCP profile {ProfileId} ({Mode}): {Message}", profile.Id, profile.Mode, result.Message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unexpected error during startup auto-connect for TCP profile {ProfileId} ({Mode}).", profile.Id, profile.Mode);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        var clients = _clients.ToArray();
        _clients.Clear();
        foreach (var pair in clients) await pair.Value.DisposeAsync();

        var servers = _servers.ToArray();
        _servers.Clear();
        foreach (var pair in servers) await pair.Value.DisposeAsync();

        // 不粗暴释放可能仍被并发路径引用的 SemaphoreSlim，交由 GC 回收。
        _profileLocks.Clear();
        _frames.Clear();
        _statuses.Clear();
    }

    private async Task<TcpDeviceOperationResult> ConnectClientAsync(TcpCommunicationProfile profile, CancellationToken cancellationToken)
    {
        if (profile.Mode != TcpCommunicationProfile.ModeClient)
            return TcpDeviceOperationResult.Fail("当前 Profile 是 Server 模式，请在全局 TCP 通讯页启动监听。");

        var validation = TcpCommunicationConfigValidator.ValidateProfileForOperation(profile);
        if (!validation.IsValid) return TcpDeviceOperationResult.Fail("TCP Profile 校验失败。", errors: validation.Errors);

        var gate = GetProfileLock(profile.Id);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed) return TcpDeviceOperationResult.Fail("TCP 设备管理器已释放。");

            if (_clients.TryGetValue(profile.Id, out var existing))
            {
                if (existing.IsConnected && existing.Profile.EndpointEquals(profile))
                    return TcpDeviceOperationResult.Ok("TCP 客户端已连接。", BuildClientStatus(profile, existing));

                if (_clients.TryRemove(new KeyValuePair<string, ClientSession>(profile.Id, existing)))
                    await existing.DisposeAsync();
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(profile.TimeoutMs);

            var client = new TcpClient { NoDelay = true, ReceiveTimeout = profile.TimeoutMs, SendTimeout = profile.TimeoutMs };
            ApplyKeepAlive(client, profile.KeepAlive);

            try
            {
                await client.ConnectAsync(profile.RemoteHost, profile.RemotePort, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                client.Dispose();
                throw;
            }
            catch (OperationCanceledException)
            {
                client.Dispose();
                var st = UpdateStatus(profile.Id, profile.Mode, c => c with { Mode = profile.Mode, IsConnected = false, LocalEndpoint = null, RemoteEndpoint = null, LastError = "连接超时" });
                return TcpDeviceOperationResult.Fail("连接超时。", st);
            }
            catch (SocketException ex)
            {
                client.Dispose();
                var st = UpdateStatus(profile.Id, profile.Mode, c => c with { Mode = profile.Mode, IsConnected = false, LocalEndpoint = null, RemoteEndpoint = null, LastError = $"连接失败: {ex.Message}" });
                return TcpDeviceOperationResult.Fail($"连接失败: {ex.Message}", st);
            }

            var session = new ClientSession(profile.CloneNormalized(), client);
            _clients[profile.Id] = session;
            var status = BuildClientStatus(profile, session) with { LastConnectedAtUtc = DateTimeOffset.UtcNow, LastError = string.Empty };
            _statuses[profile.Id] = status;
            return TcpDeviceOperationResult.Ok("TCP 客户端连接已建立。", status);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<TcpDeviceSendResult> SendClientAsync(
        TcpCommunicationProfile profile,
        EffectiveRequestOptions options,
        byte[] payloadBytes,
        CancellationToken cancellationToken)
    {
        var maxAttempts = profile.Reconnect ? 2 : 1;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var acquired = await AcquireClientSessionAsync(profile, cancellationToken);
            if (!acquired.Success) return TcpDeviceSendResult.Fail(acquired.Message, acquired.Status, acquired.Errors);

            var session = acquired.Session!;
            var lockAcquired = false;
            var invalidateSession = false;
            string? invalidationError = null;
            var shouldRetry = false;
            TcpDeviceSendResult? result = null;
            string? failureMessage = null;

            try
            {
                await session.RequestLock.WaitAsync(cancellationToken);
                lockAcquired = true;

                if (!session.IsConnected)
                {
                    invalidateSession = true;
                    invalidationError = "TCP 客户端连接已断开。";
                    if (profile.Reconnect && attempt + 1 < maxAttempts) shouldRetry = true;
                    else failureMessage = invalidationError;
                }
                else
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(options.TimeoutMs);
                    var writeAttempted = false;

                    try
                    {
                        var stream = session.Stream;
                        if (options.Operation != TcpOperationMode.ReceiveOnly || options.DrainBeforeReceive)
                        {
                            DrainResidualData(session);
                            if (!session.IsConnected)
                            {
                                invalidateSession = true;
                                invalidationError = "TCP 客户端连接已断开。";
                                if (profile.Reconnect && attempt + 1 < maxAttempts && !cancellationToken.IsCancellationRequested)
                                    shouldRetry = true;
                                else
                                    failureMessage = invalidationError;
                                goto AfterClientIo;
                            }
                        }

                        if (options.Operation != TcpOperationMode.ReceiveOnly)
                        {
                            writeAttempted = true;
                            await stream.WriteAsync(payloadBytes, timeoutCts.Token);
                            await stream.FlushAsync(timeoutCts.Token);
                            AddFrame(profile, "Tx", payloadBytes, session.RemoteEndpoint, options);
                            TouchActiveClientStatus(profile, session, c => c with { LastSentAtUtc = DateTimeOffset.UtcNow, LastError = string.Empty });
                        }

                        if (options.Operation == TcpOperationMode.SendOnly)
                        {
                            result = TcpDeviceSendResult.Ok("发送成功。", string.Empty, 0, BuildClientStatus(profile, session));
                        }
                        else
                        {
                            var rawBytes = await ReadOneFrameAsync(stream, session.FrameBuffer, options, timeoutCts.Token);
                            if (rawBytes.Length == 0)
                            {
                                invalidateSession = true;
                                if (!writeAttempted && profile.Reconnect && attempt + 1 < maxAttempts && !cancellationToken.IsCancellationRequested)
                                {
                                    invalidationError = "连接已关闭。";
                                    shouldRetry = true;
                                }
                                else
                                {
                                    invalidationError = writeAttempted
                                        ? "命令已发送但对端关闭连接未返回响应，为防止重复执行非幂等指令未自动重发。"
                                        : "连接已关闭。";
                                    failureMessage = invalidationError;
                                }
                            }
                            else
                            {
                                AddFrame(profile, "Rx", rawBytes, session.RemoteEndpoint, options);
                                TouchActiveClientStatus(profile, session, c => c with { LastReceivedAtUtc = DateTimeOffset.UtcNow, LastError = string.Empty });
                                var responseText = DecodeFrameText(ApplyStripDelimiter(rawBytes, options), options);
                                result = TcpDeviceSendResult.Ok(
                                    options.Operation == TcpOperationMode.ReceiveOnly ? "接收成功。" : "发送成功。",
                                    responseText,
                                    rawBytes.Length,
                                    BuildClientStatus(profile, session));
                            }
                        }

                    AfterClientIo: ;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        invalidateSession = true;
                        invalidationError = "操作已取消。";
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        invalidateSession = true;
                        invalidationError = "通信超时";
                        failureMessage = "通信超时。";
                    }
                    catch (TcpFrameProtocolException ex)
                    {
                        invalidateSession = true;
                        invalidationError = ex.Message;
                        failureMessage = ex.Message;
                    }
                    catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
                    {
                        invalidateSession = true;
                        if (!writeAttempted && profile.Reconnect && attempt + 1 < maxAttempts && !cancellationToken.IsCancellationRequested)
                        {
                            invalidationError = $"通信错误: {ex.Message}";
                            shouldRetry = true;
                        }
                        else
                        {
                            _logger.LogError(ex, "TCP client send failed for profile {ProfileId}", profile.Id);
                            invalidationError = writeAttempted
                                ? $"命令发送或等待响应期间通信中断，为防止重复执行非幂等指令未自动重发: {ex.Message}"
                                : $"通信错误: {ex.Message}";
                            failureMessage = invalidationError;
                        }
                    }
                }
            }
            finally
            {
                if (lockAcquired) session.RequestLock.Release();
                TcpProfileStatus? invalidatedStatus = null;
                if (invalidateSession) invalidatedStatus = await RemoveClientSessionAsync(profile.Id, session, invalidationError);
                session.ReleaseReference();

                if (failureMessage != null && result == null)
                    result = TcpDeviceSendResult.Fail(failureMessage, invalidatedStatus ?? await GetStatusAsync(profile.Id, CancellationToken.None));
            }

            if (shouldRetry)
            {
                _logger.LogWarning("TCP client connection dropped for profile {ProfileId}; reconnecting and retrying once.", profile.Id);
                continue;
            }

            if (result != null) return result;
        }

        return TcpDeviceSendResult.Fail("TCP 客户端通信失败。", await GetStatusAsync(profile.Id, cancellationToken));
    }

    private async Task<AcquiredClientSession> AcquireClientSessionAsync(TcpCommunicationProfile profile, CancellationToken cancellationToken)
    {
        if (_clients.TryGetValue(profile.Id, out var existing))
        {
            if (existing.IsConnected && existing.Profile.EndpointEquals(profile) && existing.TryRetain())
                return AcquiredClientSession.Ok(existing);

            await RemoveClientSessionAsync(profile.Id, existing, errorOnRemoved: null);
        }

        if (!profile.Reconnect)
            return AcquiredClientSession.Fail("TCP 客户端未连接，且当前 Profile 未开启自动重连，请先建立连接。", await GetStatusAsync(profile.Id, cancellationToken));

        var connectResult = await ConnectClientAsync(profile, cancellationToken);
        if (!connectResult.Success) return AcquiredClientSession.Fail(connectResult.Message, connectResult.Status, connectResult.Errors);

        return _clients.TryGetValue(profile.Id, out var fresh) && fresh.TryRetain()
            ? AcquiredClientSession.Ok(fresh)
            : AcquiredClientSession.Fail("TCP 客户端连接不可用。", connectResult.Status);
    }

    private async Task<TcpDeviceSendResult> SendServerAsync(
        TcpCommunicationProfile profile,
        EffectiveRequestOptions options,
        byte[] payloadBytes,
        CancellationToken cancellationToken)
    {
        if (!_servers.TryGetValue(profile.Id, out var session) || !session.IsListening)
            return TcpDeviceSendResult.Fail("TCP Server 未监听，请先启动监听。", await GetStatusAsync(profile.Id, cancellationToken));

        if (options.Operation == TcpOperationMode.ReceiveOnly)
        {
            if (options.DrainBeforeReceive)
            {
                session.DrainPendingReceiveOnlyFrames(options.TargetClientEndpoint);
            }

            return await ReceiveFromServerQueueAsync(profile, session, options, cancellationToken);
        }

        ServerClientSession? client;
        if (!string.IsNullOrWhiteSpace(options.TargetClientEndpoint))
        {
            if (!session.TryResolveTargetClient(options.TargetClientEndpoint, out client, out var resolveError))
            {
                return TcpDeviceSendResult.Fail(resolveError!, BuildServerStatus(profile, session));
            }
        }
        else
        {
            client = session.GetLatestClient();
        }

        if (client == null || !client.TryRetain())
            return TcpDeviceSendResult.Fail("TCP Server 当前没有已连接客户端。", BuildServerStatus(profile, session));

        var requestLockAcquired = false;
        var sendLockAcquired = false;
        var exclusiveRxReserved = false;
        var writeAttempted = false;
        try
        {
            if (options.Operation == TcpOperationMode.SendAndReceive)
            {
                await session.RequestLock.WaitAsync(cancellationToken);
                requestLockAcquired = true;
            }

            if (!session.IsListening) return TcpDeviceSendResult.Fail("TCP Server 监听已停止。", BuildServerStatus(profile, session));
            if (!client.IsConnected) return TcpDeviceSendResult.Fail("TCP Server 当前没有已连接客户端。", BuildServerStatus(profile, session));

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(options.TimeoutMs);

            await client.SendLock.WaitAsync(timeoutCts.Token);
            sendLockAcquired = true;

            // 仅独占并清理本次目标客户端自己的残余接收缓冲，防止并发 ReceiveOnly 抢读本次请求响应，且不影响其他在线客户端的数据
            if (options.Operation == TcpOperationMode.SendAndReceive)
            {
                client.RxBuffer.BeginExclusiveRequest();
                exclusiveRxReserved = true;
            }

            writeAttempted = true;
            await client.Stream.WriteAsync(payloadBytes, timeoutCts.Token);
            await client.Stream.FlushAsync(timeoutCts.Token);
            AddFrame(profile, "Tx", payloadBytes, client.RemoteEndpoint, options);
            TouchActiveServerStatus(profile, session, c => c with { LastSentAtUtc = DateTimeOffset.UtcNow, LastError = string.Empty });

            client.SendLock.Release();
            sendLockAcquired = false;

            if (options.Operation == TcpOperationMode.SendOnly)
                return TcpDeviceSendResult.Ok("Server 发送成功。", string.Empty, 0, BuildServerStatus(profile, session));

            var rawBytes = await client.RxBuffer.ReadFrameAsync(options, timeoutCts.Token);
            if (rawBytes.Length == 0)
                return TcpDeviceSendResult.Fail("目标客户端已断开连接，未收到响应。", BuildServerStatus(profile, session));

            var responseText = DecodeFrameText(ApplyStripDelimiter(rawBytes, options), options);
            return TcpDeviceSendResult.Ok("Server 收发成功。", responseText, rawBytes.Length, BuildServerStatus(profile, session));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (writeAttempted && options.Operation == TcpOperationMode.SendAndReceive)
            {
                await RetireServerClientAfterDesyncAsync(profile, session, client);
            }

            throw;
        }
        catch (OperationCanceledException)
        {
            if (writeAttempted && options.Operation == TcpOperationMode.SendAndReceive)
            {
                await RetireServerClientAfterDesyncAsync(profile, session, client);
            }

            var msg = options.Operation == TcpOperationMode.SendAndReceive ? "Server 等待客户端响应超时。" : "发送超时。";
            return TcpDeviceSendResult.Fail(msg, BuildServerStatus(profile, session));
        }
        catch (TcpFrameProtocolException ex)
        {
            return TcpDeviceSendResult.Fail(ex.Message, BuildServerStatus(profile, session));
        }
        catch (ChannelClosedException)
        {
            return TcpDeviceSendResult.Fail("TCP Server 监听已停止。", BuildServerStatus(profile, session));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogError(ex, "TCP server send failed for profile {ProfileId}", profile.Id);
            return TcpDeviceSendResult.Fail($"发送失败: {ex.Message}", BuildServerStatus(profile, session));
        }
        finally
        {
            if (exclusiveRxReserved && client.RxBuffer.EndExclusiveRequest() && client.IsConnected)
            {
                session.NotifyClientDataAvailable(client.Id);
            }

            if (sendLockAcquired) client.SendLock.Release();
            if (requestLockAcquired) session.RequestLock.Release();
            client.ReleaseReference();
        }
    }

    private async Task RetireServerClientAfterDesyncAsync(
        TcpCommunicationProfile profile,
        ServerSession session,
        ServerClientSession client)
    {
        client.RxBuffer.Clear();
        client.RxBuffer.MarkCompleted();
        session.RemoveClient(client.Id);
        await client.DisposeAsync();
        if (!session.Cancellation.IsCancellationRequested &&
            _servers.TryGetValue(profile.Id, out var current) && ReferenceEquals(current, session))
        {
            BuildServerStatus(profile, session);
        }
    }

    private async Task<TcpDeviceSendResult> ReceiveFromServerQueueAsync(
        TcpCommunicationProfile profile,
        ServerSession session,
        EffectiveRequestOptions options,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(options.TimeoutMs);
        try
        {
            var rawBytes = await session.ReadNextReceiveOnlyFrameAsync(options, timeoutCts.Token);
            if (rawBytes == null)
                return TcpDeviceSendResult.Fail("TCP Server 监听已停止。", BuildServerStatus(profile, session));

            var responseText = DecodeFrameText(ApplyStripDelimiter(rawBytes, options), options);
            return TcpDeviceSendResult.Ok("Server 接收成功。", responseText, rawBytes.Length, BuildServerStatus(profile, session));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return TcpDeviceSendResult.Fail("TCP Server 接收超时。", BuildServerStatus(profile, session)); }
        catch (TcpFrameProtocolException ex) { return TcpDeviceSendResult.Fail(ex.Message, BuildServerStatus(profile, session)); }
        catch (ChannelClosedException) { return TcpDeviceSendResult.Fail("TCP Server 监听已停止。", BuildServerStatus(profile, session)); }
    }

    private async Task AcceptLoopAsync(ServerSession session)
    {
        while (!session.Cancellation.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await session.Listener.AcceptTcpClientAsync(session.Cancellation);
                client.NoDelay = true;
                client.ReceiveTimeout = session.Profile.TimeoutMs;
                client.SendTimeout = session.Profile.TimeoutMs;
                ApplyKeepAlive(client, session.Profile.KeepAlive);

                if (session.ConnectedClientCount >= MaxServerClients)
                {
                    _logger.LogWarning("TCP server {ProfileId} reached max client limit ({MaxClients}); rejecting connection.", session.Profile.Id, MaxServerClients);
                    client.Close();
                    client.Dispose();
                    continue;
                }

                var accepted = new ServerClientSession(client);
                client = null;
                session.AddClient(accepted);
                TouchActiveServerStatus(session.Profile, session, c => c with
                {
                    IsConnected = session.ConnectedClientCount > 0,
                    IsListening = session.IsListening,
                    ConnectedClients = session.ConnectedClientCount,
                    LocalEndpoint = session.LocalEndpoint,
                    RemoteEndpoint = accepted.RemoteEndpoint,
                    LastConnectedAtUtc = DateTimeOffset.UtcNow,
                    LastError = string.Empty
                });

                session.TrackClientReadTask(accepted.Id, Task.Run(() => ServerClientReadLoopAsync(session, accepted), CancellationToken.None));
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || session.Cancellation.IsCancellationRequested)
            {
                client?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                _logger.LogError(ex, "TCP server accept failed for profile {ProfileId}", session.Profile.Id);
                TouchActiveServerStatus(session.Profile, session, c => c with { LastError = $"Accept 失败: {ex.Message}" });
            }
        }
    }

    private async Task ServerClientReadLoopAsync(ServerSession session, ServerClientSession client)
    {
        if (!TryBuildEffectiveOptions(session.Profile, new TcpDeviceSendRequest(
                IsHex: string.Equals(session.Profile.Encoding, TcpCommunicationProfile.EncodingHex, StringComparison.OrdinalIgnoreCase),
                Operation: "ReceiveOnly"),
            out var logOptions, out _))
        {
            logOptions = new EffectiveRequestOptions(
                TcpOperationMode.ReceiveOnly,
                IsHex: false,
                Encoding.UTF8,
                TcpReceiveMode.Raw,
                Array.Empty<byte>(),
                0,
                StripDelimiter: false,
                IsLineDefaultLf: false,
                AppendProfileLineEnding: false,
                TimeoutMs: session.Profile.TimeoutMs,
                DrainBeforeReceive: false,
                TargetClientEndpoint: null);
        }

        var readBuffer = new byte[DefaultReadBufferSize];
        var logBuffer = new List<byte>(256);
        try
        {
            while (!session.Cancellation.IsCancellationRequested && client.IsConnected)
            {
                var count = await client.Stream.ReadAsync(readBuffer.AsMemory(0, readBuffer.Length), session.Cancellation);
                if (count <= 0) break;

                if (!HandleServerClientChunk(session, client, readBuffer, count, logBuffer, logOptions))
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException || session.Cancellation.IsCancellationRequested)
        {
            // 停止监听期间的取消/关闭属于正常清理，不写 LastError。
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "TCP server client read ended for profile {ProfileId}", session.Profile.Id);
            TouchActiveServerStatus(session.Profile, session, c => c with { LastError = $"接收失败: {ex.Message}" });
        }
        finally
        {
            client.RxBuffer.MarkCompleted();
            if (client.RxBuffer.HasPendingDataOrFault)
            {
                session.ArchiveUnreadBuffer(client.Id, client.RemoteEndpoint, client.RxBuffer);
            }

            session.RemoveClient(client.Id);
            session.UntrackClientReadTask(client.Id);
            await client.DisposeAsync();
            if (!session.Cancellation.IsCancellationRequested &&
                _servers.TryGetValue(session.Profile.Id, out var current) && ReferenceEquals(current, session))
            {
                BuildServerStatus(session.Profile, session);
            }
        }
    }

    private bool HandleServerClientChunk(
        ServerSession session,
        ServerClientSession client,
        byte[] readBuffer,
        int count,
        List<byte> logBuffer,
        EffectiveRequestOptions logOptions)
    {
        var chunk = readBuffer.AsSpan(0, count);
        if (!client.RxBuffer.Append(chunk))
        {
            _logger.LogWarning("TCP server receive buffer overflow for profile {ProfileId} client {RemoteEndpoint}; disconnecting client to preserve framing integrity.",
                session.Profile.Id, client.RemoteEndpoint);
            session.NotifyClientDataAvailable(client.Id);
            TouchActiveServerStatus(session.Profile, session, c => c with { LastError = "接收缓冲区超过 2MB 上限导致帧失步，已断开客户端连接。" });
            return false;
        }

        session.NotifyClientDataAvailable(client.Id);
        RecordServerRxLogFrames(session.Profile, client.RemoteEndpoint, chunk, logBuffer, logOptions);
        TouchActiveServerStatus(session.Profile, session, c => c with { LastReceivedAtUtc = DateTimeOffset.UtcNow, LastError = string.Empty });
        return true;
    }

    private void RecordServerRxLogFrames(
        TcpCommunicationProfile profile,
        string? remoteEndpoint,
        ReadOnlySpan<byte> chunk,
        List<byte> logBuffer,
        EffectiveRequestOptions logOptions)
    {
        if (logOptions.ReceiveMode == TcpReceiveMode.Raw)
        {
            AddFrame(profile, "Rx", chunk.ToArray(), remoteEndpoint, logOptions);
            return;
        }

        foreach (var b in chunk) logBuffer.Add(b);
        if (logOptions.ReceiveMode == TcpReceiveMode.FixedLength && logOptions.FixedLength > 0)
        {
            var frameCount = logBuffer.Count / logOptions.FixedLength;
            if (frameCount > 0)
            {
                var startFrame = Math.Max(0, frameCount - MaxFramesPerProfile);
                for (var f = startFrame; f < frameCount; f++)
                {
                    var frame = logBuffer.GetRange(f * logOptions.FixedLength, logOptions.FixedLength).ToArray();
                    AddFrame(profile, "Rx", frame, remoteEndpoint, logOptions);
                }

                logBuffer.RemoveRange(0, frameCount * logOptions.FixedLength);
            }

            return;
        }

        var delimiter = logOptions.DelimiterBytes;
        if (delimiter.Length == 0)
        {
            AddFrame(profile, "Rx", logBuffer.ToArray(), remoteEndpoint, logOptions);
            logBuffer.Clear();
            return;
        }

        while (logBuffer.Count >= delimiter.Length)
        {
            var idx = IndexOfBytes(logBuffer, delimiter);
            if (idx < 0) break;
            var frameLen = idx + delimiter.Length;
            var frame = logBuffer.GetRange(0, frameLen).ToArray();
            logBuffer.RemoveRange(0, frameLen);
            AddFrame(profile, "Rx", frame, remoteEndpoint, logOptions);
        }

        // 防止无结束符的长期噪声流导致日志监控缓冲无限增长
        if (logBuffer.Count > 65536)
        {
            AddFrame(profile, "Rx", logBuffer.ToArray(), remoteEndpoint, logOptions);
            logBuffer.Clear();
        }
    }

    private static int IndexOfBytes(List<byte> haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Count < needle.Length) return -1;
        var limit = haystack.Count - needle.Length;
        var first = needle[0];
        for (var i = 0; i <= limit; i++)
        {
            if (haystack[i] != first) continue;
            var match = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }

            if (match) return i;
        }

        return -1;
    }

    private async Task<IReadOnlyList<TcpCommunicationProfile>> LoadProfilesAsync(CancellationToken cancellationToken)
    {
        if (_configurationService == null) return Array.Empty<TcpCommunicationProfile>();
        var config = await _configurationService.LoadAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (config == null) return Array.Empty<TcpCommunicationProfile>();
        config.Normalize();
        return config.ExecutionResources?.TcpProfiles ?? new List<TcpCommunicationProfile>();
    }

    private async Task<string?> ResolveConfiguredModeAsync(string profileId, string? fallback, CancellationToken cancellationToken)
    {
        try
        {
            var profiles = await LoadProfilesAsync(cancellationToken);
            var matched = profiles.FirstOrDefault(p => p != null && string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            return matched != null ? TcpCommunicationProfile.NormalizeMode(matched.Mode) : fallback;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return fallback; }
    }

    private async Task<ResolvedProfile> ResolveProfileAsync(string profileId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return ResolvedProfile.Fail("TCP ProfileId 不能为空。");
        var profiles = await LoadProfilesAsync(cancellationToken);
        var matches = profiles.Where(p => p != null && string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length == 0) return ResolvedProfile.Fail($"TCP Profile '{profileId}' 不存在。");
        if (matches.Length > 1) return ResolvedProfile.Fail($"TCP Profile '{profileId}' 存在重复定义。");
        return ResolvedProfile.Ok(matches[0].CloneNormalized());
    }

    private async Task<TcpProfileStatus?> RemoveClientSessionAsync(string profileId, ClientSession expectedSession, string? errorOnRemoved)
    {
        var gate = GetProfileLock(profileId);
        await gate.WaitAsync(CancellationToken.None);
        try
        {
            if (_clients.TryGetValue(profileId, out var current) && ReferenceEquals(current, expectedSession))
            {
                if (_clients.TryRemove(new KeyValuePair<string, ClientSession>(profileId, expectedSession)))
                    await expectedSession.DisposeAsync();

                return UpdateStatus(profileId, expectedSession.Profile.Mode, status => status with
                {
                    Mode = expectedSession.Profile.Mode,
                    IsConnected = false,
                    IsListening = false,
                    ConnectedClients = 0,
                    LocalEndpoint = null,
                    RemoteEndpoint = null,
                    LastError = errorOnRemoved ?? status.LastError
                });
            }

            await expectedSession.DisposeAsync();
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim GetProfileLock(string profileId) =>
        _profileLocks.GetOrAdd(NormalizeProfileId(profileId), static _ => new SemaphoreSlim(1, 1));

    private void AddFrame(TcpCommunicationProfile profile, string direction, byte[] bytes, string? remoteEndpoint, EffectiveRequestOptions options)
    {
        var safeBytes = bytes.Length > MaxFrameBytes ? bytes.AsSpan(0, MaxFrameBytes).ToArray() : bytes;
        var entry = new TcpFrameLogEntry(
            Guid.NewGuid().ToString("N")[..12],
            profile.Id,
            direction,
            DateTimeOffset.UtcNow,
            bytes.Length,
            DecodeFrameText(safeBytes, options),
            Convert.ToHexString(safeBytes),
            remoteEndpoint);

        var queue = _frames.GetOrAdd(profile.Id, static _ => new ConcurrentQueue<TcpFrameLogEntry>());
        queue.Enqueue(entry);
        while (queue.Count > MaxFramesPerProfile && queue.TryDequeue(out _)) { }
    }

    private static bool TryBuildEffectiveOptions(
        TcpCommunicationProfile profile,
        TcpDeviceSendRequest request,
        out EffectiveRequestOptions options,
        out string error) =>
        TryBuildEffectiveOptions(profile, request, advancedOptions: null, out options, out error);

    private static bool TryBuildEffectiveOptions(
        TcpCommunicationProfile profile,
        TcpDeviceSendRequest request,
        TcpSendAdvancedOptions? advancedOptions,
        out EffectiveRequestOptions options,
        out string error)
    {
        options = default;
        error = string.Empty;

        var opRaw = (request.Operation ?? string.Empty).Trim();
        TcpOperationMode operation;
        if (string.IsNullOrEmpty(opRaw) || string.Equals(opRaw, "SendAndReceive", StringComparison.OrdinalIgnoreCase))
            operation = request.WaitResponse ? TcpOperationMode.SendAndReceive : TcpOperationMode.SendOnly;
        else if (string.Equals(opRaw, "SendOnly", StringComparison.OrdinalIgnoreCase))
            operation = TcpOperationMode.SendOnly;
        else if (string.Equals(opRaw, "ReceiveOnly", StringComparison.OrdinalIgnoreCase))
            operation = TcpOperationMode.ReceiveOnly;
        else
        {
            error = $"不支持的操作类型: '{request.Operation}'。";
            return false;
        }

        int timeoutMs;
        if (request.ResponseTimeoutMs.HasValue)
        {
            if (request.ResponseTimeoutMs.Value is < 0 or > TcpCommunicationProfile.MaxTimeoutMs)
            {
                error = $"超时时间必须在 0-{TcpCommunicationProfile.MaxTimeoutMs} ms 之间。";
                return false;
            }

            timeoutMs = request.ResponseTimeoutMs.Value == 0 ? profile.TimeoutMs : request.ResponseTimeoutMs.Value;
        }
        else
        {
            timeoutMs = profile.TimeoutMs;
        }

        var isHex = request.IsHex;
        string encodingName;
        var encOverride = (request.EncodingOverride ?? string.Empty).Trim();
        if (isHex)
        {
            encodingName = TcpCommunicationProfile.EncodingHex;
        }
        else if (string.IsNullOrEmpty(encOverride) || string.Equals(encOverride, "Profile", StringComparison.OrdinalIgnoreCase))
        {
            // 当请求显式以文本格式发送（IsHex == false）时，若 Profile 编码为 HEX，不覆盖数据格式，回退 UTF-8 文本编码。
            encodingName = string.Equals(profile.Encoding, TcpCommunicationProfile.EncodingHex, StringComparison.OrdinalIgnoreCase)
                ? TcpCommunicationProfile.EncodingUtf8
                : profile.Encoding;
        }
        else if (!TryNormalizeTextEncoding(encOverride, out encodingName))
        {
            error = $"不支持的字符编码: '{request.EncodingOverride}'。";
            return false;
        }

        var textEncoding = isHex ? Encoding.UTF8 : ResolveEncoding(encodingName);
        var receiveMode = TcpReceiveMode.Raw;
        var delimiterBytes = Array.Empty<byte>();
        var fixedLength = 0;
        var isLineDefaultLf = false;
        var stripDelimiter = request.StripDelimiter;
        var modeOverride = (request.ReceiveEndModeOverride ?? string.Empty).Trim();
        var useProfileMode = string.IsNullOrEmpty(modeOverride) || string.Equals(modeOverride, "Profile", StringComparison.OrdinalIgnoreCase);

        if (operation != TcpOperationMode.SendOnly)
        {
            if (useProfileMode)
            {
                if (profile.FrameMode == TcpCommunicationProfile.FrameModeFixedLength)
                {
                    if (profile.FixedLength is < 1 or > MaxFrameBytes) { error = $"FixedLength 长度必须在 1-{MaxFrameBytes} 字节之间。"; return false; }
                    receiveMode = TcpReceiveMode.FixedLength;
                    fixedLength = profile.FixedLength;
                }
                else if (profile.FrameMode == TcpCommunicationProfile.FrameModeLine)
                {
                    receiveMode = TcpReceiveMode.Line;
                    delimiterBytes = ResolveProfileLineEndingBytes(profile, out isLineDefaultLf);
                    stripDelimiter = profile.StripDelimiter;
                }
                else if (profile.FrameMode == TcpCommunicationProfile.FrameModeDelimiter)
                {
                    if (string.IsNullOrEmpty(profile.Delimiter)) { error = "Delimiter 分帧模式下必须指定非空分隔符。"; return false; }
                    if (isHex)
                    {
                        if (!TryParseHex(profile.Delimiter, out delimiterBytes, out var hexError)) { error = $"HEX 分隔符无效: {hexError}"; return false; }
                        if (delimiterBytes.Length == 0) { error = "HEX 分帧模式下分隔符不能为空。"; return false; }
                    }
                    else
                    {
                        var decodedDelimiter = UnescapeControlSequences(profile.Delimiter);
                        if (string.IsNullOrEmpty(decodedDelimiter)) { error = "Delimiter 分帧模式下分隔符反转义结果不能为空。"; return false; }
                        delimiterBytes = textEncoding.GetBytes(decodedDelimiter);
                        if (delimiterBytes.Length == 0) { error = "自定义分隔符编码结果不能为空。"; return false; }
                    }

                    receiveMode = TcpReceiveMode.Delimiter;
                    stripDelimiter = profile.StripDelimiter;
                }
            }
            else if (string.Equals(modeOverride, "Raw", StringComparison.OrdinalIgnoreCase))
            {
                receiveMode = TcpReceiveMode.Raw;
            }
            else if (string.Equals(modeOverride, "Line", StringComparison.OrdinalIgnoreCase))
            {
                receiveMode = TcpReceiveMode.Line;
                delimiterBytes = ResolveProfileLineEndingBytes(profile, out isLineDefaultLf);
            }
            else if (string.Equals(modeOverride, "Delimiter", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(request.DelimiterOverride)) { error = "自定义分隔符模式下必须提供非空分隔符。"; return false; }
                if (isHex)
                {
                    if (!TryParseHex(request.DelimiterOverride, out delimiterBytes, out var hexError)) { error = $"HEX 分隔符无效: {hexError}"; return false; }
                    if (delimiterBytes.Length == 0) { error = "HEX 分帧模式下分隔符不能为空。"; return false; }
                }
                else
                {
                    delimiterBytes = textEncoding.GetBytes(request.DelimiterOverride);
                    if (delimiterBytes.Length == 0) { error = "自定义分隔符编码结果不能为空。"; return false; }
                }

                receiveMode = TcpReceiveMode.Delimiter;
            }
            else if (string.Equals(modeOverride, "FixedLength", StringComparison.OrdinalIgnoreCase))
            {
                var targetLen = request.FixedLengthOverride ?? profile.FixedLength;
                if (targetLen is < 1 or > MaxFrameBytes) { error = $"固定字节长度必须在 1-{MaxFrameBytes} 之间。"; return false; }
                receiveMode = TcpReceiveMode.FixedLength;
                fixedLength = targetLen;
            }
            else
            {
                error = $"不支持的接收结束条件: '{request.ReceiveEndModeOverride}'。";
                return false;
            }
        }

        var appendProfileLineEnding = operation == TcpOperationMode.SendOnly
            ? useProfileMode && profile.FrameMode == TcpCommunicationProfile.FrameModeLine
            : receiveMode == TcpReceiveMode.Line;
        var targetClientEndpoint = string.IsNullOrWhiteSpace(advancedOptions?.TargetClientEndpoint)
            ? null
            : advancedOptions!.TargetClientEndpoint!.Trim();
        options = new EffectiveRequestOptions(
            operation,
            isHex,
            textEncoding,
            receiveMode,
            delimiterBytes,
            fixedLength,
            stripDelimiter,
            isLineDefaultLf,
            appendProfileLineEnding,
            timeoutMs,
            advancedOptions?.DrainBeforeReceive ?? false,
            targetClientEndpoint);
        return true;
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

    private static bool TryBuildPayloadBytes(TcpCommunicationProfile profile, string? payload, EffectiveRequestOptions options, out byte[] bytes, out string error)
    {
        var text = payload ?? string.Empty;
        if (options.IsHex) return TryParseHex(text, out bytes, out error);

        var lineEnding = options.AppendProfileLineEnding
            ? ResolveProfileLineEndingString(profile)
            : string.Empty;
        var wireText = !string.IsNullOrEmpty(lineEnding) && !EndsWithLineEnding(text)
            ? text + lineEnding
            : text;
        bytes = options.TextEncoding.GetBytes(wireText);
        error = string.Empty;
        return true;
    }

    private static bool EndsWithLineEnding(string text) =>
        text.EndsWith("\r\n", StringComparison.Ordinal) ||
        text.EndsWith('\n') ||
        text.EndsWith('\r');

    private static bool TryParseHex(string value, out byte[] bytes, out string error)
    {
        bytes = Array.Empty<byte>();
        var compact = new string((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        if (compact.Length == 0) { error = string.Empty; return true; }
        if (compact.Length % 2 != 0) { error = "HEX 内容必须是偶数位。"; return false; }

        try
        {
            bytes = Convert.FromHexString(compact);
            error = string.Empty;
            return true;
        }
        catch (FormatException)
        {
            error = "HEX 内容包含非法字符。";
            return false;
        }
    }

    private static byte[] ApplyStripDelimiter(byte[] rawBytes, EffectiveRequestOptions options)
    {
        if (!options.StripDelimiter || rawBytes.Length == 0 || options.DelimiterBytes.Length == 0) return rawBytes;

        if (options.ReceiveMode == TcpReceiveMode.Line && options.IsLineDefaultLf &&
            rawBytes.Length >= 2 && rawBytes[^2] == (byte)'\r' && rawBytes[^1] == (byte)'\n')
            return rawBytes[..^2];

        if (options.ReceiveMode is TcpReceiveMode.Delimiter or TcpReceiveMode.Line &&
            rawBytes.Length >= options.DelimiterBytes.Length &&
            rawBytes.AsSpan(rawBytes.Length - options.DelimiterBytes.Length).SequenceEqual(options.DelimiterBytes))
            return rawBytes[..^options.DelimiterBytes.Length];

        return rawBytes;
    }

    private static string DecodeFrameText(byte[] bytes, EffectiveRequestOptions options) =>
        options.IsHex ? Convert.ToHexString(bytes) : options.TextEncoding.GetString(bytes);

    private static bool TryNormalizeTextEncoding(string raw, out string normalized)
    {
        normalized = raw.Trim().Replace("-", string.Empty, StringComparison.OrdinalIgnoreCase).ToUpperInvariant() switch
        {
            TcpCommunicationProfile.EncodingUtf8 => TcpCommunicationProfile.EncodingUtf8,
            TcpCommunicationProfile.EncodingAscii => TcpCommunicationProfile.EncodingAscii,
            TcpCommunicationProfile.EncodingGbk => TcpCommunicationProfile.EncodingGbk,
            _ => string.Empty
        };
        return normalized.Length > 0;
    }

    private static Encoding ResolveEncoding(string encoding) =>
        TcpCommunicationProfile.NormalizeEncoding(encoding) switch
        {
            TcpCommunicationProfile.EncodingAscii => Encoding.ASCII,
            TcpCommunicationProfile.EncodingGbk => Encoding.GetEncoding(936),
            _ => Encoding.UTF8
        };

    private static string ResolveProfileLineEndingString(TcpCommunicationProfile profile) =>
        profile.LineEnding switch
        {
            TcpCommunicationProfile.LineEndingCr => "\r",
            TcpCommunicationProfile.LineEndingLf => "\n",
            TcpCommunicationProfile.LineEndingCrlf => "\r\n",
            _ => "\n"
        };

    private static byte[] ResolveProfileLineEndingBytes(TcpCommunicationProfile profile, out bool isDefaultLf)
    {
        isDefaultLf = false;
        switch (profile.LineEnding)
        {
            case TcpCommunicationProfile.LineEndingCr: return "\r"u8.ToArray();
            case TcpCommunicationProfile.LineEndingLf: return "\n"u8.ToArray();
            case TcpCommunicationProfile.LineEndingCrlf: return "\r\n"u8.ToArray();
            default: isDefaultLf = true; return "\n"u8.ToArray();
        }
    }

    private static Task<byte[]> ReadOneFrameAsync(NetworkStream stream, StreamFrameBuffer reader, EffectiveRequestOptions options, CancellationToken ct)
    {
        var rawIdleGapMs = Math.Min(DefaultRawIdleGapMs, Math.Max(5, options.TimeoutMs / 10));
        return options.ReceiveMode switch
        {
            TcpReceiveMode.FixedLength => ReadExactAsync(stream, reader, options.FixedLength, ct),
            TcpReceiveMode.Line or TcpReceiveMode.Delimiter => ReadUntilDelimiterAsync(stream, reader, options.DelimiterBytes, ct),
            _ => ReadRawFrameCoreAsync(stream, reader, endMarker: null, rawIdleGapMs, ct)
        };
    }

    // 保留单一无重载 ReadRawFrameAsync(stream, endMarker, ct) 供单元测试直接验证分片收敛逻辑。
    private static Task<byte[]> ReadRawFrameAsync(NetworkStream stream, byte[]? endMarker, CancellationToken cancellationToken) =>
        ReadRawFrameCoreAsync(stream, reader: null, endMarker, DefaultRawIdleGapMs, cancellationToken);

    private static async Task<byte[]> ReadRawFrameCoreAsync(
        NetworkStream stream,
        StreamFrameBuffer? reader,
        byte[]? endMarker,
        int idleGapMs,
        CancellationToken cancellationToken)
    {
        using var frame = new MemoryStream(DefaultReadBufferSize);
        var buffer = new byte[DefaultReadBufferSize];

        if (reader is { BufferedCount: > 0 })
        {
            var buffered = reader.DrainAllBuffered();
            if (buffered.Length > MaxFrameBytes) throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，连接已断开。");
            frame.Write(buffered, 0, buffered.Length);
        }
        else
        {
            var first = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (first == 0) return Array.Empty<byte>();
            if (first > MaxFrameBytes) throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，连接已断开。");
            frame.Write(buffer, 0, first);
        }

        while (true)
        {
            if (endMarker is { Length: > 0 } && MemoryStreamEndsWith(frame, endMarker)) break;
            if (!HasDataAvailableSafe(stream) && !await WaitForMoreDataAsync(stream, idleGapMs, cancellationToken)) break;

            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (read == 0) break;
            if (frame.Length + read > MaxFrameBytes) throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，连接已断开。");
            frame.Write(buffer, 0, read);
        }

        return frame.ToArray();
    }

    private static bool HasDataAvailableSafe(NetworkStream stream)
    {
        try { return stream.DataAvailable; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { return false; }
    }

    private static async Task<bool> WaitForMoreDataAsync(NetworkStream stream, int idleGapMs, CancellationToken cancellationToken)
    {
        const int pollIntervalMs = 2;
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(Math.Max(1, idleGapMs));
        while (true)
        {
            if (HasDataAvailableSafe(stream)) return true;
            var remainingMs = (int)Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalMilliseconds);
            if (remainingMs <= 0) return false;
            await Task.Delay(Math.Min(pollIntervalMs, remainingMs), cancellationToken);
        }
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, StreamFrameBuffer reader, int length, CancellationToken cancellationToken)
    {
        if (length is < 1 or > MaxFrameBytes)
            throw new TcpFrameProtocolException($"定长帧长度 {length} 超出允许范围（1-{MaxFrameBytes}）。");

        var result = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            if (reader.BufferedCount > 0)
            {
                offset += reader.CopyTo(result.AsSpan(offset, length - offset));
                continue;
            }

            if (await reader.FillAsync(stream, cancellationToken) == 0)
            {
                if (offset == 0) return Array.Empty<byte>();
                throw new TcpFrameProtocolException($"对端连接提前关闭，未收齐定长帧（期望 {length} 字节，实际仅收到 {offset} 字节）。");
            }
        }

        return result;
    }

    private static async Task<byte[]> ReadUntilDelimiterAsync(NetworkStream stream, StreamFrameBuffer reader, byte[] delimiter, CancellationToken cancellationToken)
    {
        if (delimiter.Length == 0)
            return await ReadRawFrameCoreAsync(stream, reader, endMarker: null, DefaultRawIdleGapMs, cancellationToken);

        using var frame = new MemoryStream(256);
        var lastByte = delimiter[^1];

        while (true)
        {
            if (reader.BufferedCount == 0 && await reader.FillAsync(stream, cancellationToken) == 0)
            {
                if (frame.Length == 0) return Array.Empty<byte>();
                throw new TcpFrameProtocolException($"对端连接提前关闭，未收到帧结束符（已收到 {frame.Length} 字节不完整数据）。");
            }

            if (TryDrainBufferedUntilDelimiter(reader, frame, delimiter, lastByte))
            {
                return frame.ToArray();
            }
        }
    }

    private static bool TryDrainBufferedUntilDelimiter(
        StreamFrameBuffer reader,
        MemoryStream frame,
        byte[] delimiter,
        byte lastByte)
    {
        var available = reader.AvailableSpan;
        var searchStart = 0;
        while (searchStart < available.Length)
        {
            var relIdx = available[searchStart..].IndexOf(lastByte);
            if (relIdx < 0)
            {
                var remaining = available.Length - searchStart;
                if (frame.Length + remaining > MaxFrameBytes)
                    throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，连接已断开以防止帧失步。");

                frame.Write(available[searchStart..]);
                reader.Consume(available.Length);
                return false;
            }

            var takeEnd = searchStart + relIdx + 1;
            var chunkLen = takeEnd - searchStart;
            if (frame.Length + chunkLen > MaxFrameBytes)
                throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，连接已断开以防止帧失步。");

            frame.Write(available.Slice(searchStart, chunkLen));
            searchStart = takeEnd;

            if (MemoryStreamEndsWith(frame, delimiter))
            {
                reader.Consume(takeEnd);
                return true;
            }
        }

        reader.Consume(available.Length);
        return false;
    }

    private static bool MemoryStreamEndsWith(MemoryStream stream, byte[] suffix) =>
        suffix.Length > 0 &&
        stream.Length >= suffix.Length &&
        stream.TryGetBuffer(out var seg) &&
        seg.AsSpan((int)stream.Length - suffix.Length, suffix.Length).SequenceEqual(suffix);

    private static void DrainResidualData(ClientSession session)
    {
        session.FrameBuffer.Clear();
        var discarded = 0;
        var scratch = new byte[1024];
        try
        {
            while (session.Stream.DataAvailable && discarded < MaxFrameBytes)
            {
                var read = session.Stream.Read(scratch, 0, scratch.Length);
                if (read <= 0) break;
                discarded += read;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static IPAddress ResolveListenAddress(string? host)
    {
        var value = string.IsNullOrWhiteSpace(host) ? IPAddress.Loopback.ToString() : host.Trim();
        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase)) return IPAddress.Loopback;
        return IPAddress.TryParse(value, out var address) ? address : IPAddress.Loopback;
    }

    private static void ApplyKeepAlive(TcpClient client, bool keepAlive)
    {
        try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, keepAlive); }
        catch { }
    }

    private static void DisposeListenerSafe(TcpListener listener)
    {
        try { listener.Stop(); } catch { }
        try { listener.Dispose(); } catch { }
    }

    private static string NormalizeProfileId(string? profileId) => (profileId ?? string.Empty).Trim();

    private TcpProfileStatus UpdateStatus(string profileId, string mode, Func<TcpProfileStatus, TcpProfileStatus> update) =>
        _statuses.AddOrUpdate(profileId, id => update(CreateStatus(id, mode)), (_, current) => update(current));

    private void TouchActiveClientStatus(TcpCommunicationProfile profile, ClientSession session, Func<TcpProfileStatus, TcpProfileStatus> update)
    {
        if (_clients.TryGetValue(profile.Id, out var current) && ReferenceEquals(current, session))
            UpdateStatus(profile.Id, profile.Mode, update);
    }

    private void TouchActiveServerStatus(TcpCommunicationProfile profile, ServerSession session, Func<TcpProfileStatus, TcpProfileStatus> update)
    {
        if (!session.Cancellation.IsCancellationRequested &&
            _servers.TryGetValue(profile.Id, out var current) && ReferenceEquals(current, session))
            UpdateStatus(profile.Id, profile.Mode, update);
    }

    private static TcpProfileStatus CreateStatus(string profileId, string mode) =>
        new(profileId, mode, false, false, null, null, 0, string.Empty, null, null, null);

    private TcpProfileStatus BuildClientStatus(TcpCommunicationProfile profile, ClientSession session)
    {
        var current = _statuses.GetOrAdd(profile.Id, id => CreateStatus(id, profile.Mode));
        var status = current with
        {
            ProfileId = profile.Id,
            Mode = profile.Mode,
            IsConnected = session.IsConnected,
            IsListening = false,
            ConnectedClients = 0,
            LocalEndpoint = session.LocalEndpoint,
            RemoteEndpoint = session.RemoteEndpoint
        };
        if (_clients.TryGetValue(profile.Id, out var active) && ReferenceEquals(active, session)) _statuses[profile.Id] = status;
        return status;
    }

    private TcpProfileStatus BuildServerStatus(TcpCommunicationProfile profile, ServerSession session)
    {
        var current = _statuses.GetOrAdd(profile.Id, id => CreateStatus(id, profile.Mode));
        var status = current with
        {
            ProfileId = profile.Id,
            Mode = profile.Mode,
            IsConnected = session.ConnectedClientCount > 0,
            IsListening = session.IsListening,
            ConnectedClients = session.ConnectedClientCount,
            LocalEndpoint = session.LocalEndpoint,
            RemoteEndpoint = session.GetLatestClient()?.RemoteEndpoint
        };
        if (_servers.TryGetValue(profile.Id, out var active) && ReferenceEquals(active, session)) _statuses[profile.Id] = status;
        return status;
    }

    private static bool IsSocketConnected(TcpClient client)
    {
        try { return client.Connected && !(client.Client.Poll(1, SelectMode.SelectRead) && client.Client.Available == 0); }
        catch { return false; }
    }

    private enum TcpOperationMode { SendAndReceive, SendOnly, ReceiveOnly }
    private enum TcpReceiveMode { Raw, Line, Delimiter, FixedLength }

    private readonly record struct EffectiveRequestOptions(
        TcpOperationMode Operation,
        bool IsHex,
        Encoding TextEncoding,
        TcpReceiveMode ReceiveMode,
        byte[] DelimiterBytes,
        int FixedLength,
        bool StripDelimiter,
        bool IsLineDefaultLf,
        bool AppendProfileLineEnding,
        int TimeoutMs,
        bool DrainBeforeReceive,
        string? TargetClientEndpoint);

    private sealed class TcpFrameProtocolException(string message) : IOException(message);

    private sealed class ServerClientRxBuffer
    {
        private const int MaxRetainedBytes = MaxFrameBytes * 2;
        private readonly object _sync = new();
        private readonly List<byte> _bytes = new(256);
        private TaskCompletionSource<bool> _signal = CreateSignal();
        private bool _completed;
        private bool _overflowed;
        private bool _exclusiveRequestActive;

        private static TaskCompletionSource<bool> CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool HasBufferedBytes
        {
            get { lock (_sync) return _bytes.Count > 0; }
        }

        public bool HasPendingDataOrFault
        {
            get { lock (_sync) return _bytes.Count > 0 || _overflowed; }
        }

        public bool IsCompleted
        {
            get { lock (_sync) return _completed; }
        }

        public bool IsExclusiveRequestActive
        {
            get { lock (_sync) return _exclusiveRequestActive; }
        }

        public void BeginExclusiveRequest()
        {
            TaskCompletionSource<bool> toSignal;
            lock (_sync)
            {
                _exclusiveRequestActive = true;
                _bytes.Clear();
                _overflowed = false;
                toSignal = _signal;
                _signal = CreateSignal();
            }

            toSignal.TrySetResult(false);
        }

        public bool EndExclusiveRequest()
        {
            lock (_sync)
            {
                _exclusiveRequestActive = false;
                return _bytes.Count > 0 || _overflowed;
            }
        }

        public bool Append(ReadOnlySpan<byte> chunk)
        {
            if (chunk.IsEmpty) return true;
            TaskCompletionSource<bool> toSignal;
            var accepted = true;
            lock (_sync)
            {
                if (_completed || _overflowed) return false;
                if ((long)_bytes.Count + chunk.Length > MaxRetainedBytes)
                {
                    _bytes.Clear();
                    _overflowed = true;
                    accepted = false;
                }
                else
                {
                    foreach (var b in chunk) _bytes.Add(b);
                }

                toSignal = _signal;
                _signal = CreateSignal();
            }

            toSignal.TrySetResult(accepted);
            return accepted;
        }

        public void Clear()
        {
            lock (_sync)
            {
                _bytes.Clear();
                _overflowed = false;
            }
        }

        public void MarkCompleted()
        {
            TaskCompletionSource<bool> toSignal;
            lock (_sync)
            {
                if (_completed) return;
                _completed = true;
                toSignal = _signal;
                _signal = CreateSignal();
            }

            toSignal.TrySetResult(false);
        }

        public bool TryDequeueReadyFrame(EffectiveRequestOptions options, out byte[] frame, out string? protocolError)
        {
            frame = Array.Empty<byte>();
            protocolError = null;
            lock (_sync)
            {
                if (_exclusiveRequestActive)
                {
                    return false;
                }

                if (_overflowed)
                {
                    _overflowed = false;
                    _bytes.Clear();
                    protocolError = $"接收缓冲区超过 {MaxRetainedBytes} 字节（2MB）上限导致帧失步，已断开并重置客户端缓冲。";
                    return true;
                }

                if (options.ReceiveMode == TcpReceiveMode.FixedLength)
                {
                    if (options.FixedLength is < 1 or > MaxFrameBytes)
                    {
                        protocolError = $"定长帧长度 {options.FixedLength} 超出允许范围（1-{MaxFrameBytes}）。";
                        return true;
                    }

                    if (_bytes.Count >= options.FixedLength)
                    {
                        frame = _bytes.GetRange(0, options.FixedLength).ToArray();
                        _bytes.RemoveRange(0, options.FixedLength);
                        return true;
                    }

                    if (_completed && _bytes.Count > 0)
                    {
                        var partialCount = _bytes.Count;
                        _bytes.Clear();
                        protocolError = $"对端连接提前关闭，未收齐定长帧（期望 {options.FixedLength} 字节，实际仅收到 {partialCount} 字节）。";
                        return true;
                    }

                    return false;
                }

                if (options.ReceiveMode is TcpReceiveMode.Delimiter or TcpReceiveMode.Line &&
                    options.DelimiterBytes.Length > 0)
                {
                    var idx = IndexOfBytes(_bytes, options.DelimiterBytes);
                    if (idx >= 0)
                    {
                        var frameLen = idx + options.DelimiterBytes.Length;
                        if (frameLen > MaxFrameBytes)
                        {
                            _bytes.RemoveRange(0, frameLen);
                            protocolError = $"接收帧超过 {MaxFrameBytes} 字节（1MB）上限。";
                            return true;
                        }

                        frame = _bytes.GetRange(0, frameLen).ToArray();
                        _bytes.RemoveRange(0, frameLen);
                        return true;
                    }

                    if (_bytes.Count > MaxFrameBytes)
                    {
                        _bytes.Clear();
                        protocolError = $"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，缓冲已清空以防止帧失步。";
                        return true;
                    }

                    if (_completed && _bytes.Count > 0)
                    {
                        var partialCount = _bytes.Count;
                        _bytes.Clear();
                        protocolError = $"对端连接提前关闭，未收到帧结束符（已收到 {partialCount} 字节不完整数据）。";
                        return true;
                    }

                    return false;
                }

                return false;
            }
        }

        public async Task<byte[]> ReadFrameAsync(EffectiveRequestOptions options, CancellationToken cancellationToken)
        {
            return options.ReceiveMode switch
            {
                TcpReceiveMode.FixedLength => await ReadFixedLengthAsync(options.FixedLength, cancellationToken),
                TcpReceiveMode.Delimiter or TcpReceiveMode.Line when options.DelimiterBytes.Length > 0 =>
                    await ReadUntilDelimiterAsync(options.DelimiterBytes, cancellationToken),
                _ => await ReadRawAsync(
                    options.DelimiterBytes.Length > 0 ? options.DelimiterBytes : null,
                    DefaultRawIdleGapMs,
                    cancellationToken,
                    stopIfExclusiveReserved: false)
            };
        }

        public Task<byte[]> ReadRawForReceiveOnlyAsync(EffectiveRequestOptions options, CancellationToken cancellationToken) =>
            ReadRawAsync(
                options.DelimiterBytes.Length > 0 ? options.DelimiterBytes : null,
                DefaultRawIdleGapMs,
                cancellationToken,
                stopIfExclusiveReserved: true);

        private async Task<byte[]> ReadFixedLengthAsync(int length, CancellationToken cancellationToken)
        {
            if (length is < 1 or > MaxFrameBytes)
                throw new TcpFrameProtocolException($"定长帧长度 {length} 超出允许范围（1-{MaxFrameBytes}）。");

            while (true)
            {
                Task<bool> waitTask;
                lock (_sync)
                {
                    if (_overflowed)
                    {
                        _overflowed = false;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"接收缓冲区超过 {MaxRetainedBytes} 字节（2MB）上限导致帧失步，已断开并重置客户端缓冲。");
                    }

                    if (_bytes.Count >= length)
                    {
                        var frame = _bytes.GetRange(0, length).ToArray();
                        _bytes.RemoveRange(0, length);
                        return frame;
                    }

                    if (_completed)
                    {
                        if (_bytes.Count == 0) return Array.Empty<byte>();
                        var partialCount = _bytes.Count;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"对端连接提前关闭，未收齐定长帧（期望 {length} 字节，实际仅收到 {partialCount} 字节）。");
                    }

                    waitTask = _signal.Task;
                }

                await waitTask.WaitAsync(cancellationToken);
            }
        }

        private async Task<byte[]> ReadUntilDelimiterAsync(byte[] delimiter, CancellationToken cancellationToken)
        {
            while (true)
            {
                Task<bool> waitTask;
                lock (_sync)
                {
                    if (_overflowed)
                    {
                        _overflowed = false;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"接收缓冲区超过 {MaxRetainedBytes} 字节（2MB）上限导致帧失步，已断开并重置客户端缓冲。");
                    }

                    var idx = IndexOfBytes(_bytes, delimiter);
                    if (idx >= 0)
                    {
                        var frameLen = idx + delimiter.Length;
                        if (frameLen > MaxFrameBytes)
                        {
                            _bytes.RemoveRange(0, frameLen);
                            throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限。");
                        }

                        var frame = _bytes.GetRange(0, frameLen).ToArray();
                        _bytes.RemoveRange(0, frameLen);
                        return frame;
                    }

                    if (_bytes.Count > MaxFrameBytes)
                    {
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限，缓冲已清空以防止帧失步。");
                    }

                    if (_completed)
                    {
                        if (_bytes.Count == 0) return Array.Empty<byte>();
                        var partialCount = _bytes.Count;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"对端连接提前关闭，未收到帧结束符（已收到 {partialCount} 字节不完整数据）。");
                    }

                    waitTask = _signal.Task;
                }

                await waitTask.WaitAsync(cancellationToken);
            }
        }

        private async Task<byte[]> ReadRawAsync(byte[]? endMarker, int idleGapMs, CancellationToken cancellationToken, bool stopIfExclusiveReserved)
        {
            using var frame = new MemoryStream(DefaultReadBufferSize);

            // 等待首批字节到达
            while (true)
            {
                Task<bool> waitTask;
                lock (_sync)
                {
                    if (stopIfExclusiveReserved && _exclusiveRequestActive)
                    {
                        return Array.Empty<byte>();
                    }

                    if (_overflowed)
                    {
                        _overflowed = false;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"接收缓冲区超过 {MaxRetainedBytes} 字节（2MB）上限导致帧失步，已断开并重置客户端缓冲。");
                    }

                    if (_bytes.Count > 0)
                    {
                        var take = Math.Min(_bytes.Count, MaxFrameBytes + 1);
                        if (take > MaxFrameBytes)
                        {
                            _bytes.Clear();
                            throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限。");
                        }

                        var chunk = _bytes.GetRange(0, take).ToArray();
                        _bytes.RemoveRange(0, take);
                        frame.Write(chunk, 0, chunk.Length);
                        break;
                    }

                    if (_completed) return Array.Empty<byte>();
                    waitTask = _signal.Task;
                }

                await waitTask.WaitAsync(cancellationToken);
            }

            // 静默窗口内合并连续分片
            while (true)
            {
                if (endMarker is { Length: > 0 } && MemoryStreamEndsWith(frame, endMarker)) break;

                Task<bool> waitTask;
                var drained = false;
                lock (_sync)
                {
                    if (stopIfExclusiveReserved && _exclusiveRequestActive)
                    {
                        break;
                    }

                    if (_overflowed)
                    {
                        _overflowed = false;
                        _bytes.Clear();
                        throw new TcpFrameProtocolException($"接收缓冲区超过 {MaxRetainedBytes} 字节（2MB）上限导致帧失步，已断开并重置客户端缓冲。");
                    }

                    if (_bytes.Count > 0)
                    {
                        if (frame.Length + _bytes.Count > MaxFrameBytes)
                        {
                            _bytes.Clear();
                            throw new TcpFrameProtocolException($"接收帧超过 {MaxFrameBytes} 字节（1MB）上限。");
                        }

                        var chunk = _bytes.ToArray();
                        _bytes.Clear();
                        frame.Write(chunk, 0, chunk.Length);
                        drained = true;
                        waitTask = Task.FromResult(true);
                    }
                    else if (_completed)
                    {
                        break;
                    }
                    else
                    {
                        waitTask = _signal.Task;
                    }
                }

                if (drained) continue;

                using var gapCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                gapCts.CancelAfter(Math.Max(1, idleGapMs));
                try
                {
                    await waitTask.WaitAsync(gapCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }

            return frame.ToArray();
        }
    }

    private sealed record ResolvedProfile(bool Success, string Message, TcpCommunicationProfile? Profile, IReadOnlyList<TcpCommunicationValidationIssue>? Errors)
    {
        public static ResolvedProfile Ok(TcpCommunicationProfile profile) => new(true, string.Empty, profile, null);
        public static ResolvedProfile Fail(string message, IReadOnlyList<TcpCommunicationValidationIssue>? errors = null) => new(false, message, null, errors);
    }

    private sealed record AcquiredClientSession(bool Success, string Message, ClientSession? Session, TcpProfileStatus? Status, IReadOnlyList<TcpCommunicationValidationIssue>? Errors)
    {
        public static AcquiredClientSession Ok(ClientSession session) => new(true, string.Empty, session, null, null);
        public static AcquiredClientSession Fail(string message, TcpProfileStatus? status = null, IReadOnlyList<TcpCommunicationValidationIssue>? errors = null) => new(false, message, null, status, errors);
    }

    private sealed class StreamFrameBuffer
    {
        private readonly byte[] _buffer = new byte[DefaultReadBufferSize];
        private int _offset;
        private int _count;

        public int BufferedCount => _count;
        public ReadOnlySpan<byte> AvailableSpan => _buffer.AsSpan(_offset, _count);

        public int CopyTo(Span<byte> destination)
        {
            if (_count == 0 || destination.IsEmpty) return 0;
            var toCopy = Math.Min(_count, destination.Length);
            _buffer.AsSpan(_offset, toCopy).CopyTo(destination);
            Consume(toCopy);
            return toCopy;
        }

        public byte[] DrainAllBuffered()
        {
            if (_count == 0) return Array.Empty<byte>();
            var result = _buffer.AsSpan(_offset, _count).ToArray();
            Clear();
            return result;
        }

        public void Consume(int length)
        {
            _offset += length;
            _count -= length;
            if (_count <= 0) Clear();
        }

        public void Clear() { _offset = 0; _count = 0; }

        public async ValueTask<int> FillAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            Clear();
            _count = await stream.ReadAsync(_buffer.AsMemory(0, _buffer.Length), cancellationToken);
            return _count;
        }
    }

    private abstract class RefCountedTcpSession : IAsyncDisposable
    {
        private readonly TcpClient _client;
        private int _closed;
        private int _refCount = 1;

        protected RefCountedTcpSession(TcpClient client)
        {
            _client = client;
            Stream = client.GetStream();
        }

        public NetworkStream Stream { get; }
        public StreamFrameBuffer FrameBuffer { get; } = new();
        public SemaphoreSlim IoLock { get; } = new(1, 1);
        public bool IsConnected => Volatile.Read(ref _closed) == 0 && IsSocketConnected(_client);
        public string? LocalEndpoint => TryGetEndpoint(() => FormatEndPoint(_client.Client.LocalEndPoint));
        public string? RemoteEndpoint => TryGetEndpoint(() => FormatEndPoint(_client.Client.RemoteEndPoint));

        public bool TryRetain()
        {
            while (true)
            {
                if (Volatile.Read(ref _closed) != 0) return false;
                var current = Volatile.Read(ref _refCount);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current) return true;
            }
        }

        public void ReleaseReference()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                CloseTransportSafe();
                IoLock.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return ValueTask.CompletedTask;
            CloseTransportSafe();
            ReleaseReference();
            return ValueTask.CompletedTask;
        }

        private void CloseTransportSafe()
        {
            try { Stream.Dispose(); } catch { }
            try { _client.Close(); _client.Dispose(); } catch { }
        }

        private static string? TryGetEndpoint(Func<string?> getter)
        {
            try { return getter(); } catch { return null; }
        }
    }

    private sealed class ClientSession(TcpCommunicationProfile profile, TcpClient client) : RefCountedTcpSession(client)
    {
        public TcpCommunicationProfile Profile { get; } = profile;
        public SemaphoreSlim RequestLock => IoLock;
    }

    private sealed class ServerClientSession(TcpClient client) : RefCountedTcpSession(client)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public DateTimeOffset ConnectedAtUtc { get; } = DateTimeOffset.UtcNow;
        public SemaphoreSlim SendLock => IoLock;
        public ServerClientRxBuffer RxBuffer { get; } = new();
    }

    private sealed class ServerSession : IAsyncDisposable
    {
        private const int MaxDisconnectedUnreadBuffers = MaxServerClients * 2;
        private readonly ConcurrentDictionary<string, ServerClientSession> _clients = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _disconnectedSync = new();
        private readonly Dictionary<string, LinkedListNode<(string ClientId, string? RemoteEndpoint, ServerClientRxBuffer Buffer)>> _disconnectedUnread = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<(string ClientId, string? RemoteEndpoint, ServerClientRxBuffer Buffer)> _disconnectedOrder = new();
        private readonly ConcurrentDictionary<string, Task> _clientReadTasks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Channel<string> _readyClientIds;
        private int _disposed;

        public ServerSession(TcpCommunicationProfile profile, TcpListener listener)
        {
            Profile = profile;
            Listener = listener;
            CancellationSource = new CancellationTokenSource();
            _readyClientIds = Channel.CreateBounded<string>(new BoundedChannelOptions(ServerIncomingQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = false,
                SingleWriter = false
            });
        }

        public TcpCommunicationProfile Profile { get; }
        public TcpListener Listener { get; }
        public CancellationTokenSource CancellationSource { get; }
        public CancellationToken Cancellation => CancellationSource.Token;
        public SemaphoreSlim RequestLock { get; } = new(1, 1);
        public Task? AcceptLoopTask { get; set; }
        public bool IsListening => Volatile.Read(ref _disposed) == 0 && !Cancellation.IsCancellationRequested;
        public string? LocalEndpoint { get { try { return FormatEndPoint(Listener.LocalEndpoint); } catch { return null; } } }
        public int ConnectedClientCount => _clients.Values.Count(c => c.IsConnected);

        public void AddClient(ServerClientSession client) => _clients[client.Id] = client;
        public void RemoveClient(string id) => _clients.TryRemove(id, out _);
        public void TrackClientReadTask(string id, Task task) => _clientReadTasks[id] = task;
        public void UntrackClientReadTask(string id) => _clientReadTasks.TryRemove(id, out _);
        public void NotifyClientDataAvailable(string clientId) => _readyClientIds.Writer.TryWrite(clientId);

        public void ArchiveUnreadBuffer(string clientId, string? remoteEndpoint, ServerClientRxBuffer rxBuffer)
        {
            if (!IsListening || !rxBuffer.HasPendingDataOrFault) return;
            lock (_disconnectedSync)
            {
                if (!IsListening) return;
                if (_disconnectedUnread.TryGetValue(clientId, out var existing))
                {
                    _disconnectedOrder.Remove(existing);
                }

                var node = _disconnectedOrder.AddLast((clientId, remoteEndpoint, rxBuffer));
                _disconnectedUnread[clientId] = node;

                while (_disconnectedOrder.Count > MaxDisconnectedUnreadBuffers && _disconnectedOrder.First is { } oldest)
                {
                    _disconnectedOrder.RemoveFirst();
                    _disconnectedUnread.Remove(oldest.Value.ClientId);
                }
            }

            _readyClientIds.Writer.TryWrite(clientId);
        }

        public void CleanupArchivedBufferIfEmpty(string clientId, ServerClientRxBuffer rxBuffer)
        {
            if (!rxBuffer.IsCompleted || rxBuffer.HasPendingDataOrFault) return;
            lock (_disconnectedSync)
            {
                if (_disconnectedUnread.TryGetValue(clientId, out var node) && ReferenceEquals(node.Value.Buffer, rxBuffer))
                {
                    _disconnectedOrder.Remove(node);
                    _disconnectedUnread.Remove(clientId);
                }
            }
        }

        public async Task<byte[]?> ReadNextReceiveOnlyFrameAsync(EffectiveRequestOptions options, CancellationToken cancellationToken)
        {
            var isFramed = options.ReceiveMode == TcpReceiveMode.FixedLength ||
                (options.ReceiveMode is TcpReceiveMode.Delimiter or TcpReceiveMode.Line && options.DelimiterBytes.Length > 0);
            var skippedReadyIds = string.IsNullOrWhiteSpace(options.TargetClientEndpoint)
                ? null
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                while (true)
                {
                    if (!IsListening)
                    {
                        return null;
                    }

                    if (isFramed)
                    {
                        if (TryDequeueAnyReadyFrame(options, skippedReadyIds, out var frame, out var protocolError))
                        {
                            if (protocolError != null)
                            {
                                throw new TcpFrameProtocolException(protocolError);
                            }

                            return frame;
                        }
                    }
                    else
                    {
                        if (TrySelectRawBuffer(options.TargetClientEndpoint, skippedReadyIds, out var rawClientId, out var rawBuffer))
                        {
                            try
                            {
                                var rawBytes = await rawBuffer!.ReadRawForReceiveOnlyAsync(options, cancellationToken);
                                if (rawBytes.Length > 0)
                                {
                                    return rawBytes;
                                }
                            }
                            finally
                            {
                                CleanupArchivedBufferIfEmpty(rawClientId!, rawBuffer!);
                            }

                            continue;
                        }
                    }

                    if (!await _readyClientIds.Reader.WaitToReadAsync(cancellationToken))
                    {
                        return null;
                    }
                }
            }
            finally
            {
                if (skippedReadyIds is { Count: > 0 } && IsListening)
                {
                    foreach (var readyId in skippedReadyIds)
                    {
                        _readyClientIds.Writer.TryWrite(readyId);
                    }
                }
            }
        }

        private bool TryDequeueAnyReadyFrame(
            EffectiveRequestOptions options,
            HashSet<string>? skippedReadyIds,
            out byte[] frame,
            out string? protocolError)
        {
            frame = Array.Empty<byte>();
            protocolError = null;
            var checkedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 优先按到达顺序检查通知队列中的客户端，仅当凑齐完整帧（或存在溢出/断连残包错误）时出队，避免在线半包阻塞其他已就绪客户端
            while (_readyClientIds.Reader.TryRead(out var readyId))
            {
                if (!checkedIds.Add(readyId)) continue;
                if (!TryResolveBufferById(readyId, out var queuedBuffer, out var remoteEndpoint)) continue;
                if (!MatchesTargetEndpoint(remoteEndpoint, options.TargetClientEndpoint))
                {
                    skippedReadyIds?.Add(readyId);
                    continue;
                }

                if (TryConsumeFramedFromBuffer(readyId, queuedBuffer!, options, out frame, out protocolError))
                {
                    return true;
                }
            }

            // 2. 兜底按 FIFO 顺序检查已断连未读缓冲
            foreach (var archived in SnapshotArchivedBuffers())
            {
                if (!MatchesTargetEndpoint(archived.RemoteEndpoint, options.TargetClientEndpoint)) continue;
                if (!checkedIds.Add(archived.ClientId)) continue;
                if (TryConsumeFramedFromBuffer(archived.ClientId, archived.Buffer, options, out frame, out protocolError))
                {
                    return true;
                }
            }

            // 3. 兜底检查所有在线客户端
            foreach (var candidate in _clients.Values)
            {
                if (!MatchesTargetEndpoint(candidate.RemoteEndpoint, options.TargetClientEndpoint)) continue;
                if (!checkedIds.Add(candidate.Id)) continue;
                if (TryConsumeFramedFromBuffer(candidate.Id, candidate.RxBuffer, options, out frame, out protocolError))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryConsumeFramedFromBuffer(
            string clientId,
            ServerClientRxBuffer buffer,
            EffectiveRequestOptions options,
            out byte[] frame,
            out string? protocolError)
        {
            if (buffer.TryDequeueReadyFrame(options, out frame, out protocolError))
            {
                CleanupArchivedBufferIfEmpty(clientId, buffer);
                return true;
            }

            CleanupArchivedBufferIfEmpty(clientId, buffer);
            return false;
        }

        private bool TrySelectRawBuffer(
            string? targetEndpoint,
            HashSet<string>? skippedReadyIds,
            out string? clientId,
            out ServerClientRxBuffer? buffer)
        {
            var checkedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (_readyClientIds.Reader.TryRead(out var readyId))
            {
                if (!checkedIds.Add(readyId)) continue;
                if (!TryResolveBufferById(readyId, out var candidate, out var remoteEndpoint)) continue;
                if (!MatchesTargetEndpoint(remoteEndpoint, targetEndpoint))
                {
                    skippedReadyIds?.Add(readyId);
                    continue;
                }

                if (!candidate!.IsExclusiveRequestActive && candidate.HasPendingDataOrFault)
                {
                    clientId = readyId;
                    buffer = candidate;
                    return true;
                }
            }

            foreach (var archived in SnapshotArchivedBuffers())
            {
                if (!MatchesTargetEndpoint(archived.RemoteEndpoint, targetEndpoint)) continue;
                if (!checkedIds.Add(archived.ClientId)) continue;
                if (!archived.Buffer.IsExclusiveRequestActive && archived.Buffer.HasPendingDataOrFault)
                {
                    clientId = archived.ClientId;
                    buffer = archived.Buffer;
                    return true;
                }

                CleanupArchivedBufferIfEmpty(archived.ClientId, archived.Buffer);
            }

            foreach (var candidate in _clients.Values)
            {
                if (!MatchesTargetEndpoint(candidate.RemoteEndpoint, targetEndpoint)) continue;
                if (!checkedIds.Add(candidate.Id)) continue;
                if (!candidate.RxBuffer.IsExclusiveRequestActive && candidate.RxBuffer.HasPendingDataOrFault)
                {
                    clientId = candidate.Id;
                    buffer = candidate.RxBuffer;
                    return true;
                }
            }

            clientId = null;
            buffer = null;
            return false;
        }

        private (string ClientId, string? RemoteEndpoint, ServerClientRxBuffer Buffer)[] SnapshotArchivedBuffers()
        {
            lock (_disconnectedSync)
            {
                if (_disconnectedOrder.Count == 0)
                {
                    return Array.Empty<(string, string?, ServerClientRxBuffer)>();
                }

                return _disconnectedOrder.ToArray();
            }
        }

        private bool TryResolveBufferById(string clientId, out ServerClientRxBuffer? buffer, out string? remoteEndpoint)
        {
            if (_clients.TryGetValue(clientId, out var liveClient))
            {
                buffer = liveClient.RxBuffer;
                remoteEndpoint = liveClient.RemoteEndpoint;
                return true;
            }

            lock (_disconnectedSync)
            {
                if (_disconnectedUnread.TryGetValue(clientId, out var node))
                {
                    buffer = node.Value.Buffer;
                    remoteEndpoint = node.Value.RemoteEndpoint;
                    return true;
                }
            }

            buffer = null;
            remoteEndpoint = null;
            return false;
        }

        private static bool MatchesTargetEndpoint(string? candidateEndpoint, string? targetEndpoint)
        {
            if (string.IsNullOrWhiteSpace(targetEndpoint))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(candidateEndpoint))
            {
                return false;
            }

            var trimmedTarget = targetEndpoint.Trim();
            var normalizedTarget = NormalizeEndpointString(trimmedTarget);
            return string.Equals(NormalizeEndpointString(candidateEndpoint), normalizedTarget, StringComparison.OrdinalIgnoreCase) ||
                   MatchesHostOnly(candidateEndpoint, trimmedTarget);
        }

        public ServerClientSession? GetLatestClient() =>
            _clients.Values.Where(c => c.IsConnected).OrderByDescending(c => c.ConnectedAtUtc).FirstOrDefault();

        public bool TryResolveTargetClient(
            string targetEndpoint,
            out ServerClientSession? client,
            out string? error)
        {
            client = null;
            error = null;
            var target = (targetEndpoint ?? string.Empty).Trim();
            var normalizedTarget = NormalizeEndpointString(target);
            var online = _clients.Values.Where(c => c.IsConnected).ToArray();
            if (online.Length == 0)
            {
                error = "TCP Server 当前没有已连接客户端。";
                return false;
            }

            var exact = online.FirstOrDefault(c =>
                string.Equals(NormalizeEndpointString(c.RemoteEndpoint), normalizedTarget, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                client = exact;
                return true;
            }

            var ipMatches = online
                .Where(c => MatchesHostOnly(c.RemoteEndpoint, target))
                .ToArray();
            if (ipMatches.Length == 1)
            {
                client = ipMatches[0];
                return true;
            }

            if (ipMatches.Length > 1)
            {
                error = $"TCP Server 目标客户端 '{target}' 匹配到 {ipMatches.Length} 个并发连接，请指定完整 IP:Port（在线：{string.Join(", ", ipMatches.Select(c => c.RemoteEndpoint))}）。";
                return false;
            }

            var onlineEndpoints = string.Join(", ", online.Select(c => c.RemoteEndpoint ?? "(unknown)"));
            error = $"TCP Server 未找到匹配目标 '{target}' 的在线客户端（当前在线 {online.Length} 个：{onlineEndpoints}）。";
            return false;
        }

        public void DrainPendingReceiveOnlyFrames(string? targetEndpoint = null)
        {
            var trimmedTarget = (targetEndpoint ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmedTarget))
            {
                while (_readyClientIds.Reader.TryRead(out _)) { }
                lock (_disconnectedSync)
                {
                    _disconnectedOrder.Clear();
                    _disconnectedUnread.Clear();
                }

                foreach (var client in _clients.Values)
                {
                    if (!client.RxBuffer.IsExclusiveRequestActive)
                    {
                        client.RxBuffer.Clear();
                    }
                }

                return;
            }

            foreach (var archived in SnapshotArchivedBuffers())
            {
                if (!archived.Buffer.IsExclusiveRequestActive &&
                    MatchesTargetEndpoint(archived.RemoteEndpoint, trimmedTarget))
                {
                    archived.Buffer.Clear();
                    CleanupArchivedBufferIfEmpty(archived.ClientId, archived.Buffer);
                }
            }

            foreach (var client in _clients.Values)
            {
                if (!client.RxBuffer.IsExclusiveRequestActive &&
                    MatchesTargetEndpoint(client.RemoteEndpoint, trimmedTarget))
                {
                    client.RxBuffer.Clear();
                }
            }
        }

        private static bool MatchesHostOnly(string? remoteEndpoint, string target)
        {
            if (string.IsNullOrWhiteSpace(remoteEndpoint) || string.IsNullOrWhiteSpace(target))
            {
                return false;
            }

            var normalizedTargetHost = target.Trim().Trim('[', ']');
            if (IPEndPoint.TryParse(remoteEndpoint.Trim(), out var parsed))
            {
                var remoteAddress = NormalizeIpAddress(parsed.Address);
                if (IPAddress.TryParse(normalizedTargetHost, out var targetAddress))
                {
                    return remoteAddress.Equals(NormalizeIpAddress(targetAddress));
                }

                return string.Equals(remoteAddress.ToString(), normalizedTargetHost, StringComparison.OrdinalIgnoreCase);
            }

            var colonIdx = remoteEndpoint.LastIndexOf(':');
            if (colonIdx > 0)
            {
                return string.Equals(remoteEndpoint[..colonIdx], normalizedTargetHost, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { CancellationSource.Cancel(); } catch { }
            DisposeListenerSafe(Listener);
            _readyClientIds.Writer.TryComplete();

            ServerClientRxBuffer[] archivedBuffers;
            lock (_disconnectedSync)
            {
                archivedBuffers = _disconnectedOrder.Select(x => x.Buffer).ToArray();
                _disconnectedOrder.Clear();
                _disconnectedUnread.Clear();
            }

            foreach (var rx in archivedBuffers)
            {
                rx.MarkCompleted();
            }

            var clients = _clients.Values.ToArray();
            _clients.Clear();
            foreach (var client in clients)
            {
                client.RxBuffer.MarkCompleted();
                await client.DisposeAsync();
            }

            var pendingTasks = new List<Task>();
            if (AcceptLoopTask != null) pendingTasks.Add(AcceptLoopTask);
            pendingTasks.AddRange(_clientReadTasks.Values);
            if (pendingTasks.Count > 0)
            {
                try { await Task.WhenAll(pendingTasks).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }

            _clientReadTasks.Clear();
            CancellationSource.Dispose();
        }
    }

    private static IPAddress NormalizeIpAddress(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static string? FormatEndPoint(EndPoint? endpoint) =>
        endpoint is IPEndPoint ipEndPoint
            ? new IPEndPoint(NormalizeIpAddress(ipEndPoint.Address), ipEndPoint.Port).ToString()
            : endpoint?.ToString();

    private static string NormalizeEndpointString(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return string.Empty;
        }

        var trimmed = endpoint.Trim();
        if (HasExplicitPort(trimmed) && IPEndPoint.TryParse(trimmed, out var parsed))
        {
            return new IPEndPoint(NormalizeIpAddress(parsed.Address), parsed.Port).ToString();
        }

        return trimmed;
    }

    private static bool HasExplicitPort(string endpoint)
    {
        if (endpoint.StartsWith('['))
        {
            return endpoint.Contains("]:", StringComparison.Ordinal);
        }

        var firstColon = endpoint.IndexOf(':');
        return firstColon > 0 && firstColon == endpoint.LastIndexOf(':');
    }
}
