// AiGenerationServiceExtensions.cs
// AI 服务注入扩展
// 提供 AI 相关服务的依赖注入扩展方法
// 作者：蘅芜君
using System.Net;
using System.Net.Sockets;
using ClearVision.Product.Core.AI.Tools;
using ClearVision.Product.Core.DTOs;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Infrastructure.AI;

using ClearVision.Product.Infrastructure.AI.Agent;
using ClearVision.Product.Infrastructure.AI.AgentRun;
using ClearVision.Product.Infrastructure.AI.Connectors;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.AI.Tools;

public static class AiGenerationServiceExtensions
{
    public static IServiceCollection AddAiFlowGeneration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // 注册 IOptions<AiGenerationOptions>（供 AiConfigStore 初始化时读取 appsettings.json 默认值）
        services.Configure<AiGenerationOptions>(
            configuration.GetSection(AiGenerationOptions.SectionName));
        services.AddOptions<AgentGenerateFlowOptions>()
            .Bind(configuration.GetSection(AgentGenerateFlowOptions.SectionName))
            .Validate(options =>
                AiAgentGenerateFlowModePolicy.IsKnownPolicy(options.Policy),
                "AI:VisionAgent:GenerateFlow:Policy must be production, developer_only, offline_evaluation, or deprecated.")
            .ValidateOnStart();
        services.Configure<VisionAgentPlanPlannerOptions>(
            configuration.GetSection(VisionAgentPlanPlannerOptions.SectionName));
        services.Configure<VisionAgentIntentRouterOptions>(
            configuration.GetSection(VisionAgentIntentRouterOptions.SectionName));
        services.Configure<VisionAgentSemanticExtractorOptions>(
            configuration.GetSection(VisionAgentSemanticExtractorOptions.SectionName));
        services.Configure<VisionAgentPlanningDeadlineOptions>(
            configuration.GetSection(VisionAgentPlanningDeadlineOptions.SectionName));

        // 注册运行时配置管理器（单例：启动时从 ai_models.json 加载，必要时从 ai_config.json 迁移）
        services.AddSingleton<AiConfigStore>();

