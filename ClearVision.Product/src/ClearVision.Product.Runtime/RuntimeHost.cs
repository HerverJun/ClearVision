using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Entities.Base;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

public sealed class RuntimeHost : IAsyncDisposable
{
    private readonly IFlowExecutionService? _directFlowExecutionService;
    private readonly IServiceScopeFactory? _serviceScopeFactory;
    private readonly RuntimePackageLoader _packageLoader;
    private readonly RuntimeResultNormalizer _resultNormalizer;
    private readonly ILogger<RuntimeHost> _logger;
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly object _profileGate = new();
    private RuntimeHostState _state = RuntimeHostState.Idle;
    private RuntimePackage? _loadedPackage;
    private RuntimeSiteProfile? _activeSiteProfile;
    private CancellationTokenSource? _activeRunCts;
    private IFlowExecutionService? _activeFlowExecutionService;
    private Task? _backgroundRunTask;
    private long _runGenerationCounter;
    private long _activeRunGeneration;
    private bool _stopTimeoutPending;
    private Guid? _currentFlowId;
    private string? _currentRunId;
    private ExecutionSnapshot? _currentExecutionSnapshot;
    private int _sessionOkCount;
    private int _sessionNgCount;
    private int _sessionErrorCount;
    private int _sessionUndeterminedCount;
    private int _sessionNotApplicableCount;
    private int _sessionInvalidCount;
    private int _sessionFailedCount;
    private int _sessionCancelledCount;
    private int _sessionTimedOutCount;
    private int _sessionSkippedCount;
    private int _pendingCount;
    private IRuntimeResultRecordWriter? _resultWriter;
    private IRuntimeImageWriter? _imageWriter;
    private IProjectVariableSession? _projectVariableSession;
    private readonly IProjectVariableStateStore? _projectVariableStateStore;
    private readonly ICameraManager? _cameraManager;
    private readonly ICameraFrameStreamCoordinator? _streamCoordinator;
    private readonly ITriggerInputService? _triggerInputService;
    private readonly ISerialPhotoelectricTriggerInputService? _serialPhotoelectricTriggerInputService;
    private readonly IProtectionStopOutputWriter? _protectionStopOutputWriter;
    private readonly IConfigurationService? _configurationService;
    private readonly RuntimeStorageRetentionManager _storageRetentionManager = new();
    private RuntimeProtectionDecision? _lastProtectionStopDecision;
    private string? _lastStopReasonCode;
    private string? _lastStopReasonMessage;
    private string? _projectVariableStateScopeId;
    private RuntimeRunMode _currentRunMode = RuntimeRunMode.None;
    private readonly Func<RuntimeProfile, ValueTask<RuntimePreparedWriters>> _writerFactory;
    private readonly Func<string, RuntimeProfile, IRuntimeResultRecordWriter> _resultWriterFactory;
    private readonly Func<string, RuntimeProfile, IRuntimeImageWriter> _imageWriterFactory;
    private int _disposeStarted;

    public RuntimeHost(
        IServiceScopeFactory serviceScopeFactory,
        RuntimePackageLoader packageLoader,
        RuntimeResultNormalizer resultNormalizer,
        ILogger<RuntimeHost> logger,
        IProjectVariableStateStore? projectVariableStateStore = null,
        ICameraManager? cameraManager = null,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        IProtectionStopOutputWriter? protectionStopOutputWriter = null,
        IConfigurationService? configurationService = null,
        ITriggerInputService? triggerInputService = null,
        ISerialPhotoelectricTriggerInputService? serialPhotoelectricTriggerInputService = null)
        : this(
            flowExecutionService: null,
            serviceScopeFactory: serviceScopeFactory ?? throw new ArgumentNullException(nameof(serviceScopeFactory)),
            packageLoader,
            resultNormalizer,
            logger,
            writerFactory: null,
            projectVariableStateStore,
            cameraManager: cameraManager,
            streamCoordinator: streamCoordinator,
            protectionStopOutputWriter: protectionStopOutputWriter,
            configurationService: configurationService,
            triggerInputService: triggerInputService,
            serialPhotoelectricTriggerInputService: serialPhotoelectricTriggerInputService)
    {
    }

    public static RuntimeHost CreateForDirectExecution(
        IFlowExecutionService flowExecutionService,
        RuntimePackageLoader packageLoader,
        RuntimeResultNormalizer resultNormalizer,
        ILogger<RuntimeHost> logger,
        IProjectVariableStateStore? projectVariableStateStore = null,
        ICameraManager? cameraManager = null,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        IProtectionStopOutputWriter? protectionStopOutputWriter = null,
        IConfigurationService? configurationService = null,
        ITriggerInputService? triggerInputService = null,
        ISerialPhotoelectricTriggerInputService? serialPhotoelectricTriggerInputService = null)
    {
        return new RuntimeHost(
            flowExecutionService,
            packageLoader,
            resultNormalizer,
            logger,
            null,
            projectVariableStateStore,
            cameraManager: cameraManager,
            streamCoordinator: streamCoordinator,
            protectionStopOutputWriter: protectionStopOutputWriter,
            configurationService: configurationService,
            triggerInputService: triggerInputService,
            serialPhotoelectricTriggerInputService: serialPhotoelectricTriggerInputService);
    }

    internal RuntimeHost(
        IFlowExecutionService flowExecutionService,
        RuntimePackageLoader packageLoader,
        RuntimeResultNormalizer resultNormalizer,
        ILogger<RuntimeHost> logger,
        IProjectVariableStateStore? projectVariableStateStore = null)
        : this(flowExecutionService, packageLoader, resultNormalizer, logger, null, projectVariableStateStore)
    {
    }

    internal RuntimeHost(
        IFlowExecutionService flowExecutionService,
        RuntimePackageLoader packageLoader,
        RuntimeResultNormalizer resultNormalizer,
        ILogger<RuntimeHost> logger,
        Func<RuntimeProfile, ValueTask<RuntimePreparedWriters>>? writerFactory,
        IProjectVariableStateStore? projectVariableStateStore = null,
        Func<string, RuntimeProfile, IRuntimeResultRecordWriter>? resultWriterFactory = null,
        Func<string, RuntimeProfile, IRuntimeImageWriter>? imageWriterFactory = null,
        ICameraManager? cameraManager = null,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        IProtectionStopOutputWriter? protectionStopOutputWriter = null,
        IConfigurationService? configurationService = null,
        ITriggerInputService? triggerInputService = null,
        ISerialPhotoelectricTriggerInputService? serialPhotoelectricTriggerInputService = null)
        : this(
            flowExecutionService ?? throw new ArgumentNullException(nameof(flowExecutionService)),
            serviceScopeFactory: null,
            packageLoader,
            resultNormalizer,
            logger,
            writerFactory,
            projectVariableStateStore,
            resultWriterFactory,
            imageWriterFactory,
            cameraManager,
            streamCoordinator,
            protectionStopOutputWriter,
            configurationService,
            triggerInputService,
            serialPhotoelectricTriggerInputService)
    {
    }

    private RuntimeHost(
        IFlowExecutionService? flowExecutionService,
        IServiceScopeFactory? serviceScopeFactory,
        RuntimePackageLoader packageLoader,
        RuntimeResultNormalizer resultNormalizer,
        ILogger<RuntimeHost> logger,
        Func<RuntimeProfile, ValueTask<RuntimePreparedWriters>>? writerFactory,
        IProjectVariableStateStore? projectVariableStateStore = null,
        Func<string, RuntimeProfile, IRuntimeResultRecordWriter>? resultWriterFactory = null,
        Func<string, RuntimeProfile, IRuntimeImageWriter>? imageWriterFactory = null,
        ICameraManager? cameraManager = null,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        IProtectionStopOutputWriter? protectionStopOutputWriter = null,
        IConfigurationService? configurationService = null,
        ITriggerInputService? triggerInputService = null,
        ISerialPhotoelectricTriggerInputService? serialPhotoelectricTriggerInputService = null)
    {
        _directFlowExecutionService = flowExecutionService;
        _serviceScopeFactory = serviceScopeFactory;
        _packageLoader = packageLoader;
        _resultNormalizer = resultNormalizer;
        _logger = logger;
        _cameraManager = cameraManager ?? ResolveOptionalSingleton<ICameraManager>(serviceScopeFactory);
        _streamCoordinator = streamCoordinator ?? ResolveOptionalSingleton<ICameraFrameStreamCoordinator>(serviceScopeFactory);
        _triggerInputService = triggerInputService ?? ResolveOptionalSingleton<ITriggerInputService>(serviceScopeFactory);
        _serialPhotoelectricTriggerInputService = serialPhotoelectricTriggerInputService ?? ResolveOptionalSingleton<ISerialPhotoelectricTriggerInputService>(serviceScopeFactory);
        _protectionStopOutputWriter = protectionStopOutputWriter ?? ResolveOptionalSingleton<IProtectionStopOutputWriter>(serviceScopeFactory);
        _configurationService = configurationService ?? ResolveOptionalSingleton<IConfigurationService>(serviceScopeFactory);
        _resultWriterFactory = resultWriterFactory ?? ((dataRoot, profile) =>
            new RuntimeResultRecordWriter(
                dataRoot,
                profile.ResultRecordQueueCapacity,
                _logger,
                retentionManager: _storageRetentionManager,
                profile: profile,
                alarmCallback: EmitAlarm));
        _imageWriterFactory = imageWriterFactory ?? ((dataRoot, profile) =>
            new RuntimeImageWriter(
                dataRoot,
                profile,
                _logger,
                retentionManager: _storageRetentionManager,
                alarmCallback: EmitAlarm));
        _writerFactory = writerFactory ?? CreateWritersAsync;
        _projectVariableStateStore = projectVariableStateStore;
    }

    public event Action<RuntimeHostSnapshot>? SnapshotChanged;

    public event Action<RuntimeNormalizedResult>? ResultAvailable;

    public event Action<string>? LogMessage;

    public event Action<RuntimeAlarmNotification>? AlarmRaised;

    public RuntimePackage? LoadedPackage => _loadedPackage;

    public RuntimeRunMode CurrentRunMode => _currentRunMode;

    public bool IsCameraModeLoaded =>
        _loadedPackage != null && RuntimeCameraLoopRunner.TryResolveCameraId(_loadedPackage, null, out _);

    public int PersistenceFailureCount =>
        (_resultWriter?.PersistenceFailureCount ?? 0) + (_imageWriter?.PersistenceFailureCount ?? 0);

