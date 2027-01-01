using ClearVision.Product.Runtime.Abstractions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Station.Sync;

public sealed class StationHubClient : IAsyncDisposable
{
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultInvocationTimeout = TimeSpan.FromSeconds(15);

    private readonly StationSyncOptions _options;
    private readonly ILogger<StationHubClient> _logger;
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly object _inFlightGate = new();
    private readonly Func<string, string, IStationHubConnection> _connectionFactory;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _invocationTimeout;
    private IStationHubConnection? _connection;
    private ConnectionSignature? _connectionSignature;
    private Func<Exception?, Task>? _closedHandler;
    private Func<Exception?, Task>? _reconnectingHandler;
    private Func<string?, Task>? _reconnectedHandler;
    private Action<string?>? _commandAvailableHandler;
    private Action<StationIdentitySyncDto>? _identityUpdatedHandler;
    private int _inFlightInvocations;
    private TaskCompletionSource _allInFlightCompleted = CreateCompletedTcs();
    private long _connectionEpoch;
    private bool _disposed;

    public StationHubClient(
        IOptions<StationSyncOptions> options,
        ILogger<StationHubClient> logger)
        : this(options, logger, null, null, null)
    {
    }

    internal StationHubClient(
        IOptions<StationSyncOptions> options,
        ILogger<StationHubClient> logger,
        Func<string, string, IStationHubConnection>? connectionFactory,
        TimeSpan? connectTimeout = null,
        TimeSpan? invocationTimeout = null)
    {
        _options = options.Value;
        _logger = logger;
        _connectionFactory = connectionFactory ?? BuildSignalRConnection;
        _connectTimeout = connectTimeout.HasValue && connectTimeout.Value > TimeSpan.Zero
            ? connectTimeout.Value
            : DefaultConnectTimeout;
        _invocationTimeout = invocationTimeout.HasValue && invocationTimeout.Value > TimeSpan.Zero
            ? invocationTimeout.Value
            : DefaultInvocationTimeout;
    }

