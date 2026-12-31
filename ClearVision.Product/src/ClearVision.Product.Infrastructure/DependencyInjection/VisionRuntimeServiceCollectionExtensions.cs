using System;
using System.Text;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Logging;
using ClearVision.Product.Infrastructure.Metrics;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Replay;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using IConfigurationService = ClearVision.Product.Core.Interfaces.IConfigurationService;
using IImageAcquisitionService = ClearVision.Product.Application.Services.IImageAcquisitionService;

namespace ClearVision.Product.Infrastructure.DependencyInjection;

public static class VisionRuntimeServiceCollectionExtensions
{
    public const string DatabasePathConfigKey = "Database:Path";

    /// <summary>
    /// 注册共享的 Runtime 核心服务（FlowExecutionService、算子执行器、Camera 等）。
    /// Station 和 Desktop 都应调用此方法获取执行核心。
    /// </summary>
    public static IServiceCollection AddVisionRuntimeCoreServices(this IServiceCollection services)
    {
        // Register GBK/GB2312/GB18030 and legacy industrial code pages once at startup.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        services.AddScoped<FlowExecutionService>();
        services.AddScoped<IFlowExecutionEngine>(provider => provider.GetRequiredService<FlowExecutionService>());
        services.AddScoped<GovernedFlowExecutionService>();
        services.AddScoped<IFlowExecutionService>(provider => provider.GetRequiredService<GovernedFlowExecutionService>());
        services.AddScoped<IFlowDefinitionValidator>(provider => provider.GetRequiredService<GovernedFlowExecutionService>());
        services.AddScoped<IExecutionResourceAuthority>(provider =>
            new ServerExecutionResourceAuthority(provider.GetService<IConfigurationService>()));
        services.TryAddSingleton<IExecutionResourceProfileResolver>(provider =>
            new ServerExecutionResourceProfileResolver(provider.GetService<IConfigurationService>()));
        services.AddScoped<IExecutionAdmissionService, ExecutionAdmissionService>();
        services.AddOptions<HttpResourceBrokerOptions>();
        services.TryAddSingleton<IHttpResourceDnsResolver, SystemHttpResourceDnsResolver>();
        services.TryAddSingleton<IHttpResourceTransport, SecureHttpResourceTransport>();
        services.TryAddSingleton<IHttpResourceBroker, ServerHttpResourceBroker>();
        services.AddSingleton<IOperatorFactory, OperatorFactory>();
        services.AddSingleton<WorkflowLegacyScanner>();
        services.AddSingleton<WorkflowLegacyRepairService>();
        services.AddSingleton<IWorkflowArtifactQuarantineStore, WorkflowArtifactQuarantineStore>();
        services.AddSingleton<IWorkflowArtifactAdmissionGate, WorkflowArtifactAdmissionGate>();
        services.AddSingleton<ParameterRecommender>();
        services.AddSingleton<ITcpDeviceManager>(sp => new TcpDeviceManager(
            sp.GetService<IConfigurationService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TcpDeviceManager>>()));
        services.AddSingleton<ICommunicationLifecycleCoordinator, CommunicationLifecycleCoordinator>();
        services.AddHostedService<TcpStartupHostedService>();
        services.AddScoped<OperatorPreviewService>();

        services.AddSingleton<IResultOutputStorage, ResultOutputStorage>();
        services.AddSingleton<IVariableContext, VariableContext>();
        services.AddSingleton<IProjectVariableExecutionContextAccessor, ProjectVariableExecutionContextAccessor>();
        services.AddSingleton<OcrEngineProvider>();
        RegisterAllOperatorExecutors(services);

        services.AddSingleton<FlowLinter>();
        services.TryAddSingleton<ISerialPhotoelectricTriggerInputService>(NoOpSerialPhotoelectricTriggerInputService.Instance);
        services.TryAddSingleton<IFrameReplayRecorderFactory>(FrameReplayRecorderFactory.Instance);
        services.AddSingleton<ICameraManager, CameraManager>();
        services.AddSingleton<ICameraFrameStreamCoordinator, CameraFrameStreamCoordinator>();

        return services;
    }