    public string? LastStopReasonCode => _lastStopReasonCode;

    public string? LastStopReasonMessage => _lastStopReasonMessage;

    public RuntimeProtectionDecision? LastProtectionStopDecision => _lastProtectionStopDecision;

    public RuntimeSiteProfile? ActiveSiteProfile
    {
        get
        {
            lock (_profileGate)
            {
                return _activeSiteProfile == null
                    ? null
                    : RuntimeParameterOverrideApplier.CloneProfile(_activeSiteProfile);
            }
        }
    }

    public RuntimeHostSnapshot GetSnapshot()
    {
        return new RuntimeHostSnapshot
        {
            State = _state,
            PackageId = _loadedPackage?.Manifest.PackageId,
            PackageName = _loadedPackage?.Manifest.PackageName,
            PackageFlowHash = _loadedPackage?.Manifest.FlowHash,
            ExecutionFlowHash = _currentExecutionSnapshot?.FlowHash,
            FlowHash = _currentExecutionSnapshot?.FlowHash,
            ExecutionSnapshotId = _currentExecutionSnapshot?.SnapshotId,
            ProjectRevision = _currentExecutionSnapshot?.PersistenceRevision,
            DecisionConfigurationHash = _currentExecutionSnapshot?.DecisionConfigurationHash,
            ExecutionRunMode = _currentExecutionSnapshot?.RunMode.ToString(),
            CurrentRunId = _currentRunId,
            SessionOkCount = _sessionOkCount,
            SessionNgCount = _sessionNgCount,
            SessionErrorCount = _sessionErrorCount,
            SessionOutcomeStatistics = BuildSessionOutcomeStatistics()
        };
    }

    public IReadOnlyList<ProjectVariableValueSnapshot> GetProjectVariableSnapshots()
    {
        var session = _projectVariableSession;
        if (session == null)
        {
            return [];
        }

        try
        {
            return session.GetSnapshots();
        }
        catch (ObjectDisposedException)
        {
            return [];
        }
    }

    public async Task<ProjectVariableValueSnapshot> SetProjectVariableValueAsync(
        Guid variableId,
        object? value,
        CancellationToken cancellationToken = default)
    {
        return await SetProjectVariableValueAsync(variableId, value, expectedVersion: null, cancellationToken);
    }

    public async Task<ProjectVariableValueSnapshot> SetProjectVariableValueAsync(
        Guid variableId,
        object? value,
        long? expectedVersion,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsurePackageLoaded();
            EnsureNotRunning();
            var session = _projectVariableSession ?? throw new RuntimePackageException("Project variable session is not initialized.");
            if (!session.TryGetDefinition(variableId, out var definition))
            {
                throw new RuntimePackageException($"Project global variable '{variableId}' does not exist.");
            }

            if (!definition.ManualWriteAllowed)
            {
                throw new RuntimePackageException($"Project global variable '{definition.Name}' does not allow manual Station writes.");
            }

            var expectedVersions = CaptureProjectVariableVersions(session, variableId, expectedVersion);
            using var candidate = session.CreateSnapshotClone();
            var snapshot = candidate.SetValue(variableId, value, ProjectVariableUpdatedBy.StationManual);
            var commitResult = CommitLoadedProjectVariableSessionNoLock(candidate, expectedVersions);
            if (!commitResult.Succeeded)
            {
                throw new RuntimePackageException(commitResult.Error ?? "Project global variable state could not be persisted.");
            }

            EmitLog($"Station updated project global variable '{definition.Name}'.");
            return snapshot;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task<ProjectVariableValueSnapshot> ResetProjectVariableAsync(
        Guid variableId,
        CancellationToken cancellationToken = default)
    {
        return await ResetProjectVariableAsync(variableId, expectedVersion: null, cancellationToken);
    }

    public async Task<ProjectVariableValueSnapshot> ResetProjectVariableAsync(
        Guid variableId,
        long? expectedVersion,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsurePackageLoaded();
            EnsureNotRunning();
            var session = _projectVariableSession ?? throw new RuntimePackageException("Project variable session is not initialized.");
            if (!session.TryGetDefinition(variableId, out var definition))
            {
                throw new RuntimePackageException($"Project global variable '{variableId}' does not exist.");
            }

            if (!definition.ManualWriteAllowed)
            {
                throw new RuntimePackageException($"Project global variable '{definition.Name}' does not allow manual Station resets.");
            }

            var expectedVersions = CaptureProjectVariableVersions(session, variableId, expectedVersion);
            using var candidate = session.CreateSnapshotClone();
            var snapshot = candidate.Reset(variableId, ProjectVariableUpdatedBy.Reset);
            var commitResult = CommitLoadedProjectVariableSessionNoLock(candidate, expectedVersions);
            if (!commitResult.Succeeded)
            {
                throw new RuntimePackageException(commitResult.Error ?? "Project global variable state could not be persisted.");
            }

            EmitLog($"Station reset project global variable '{definition.Name}' to its initial value.");
            return snapshot;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public Task<RuntimePackage> LoadPackageAsync(string packageRoot, CancellationToken cancellationToken = default)
    {
        return LoadPackageAsync(packageRoot, RuntimePathTrustMode.RestrictedRoots, cancellationToken);
    }

    public async Task<RuntimePackage> LoadPackageAsync(
        string packageRoot,
        RuntimePathTrustMode pathTrustMode,
        CancellationToken cancellationToken = default)
    {
        var package = await _packageLoader.LoadAsync(packageRoot, pathTrustMode, cancellationToken);
        // Package identity, execution authority, resource bindings, and every
        // operator parameter must be accepted before result/image writers or
        // persisted variable stores can touch external state.
        ValidateRuntimeAdmission(package);
        cancellationToken.ThrowIfCancellationRequested();
        var stateScopeId = BuildRuntimeProjectVariableStateScopeId(package);
        var persistedSnapshots = _projectVariableStateStore?.Load(stateScopeId, package.GlobalVariables) ?? [];
        var projectVariableSession = new ProjectVariableSession(package.GlobalVariables, persistedSnapshots);
        var nextSiteProfile = RuntimeParameterOverrideApplier.CloneProfile(package.DefaultSiteProfile);
        RuntimePreparedWriters? preparedWriters = null;
        IProjectVariableSession? oldProjectVariableSession = null;
        IRuntimeResultRecordWriter? oldResultWriter = null;
        IRuntimeImageWriter? oldImageWriter = null;

        try
        {
            preparedWriters = await _writerFactory(package.RuntimeProfile);

            await _stateGate.WaitAsync(cancellationToken);
            try
            {
                EnsureNotRunning();

                oldProjectVariableSession = _projectVariableSession;
                oldResultWriter = _resultWriter;
                oldImageWriter = _imageWriter;

                _loadedPackage = package;
                _currentExecutionSnapshot = package.ExecutionSnapshot;
                _projectVariableSession = projectVariableSession;
                _projectVariableStateScopeId = stateScopeId;
                projectVariableSession = null;
                _resultWriter = preparedWriters.ResultWriter;
                _imageWriter = preparedWriters.ImageWriter;
                preparedWriters = null;
                lock (_profileGate)
                {
                    _activeSiteProfile = nextSiteProfile;
                }

                ResetSessionCounters();
                _lastProtectionStopDecision = null;
                _lastStopReasonCode = null;
                _lastStopReasonMessage = null;
                _state = RuntimeHostState.Loaded;
            }
            finally
            {
                _stateGate.Release();
            }
        }
        catch
        {
            projectVariableSession?.Dispose();
            if (preparedWriters != null)
            {
                await DisposePreparedWritersAfterPrepareFailureAsync(preparedWriters);
            }

            throw;
        }

        DisposeOldProjectVariableSession(oldProjectVariableSession);
        await DisposeOldWriterAfterCommitAsync(oldResultWriter, "runtime result record writer");
        await DisposeOldWriterAfterCommitAsync(oldImageWriter, "runtime image writer");

        EmitSnapshot();
        EmitLog($"已加载运行包：{package.Manifest.PackageName}（{package.Manifest.FlowHash}）");
        return package;
    }

    public void SetActiveSiteProfile(RuntimeSiteProfile? profile)
    {
        var package = _loadedPackage;
        if (package == null)
        {
            if (profile != null)
            {
                throw new RuntimePackageException("当前尚未加载运行包。");
            }

            lock (_profileGate)
            {
                _activeSiteProfile = null;
            }

            return;
        }

        var nextProfile = profile ?? package.DefaultSiteProfile;
        RuntimeParameterValidator.ThrowIfInvalid(package.ParameterSchema, nextProfile);

        lock (_profileGate)
        {
            _activeSiteProfile = RuntimeParameterOverrideApplier.CloneProfile(nextProfile);
        }

        EmitLog($"现场参数 Profile 已激活：{nextProfile.ProfileId}，Revision {nextProfile.Revision}。");
    }

    public Task<RuntimeNormalizedResult> RunSingleAsync(
        string imagePath,
        CancellationToken cancellationToken = default)
    {
        return RunSingleAsync(imagePath, RuntimePathTrustMode.RestrictedRoots, cancellationToken);
    }

    public async Task<RuntimeNormalizedResult> RunSingleAsync(
        string imagePath,
        RuntimePathTrustMode pathTrustMode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            throw new RuntimePackageException("Input image path is required.");
        }

        return await RunSingleCoreWithStateAsync(imagePath, pathTrustMode, cancellationToken);
    }

    public async Task<RuntimeNormalizedResult> RunPackageConfiguredSingleAsync(
        CancellationToken cancellationToken = default)
    {
        return await RunSingleCoreWithStateAsync(null, RuntimePathTrustMode.RestrictedRoots, cancellationToken);
    }

    private async Task<RuntimeNormalizedResult> RunSingleCoreWithStateAsync(
        string? imagePath,
        RuntimePathTrustMode pathTrustMode,
        CancellationToken cancellationToken)
    {
        CancellationTokenSource runCts;
        Task<RuntimeNormalizedResult> backgroundRunTask;
        long runGeneration;

        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsurePackageLoaded();
            EnsureNotRunning();
            ValidateRuntimeAdmission(_loadedPackage!);
            imagePath = string.IsNullOrWhiteSpace(imagePath)
                ? null
                : RuntimePathGuard.ResolveApprovedInputPath(imagePath, _loadedPackage!.RootPath, pathTrustMode);
            runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runGeneration = Interlocked.Increment(ref _runGenerationCounter);
            _activeRunGeneration = runGeneration;
            _stopTimeoutPending = false;
            _lastProtectionStopDecision = null;
            _lastStopReasonCode = null;
            _lastStopReasonMessage = null;
            _activeRunCts = runCts;
            _currentRunMode = RuntimeRunMode.SingleImage;
            _state = RuntimeHostState.Running;
            backgroundRunTask = Task.Run(
                () => ExecuteSingleCoreAsync(imagePath, runCts.Token),
                CancellationToken.None);
            _backgroundRunTask = backgroundRunTask;
        }
        finally
        {
            _stateGate.Release();
        }

        EmitSnapshot();

        try
        {
            return await backgroundRunTask;
        }
        finally
        {
            await FinalizeRunAsync(runGeneration, runCts);
        }
    }