    private static TaskCompletionSource CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.TrySetResult();
        return tcs;
    }

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public string CurrentHubUrl => _connectionSignature?.HubUrl ?? _options.ResolvedStudioHubUrl;

    public string LastErrorMessage { get; private set; } = string.Empty;

    public DateTimeOffset? LastConnectedAtUtc { get; private set; }

    public string ConnectionState => _connection?.State.ToString() ?? "Disconnected";

    public long ConnectionEpoch => Interlocked.Read(ref _connectionEpoch);

    public event Action<string?>? CommandAvailableReceived;

    public event Action<StationIdentitySyncDto>? IdentityUpdatedReceived;

    public async Task<bool> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            await _connectionGate.WaitAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            return await EnsureConnectedCoreAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            LastErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Failed to connect to Studio Station hub.");
            return false;
        }
        finally
        {
            try
            {
                _connectionGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public Task<StationReplayCursorDto?> RegisterStationAsync(
        StationRegistrationDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationReplayCursorDto>(StationHubMethods.RegisterStationAsync, payload, cancellationToken);
    }

    public Task<StationReplayCursorDto?> PushHeartbeatAsync(
        StationHeartbeatDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationReplayCursorDto>(StationHubMethods.PushHeartbeatAsync, payload, cancellationToken);
    }

    public Task<StationReplayCursorDto?> PushSnapshotAsync(
        StationSnapshotDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationReplayCursorDto>(StationHubMethods.PushSnapshotAsync, payload, cancellationToken);
    }

    public Task<StationReplayCursorDto?> PushResultSummaryAsync(
        StationResultSummaryDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationReplayCursorDto>(StationHubMethods.PushResultSummaryAsync, payload, cancellationToken);
    }

    public Task<StationAckDto?> ReportResultGapAsync(
        StationResultGapDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationAckDto>(StationHubMethods.ReportResultGap, payload, cancellationToken);
    }

    public Task<StationAckDto?> PushHealthAsync(
        StationHealthSnapshotDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationAckDto>(StationHubMethods.PushHealth, payload, cancellationToken);
    }

    public Task<StationAckDto?> PushLogAsync(
        StationLogSummaryDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationAckDto>(StationHubMethods.PushLog, payload, cancellationToken);
    }

    public Task<StationAckDto?> ReportAlarmAsync(
        StationAlarmDto payload,
        CancellationToken cancellationToken)
    {
        return InvokeAsync<StationAckDto>(StationHubMethods.ReportAlarm, payload, cancellationToken);
    }

    public Task<StationCommandDto?> PollCommandAsync(string stationId, CancellationToken cancellationToken)
    {
        return InvokeAsync<StationCommandDto?>(StationHubMethods.PollCommand, stationId, cancellationToken);
    }

    public async Task<bool> ReportCommandResultAsync(StationCommandResultDto payload, CancellationToken cancellationToken)
    {
        return await InvokeVoidAsync(StationHubMethods.ReportCommandResult, payload, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true; // 1. 先置为已销毁，防止任何新的 EnsureConnectedAsync / DisconnectAsync 进入

        try
        {
            // 2. 等待并独占锁。一旦 Wait 成功，代表此前所有并发线程已全部安全退出。
            await _connectionGate.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            // 3. 安全销毁物理连接
            await DisposeConnectionCoreAsync();
        }
        finally
        {
            // 4. 安全 Dispose 信号量。由于此时没有任何其他线程在等待或并发占有该锁，这里绝对安全！
            _connectionGate.Dispose();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _connectionGate.WaitAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }
            await DisposeConnectionCoreAsync();
        }
        finally
        {
            try
            {
                _connectionGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task DisposeConnectionCoreAsync()
    {
        await WaitForInFlightInvocationsAsync();

        if (_connection != null)
        {
            DetachConnectionEvents(_connection);
            try
            {
                await _connection.DisposeAsync();
            }
            catch
            {
            }
        }

        _connection = null;
        _connectionSignature = null;
    }

    private Task WaitForInFlightInvocationsAsync()
    {
        lock (_inFlightGate)
        {
            return _inFlightInvocations == 0 ? Task.CompletedTask : _allInFlightCompleted.Task;
        }
    }

    private void BeginInFlightInvocation()
    {
        lock (_inFlightGate)
        {
            if (_inFlightInvocations == 0)
            {
                _allInFlightCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _inFlightInvocations++;
        }
    }

    private void EndInFlightInvocation()
    {
        lock (_inFlightGate)
        {
            if (_inFlightInvocations > 0)
            {
                _inFlightInvocations--;
                if (_inFlightInvocations == 0)
                {
                    _allInFlightCompleted.TrySetResult();
                }
            }
        }
    }

    private async Task<bool> EnsureConnectedCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return false;
        }

        var desiredSignature = BuildConnectionSignature();
        if (desiredSignature == null)
        {
            await DisposeConnectionCoreAsync();
            return false;
        }

        if (_connection != null && !desiredSignature.Equals(_connectionSignature))
        {
            _logger.LogInformation(
                "Station sync connection settings changed. Reconnecting Studio Station hub from {OldHubUrl} to {NewHubUrl}.",
                _connectionSignature?.HubUrl ?? "none",
                desiredSignature.HubUrl);
            await DisposeConnectionCoreAsync();
        }

        if (_connection == null)
        {
            _connection = _connectionFactory(desiredSignature.HubUrl, desiredSignature.SharedToken);
            ConfigureConnectionEvents(_connection);
            _connectionSignature = desiredSignature;
        }

        if (_connection.State == HubConnectionState.Connected ||
            _connection.State == HubConnectionState.Connecting ||
            _connection.State == HubConnectionState.Reconnecting)
        {
            return _connection.State == HubConnectionState.Connected;
        }

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(_connectTimeout);
        try
        {
            await _connection.StartAsync(connectCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && connectCts.IsCancellationRequested)
        {
            await DisposeConnectionCoreAsync();
            throw new TimeoutException($"Timed out connecting to Studio Station hub after {_connectTimeout.TotalSeconds:0.#}s.");
        }

        BumpConnectionEpoch();
        LastConnectedAtUtc = DateTimeOffset.UtcNow;
        LastErrorMessage = string.Empty;
        _logger.LogInformation("Connected to Studio Station hub at {HubUrl}", desiredSignature.HubUrl);
        return true;
    }

    private IStationHubConnection BuildSignalRConnection(string hubUrl, string sharedToken)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(
                hubUrl,
                options =>
                {
                    options.Transports = HttpTransportType.WebSockets | HttpTransportType.LongPolling;
                    options.WebSocketConfiguration = webSocketOptions => webSocketOptions.Proxy = null;
                    options.HttpMessageHandlerFactory = DisableSystemProxy;
                    if (!string.IsNullOrWhiteSpace(sharedToken))
                    {
                        options.AccessTokenProvider = () => Task.FromResult<string?>(sharedToken);
                        options.Headers[StationSyncContractDefaults.StationTokenHeaderName] = sharedToken;
                        options.Headers["X-Station-Token"] = sharedToken;
                    }
                })
            .WithAutomaticReconnect()
            .Build();

        return new SignalRStationHubConnection(connection);
    }

    internal static HttpMessageHandler DisableSystemProxy(HttpMessageHandler handler)
    {
        if (handler is HttpClientHandler httpClientHandler)
        {
            httpClientHandler.UseProxy = false;
        }
        else if (handler is SocketsHttpHandler socketsHttpHandler)
        {
            socketsHttpHandler.UseProxy = false;
        }

        return handler;
    }

    private void ConfigureConnectionEvents(IStationHubConnection connection)
    {
        _closedHandler = error =>
        {
            if (error != null)
            {
                LastErrorMessage = error.Message;
                _logger.LogWarning(error, "Studio Station hub connection closed.");
            }

            BumpConnectionEpoch();
            return Task.CompletedTask;
        };

        _reconnectingHandler = error =>
        {
            if (error != null)
            {
                LastErrorMessage = error.Message;
                _logger.LogWarning(error, "Reconnecting to Studio Station hub.");
            }

            return Task.CompletedTask;
        };

        _reconnectedHandler = connectionId =>
        {
            BumpConnectionEpoch();
            LastConnectedAtUtc = DateTimeOffset.UtcNow;
            LastErrorMessage = string.Empty;
            _logger.LogInformation("Reconnected to Studio Station hub. ConnectionId={ConnectionId}", connectionId);
            return Task.CompletedTask;
        };

        _commandAvailableHandler = commandId =>
        {
            CommandAvailableReceived?.Invoke(commandId);
        };

        _identityUpdatedHandler = identity =>
        {
            IdentityUpdatedReceived?.Invoke(identity);
        };

        connection.Closed += _closedHandler;
        connection.Reconnecting += _reconnectingHandler;
        connection.Reconnected += _reconnectedHandler;
        connection.CommandAvailable += _commandAvailableHandler;
        connection.IdentityUpdated += _identityUpdatedHandler;
    }

    private void DetachConnectionEvents(IStationHubConnection connection)
    {
        if (_commandAvailableHandler != null)
        {
            connection.CommandAvailable -= _commandAvailableHandler;
            _commandAvailableHandler = null;
        }

        if (_identityUpdatedHandler != null)
        {
            connection.IdentityUpdated -= _identityUpdatedHandler;
            _identityUpdatedHandler = null;
        }

        if (_closedHandler != null)
        {
            connection.Closed -= _closedHandler;
            _closedHandler = null;
        }

        if (_reconnectingHandler != null)
        {
            connection.Reconnecting -= _reconnectingHandler;
            _reconnectingHandler = null;
        }

        if (_reconnectedHandler != null)
        {
            connection.Reconnected -= _reconnectedHandler;
            _reconnectedHandler = null;
        }
    }

    private async Task<IStationHubConnection?> AcquireConnectionForInvocationAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return null;
        }

        try
        {
            await _connectionGate.WaitAsync(cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        try
        {
            if (!await EnsureConnectedCoreAsync(cancellationToken) || _connection == null)
            {
                return null;
            }

            BeginInFlightInvocation();
            return _connection;
        }
        finally
        {
            try
            {
                _connectionGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task<T?> InvokeAsync<T>(string methodName, object payload, CancellationToken cancellationToken)
    {
        Exception? invocationFailure = null;
        IStationHubConnection? connection = null;
        try
        {
            connection = await AcquireConnectionForInvocationAsync(cancellationToken);
            if (connection == null)
            {
                return default;
            }

            using var invokeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            invokeCts.CancelAfter(_invocationTimeout);
            try
            {
                return await connection.InvokeAsync<T>(methodName, payload, invokeCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && invokeCts.IsCancellationRequested)
            {
                invocationFailure = new TimeoutException($"Studio Station hub invocation '{methodName}' timed out after {_invocationTimeout.TotalSeconds:0.#}s.");
                return default;
            }
        }
        catch (Exception ex)
        {
            invocationFailure = ex;
            return default;
        }
        finally
        {
            if (connection != null)
            {
                EndInFlightInvocation();
            }

            if (invocationFailure != null)
            {
                await HandleInvocationFailureAsync(methodName, invocationFailure);
            }
        }
    }

    private async Task<bool> InvokeVoidAsync(string methodName, object payload, CancellationToken cancellationToken)
    {
        Exception? invocationFailure = null;
        IStationHubConnection? connection = null;
        try
        {
            connection = await AcquireConnectionForInvocationAsync(cancellationToken);
            if (connection == null)
            {
                return false;
            }

            using var invokeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            invokeCts.CancelAfter(_invocationTimeout);
            try
            {
                await connection.InvokeAsync(methodName, payload, invokeCts.Token);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && invokeCts.IsCancellationRequested)
            {
                invocationFailure = new TimeoutException($"Studio Station hub invocation '{methodName}' timed out after {_invocationTimeout.TotalSeconds:0.#}s.");
                return false;
            }
        }
        catch (Exception ex)
        {
            invocationFailure = ex;
            return false;
        }
        finally
        {
            if (connection != null)
            {
                EndInFlightInvocation();
            }

            if (invocationFailure != null)
            {
                await HandleInvocationFailureAsync(methodName, invocationFailure);
            }
        }
    }

    private async Task HandleInvocationFailureAsync(
        string methodName,
        Exception ex)
    {
        LastErrorMessage = ex.Message;
        _logger.LogWarning(ex, "Studio Station hub invocation failed: {MethodName}", methodName);

        if (ex is TimeoutException || IsRegistrationOrAuthorizationFailure(ex))
        {
            await DisconnectAsync(CancellationToken.None);
        }
    }

    private static bool IsRegistrationOrAuthorizationFailure(Exception ex)
    {
        return ex.Message.Contains("not registered", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("not authorized", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("already registered", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("token", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("ingress", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
               ex.Message.Contains("not configured", StringComparison.OrdinalIgnoreCase);
    }

    private void BumpConnectionEpoch()
    {
        Interlocked.Increment(ref _connectionEpoch);
    }

    private ConnectionSignature? BuildConnectionSignature()
    {
        if (!_options.Enabled)
        {
            LastErrorMessage = "Station sync is disabled.";
            return null;
        }

        var hubUrl = _options.ResolvedStudioHubUrl;
        if (string.IsNullOrWhiteSpace(hubUrl))
        {
            LastErrorMessage = "Station sync is enabled but StudioHubUrl is empty.";
            return null;
        }

        var sharedToken = _options.SharedToken ?? string.Empty;
        return new ConnectionSignature(hubUrl.Trim(), sharedToken.Trim());
    }

    private sealed record ConnectionSignature(string HubUrl, string SharedToken);
}

internal interface IStationHubConnection : IAsyncDisposable
{
    HubConnectionState State { get; }

    event Func<Exception?, Task>? Closed;

    event Func<Exception?, Task>? Reconnecting;

    event Func<string?, Task>? Reconnected;

    event Action<string?>? CommandAvailable
    {
        add { }
        remove { }
    }

    event Action<StationIdentitySyncDto>? IdentityUpdated
    {
        add { }
        remove { }
    }

    Task StartAsync(CancellationToken cancellationToken);

    Task<T> InvokeAsync<T>(string methodName, object payload, CancellationToken cancellationToken);

    Task InvokeAsync(string methodName, object payload, CancellationToken cancellationToken);
}

internal sealed class SignalRStationHubConnection : IStationHubConnection
{
    private readonly HubConnection _inner;
    private readonly IDisposable _commandAvailableSubscription;
    private readonly IDisposable _identityUpdatedSubscription;

    public SignalRStationHubConnection(HubConnection inner)
    {
        _inner = inner;
        _commandAvailableSubscription = _inner.On<string?>(
            StationHubClientEvents.CommandAvailable,
            commandId => CommandAvailable?.Invoke(commandId));
        _identityUpdatedSubscription = _inner.On<StationIdentitySyncDto>(
            StationHubClientEvents.IdentityUpdated,
            identity => IdentityUpdated?.Invoke(identity));
    }

    public HubConnectionState State => _inner.State;

    public event Action<string?>? CommandAvailable;

    public event Action<StationIdentitySyncDto>? IdentityUpdated;

    public event Func<Exception?, Task>? Closed
    {
        add => _inner.Closed += value;
        remove => _inner.Closed -= value;
    }

    public event Func<Exception?, Task>? Reconnecting
    {
        add => _inner.Reconnecting += value;
        remove => _inner.Reconnecting -= value;
    }

    public event Func<string?, Task>? Reconnected
    {
        add => _inner.Reconnected += value;
        remove => _inner.Reconnected -= value;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return _inner.StartAsync(cancellationToken);
    }

    public Task<T> InvokeAsync<T>(string methodName, object payload, CancellationToken cancellationToken)
    {
        return _inner.InvokeAsync<T>(methodName, payload, cancellationToken);
    }

    public Task InvokeAsync(string methodName, object payload, CancellationToken cancellationToken)
    {
        return _inner.InvokeAsync(methodName, payload, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _commandAvailableSubscription.Dispose();
        _identityUpdatedSubscription.Dispose();
        return _inner.DisposeAsync();
    }
}