    private static void RegisterAllOperatorExecutors(IServiceCollection services)
    {
        var rootNamespace = typeof(ImageAcquisitionOperator).Namespace!;
        var executorTypes = typeof(ImageAcquisitionOperator).Assembly
            .GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                typeof(IOperatorExecutor).IsAssignableFrom(type) &&
                type.Namespace != null &&
                (string.Equals(type.Namespace, rootNamespace, StringComparison.Ordinal) ||
                    type.Namespace.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
            .OrderBy(type => type.Name);

        foreach (var executorType in executorTypes)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IOperatorExecutor), executorType));
        }
    }

    /// <summary>
    /// 注册完整的 Studio / Desktop 服务栈。包含 Runtime 核心 + 数据库 + 仓储 + HostedService + Auth 等。
    /// 仅供 ClearVision.Product.Desktop 调用。
    /// </summary>
    public static IServiceCollection AddVisionRuntimeServices(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        if (configuration != null)
        {
            services.Configure<HttpResourceBrokerOptions>(
                configuration.GetSection(HttpResourceBrokerOptions.ConfigurationSection));
        }

        var loggerFactory = SerilogConfiguration.ConfigureSerilog();
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(loggerFactory);

        var databasePath = ResolveVisionDatabasePath(
            configuration?[DatabasePathConfigKey],
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        services.AddDbContext<VisionDbContext>(options =>
        {
            options.UseSqlite($"Data Source={databasePath}");
        });

        services.AddScoped(typeof(IRepository<>), typeof(RepositoryBase<>));
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IOperatorRepository, OperatorRepository>();
        services.AddScoped<IInspectionResultRepository, InspectionResultRepository>();
        var imageCacheQueueCapacity = ResolveConfiguredInt(
            configuration?["Performance:Persistence:ImageCacheQueueCapacity"],
            "Performance__Persistence__ImageCacheQueueCapacity",
            "CV_IMAGE_CACHE_QUEUE_CAPACITY",
            fallback: 512,
            min: 1,
            max: 100_000);
        services.AddSingleton(_ => new LruImageCacheRepository(queueCapacity: imageCacheQueueCapacity));
        services.AddSingleton<IImageCacheRepository>(sp => sp.GetRequiredService<LruImageCacheRepository>());
        services.AddHostedService(sp => sp.GetRequiredService<LruImageCacheRepository>());
        services.AddSingleton<IProjectFlowStorage, JsonFileProjectFlowStorage>();
        services.AddSingleton<IProjectAssetStorage, JsonFileProjectAssetStorage>();
        services.AddSingleton<IProjectVariableStateStore, JsonFileProjectVariableStateStore>();

        services.AddSingleton<InspectionResultBackgroundService>();
        services.AddHostedService(sp => sp.GetRequiredService<InspectionResultBackgroundService>());
        services.AddSingleton<IInspectionResultChannelWriter>(sp => sp.GetRequiredService<InspectionResultBackgroundService>());
        services.AddSingleton<IInspectionStorageFreeSpaceProvider, DriveInspectionStorageFreeSpaceProvider>();
        services.AddSingleton<InspectionImagePersistenceService>();
        services.AddSingleton<QueuedInspectionImagePersistenceService>();
        services.AddHostedService(sp => sp.GetRequiredService<QueuedInspectionImagePersistenceService>());
        services.AddSingleton<IInspectionImagePersistenceService>(sp => sp.GetRequiredService<QueuedInspectionImagePersistenceService>());
        services.AddSingleton<IInspectionResultImageResolver, InspectionResultImageResolver>();

        services.AddSingleton<ProjectVariableSessionRegistry>();
        services.AddScoped<ProjectSaveCoordinator>();
        services.AddScoped<ProjectMutationAuthority>();
        services.AddHostedService<ProjectSaveRecoveryHostedService>();

        services.AddSingleton<IInspectionRuntimeCoordinator, InspectionRuntimeCoordinator>();
        services.AddSingleton<InspectionWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<InspectionWorker>());
        services.AddSingleton<IInspectionWorker>(sp => sp.GetRequiredService<InspectionWorker>());

        services.AddSingleton<InspectionMetrics>();
        services.AddSingleton<IEventStore, InMemoryEventStore>();
        services.AddSingleton<IInspectionEventBus, InMemoryInspectionEventBus>();
        services.AddSingleton<SseHeartbeatService>();
        services.AddHostedService(sp => sp.GetRequiredService<SseHeartbeatService>());

        services.AddScoped<IPreviewMetricsAnalyzer, PreviewMetricsAnalyzer>();
        services.AddScoped<IFlowNodePreviewService, FlowNodePreviewService>();
        services.AddScoped<IAutoTuneService, AutoTuneService>();

        services.AddScoped<ProjectService>();
        services.AddSingleton<IAnalysisDataBuilder, AnalysisDataBuilder>();
        services.AddScoped<IInspectionEvidenceManifestService, InspectionEvidenceManifestService>();
        services.AddScoped<IInspectionService, InspectionService>();

        // 共享 Runtime 核心（算子注册、FlowExecutionService 等）
        services.AddVisionRuntimeCoreServices();

        services.AddScoped<IOperatorService, OperatorService>();
        services.AddScoped<IImageAcquisitionService, ImageAcquisitionService>();
        services.AddScoped<IPlanarScaleOffsetCalibrationService, PlanarScaleOffsetCalibrationService>();
        services.AddScoped<DemoProjectService>();
        services.AddSingleton<IFlowTemplateService, FlowTemplateService>();
        services.AddScoped<IResultAnalysisService, ResultAnalysisService>();

        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(ClearVision.Product.Application.Commands.Projects.CreateProjectCommand).Assembly));

        services.AddSingleton<IProjectSerializer, ProjectJsonSerializer>();
        services.AddSingleton<IResultExporter, CsvResultExporter>();
        services.AddSingleton<IConfigurationService, JsonConfigurationService>();
        services.TryAddSingleton<ICommunicationProfileService, CommunicationProfileService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<AuthService>();
        services.AddScoped<IAuthService>(sp => sp.GetRequiredService<AuthService>());
        services.AddScoped<IAuthSessionRevocationService>(sp => sp.GetRequiredService<AuthService>());
        services.AddScoped<AuthenticatedContextProjectionService>();
        services.AddScoped<UserManagementService>();

        return services;
    }

    public static string ResolveVisionDatabasePath(
        string? configuredPath,
        string baseDirectory,
        string currentDirectory,
        string localApplicationDataRoot)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var overridePath = NormalizeDatabasePath(configuredPath, baseDirectory);
            EnsureParentDirectory(overridePath);
            return overridePath;
        }

        var defaultPath = Path.GetFullPath(Path.Combine(localApplicationDataRoot, "ClearVision", "vision.db"));
        MigrateLegacyDatabaseIfNeeded(defaultPath, baseDirectory, currentDirectory);
        EnsureParentDirectory(defaultPath);
        return defaultPath;
    }

    public static string NormalizeDatabasePath(string configuredPath, string baseDirectory)
    {
        var trimmedPath = configuredPath.Trim();
        var combinedPath = Path.IsPathRooted(trimmedPath)
            ? trimmedPath
            : Path.Combine(baseDirectory, trimmedPath);

        return Path.GetFullPath(combinedPath);
    }

    public static void MigrateLegacyDatabaseIfNeeded(
        string targetPath,
        string baseDirectory,
        string currentDirectory)
    {
        if (File.Exists(targetPath))
        {
            return;
        }

        var candidates = new[]
            {
                Path.Combine(baseDirectory, "vision.db"),
                Path.Combine(currentDirectory, "vision.db")
            }
            .Select(Path.GetFullPath)
            .Where(path => !string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(File.Exists)
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Length)
            .ToList();

        if (candidates.Count == 0)
        {
            return;
        }

        EnsureParentDirectory(targetPath);
        File.Copy(candidates[0].FullName, targetPath);
    }

    private static void EnsureParentDirectory(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static int ResolveConfiguredInt(
        string? configuredValue,
        string environmentKey,
        string fallbackEnvironmentKey,
        int fallback,
        int min,
        int max)
    {
        var raw = configuredValue;
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Environment.GetEnvironmentVariable(environmentKey);
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Environment.GetEnvironmentVariable(fallbackEnvironmentKey);
        }

        return int.TryParse(raw, out var parsed)
            ? Math.Clamp(parsed, min, max)
            : fallback;
    }
}