        // 注册 HttpClient（对内网与回环地址绕过系统代理，避免局域网模型服务被宿主机代理劫持）
        services.AddHttpClient<AiApiClient>(client =>
        {
            // Request-level cancellation in AiApiClient owns per-model timeouts.
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => CreateAiHttpMessageHandler(allowAutoRedirect: true));

        services.AddHttpClient<AiUpstreamModelCatalog>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        .ConfigurePrimaryHttpMessageHandler(AiUpstreamModelCatalog.CreateHttpMessageHandler);

        // 注册核心组件
        services.AddSingleton<IOperatorKnowledgeGraphService, OperatorKnowledgeGraphService>();
        services.AddScoped<IOperatorKnowledgeRetriever, OperatorKnowledgeRetriever>();
        services.AddScoped<PromptBuilder>();
        services.AddSingleton<IConversationalFlowService, ConversationalFlowService>();
        services.AddSingleton<IFlowTemplateService, FlowTemplateService>();
        services.AddScoped<IScenarioMatcher, ScenarioMatcher>();
        services.AddScoped<IRequirementBriefExtractor, RequirementBriefExtractor>();
        services.AddScoped<IAiTurnRouter, AiTurnRouter>();
        services.AddScoped<IClarificationEngine, ClarificationEngine>();
        services.AddScoped<ITemplateConstraintValidator, TemplateConstraintValidator>();
        services.AddScoped<IAiFlowValidator, AiFlowValidator>();
        services.AddScoped<IAiFlowResponseParser, AiFlowResponseParser>();
        services.AddScoped<AutoLayoutService>();
        services.AddSingleton<AgentRunEventRedactor>();
        services.AddSingleton<AgentRunEventStore>();
        services.AddSingleton<IAgentRunEventStreamService, AgentRunEventStreamService>();
        services.AddScoped<IAgentRunEventSink, AgentRunEventSink>();
        services.AddScoped<VisionAgentPlanPromptComposer>();
        services.AddScoped<IVisionAgentPlanCompletionSource, LlmVisionAgentPlanCompletionSource>();
        services.AddScoped<IVisionAgentPlanPlannerService, VisionAgentPlanPlannerService>();
        services.AddScoped<IVisionAgentIntentRouterCompletionSource, LlmVisionAgentIntentRouterCompletionSource>();
        services.AddScoped<IVisionAgentIntentRouterService, VisionAgentIntentRouterService>();
        services.AddScoped<IVisionAgentSemanticExtractionCompletionSource, LlmVisionAgentSemanticExtractionCompletionSource>();
        services.AddScoped<IVisionAgentSemanticExtractorService, VisionAgentSemanticExtractorService>();
        services.AddScoped<IVisionAgentOperatorContractCatalog, VisionAgentOperatorContractCatalog>();
        services.AddScoped<VisionAgentPlanAnswerValidator>();
        services.AddScoped<VisionAgentPlanRequirementOverlay>();
        services.AddScoped<BuildToolRunner>();
        services.AddScoped<BuildPlanContextLoader>();
        services.AddScoped<BuildIntentResolver>();
        services.AddScoped<TemplateStrategyResolver>();
        services.AddScoped<PlanSelectionResolver>();
        services.AddScoped<OperatorPipelineSelector>();
        services.AddScoped<ParameterMappingService>();
        services.AddScoped<WorkflowDraftBuilder>();
        services.AddScoped<BuildReadinessReviewService>();
        services.AddScoped<WorkflowDiffService>();
        services.AddScoped<VisionTaskRouteContractRegistry>();
        services.AddScoped<ApplyGateResolver>();
        services.AddScoped<BuildResultAssembler>();
        services.AddScoped<IVisionAgentBuildOrchestrator, VisionAgentBuildOrchestrator>();
        services.AddScoped<IVisionAgentBuildApplicationService, VisionAgentBuildApplicationService>();
        services.AddSingleton<VisionAgentBuildProjectionDispositionResolver>();
        services.AddSingleton<IVisionAgentBuildProjectionJournal, VisionAgentBuildProjectionJournal>();
        services.AddScoped<IVisionAgentBuildTerminalProjector, VisionAgentBuildTerminalProjector>();
        services.AddScoped<IVisionAgentBuildRunService, VisionAgentBuildRunService>();
        services.AddScoped<IVisionAgentGenerateCompatibilityAdapter, VisionAgentGenerateCompatibilityAdapter>();
        services.AddHostedService<VisionAgentRunRecoveryReconciliationService>();
        services.AddHostedService<VisionAgentBuildProjectionReconciliationService>();
        services.AddScoped<IVisionAgentStationStatusReader, NoOpVisionAgentStationStatusReader>();
        services.AddScoped<RuntimePreviewArtifactStore>();
        services.AddScoped<RuntimePreviewPilotResourceCatalog>();
        services.AddSingleton<RuntimePreviewGovernanceStore>();
        services.AddSingleton<RuntimePreviewSessionStore>();
        services.AddSingleton<RuntimePreviewAuditTrail>();
        services.AddSingleton<RuntimePreviewReportArchive>();
        services.AddScoped<RuntimePreviewResourceBroker>();
        services.AddScoped<RuntimePreviewPermissionBroker>();
        services.AddScoped<RuntimePreviewResourceAllowlistResolver>();
        services.AddScoped<RuntimePreviewPilotReadinessGate>();
        services.AddScoped<RuntimePreviewSimulatedExecutionHarness>();
        services.AddScoped<RuntimePreviewGovernanceMaintenanceService>();
        services.AddScoped<RuntimePreviewDeployReadinessService>();
        services.AddScoped<RuntimePackageManifestDryRunService>();
        services.AddScoped<RuntimePreviewPackageReadinessBridge>();
        services.AddScoped<RuntimePreviewScenarioCorpusService>();
        services.AddScoped<RuntimePreviewRedactedFlowCorpusService>();
        services.AddScoped<RuntimePreviewStationProfileCatalog>();
        services.AddScoped<RuntimePreviewOperatorContractRegistry>();
        services.AddScoped<RuntimePreviewStationCompatibilityDryRunService>();
        services.AddScoped<RuntimePreviewPreReleaseReviewService>();
        services.AddScoped<RuntimePreviewScenarioEvidenceService>();
        services.AddScoped<RuntimePreviewAgentExplanationService>();
        services.AddScoped<OfflineRuntimePreviewAdapter>();
        services.AddScoped<PilotRuntimePreviewAdapter>();
        services.AddScoped<IRuntimePreviewAdapter>(sp => sp.GetRequiredService<OfflineRuntimePreviewAdapter>());
        services.AddScoped<IRuntimePreviewAdapter>(sp => sp.GetRequiredService<PilotRuntimePreviewAdapter>());
        services.AddScoped<RuntimePreviewAdapterRegistry>();
        services.AddScoped<IVisionAgentTool, OperatorCatalogTool>();
        services.AddScoped<IVisionAgentTool, OperatorSchemaTool>();
        services.AddScoped<IVisionAgentTool, OperatorKnowledgeTool>();
        services.AddScoped<IVisionAgentTool, FlowTemplateMatchTool>();
        services.AddScoped<IVisionAgentTool, FlowTemplateSkeletonTool>();
        services.AddScoped<IVisionAgentTool, CurrentFlowInspectTool>();
        services.AddScoped<IVisionAgentTool, FlowValidationTool>();
        services.AddScoped<IVisionAgentTool, DryRunFlowTool>();
        services.AddScoped<RuntimePackagePrecheckTool>();
        services.AddScoped<IVisionAgentTool>(sp => sp.GetRequiredService<RuntimePackagePrecheckTool>());
        services.AddScoped<IVisionAgentTool, RuntimePreviewSimulateMetadataSessionTool>();
        services.AddScoped<IVisionAgentTool, RuntimePreviewCaptureStubTool>();
        services.AddScoped<IVisionAgentTool, RuntimePreviewReplayStubTool>();
        services.AddScoped<IVisionAgentToolRegistry, VisionAgentToolRegistry>();
        services.AddScoped<IAiFlowGenerationService, AiFlowGenerationService>();
        services.AddScoped<IVisionAgentOrchestrator, VisionAgentOrchestrator>();
        services.AddScoped<GenerateFlowMessageHandler>();

        // Stage A: unified AI runtime pipeline
        services.AddScoped<IAiModelRegistry, AiModelRegistry>();
        services.AddScoped<IAiModelSelector, RoleAwareAiModelSelector>();
        services.AddScoped<IAiConnectorFactory, AiConnectorFactory>();
        services.AddScoped<AiGenerationOrchestrator>();

        services.AddHttpClient("LLM", client =>
        {
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => CreateAiHttpMessageHandler(allowAutoRedirect: true));

        services.AddSingleton<ILLMConfigurationStore, JsonLLMConfigurationStore>();
        services.AddSingleton<AiAuxiliaryPersistenceHealth>();
        services.AddSingleton<IPromptVersionManager>(serviceProvider =>
            new PromptVersionManager(
                baseDirectory: null,
                faultInjector: null,
                persistenceHealth: serviceProvider.GetRequiredService<AiAuxiliaryPersistenceHealth>()));
        services.AddSingleton<IAIGeneratedFlowVersionManager>(_ =>
            new AIGeneratedFlowVersionManager(baseDirectory: null, faultInjector: null));
        services.AddScoped<LLMConnectorFactory>();
        services.AddScoped<ILLMConnector, DynamicLLMConnector>();

        return services;
    }

    internal static SocketsHttpHandler CreateAiHttpMessageHandler(bool allowAutoRedirect = true) =>
        new()
        {
            AllowAutoRedirect = allowAutoRedirect,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            UseProxy = true,
            Proxy = new IntranetBypassWebProxy(HttpClient.DefaultProxy)
        };
}

internal sealed class IntranetBypassWebProxy : IWebProxy
{
    private readonly IWebProxy? _inner;

    public IntranetBypassWebProxy(IWebProxy? inner)
    {
        _inner = inner;
    }

    public ICredentials? Credentials
    {
        get => _inner?.Credentials;
        set
        {
            if (_inner != null)
            {
                _inner.Credentials = value;
            }
        }
    }

    public Uri? GetProxy(Uri destination) =>
        IsBypassed(destination) ? null : _inner?.GetProxy(destination);

    public bool IsBypassed(Uri host) =>
        IsIntranetOrLoopback(host) || (_inner?.IsBypassed(host) ?? true);

    internal static bool IsIntranetOrLoopback(Uri? uri)
    {
        if (uri == null || uri.IsLoopback)
        {
            return true;
        }

        var host = uri.IdnHost.Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        // 先判定 IP 字面量，避免公网 IPv6 字面量因不含 '.' 被误判为单标签内网主机名
        if (IPAddress.TryParse(host, out var ip))
        {
            return IsPrivateOrLoopbackIp(ip);
        }

        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
               !host.Contains('.');
    }

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            var bytes = ip.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }
}