    public Task StartFolderRunAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        return StartFolderRunAsync(folderPath, RuntimePathTrustMode.RestrictedRoots, cancellationToken);
    }

    public async Task StartFolderRunAsync(
        string folderPath,
        RuntimePathTrustMode pathTrustMode,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsurePackageLoaded();
            EnsureNotRunning();
            ValidateRuntimeAdmission(_loadedPackage!);

            var approvedFolderPath = RuntimePathGuard.ResolveApprovedInputPath(
                folderPath,
                _loadedPackage!.RootPath,
                pathTrustMode);
            var files = EnumerateReplayFiles(approvedFolderPath, _loadedPackage.RuntimeProfile).ToList();
            if (files.Count == 0)
            {
                throw new RuntimePackageException("所选文件夹中没有可运行的图片文件。");
            }

            _pendingCount = files.Count;
            var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var runGeneration = Interlocked.Increment(ref _runGenerationCounter);
            _activeRunGeneration = runGeneration;
            _stopTimeoutPending = false;
            _lastProtectionStopDecision = null;
            _lastStopReasonCode = null;
            _lastStopReasonMessage = null;
            _activeRunCts = runCts;
            _currentRunMode = RuntimeRunMode.FolderSimulation;
            _state = RuntimeHostState.Running;
            _backgroundRunTask = Task.Run(
                () => ExecuteFolderReplayAsync(files, runGeneration, runCts),
                CancellationToken.None);
        }
        finally
        {
            _stateGate.Release();
        }

        EmitSnapshot();
        EmitLog($"已开始批量运行，共 {_pendingCount} 张图片。");
    }

    public async Task StartCameraRunAsync(
        string? cameraId = null,
        CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            EnsurePackageLoaded();
            EnsureNotRunning();
            ValidateRuntimeAdmission(_loadedPackage!);

            if (!RuntimeCameraLoopRunner.TryResolveCameraId(_loadedPackage!, cameraId, out var resolvedCameraId))
            {
                throw new RuntimePackageException("当前运行包未配置相机采图源，无法启动连续相机采集。");
            }

            _pendingCount = 0;
            var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var runGeneration = Interlocked.Increment(ref _runGenerationCounter);
            _activeRunGeneration = runGeneration;
            _stopTimeoutPending = false;
            _lastProtectionStopDecision = null;
            _lastStopReasonCode = null;
            _lastStopReasonMessage = null;
            _activeRunCts = runCts;
            _currentRunMode = RuntimeRunMode.CameraContinuous;
            _state = RuntimeHostState.Running;
            _backgroundRunTask = Task.Run(
                () => ExecuteCameraLoopAsync(_loadedPackage!, resolvedCameraId, runGeneration, runCts),
                CancellationToken.None);
        }
        finally
        {
            _stateGate.Release();
        }

        EmitSnapshot();
        EmitLog("已启动连续相机采集检测。");
    }

    public async Task<RuntimeStopSummary> StopAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? activeRunCts;
        Task? backgroundRunTask;
        Guid? currentFlowId;
        RuntimeProfile? profile;
        int pendingCount;
        bool wasRunning;
        long activeRunGeneration;

        await _stateGate.WaitAsync(cancellationToken);
        try
        {
            wasRunning = _state is RuntimeHostState.Running or RuntimeHostState.Stopping || HasActiveRun();
            activeRunCts = _activeRunCts;
            backgroundRunTask = _backgroundRunTask;
            activeRunGeneration = _activeRunGeneration;
            currentFlowId = _currentFlowId;
            profile = _loadedPackage?.RuntimeProfile;
            pendingCount = _pendingCount;

            if (!wasRunning || backgroundRunTask == null || activeRunCts == null)
            {
                return new RuntimeStopSummary
                {
                    WasRunning = false,
                    Completed = true,
                    PendingCount = _pendingCount,
                    DroppedCount = GetDroppedCount()
                };
            }

            _state = RuntimeHostState.Stopping;
        }
        finally
        {
            _stateGate.Release();
        }

        EmitSnapshot();
        EmitLog("已收到停止请求。");

        try
        {
            await activeRunCts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
        }

        if (currentFlowId.HasValue)
        {
            var activeFlowExecution = Volatile.Read(ref _activeFlowExecutionService) ?? _directFlowExecutionService;
            if (activeFlowExecution != null)
            {
                try
                {
                    await activeFlowExecution.CancelExecutionAsync(currentFlowId.Value);
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        var timeout = TimeSpan.FromMilliseconds(profile?.StopTimeoutMs ?? 5_000);
        var completedTask = await Task.WhenAny(backgroundRunTask, Task.Delay(timeout));
        var completed = completedTask == backgroundRunTask || backgroundRunTask.IsCompleted;

        if (completed)
        {
            await FinalizeRunAsync(activeRunGeneration, activeRunCts);
        }
        else
        {
            var markTimedOut = false;
            var completedAfterTimeout = false;
            await _stateGate.WaitAsync(CancellationToken.None);
            try
            {
                if (_activeRunGeneration == activeRunGeneration &&
                    ReferenceEquals(_backgroundRunTask, backgroundRunTask))
                {
                    if (backgroundRunTask.IsCompleted)
                    {
                        completedAfterTimeout = true;
                    }
                    else
                    {
                        _state = RuntimeHostState.Faulted;
                        _stopTimeoutPending = true;
                        markTimedOut = true;
                    }
                }
            }
            finally
            {
                _stateGate.Release();
            }

            if (completedAfterTimeout)
            {
                completed = true;
                await FinalizeRunAsync(activeRunGeneration, activeRunCts);
            }
            else if (markTimedOut)
            {
                EmitSnapshot();
                EmitLog("停止等待超时，当前任务未在超时前退出。");
            }
        }

        return new RuntimeStopSummary
        {
            WasRunning = wasRunning,
            Completed = completed,
            TimedOut = !completed,
            PendingCount = pendingCount,
            DroppedCount = GetDroppedCount(),
            CompletedAtUtc = DateTimeOffset.UtcNow
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync();
        }
        catch
        {
        }

        var resultWriter = _resultWriter;
        _resultWriter = null;
        if (resultWriter != null)
        {
            await resultWriter.DisposeAsync();
        }

        var imageWriter = _imageWriter;
        _imageWriter = null;
        if (imageWriter != null)
        {
            await imageWriter.DisposeAsync();
        }

        _projectVariableSession?.Dispose();
        _projectVariableSession = null;

        var activeRunCts = _activeRunCts;
        _activeRunCts = null;
        activeRunCts?.Dispose();
        _stateGate.Dispose();
    }

    private async Task ExecuteFolderReplayAsync(
        IReadOnlyList<string> files,
        long runGeneration,
        CancellationTokenSource runCts)
    {
        var cancellationToken = runCts.Token;

        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ExecuteSingleCoreAsync(file, cancellationToken);
                Interlocked.Decrement(ref _pendingCount);
                EmitSnapshot();
            }
        }
        catch (OperationCanceledException)
        {
            EmitLog("批量运行已取消。");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Folder replay failed.");
            EmitLog($"批量运行失败：{ex.Message}");
            try
            {
                await _stateGate.WaitAsync(CancellationToken.None);
                try
                {
                    if (_activeRunGeneration == runGeneration)
                    {
                        _state = RuntimeHostState.Faulted;
                        _stopTimeoutPending = false;
                    }
                }
                finally
                {
                    _stateGate.Release();
                }

                EmitSnapshot();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        finally
        {
            await FinalizeRunAsync(runGeneration, runCts);
        }
    }

    private async Task ExecuteCameraLoopAsync(
        RuntimePackage package,
        string cameraId,
        long runGeneration,
        CancellationTokenSource runCts)
    {
        var cancellationToken = runCts.Token;
        var runner = new RuntimeCameraLoopRunner(
            _cameraManager,
            _streamCoordinator,
            _protectionStopOutputWriter,
            _configurationService,
            _logger,
            _triggerInputService,
            _serialPhotoelectricTriggerInputService);

        try
        {
            var stopDecision = await runner.RunAsync(
                package,
                cameraId,
                (imageBytes, imageId, ct) => ExecuteSingleCoreFromMemoryAsync(imageBytes, imageId, ct),
                EmitLog,
                EmitAlarm,
                cancellationToken);
            if (stopDecision != null)
            {
                await _stateGate.WaitAsync(CancellationToken.None);
                try
                {
                    if (_activeRunGeneration == runGeneration)
                    {
                        _lastProtectionStopDecision = stopDecision;
                        _lastStopReasonCode = stopDecision.StopReasonCode;
                        _lastStopReasonMessage = stopDecision.StopReasonMessage;
                        if (stopDecision.TargetStatus == RuntimeStatus.Faulted)
                        {
                            _state = RuntimeHostState.Faulted;
                            _stopTimeoutPending = false;
                        }
                    }
                }
                finally
                {
                    _stateGate.Release();
                }

                EmitSnapshot();
            }
        }
        catch (OperationCanceledException)
        {
            EmitLog("连续相机采集已停止。");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Continuous camera run failed.");
            EmitLog($"连续相机采集异常停止：{ex.Message}");
            EmitAlarm(new RuntimeAlarmNotification(
                "CAMERA_LOOP_FAILED",
                $"连续相机采集异常停止：{ex.Message}",
                IsCritical: true,
                OccurredAtUtc: DateTimeOffset.UtcNow,
                Source: "RuntimeHost"));
            try
            {
                await _stateGate.WaitAsync(CancellationToken.None);
                try
                {
                    if (_activeRunGeneration == runGeneration)
                    {
                        _lastProtectionStopDecision = null;
                        _lastStopReasonCode = "CAMERA_LOOP_FAILED";
                        _lastStopReasonMessage = ex.Message;
                        _state = RuntimeHostState.Faulted;
                        _stopTimeoutPending = false;
                    }
                }
                finally
                {
                    _stateGate.Release();
                }

                EmitSnapshot();
            }
            catch (ObjectDisposedException)
            {
            }
        }
        finally
        {
            await FinalizeRunAsync(runGeneration, runCts);
        }
    }

    private Task<RuntimeNormalizedResult> ExecuteSingleCoreAsync(string? imagePath, CancellationToken cancellationToken) =>
        ExecuteSingleCoreInternalAsync(imagePath, preloadedImageBytes: null, overrideImageId: null, cancellationToken);

    private Task<RuntimeNormalizedResult> ExecuteSingleCoreFromMemoryAsync(
        byte[]? sourceImageBytes,
        string? imageId,
        CancellationToken cancellationToken) =>
        ExecuteSingleCoreInternalAsync(imagePath: null, preloadedImageBytes: sourceImageBytes, overrideImageId: imageId, cancellationToken);

    private async Task<RuntimeNormalizedResult> ExecuteSingleCoreInternalAsync(
        string? imagePath,
        byte[]? preloadedImageBytes,
        string? overrideImageId,
        CancellationToken cancellationToken)
    {
        var package = _loadedPackage ?? throw new RuntimePackageException("当前尚未加载运行包。");
        var imageId = !string.IsNullOrWhiteSpace(overrideImageId)
            ? overrideImageId.Trim()
            : string.IsNullOrWhiteSpace(imagePath)
                ? BuildGeneratedImageId()
                : BuildImageId(imagePath);
        var startedAt = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid().ToString("N");
        byte[]? sourceImageBytes = preloadedImageBytes;
        var runtimeSnapshot = package.ExecutionSnapshot
            ?? throw new RuntimePackageException("The loaded package does not contain a runtime execution snapshot.");
        CancellationTokenSource? timeoutCts = null;
        try
        {
            await using var executionLease = AcquireFlowExecutionLease();
            var flowExecutionService = executionLease.Service;
            var profile = GetActiveSiteProfileSnapshot(package);
            var applyResult = RuntimeParameterOverrideApplier.CloneAndApply(package, profile);
            var appliedFlow = RuntimeFlowAdapter.ToEntity(applyResult.Flow);
            var appliedIdentityFlow = RuntimeFlowAdapter.ToEntity(applyResult.IdentityFlow);
            runtimeSnapshot = CreateRuntimeExecutionSnapshot(package, appliedFlow, appliedIdentityFlow, runtimeSnapshot);
            var flow = runtimeSnapshot.CreateExecutionFlow();
            var validation = flowExecutionService.ValidateSnapshot(runtimeSnapshot);
            _currentExecutionSnapshot = runtimeSnapshot;
            _currentRunId = runId;
            _currentFlowId = flow.Id;
            EmitSnapshot();
            if (!validation.IsValid)
            {
                var invalidResult = _resultNormalizer.CreateValidationFailure(
                    package,
                    runtimeSnapshot,
                    runId,
                    imageId,
                    imagePath,
                    sourceImageBytes,
                    validation,
                    startedAt,
                    DateTimeOffset.UtcNow);
                await PersistResultAsync(invalidResult, CancellationToken.None);
                return invalidResult;
            }

            sourceImageBytes ??= await PrepareRuntimeInputAsync(imagePath, cancellationToken);
            var variableSession = _projectVariableSession ?? new ProjectVariableSession(package.GlobalVariables);
            var variableContext = new ProjectVariableExecutionContext(
                variableSession,
                ProjectVariableBindingIndex.Build(package.GlobalVariables),
                Guid.TryParse(runId, out var parsedRunId) ? parsedRunId : Guid.NewGuid(),
                commitHandler: CommitLoadedProjectVariableSession);

            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(package.RuntimeProfile.SingleRunTimeoutMs));

            Volatile.Write(ref _activeFlowExecutionService, flowExecutionService);
            FlowExecutionResult flowResult;
            try
            {
                flowResult = await flowExecutionService.ExecuteWithSnapshotAsync(
                    runtimeSnapshot,
                    BuildFlowInputData(sourceImageBytes, package.AssetContext),
                    variableContext,
                    cancellationToken: timeoutCts.Token);
            }
            finally
            {
                Interlocked.CompareExchange(ref _activeFlowExecutionService, null, flowExecutionService);
            }
            var resultVariableSession = _projectVariableSession ?? variableSession;

            var normalizedResult = _resultNormalizer.Normalize(
                package,
                runtimeSnapshot,
                runId,
                imageId,
                imagePath,
                sourceImageBytes,
                flowResult,
                flow,
                startedAt,
                DateTimeOffset.UtcNow,
                cancellationRequested: cancellationToken.IsCancellationRequested,
                timedOut: IsTimeoutCancellation(timeoutCts, cancellationToken));
            AttachPublicGlobalVariables(normalizedResult, package.GlobalVariables, resultVariableSession);

            // Persist once with CancellationToken.None after the run outcome is finalized so a late
            // stop signal cannot throw mid-enqueue and trigger a duplicate Canceled record.
            await PersistResultAsync(normalizedResult, CancellationToken.None);
            return normalizedResult;
        }
        catch (OperationCanceledException)
        {
            var terminalResult = IsTimeoutCancellation(timeoutCts, cancellationToken)
                ? _resultNormalizer.CreateTimedOutResult(
                    package,
                    runtimeSnapshot,
                    runId,
                    imageId,
                    imagePath,
                    sourceImageBytes,
                    startedAt,
                    DateTimeOffset.UtcNow)
                : _resultNormalizer.CreateCanceledResult(
                    package,
                    runtimeSnapshot,
                    runId,
                    imageId,
                    imagePath,
                    sourceImageBytes,
                    startedAt,
                    DateTimeOffset.UtcNow);
            await PersistResultAsync(terminalResult, CancellationToken.None);
            return terminalResult;
        }
        catch (RuntimeInputPreparationException ex)
        {
            _logger.LogWarning(ex, "Runtime input preparation failed for image {ImagePath}", imagePath);
            var failure = _resultNormalizer.CreateInputFailure(
                package,
                runtimeSnapshot,
                runId,
                imageId,
                imagePath,
                sourceImageBytes,
                ex.ReasonCode,
                ex.Message,
                startedAt,
                DateTimeOffset.UtcNow);
            await PersistResultAsync(failure, CancellationToken.None);
            return failure;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Single run failed for image {ImagePath}", imagePath);
            var failure = _resultNormalizer.CreateUnhandledFailure(
                package,
                runtimeSnapshot,
                runId,
                imageId,
                imagePath,
                sourceImageBytes,
                ex,
                startedAt,
                DateTimeOffset.UtcNow);
            await PersistResultAsync(failure, CancellationToken.None);
            return failure;
        }
        finally
        {
            timeoutCts?.Dispose();
            _currentFlowId = null;
            _currentRunId = null;
            EmitSnapshot();
        }
    }

    private static bool IsTimeoutCancellation(CancellationTokenSource? timeoutCts, CancellationToken callerToken)
    {
        return timeoutCts != null &&
               timeoutCts.IsCancellationRequested &&
               !callerToken.IsCancellationRequested;
    }

    private static ExecutionSnapshot CreateRuntimeExecutionSnapshot(
        RuntimePackage package,
        OperatorFlow appliedFlow,
        OperatorFlow appliedIdentityFlow,
        ExecutionSnapshot loadedSnapshot)
    {
        var appliedFlowHash = ExecutionFlowIdentity.ComputeFlowHash(appliedIdentityFlow);
        var appliedDecisionHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(
            appliedIdentityFlow.DecisionConfiguration);
        if (string.Equals(appliedFlowHash, loadedSnapshot.FlowHash, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(appliedDecisionHash, loadedSnapshot.DecisionConfigurationHash, StringComparison.OrdinalIgnoreCase))
        {
            return loadedSnapshot;
        }

        var reboundResources = loadedSnapshot.ResourceBindings.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        reboundResources["PackageFlowHash"] = appliedFlowHash;
        return new ExecutionSnapshot(
            loadedSnapshot.ProjectId,
            appliedFlow,
            package.Manifest.SourceProjectRevision,
            ExecutionSnapshotSource.RuntimePackage,
            ExecutionRunMode.StationRuntime,
            reboundResources,
            runtimePackageId: package.Manifest.PackageId,
            globalVariables: package.GlobalVariables,
            executionIdentityFlow: appliedIdentityFlow);
    }

    private static void AttachPublicGlobalVariables(
        RuntimeNormalizedResult result,
        ProjectGlobalVariableSchema schema,
        IProjectVariableSession session)
    {
        result.GlobalVariableSchemaHash = ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(schema);

        var publicVariables = schema.Variables
            .Where(variable => variable.IncludeInResultMetadata)
            .ToDictionary(variable => variable.Id);
        if (publicVariables.Count == 0)
        {
            return;
        }

        foreach (var snapshot in session.GetSnapshots())
        {
            if (!publicVariables.TryGetValue(snapshot.VariableId, out var definition))
            {
                continue;
            }

            var rawValue = ProjectVariableValueConverter.ToObject(snapshot.Value);
            result.PublicGlobalVariables[definition.Name] =
                definition.ValueType == ProjectGlobalVariableValueType.Int64 && rawValue is long longValue
                    ? longValue.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : rawValue;
        }
    }

    private async Task PersistResultAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken)
    {
        UpdateSessionCounters(result);

        if (_imageWriter != null && _imageWriter.ShouldPersist(result))
        {
            result.SavedImagePath = _imageWriter.PlanPath(result);
            if (!await _imageWriter.EnqueueAsync(result, cancellationToken))
            {
                result.SavedImagePath = null;
            }
        }

        if (_resultWriter != null)
        {
            await _resultWriter.EnqueueAsync(result, cancellationToken);
        }

        InvokeRuntimeEventHandlers(ResultAvailable, result, nameof(ResultAvailable));
        EmitLog($"{result.ImageId}: {FormatOutcome(result.Outcome)}（{result.ExecutionTimeMs} ms）");
        EmitSnapshot();
        await Task.CompletedTask;
    }

    private void ResetSessionCounters()
    {
        _sessionOkCount = 0;
        _sessionNgCount = 0;
        _sessionErrorCount = 0;
        _sessionUndeterminedCount = 0;
        _sessionNotApplicableCount = 0;
        _sessionInvalidCount = 0;
        _sessionFailedCount = 0;
        _sessionCancelledCount = 0;
        _sessionTimedOutCount = 0;
        _sessionSkippedCount = 0;
        _pendingCount = 0;
    }

    private void UpdateSessionCounters(RuntimeNormalizedResult result)
    {
        var canonical = new InspectionOutcome(
            result.ExecutionOutcome,
            result.DecisionOutcome,
            result.DecisionSource,
            result.ReasonCode,
            result.DiagnosticMessage,
            result.HasJudgmentSignal);
        switch (InspectionOutcomeClassifier.Classify(canonical))
        {
            case CanonicalInspectionOutcomeKind.Ok:
                _sessionOkCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Ng:
                _sessionNgCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Undetermined:
                _sessionUndeterminedCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.NotApplicable:
                _sessionNotApplicableCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Invalid:
                _sessionInvalidCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Failed:
                _sessionFailedCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Cancelled:
                _sessionCancelledCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.TimedOut:
                _sessionTimedOutCount += 1;
                break;
            case CanonicalInspectionOutcomeKind.Skipped:
                _sessionSkippedCount += 1;
                break;
        }

        // Compatibility counter: historic Station UIs classified Invalid together with
        // execution errors. Canonical consumers use SessionOutcomeStatistics instead.
        switch (result.Outcome)
        {
            case RuntimeRunOutcome.Error:
                _sessionErrorCount += 1;
                break;
        }
    }

    private static async Task<byte[]?> PrepareRuntimeInputAsync(
        string? imagePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        if (!File.Exists(imagePath))
        {
            throw new RuntimeInputPreparationException("InputFileNotFound", $"Input image does not exist: {imagePath}");
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeInputPreparationException("InputReadFailed", $"Failed to read input image: {ex.Message}", ex);
        }

        if (bytes.Length == 0)
        {
            throw new RuntimeInputPreparationException("InputImageEmpty", "Input image data is empty.");
        }

        if (!HasSupportedImageSignature(bytes, Path.GetExtension(imagePath)))
        {
            throw new RuntimeInputPreparationException("InputDecodeFailed", "Input image data is not a valid supported image payload.");
        }

        return bytes;
    }

    private static bool HasSupportedImageSignature(ReadOnlySpan<byte> bytes, string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".png" => bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            ".jpg" or ".jpeg" => bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,
            ".bmp" => bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M',
            ".tif" or ".tiff" => bytes.Length >= 4 &&
                ((bytes[0] == (byte)'I' && bytes[1] == (byte)'I' && bytes[2] == 42 && bytes[3] == 0) ||
                 (bytes[0] == (byte)'M' && bytes[1] == (byte)'M' && bytes[2] == 0 && bytes[3] == 42)),
            _ => false
        };
    }

    private sealed class RuntimeInputPreparationException : Exception
    {
        public RuntimeInputPreparationException(string reasonCode, string message, Exception? innerException = null)
            : base(message, innerException)
        {
            ReasonCode = reasonCode;
        }

        public string ReasonCode { get; }
    }

    private InspectionOutcomeStatistics BuildSessionOutcomeStatistics()
    {
        var executionSucceeded = _sessionOkCount +
                                 _sessionNgCount +
                                 _sessionUndeterminedCount +
                                 _sessionNotApplicableCount +
                                 _sessionInvalidCount;
        return new InspectionOutcomeStatistics
        {
            TotalAttemptCount = executionSucceeded +
                                _sessionFailedCount +
                                _sessionCancelledCount +
                                _sessionTimedOutCount +
                                _sessionSkippedCount,
            ExecutionSucceededCount = executionSucceeded,
            ValidDecisionCount = _sessionOkCount + _sessionNgCount,
            OkCount = _sessionOkCount,
            NgCount = _sessionNgCount,
            UndeterminedCount = _sessionUndeterminedCount,
            NotApplicableCount = _sessionNotApplicableCount,
            InvalidCount = _sessionInvalidCount,
            FailedCount = _sessionFailedCount,
            CancelledCount = _sessionCancelledCount,
            TimedOutCount = _sessionTimedOutCount,
            SkippedCount = _sessionSkippedCount
        };
    }

    private int GetDroppedCount()
    {
        return (_resultWriter?.DroppedCount ?? 0) + (_imageWriter?.DroppedCount ?? 0);
    }

    private async Task FinalizeRunAsync(long expectedGeneration, CancellationTokenSource? runCts)
    {
        var emitSnapshot = false;

        if (Interlocked.CompareExchange(ref _disposeStarted, 0, 0) != 0)
        {
            runCts?.Dispose();
            return;
        }

        try
        {
            await _stateGate.WaitAsync(CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            runCts?.Dispose();
            return;
        }

        try
        {
            if (_activeRunGeneration == expectedGeneration)
            {
                _activeRunCts = null;
                _backgroundRunTask = null;
                _activeRunGeneration = 0;
                _currentFlowId = null;
                _currentRunId = null;
                _pendingCount = 0;
                _currentRunMode = RuntimeRunMode.None;

                if (_state != RuntimeHostState.Faulted || _stopTimeoutPending)
                {
                    _state = _loadedPackage == null ? RuntimeHostState.Idle : RuntimeHostState.Loaded;
                }

                _stopTimeoutPending = false;
                emitSnapshot = true;
            }
        }
        finally
        {
            _stateGate.Release();
            runCts?.Dispose();
        }

        if (emitSnapshot)
        {
            EmitSnapshot();
        }
    }

    private async ValueTask<RuntimePreparedWriters> CreateWritersAsync(RuntimeProfile profile)
    {
        var dataRoot = RuntimePathGuard.GetDefaultStationDataRoot();
        Directory.CreateDirectory(dataRoot);
        _storageRetentionManager.EnforceIfDue(dataRoot, profile, _logger, EmitAlarm, force: true);
        IRuntimeResultRecordWriter? resultWriter = null;

        try
        {
            resultWriter = _resultWriterFactory(dataRoot, profile);
            var imageWriter = _imageWriterFactory(dataRoot, profile);
            return new RuntimePreparedWriters(resultWriter, imageWriter);
        }
        catch
        {
            if (resultWriter != null)
            {
                await DisposePreparedWriterAfterCreateFailureAsync(resultWriter, "runtime result record writer");
            }

            throw;
        }
    }

    private async ValueTask DisposePreparedWriterAfterCreateFailureAsync(IAsyncDisposable writer, string resourceName)
    {
        try
        {
            await writer.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose prepared {ResourceName} after writer creation failed.", resourceName);
        }
    }

    private async ValueTask DisposePreparedWritersAfterPrepareFailureAsync(RuntimePreparedWriters preparedWriters)
    {
        try
        {
            await preparedWriters.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose prepared runtime writers after package load prepare failed.");
        }
    }

    private void DisposeOldProjectVariableSession(IProjectVariableSession? session)
    {
        if (session == null)
        {
            return;
        }

        try
        {
            session.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose old project variable session after runtime package commit.");
        }
    }

    private ProjectVariableCommitResult CommitLoadedProjectVariableSession(
        IProjectVariableSession workingSession,
        IReadOnlyDictionary<Guid, long> expectedVersions)
    {
        _stateGate.Wait();
        try
        {
            return CommitLoadedProjectVariableSessionNoLock(workingSession, expectedVersions);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private ProjectVariableCommitResult CommitLoadedProjectVariableSessionNoLock(
        IProjectVariableSession workingSession,
        IReadOnlyDictionary<Guid, long> expectedVersions)
    {
        var authoritative = _projectVariableSession;
        if (authoritative == null)
        {
            return ProjectVariableCommitResult.Failure("GV025: project global variable session is not initialized.");
        }

        var authoritativeHash = ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(authoritative.Schema);
        var workingHash = ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(workingSession.Schema);
        if (!string.Equals(authoritativeHash, workingHash, StringComparison.Ordinal))
        {
            return ProjectVariableCommitResult.Failure("GV025: project global variable schema changed before this run could commit.");
        }

        using var candidate = authoritative.CreateSnapshotClone();
        if (!candidate.TryCommitFrom(workingSession, expectedVersions, out var commitError))
        {
            return ProjectVariableCommitResult.Failure(commitError);
        }

        try
        {
            PersistLoadedProjectVariableSession(candidate);
            var previousSession = _projectVariableSession;
            _projectVariableSession = candidate.CreateSnapshotClone();
            previousSession?.Dispose();
            return ProjectVariableCommitResult.Success();
        }
        catch (Exception ex)
        {
            return ProjectVariableCommitResult.Failure($"GV030: project global variable state could not be persisted: {ex.Message}");
        }
    }

    private static IReadOnlyDictionary<Guid, long> CaptureProjectVariableVersions(
        IProjectVariableSession session,
        Guid? callerVariableId = null,
        long? callerExpectedVersion = null)
    {
        var versions = session.GetSnapshots().ToDictionary(snapshot => snapshot.VariableId, snapshot => snapshot.Version);
        if (callerVariableId.HasValue && callerExpectedVersion.HasValue)
        {
            versions[callerVariableId.Value] = callerExpectedVersion.Value;
        }

        return versions;
    }

    private void PersistLoadedProjectVariableSession(IProjectVariableSession session)
    {
        if (_projectVariableStateStore == null || string.IsNullOrWhiteSpace(_projectVariableStateScopeId))
        {
            return;
        }

        _projectVariableStateStore.Save(_projectVariableStateScopeId, session.Schema, session.GetSnapshots());
    }

    private static string BuildRuntimeProjectVariableStateScopeId(RuntimePackage package)
    {
        return $"runtime:{package.Manifest.PackageId}";
    }

    private async ValueTask DisposeOldWriterAfterCommitAsync(IAsyncDisposable? writer, string resourceName)
    {
        if (writer == null)
        {
            return;
        }

        try
        {
            await writer.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to dispose old {ResourceName} after runtime package commit.", resourceName);
        }
    }

    private static string BuildImageId(string imagePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(imagePath);
        return RuntimePathGuard.SanitizeFileName(fileName, Guid.NewGuid().ToString("N"));
    }

    private static string BuildGeneratedImageId()
    {
        return $"package-configured-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";
    }

    private static Dictionary<string, object>? BuildFlowInputData(
        byte[]? sourceImageBytes,
        IRuntimeAssetContext assetContext)
    {
        var inputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (sourceImageBytes is { Length: > 0 })
        {
            inputs["Image"] = sourceImageBytes;
        }

        if (!assetContext.IsEmpty)
        {
            inputs[RuntimeAssetInputKeys.RuntimeAssetContext] = assetContext;
        }

        return inputs.Count == 0 ? null : inputs;
    }

    private static IEnumerable<string> EnumerateReplayFiles(string folderPath, RuntimeProfile profile)
    {
        if (!Directory.Exists(folderPath))
        {
            throw new RuntimePackageException($"批量运行文件夹不存在：{folderPath}");
        }

        var allowedExtensions = new HashSet<string>(profile.SupportedInputExtensions, StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(folderPath)
            .Where(path => allowedExtensions.Contains(Path.GetExtension(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Take(profile.DirectoryReplayMaxFileCount);
    }

    private void EnsurePackageLoaded()
    {
        if (_loadedPackage == null)
        {
            throw new RuntimePackageException("当前尚未加载运行包。");
        }
    }

    private void EnsureNotRunning()
    {
        if (_state is RuntimeHostState.Running or RuntimeHostState.Stopping || HasActiveRun())
        {
            throw new RuntimePackageException("运行引擎当前正忙，请先等待当前任务结束。");
        }
    }

    private bool HasActiveRun()
    {
        return _backgroundRunTask is { IsCompleted: false };
    }

    private void EmitSnapshot()
    {
        InvokeRuntimeEventHandlers(SnapshotChanged, GetSnapshot(), nameof(SnapshotChanged));
    }

    private void EmitLog(string message)
    {
        InvokeRuntimeEventHandlers(LogMessage, message, nameof(LogMessage));
        _logger.LogInformation("{Message}", message);
    }

    private void EmitAlarm(RuntimeAlarmNotification alarm)
    {
        InvokeRuntimeEventHandlers(AlarmRaised, alarm, nameof(AlarmRaised));
    }

    private static T? ResolveOptionalSingleton<T>(IServiceScopeFactory? scopeFactory)
        where T : class
    {
        if (scopeFactory == null)
        {
            return null;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            return scope.ServiceProvider.GetService<T>();
        }
        catch
        {
            return null;
        }
    }

    private void InvokeRuntimeEventHandlers<T>(Action<T>? handlers, T value, string eventName)
    {
        if (handlers == null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<T>)handler).Invoke(value);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "RuntimeHost {EventName} subscriber failed; continuing with remaining subscribers.",
                    eventName);
            }
        }
    }

    private RuntimeSiteProfile GetActiveSiteProfileSnapshot(RuntimePackage package)
    {
        lock (_profileGate)
        {
            return RuntimeParameterOverrideApplier.CloneProfile(_activeSiteProfile ?? package.DefaultSiteProfile);
        }
    }

    private static string FormatOutcome(RuntimeRunOutcome outcome)
    {
        return outcome switch
        {
            RuntimeRunOutcome.Ok => "OK",
            RuntimeRunOutcome.Ng => "NG",
            RuntimeRunOutcome.Error => "异常",
            RuntimeRunOutcome.Canceled => "已取消",
            RuntimeRunOutcome.Undetermined => "未判定",
            _ => outcome.ToString()
        };
    }

    private void ValidateRuntimeAdmission(RuntimePackage package)
    {
        var flow = RuntimeFlowAdapter.ToEntity(package.Flow);
        var admission = ExecutionAdmissionService.ValidateStandaloneFlow(
            flow,
            ExecutionAdmissionSurface.StationRuntimeExecution);
        if (!admission.IsAllowed)
        {
            throw new RuntimePackageException($"{admission.Code}: {admission.Message}");
        }

        var snapshot = package.ExecutionSnapshot
            ?? throw new RuntimePackageException("The loaded package does not contain an execution snapshot.");
        FlowValidationResult validation;
        if (_directFlowExecutionService != null)
        {
            validation = _directFlowExecutionService.ValidateSnapshot(snapshot);
        }
        else
        {
            using var scope = _serviceScopeFactory!.CreateScope();
            var flowExecutionService = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
            validation = flowExecutionService.ValidateSnapshot(snapshot);
        }

        if (!validation.IsValid)
        {
            throw new RuntimePackageException($"ADMISSION_FLOW_INVALID: {string.Join("; ", validation.Errors)}");
        }
    }

    private FlowExecutionLease AcquireFlowExecutionLease()
    {
        if (_directFlowExecutionService != null)
        {
            return new FlowExecutionLease(_directFlowExecutionService, scope: null);
        }

        var scope = _serviceScopeFactory!.CreateAsyncScope();
        try
        {
            var service = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
            return new FlowExecutionLease(service, scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    private readonly struct FlowExecutionLease : IAsyncDisposable
    {
        private readonly AsyncServiceScope? _scope;

        public FlowExecutionLease(IFlowExecutionService service, AsyncServiceScope? scope)
        {
            Service = service;
            _scope = scope;
        }

        public IFlowExecutionService Service { get; }

        public ValueTask DisposeAsync()
        {
            return _scope.HasValue ? _scope.Value.DisposeAsync() : ValueTask.CompletedTask;
        }
    }
}

internal static class RuntimeFlowAdapter
{
    public static OperatorFlow ToEntity(OperatorFlowDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var flow = dto.ToEntity();
        if (dto.Id != Guid.Empty)
        {
            typeof(Entity)
                .GetProperty(nameof(Entity.Id))?
                .SetValue(flow, dto.Id);
        }

        return flow;
    }
}

public sealed class RuntimeResultNormalizer
{
    public RuntimeNormalizedResult Normalize(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        FlowExecutionResult flowResult,
        OperatorFlow flow,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc,
        bool cancellationRequested,
        bool timedOut = false)
    {
        var outputData = flowResult.OutputData ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var canonicalOutcome = cancellationRequested
            ? new InspectionOutcome(
                ExecutionOutcome.Cancelled,
                DecisionOutcome.Undetermined,
                "RuntimeHost",
                "Canceled",
                "Run canceled.")
            : timedOut
                ? new InspectionOutcome(
                    ExecutionOutcome.TimedOut,
                    DecisionOutcome.Undetermined,
                    "RuntimeHost",
                    "TimedOut",
                    "Run timed out.")
                : InspectionOutcomeResolver.Resolve(flowResult, flow);

        var outcome = ResolveOutcome(canonicalOutcome);
        InspectionStatus? inspectionStatus = canonicalOutcome.Execution == ExecutionOutcome.Cancelled
            ? null
            : LegacyInspectionStatusProjection.Project(canonicalOutcome);
        var diagnosticCode = canonicalOutcome.ReasonCode ?? string.Empty;
        var diagnosticMessage = canonicalOutcome.Message;

        return new RuntimeNormalizedResult
        {
            RunId = runId,
            PackageId = package.Manifest.PackageId,
            PackageName = package.Manifest.PackageName,
            PackageFlowHash = package.Manifest.FlowHash,
            ExecutionFlowHash = snapshot.FlowHash,
            FlowHash = snapshot.FlowHash,
            ProjectRevision = snapshot.PersistenceRevision,
            DecisionConfigurationHash = snapshot.DecisionConfigurationHash,
            ExecutionSnapshotId = snapshot.SnapshotId,
            ExecutionRunMode = snapshot.RunMode.ToString(),
            ImageId = imageId,
            SourceImagePath = imagePath,
            Outcome = outcome,
            InspectionStatus = inspectionStatus,
            ExecutionOutcome = canonicalOutcome.Execution,
            DecisionOutcome = canonicalOutcome.Decision,
            DecisionSource = canonicalOutcome.DecisionSource,
            ReasonCode = canonicalOutcome.ReasonCode,
            ExecutionTimeMs = flowResult.ExecutionTimeMs,
            DiagnosticCode = diagnosticCode,
            DiagnosticMessage = diagnosticMessage,
            HasJudgmentSignal = canonicalOutcome.HasJudgmentSignal,
            StartedAtUtc = startedAtUtc,
            CompletedAtUtc = completedAtUtc,
            PrimaryOutputs = BuildPrimaryOutputs(outputData),
            OutputImageBytes = TryExtractOutputImage(outputData) ?? sourceImageBytes,
            SourceImageBytes = sourceImageBytes
        };
    }

    public RuntimeNormalizedResult CreateValidationFailure(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        FlowValidationResult validation,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc)
    {
        return CreateFixedResult(
            package,
            snapshot,
            runId,
            imageId,
            imagePath,
            sourceImageBytes,
            RuntimeRunOutcome.Error,
            InspectionStatus.Error,
            "FlowInvalid",
            string.Join("; ", validation.Errors),
            startedAtUtc,
            completedAtUtc);
    }

    public RuntimeNormalizedResult CreateCanceledResult(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc)
    {
        return CreateFixedResult(
            package,
            snapshot,
            runId,
            imageId,
            imagePath,
            sourceImageBytes,
            RuntimeRunOutcome.Canceled,
            null,
            "Canceled",
            "Run canceled.",
            startedAtUtc,
            completedAtUtc);
    }

    public RuntimeNormalizedResult CreateTimedOutResult(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc)
    {
        return CreateFixedResult(
            package,
            snapshot,
            runId,
            imageId,
            imagePath,
            sourceImageBytes,
            RuntimeRunOutcome.Error,
            InspectionStatus.Error,
            "TimedOut",
            "Run timed out.",
            startedAtUtc,
            completedAtUtc,
            ExecutionOutcome.TimedOut);
    }

    public RuntimeNormalizedResult CreateUnhandledFailure(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        Exception exception,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc)
    {
        return CreateFixedResult(
            package,
            snapshot,
            runId,
            imageId,
            imagePath,
            sourceImageBytes,
            RuntimeRunOutcome.Error,
            InspectionStatus.Error,
            "ExecutionFailed",
            exception.Message,
            startedAtUtc,
            completedAtUtc);
    }

    public RuntimeNormalizedResult CreateInputFailure(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        string reasonCode,
        string message,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc)
    {
        return CreateFixedResult(
            package,
            snapshot,
            runId,
            imageId,
            imagePath,
            sourceImageBytes,
            RuntimeRunOutcome.Error,
            InspectionStatus.Error,
            reasonCode,
            message,
            startedAtUtc,
            completedAtUtc);
    }

    private static RuntimeNormalizedResult CreateFixedResult(
        RuntimePackage package,
        ExecutionSnapshot snapshot,
        string runId,
        string imageId,
        string? imagePath,
        byte[]? sourceImageBytes,
        RuntimeRunOutcome outcome,
        InspectionStatus? inspectionStatus,
        string diagnosticCode,
        string diagnosticMessage,
        DateTimeOffset startedAtUtc,
        DateTimeOffset completedAtUtc,
        ExecutionOutcome? executionOutcomeOverride = null)
    {
        return new RuntimeNormalizedResult
        {
            RunId = runId,
            PackageId = package.Manifest.PackageId,
            PackageName = package.Manifest.PackageName,
            PackageFlowHash = package.Manifest.FlowHash,
            ExecutionFlowHash = snapshot.FlowHash,
            FlowHash = snapshot.FlowHash,
            ProjectRevision = snapshot.PersistenceRevision,
            DecisionConfigurationHash = snapshot.DecisionConfigurationHash,
            ExecutionSnapshotId = snapshot.SnapshotId,
            ExecutionRunMode = snapshot.RunMode.ToString(),
            ImageId = imageId,
            SourceImagePath = imagePath,
            Outcome = outcome,
            InspectionStatus = inspectionStatus,
            ExecutionOutcome = executionOutcomeOverride ?? outcome switch
            {
                RuntimeRunOutcome.Canceled => ExecutionOutcome.Cancelled,
                RuntimeRunOutcome.Error => ExecutionOutcome.Failed,
                _ => ExecutionOutcome.Succeeded
            },
            DecisionOutcome = inspectionStatus switch
            {
                InspectionStatus.OK => DecisionOutcome.Ok,
                InspectionStatus.NG => DecisionOutcome.Ng,
                _ => DecisionOutcome.Undetermined
            },
            DecisionSource = "RuntimeHost",
            ReasonCode = diagnosticCode,
            ExecutionTimeMs = (long)Math.Max(0, (completedAtUtc - startedAtUtc).TotalMilliseconds),
            DiagnosticCode = diagnosticCode,
            DiagnosticMessage = diagnosticMessage,
            HasJudgmentSignal = false,
            StartedAtUtc = startedAtUtc,
            CompletedAtUtc = completedAtUtc,
            PrimaryOutputs = new Dictionary<string, object?>
            {
                ["DiagnosticMessage"] = diagnosticMessage
            },
            OutputImageBytes = sourceImageBytes,
            SourceImageBytes = sourceImageBytes
        };
    }

    private static RuntimeRunOutcome ResolveOutcome(InspectionOutcome outcome)
    {
        if (outcome.Execution == ExecutionOutcome.Cancelled)
        {
            return RuntimeRunOutcome.Canceled;
        }

        if (outcome.Execution is ExecutionOutcome.Failed or ExecutionOutcome.TimedOut ||
            outcome.Decision == DecisionOutcome.Invalid)
        {
            return RuntimeRunOutcome.Error;
        }

        return outcome.Decision switch
        {
            DecisionOutcome.Ok => RuntimeRunOutcome.Ok,
            DecisionOutcome.Ng => RuntimeRunOutcome.Ng,
            _ => RuntimeRunOutcome.Undetermined
        };
    }

    private static Dictionary<string, object?> BuildPrimaryOutputs(Dictionary<string, object> outputData)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in outputData.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (ShouldSkipPrimaryOutput(key))
            {
                continue;
            }

            if (TryNormalizeOutputValue(value, out var normalized))
            {
                result[key] = normalized;
            }
        }

        return result;
    }

    private static bool TryNormalizeOutputValue(object? value, out object? normalized)
    {
        switch (value)
        {
            case null:
                normalized = null;
                return true;
            case byte[]:
                normalized = null;
                return false;
            case string or bool or int or long or double or float or decimal:
                normalized = value;
                return true;
            case JsonElement element when element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                normalized = element.ToString();
                return true;
            case IDictionary<string, object> typedDictionary:
                normalized = typedDictionary
                    .Where(pair => TryNormalizeOutputValue(pair.Value, out _))
                    .ToDictionary(pair => pair.Key, pair =>
                    {
                        TryNormalizeOutputValue(pair.Value, out var nested);
                        return nested;
                    }, StringComparer.OrdinalIgnoreCase);
                return true;
            case IEnumerable<object?> sequence:
                var list = new List<object?>();
                foreach (var item in sequence)
                {
                    if (TryNormalizeOutputValue(item, out var nested))
                    {
                        list.Add(nested);
                    }
                }

                normalized = list;
                return true;
            default:
                normalized = value.ToString();
                return true;
        }
    }

    private static bool ShouldSkipPrimaryOutput(string key)
    {
        return key.Equals("Image", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("Scene", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("VisualScene", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("OutputScene", StringComparison.OrdinalIgnoreCase) ||
               key.Equals("ArtifactPayload", StringComparison.OrdinalIgnoreCase) ||
               key.Equals(RuntimeAssetInputKeys.RuntimeAssetContext, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[]? TryExtractOutputImage(Dictionary<string, object> outputData)
    {
        if (!outputData.TryGetValue("Image", out var outputImage) || outputImage == null)
        {
            return null;
        }

        return outputImage as byte[];
    }
}

internal interface IRuntimeResultRecordWriter : IAsyncDisposable
{
    int DroppedCount { get; }

    int PersistenceFailureCount => 0;

    ValueTask<bool> EnqueueAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken);
}

internal interface IRuntimeImageWriter : IAsyncDisposable
{
    int DroppedCount { get; }

    int PersistenceFailureCount => 0;

    bool ShouldPersist(RuntimeNormalizedResult result);

    string PlanPath(RuntimeNormalizedResult result);

    ValueTask<bool> EnqueueAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken);
}

internal sealed class RuntimePreparedWriters : IAsyncDisposable
{
    public RuntimePreparedWriters(IRuntimeResultRecordWriter resultWriter, IRuntimeImageWriter imageWriter)
    {
        ResultWriter = resultWriter;
        ImageWriter = imageWriter;
    }

    public IRuntimeResultRecordWriter ResultWriter { get; }

    public IRuntimeImageWriter ImageWriter { get; }

    public async ValueTask DisposeAsync()
    {
        Exception? firstException = null;

        try
        {
            await ResultWriter.DisposeAsync();
        }
        catch (Exception ex)
        {
            firstException = ex;
        }

        try
        {
            await ImageWriter.DisposeAsync();
        }
        catch (Exception ex) when (firstException == null)
        {
            firstException = ex;
        }

        if (firstException != null)
        {
            throw firstException;
        }
    }
}

internal static class RuntimeResultSnapshot
{
    public static RuntimeNormalizedResult Create(RuntimeNormalizedResult source, bool includeImageBytes)
    {
        return new RuntimeNormalizedResult
        {
            RunId = source.RunId,
            PackageId = source.PackageId,
            PackageName = source.PackageName,
            PackageFlowHash = source.PackageFlowHash,
            ExecutionFlowHash = source.ExecutionFlowHash,
            FlowHash = source.FlowHash,
            ProjectRevision = source.ProjectRevision,
            DecisionConfigurationHash = source.DecisionConfigurationHash,
            ExecutionSnapshotId = source.ExecutionSnapshotId,
            ExecutionRunMode = source.ExecutionRunMode,
            ImageId = source.ImageId,
            SourceImagePath = source.SourceImagePath,
            Outcome = source.Outcome,
            InspectionStatus = source.InspectionStatus,
            ExecutionOutcome = source.ExecutionOutcome,
            DecisionOutcome = source.DecisionOutcome,
            DecisionSource = source.DecisionSource,
            ReasonCode = source.ReasonCode,
            ExecutionTimeMs = source.ExecutionTimeMs,
            DiagnosticCode = source.DiagnosticCode,
            DiagnosticMessage = source.DiagnosticMessage,
            HasJudgmentSignal = source.HasJudgmentSignal,
            SavedImagePath = source.SavedImagePath,
            StartedAtUtc = source.StartedAtUtc,
            CompletedAtUtc = source.CompletedAtUtc,
            PrimaryOutputs = ClonePrimaryOutputs(source.PrimaryOutputs),
            GlobalVariableSchemaHash = source.GlobalVariableSchemaHash,
            PublicGlobalVariables = ClonePrimaryOutputs(source.PublicGlobalVariables),
            OutputImageBytes = includeImageBytes ? source.OutputImageBytes?.ToArray() : null,
            SourceImageBytes = includeImageBytes ? source.SourceImageBytes?.ToArray() : null
        };
    }

    private static Dictionary<string, object?> ClonePrimaryOutputs(Dictionary<string, object?> source)
    {
        return source.ToDictionary(
            pair => pair.Key,
            pair => CloneOutputValue(pair.Value),
            StringComparer.OrdinalIgnoreCase);
    }

    private static object? CloneOutputValue(object? value)
    {
        return value switch
        {
            null => null,
            byte[] bytes => bytes.ToArray(),
            JsonElement element => element.Clone(),
            string or bool or int or long or double or float or decimal or DateTime or DateTimeOffset or Guid => value,
            IDictionary<string, object?> dictionary => dictionary.ToDictionary(
                pair => pair.Key,
                pair => CloneOutputValue(pair.Value),
                StringComparer.OrdinalIgnoreCase),
            IEnumerable<object?> sequence => sequence.Select(CloneOutputValue).ToList(),
            _ => value
        };
    }
}

internal sealed class RuntimeResultRecordWriter : IRuntimeResultRecordWriter
{
    private readonly Channel<RuntimeNormalizedResult> _channel;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _consumerTask;
    private readonly ILogger _logger;
    private readonly TimeSpan _disposeDrainTimeout;
    private readonly RuntimeStorageRetentionManager? _retentionManager;
    private readonly RuntimeProfile? _profile;
    private readonly Action<RuntimeAlarmNotification>? _alarmCallback;
    private int _backpressureWaitCount;
    private int _droppedCount;
    private int _persistenceFailureCount;
    private int _disposeStarted;

    public RuntimeResultRecordWriter(
        string dataRoot,
        int capacity,
        ILogger logger)
        : this(dataRoot, capacity, logger, default, null)
    {
    }

    public RuntimeResultRecordWriter(
        string dataRoot,
        int capacity,
        ILogger logger,
        TimeSpan disposeDrainTimeout = default,
        Task? consumerTaskOverride = null,
        RuntimeStorageRetentionManager? retentionManager = null,
        RuntimeProfile? profile = null,
        Action<RuntimeAlarmNotification>? alarmCallback = null)
    {
        DataRoot = dataRoot;
        _logger = logger;
        _disposeDrainTimeout = disposeDrainTimeout > TimeSpan.Zero ? disposeDrainTimeout : TimeSpan.FromSeconds(10);
        _retentionManager = retentionManager;
        _profile = profile;
        _alarmCallback = alarmCallback;
        _channel = Channel.CreateBounded<RuntimeNormalizedResult>(new BoundedChannelOptions(Math.Max(1, capacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _consumerTask = consumerTaskOverride ?? Task.Run(() => ConsumeAsync(_disposeCts.Token));
    }

    public string DataRoot { get; }

    public int DroppedCount => Volatile.Read(ref _droppedCount);

    public int BackpressureWaitCount => Volatile.Read(ref _backpressureWaitCount);

    public int PersistenceFailureCount => Volatile.Read(ref _persistenceFailureCount);

    public async ValueTask<bool> EnqueueAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _disposeStarted, 0, 0) != 0)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime result record for run {RunId} because the writer is disposed.", result.RunId);
            return false;
        }

        var snapshot = RuntimeResultSnapshot.Create(result, includeImageBytes: false);
        if (_channel.Writer.TryWrite(snapshot))
        {
            return true;
        }

        var waitCount = Interlocked.Increment(ref _backpressureWaitCount);
        if (waitCount == 1 || waitCount % 100 == 0)
        {
            _logger.LogWarning(
                "Runtime result record writer is applying backpressure instead of dropping records. BackpressureWaitCount={BackpressureWaitCount}",
                waitCount);
        }

        try
        {
            await _channel.Writer.WriteAsync(snapshot, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ChannelClosedException)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime result record for run {RunId} because the writer is closed.", result.RunId);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime result record for run {RunId} because enqueue was canceled.", result.RunId);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        try
        {
            var completedTask = await Task.WhenAny(_consumerTask, Task.Delay(_disposeDrainTimeout)).ConfigureAwait(false);
            if (completedTask == _consumerTask)
            {
                await _consumerTask.ConfigureAwait(false);
            }
            else
            {
                _logger.LogWarning(
                    "Runtime result record writer dispose timed out after {Timeout}. Pending records may be dropped.",
                    _disposeDrainTimeout);
                _ = _consumerTask.ContinueWith(
                    task => _logger.LogDebug(task.Exception, "Runtime result record writer consumer faulted after timed out disposal."),
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }
        }
        finally
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (_channel.Reader.TryRead(out var result))
                {
                    try
                    {
                        var runDate = result.CompletedAtUtc.LocalDateTime.ToString("yyyyMMdd");
                        var targetDirectory = Path.Combine(DataRoot, "runs", runDate);
                        Directory.CreateDirectory(targetDirectory);
                        var targetPath = Path.Combine(targetDirectory, "runtime-results.jsonl");
                        var line = JsonSerializer.Serialize(result, RuntimeJson.StableSerializerOptions);
                        await File.AppendAllTextAsync(targetPath, line + Environment.NewLine, Encoding.UTF8, cancellationToken);
                        if (_retentionManager != null && _profile != null)
                        {
                            _retentionManager.EnforceIfDue(DataRoot, _profile, _logger, _alarmCallback);
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var failureCount = Interlocked.Increment(ref _persistenceFailureCount);
                        _logger.LogError(
                            ex,
                            "Failed to persist runtime result record for run {RunId}. PersistenceFailureCount={PersistenceFailureCount}",
                            result.RunId,
                            failureCount);
                        if (failureCount == 1 || failureCount % 10 == 0)
                        {
                            _alarmCallback?.Invoke(new RuntimeAlarmNotification(
                                "STORAGE_RESULT_WRITE_FAILED",
                                $"运行结果落盘失败（累计 {failureCount} 次）：{ex.Message}",
                                IsCritical: true,
                                OccurredAtUtc: DateTimeOffset.UtcNow,
                                Source: "RuntimeResultRecordWriter"));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

internal sealed class RuntimeImageWriter : IRuntimeImageWriter
{
    private readonly Channel<RuntimeNormalizedResult> _channel;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _consumerTask;
    private readonly RuntimeProfile _profile;
    private readonly ILogger _logger;
    private readonly TimeSpan _disposeDrainTimeout;
    private readonly RuntimeStorageRetentionManager? _retentionManager;
    private readonly Action<RuntimeAlarmNotification>? _alarmCallback;
    private int _backpressureWaitCount;
    private int _droppedCount;
    private int _persistenceFailureCount;
    private int _disposeStarted;

    public RuntimeImageWriter(
        string dataRoot,
        RuntimeProfile profile,
        ILogger logger)
        : this(dataRoot, profile, logger, default, null)
    {
    }

    public RuntimeImageWriter(
        string dataRoot,
        RuntimeProfile profile,
        ILogger logger,
        TimeSpan disposeDrainTimeout = default,
        Task? consumerTaskOverride = null,
        RuntimeStorageRetentionManager? retentionManager = null,
        Action<RuntimeAlarmNotification>? alarmCallback = null)
    {
        DataRoot = dataRoot;
        _profile = profile;
        _logger = logger;
        _disposeDrainTimeout = disposeDrainTimeout > TimeSpan.Zero ? disposeDrainTimeout : TimeSpan.FromSeconds(10);
        _retentionManager = retentionManager;
        _alarmCallback = alarmCallback;
        _channel = Channel.CreateBounded<RuntimeNormalizedResult>(new BoundedChannelOptions(Math.Max(1, profile.ImageQueueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _consumerTask = consumerTaskOverride ?? Task.Run(() => ConsumeAsync(_disposeCts.Token));
    }

    public string DataRoot { get; }

    public int DroppedCount => Volatile.Read(ref _droppedCount);

    public int BackpressureWaitCount => Volatile.Read(ref _backpressureWaitCount);

    public int PersistenceFailureCount => Volatile.Read(ref _persistenceFailureCount);

    public bool ShouldPersist(RuntimeNormalizedResult result)
    {
        return result.Outcome switch
        {
            RuntimeRunOutcome.Ok => _profile.SaveOkImages,
            RuntimeRunOutcome.Ng => _profile.SaveNgImages,
            RuntimeRunOutcome.Error => _profile.SaveErrorImages,
            _ => false
        };
    }

    public string PlanPath(RuntimeNormalizedResult result)
    {
        var runDate = result.CompletedAtUtc.LocalDateTime.ToString("yyyyMMdd");
        var outcomeFolder = result.Outcome switch
        {
            RuntimeRunOutcome.Ok => "OK",
            RuntimeRunOutcome.Ng => "NG",
            _ => "ERROR"
        };
        var extension = InspectionImageFormatDetector.GuessExtension(SelectImageBytes(result));
        return Path.Combine(
            DataRoot,
            "images",
            runDate,
            outcomeFolder,
            $"{result.ImageId}_{result.RunId}{extension}");
    }

    public async ValueTask<bool> EnqueueAsync(RuntimeNormalizedResult result, CancellationToken cancellationToken)
    {
        if (SelectImageBytes(result) == null || string.IsNullOrWhiteSpace(result.SavedImagePath))
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _disposeStarted, 0, 0) != 0)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime image write for run {RunId} because the writer is disposed.", result.RunId);
            return false;
        }

        var snapshot = RuntimeResultSnapshot.Create(result, includeImageBytes: true);
        if (_channel.Writer.TryWrite(snapshot))
        {
            return true;
        }

        var waitCount = Interlocked.Increment(ref _backpressureWaitCount);
        if (waitCount == 1 || waitCount % 100 == 0)
        {
            _logger.LogWarning(
                "Runtime image writer is applying backpressure instead of dropping configured image saves. BackpressureWaitCount={BackpressureWaitCount}",
                waitCount);
        }

        try
        {
            await _channel.Writer.WriteAsync(snapshot, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (ChannelClosedException)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime image write for run {RunId} because the writer is closed.", result.RunId);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Increment(ref _droppedCount);
            _logger.LogWarning("Dropped runtime image write for run {RunId} because enqueue was canceled.", result.RunId);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        try
        {
            var completedTask = await Task.WhenAny(_consumerTask, Task.Delay(_disposeDrainTimeout)).ConfigureAwait(false);
            if (completedTask == _consumerTask)
            {
                await _consumerTask.ConfigureAwait(false);
            }
            else
            {
                _logger.LogWarning(
                    "Runtime image writer dispose timed out after {Timeout}. Pending images may be dropped.",
                    _disposeDrainTimeout);
                _ = _consumerTask.ContinueWith(
                    task => _logger.LogDebug(task.Exception, "Runtime image writer consumer faulted after timed out disposal."),
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }
        }
        finally
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (_channel.Reader.TryRead(out var result))
                {
                    try
                    {
                        var bytes = SelectImageBytes(result);
                        if (bytes == null || bytes.Length == 0 || string.IsNullOrWhiteSpace(result.SavedImagePath))
                        {
                            continue;
                        }

                        var directory = Path.GetDirectoryName(result.SavedImagePath);
                        if (!string.IsNullOrWhiteSpace(directory))
                        {
                            Directory.CreateDirectory(directory);
                        }

                        await File.WriteAllBytesAsync(result.SavedImagePath, bytes, cancellationToken);
                        _retentionManager?.EnforceIfDue(DataRoot, _profile, _logger, _alarmCallback);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var failureCount = Interlocked.Increment(ref _persistenceFailureCount);
                        _logger.LogError(
                            ex,
                            "Failed to persist runtime image for run {RunId}. PersistenceFailureCount={PersistenceFailureCount}",
                            result.RunId,
                            failureCount);
                        if (failureCount == 1 || failureCount % 10 == 0)
                        {
                            _alarmCallback?.Invoke(new RuntimeAlarmNotification(
                                "STORAGE_IMAGE_WRITE_FAILED",
                                $"运行图像落盘失败（累计 {failureCount} 次）：{ex.Message}",
                                IsCritical: true,
                                OccurredAtUtc: DateTimeOffset.UtcNow,
                                Source: "RuntimeImageWriter"));
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static byte[]? SelectImageBytes(RuntimeNormalizedResult result)
    {
        if (result.OutputImageBytes is { Length: > 0 } outputImageBytes)
        {
            return outputImageBytes;
        }

        if (result.SourceImageBytes is { Length: > 0 } sourceImageBytes)
        {
            return sourceImageBytes;
        }

        return null;
    }

}
