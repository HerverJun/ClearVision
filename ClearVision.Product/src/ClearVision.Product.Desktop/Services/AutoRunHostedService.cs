using System;
using System.Threading;
using System.Threading.Tasks;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Services;

public sealed class AutoRunHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfigurationService _configurationService;
    private readonly IInspectionRuntimeCoordinator _coordinator;
    private readonly ILogger<AutoRunHostedService> _logger;

    public AutoRunHostedService(
        IServiceScopeFactory scopeFactory,
        IConfigurationService configurationService,
        IInspectionRuntimeCoordinator coordinator,
        ILogger<AutoRunHostedService> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await ExecuteAutoRunOnceAsync(stoppingToken);
    }

    internal async Task ExecuteAutoRunOnceAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var config = _configurationService.GetCurrent();
        config.Normalize();
        var runtime = config.Runtime;
        if (runtime?.AutoRun != true)
        {
            return;
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var userRepository = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            if (!await userRepository.IsInstallationCompletedAsync(cancellationToken))
            {
                const string message = "系统尚未完成首次安装初始化，已阻止自动启动检测。";
                const string recovery = "请先完成首次安装向导并创建管理员账号后再启用或手动启动检测。";
                _coordinator.RecordAutoRunStatus(
                    runtime.AutoRunProjectId,
                    RuntimeStopReasonCodes.AutoRunBlocked,
                    message,
                    recovery);
                _logger.LogWarning("[AutoRun] {Message}", message);
                return;
            }

            if (!runtime.AutoRunProjectId.HasValue || runtime.AutoRunProjectId.Value == Guid.Empty)
            {
                const string message = "已开启开机自动运行，但未指定自动运行目标工程。";
                const string recovery = "请在系统设置 -> 运行保护中选择自动运行工程。";
                _coordinator.RecordAutoRunStatus(
                    null,
                    RuntimeStopReasonCodes.AutoRunBlocked,
                    message,
                    recovery);
                _logger.LogWarning("[AutoRun] {Message}", message);
                return;
            }

            var projectId = runtime.AutoRunProjectId.Value;
            var projectRepository = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = await projectRepository.GetByIdFreshAsync(projectId);
            if (project == null || project.IsDeleted)
            {
                var message = $"自动运行目标工程不存在或已被删除（{projectId:D}）。";
                const string recovery = "请在系统设置 -> 运行保护中重新选择有效的检测工程。";
                _coordinator.RecordAutoRunStatus(
                    projectId,
                    RuntimeStopReasonCodes.AutoRunBlocked,
                    message,
                    recovery);
                _logger.LogWarning("[AutoRun] {Message}", message);
                return;
            }

            var effectiveCameraId = !string.IsNullOrWhiteSpace(runtime.AutoRunCameraId)
                ? runtime.AutoRunCameraId.Trim()
                : (!string.IsNullOrWhiteSpace(config.ActiveCameraId) ? config.ActiveCameraId.Trim() : null);

            var inspectionService = scope.ServiceProvider.GetRequiredService<IInspectionService>();
            var webMessageHandler = scope.ServiceProvider.GetService<WebMessageHandler>();

            await inspectionService.StartRealtimeInspectionAsync(
                projectId,
                effectiveCameraId,
                ExecutionRequestAuthority.InternalSystem,
                cancellationToken,
                webMessageHandler == null
                    ? null
                    : result => webMessageHandler.NotifyInspectionResult(result, projectId));

            var successMessage = $"已自动启动工程“{project.Name}”实时检测。";
            _coordinator.RecordAutoRunStatus(projectId, null, successMessage, null);
            _logger.LogInformation(
                "[AutoRun] 自动运行已启动: ProjectId={ProjectId}, ProjectName={ProjectName}, CameraId={CameraId}",
                projectId,
                project.Name,
                effectiveCameraId ?? "(流程内)");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ExecutionAdmissionService.ExecutionAdmissionRejectedException ex)
        {
            var reasonCode = ex.Admission.Code.Contains("DEVICE", StringComparison.OrdinalIgnoreCase) ||
                             ex.Admission.Code.Contains("CAMERA", StringComparison.OrdinalIgnoreCase)
                ? RuntimeStopReasonCodes.DeviceNotReady
                : RuntimeStopReasonCodes.AutoRunBlocked;
            var message = $"开机自动运行启动失败：{ex.Admission.Message}";
            const string recovery = "请检查目标工程的相机连接、触发器状态或流程配置后手动启动。";
            _coordinator.RecordAutoRunStatus(runtime.AutoRunProjectId, reasonCode, message, recovery);
            _logger.LogWarning(ex, "[AutoRun] {Message}", message);
        }
        catch (Exception ex)
        {
            var reasonCode = ex.Message.Contains("INSPECTION_STORAGE_START_BLOCKED", StringComparison.OrdinalIgnoreCase) ||
                             ex.Message.Contains("相机", StringComparison.Ordinal) ||
                             ex.Message.Contains("Camera", StringComparison.OrdinalIgnoreCase)
                ? RuntimeStopReasonCodes.DeviceNotReady
                : RuntimeStopReasonCodes.AutoRunBlocked;
            var message = $"开机自动运行启动失败：{ex.Message}";
            const string recovery = "请检查相机连接、磁盘剩余空间与目标工程配置后手动启动。";
            _coordinator.RecordAutoRunStatus(runtime.AutoRunProjectId, reasonCode, message, recovery);
            _logger.LogError(ex, "[AutoRun] {Message}", message);
        }
    }
}
