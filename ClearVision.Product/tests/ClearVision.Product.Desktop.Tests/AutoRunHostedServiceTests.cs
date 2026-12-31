using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class AutoRunHostedServiceTests
{
    [Fact]
    public async Task ExecuteAutoRunOnceAsync_WhenInstallationIncomplete_ShouldRecordAutoRunBlockedAndSkipStart()
    {
        var project = new Project("PendingInstall");
        var userRepo = Substitute.For<IUserRepository>();
        userRepo.IsInstallationCompletedAsync(Arg.Any<CancellationToken>()).Returns(false);
        var projectRepo = Substitute.For<IProjectRepository>();
        var inspectionService = Substitute.For<IInspectionService>();
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var configService = CreateConfigService(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                AutoRun = true,
                AutoRunProjectId = project.Id
            }
        });

        await using var provider = BuildProvider(userRepo, projectRepo, inspectionService);
        var hostedService = new AutoRunHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configService,
            coordinator,
            NullLogger<AutoRunHostedService>.Instance);

        await hostedService.ExecuteAutoRunOnceAsync(CancellationToken.None);

        var status = coordinator.GetAutoRunStatus();
        status.Should().NotBeNull();
        status!.StopReasonCode.Should().Be(RuntimeStopReasonCodes.AutoRunBlocked);
        status.AutoRunLastMessage.Should().Contain("首次安装");
        await inspectionService.DidNotReceiveWithAnyArgs().StartRealtimeInspectionAsync(default, null, null!, CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAutoRunOnceAsync_WhenAutoRunProjectIdMissing_ShouldRecordAutoRunBlockedAndSkipStart()
    {
        var userRepo = Substitute.For<IUserRepository>();
        userRepo.IsInstallationCompletedAsync(Arg.Any<CancellationToken>()).Returns(true);
        var projectRepo = Substitute.For<IProjectRepository>();
        var inspectionService = Substitute.For<IInspectionService>();
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var configService = CreateConfigService(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                AutoRun = true,
                AutoRunProjectId = null
            }
        });

        await using var provider = BuildProvider(userRepo, projectRepo, inspectionService);
        var hostedService = new AutoRunHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configService,
            coordinator,
            NullLogger<AutoRunHostedService>.Instance);

        await hostedService.ExecuteAutoRunOnceAsync(CancellationToken.None);

        var status = coordinator.GetAutoRunStatus();
        status.Should().NotBeNull();
        status!.StopReasonCode.Should().Be(RuntimeStopReasonCodes.AutoRunBlocked);
        await inspectionService.DidNotReceiveWithAnyArgs().StartRealtimeInspectionAsync(default, null, null!, CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAutoRunOnceAsync_WhenConfiguredWithAutoRunCameraId_ShouldStartRealtimeAndRecordStatus()
    {
        var project = new Project("AutoRunTarget");
        var userRepo = Substitute.For<IUserRepository>();
        userRepo.IsInstallationCompletedAsync(Arg.Any<CancellationToken>()).Returns(true);
        var projectRepo = Substitute.For<IProjectRepository>();
        projectRepo.GetByIdFreshAsync(project.Id).Returns(project);
        var inspectionService = Substitute.For<IInspectionService>();
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var configService = CreateConfigService(new AppConfig
        {
            ActiveCameraId = "cam-fallback",
            Runtime = new RuntimeConfig
            {
                AutoRun = true,
                AutoRunProjectId = project.Id,
                AutoRunCameraId = "cam-autorun"
            }
        });

        await using var provider = BuildProvider(userRepo, projectRepo, inspectionService);
        var hostedService = new AutoRunHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configService,
            coordinator,
            NullLogger<AutoRunHostedService>.Instance);

        await hostedService.ExecuteAutoRunOnceAsync(CancellationToken.None);

        await inspectionService.Received(1).StartRealtimeInspectionAsync(
            project.Id,
            "cam-autorun",
            ExecutionRequestAuthority.InternalSystem,
            Arg.Any<CancellationToken>(),
            Arg.Any<Action<InspectionResult>?>());

        var status = coordinator.GetAutoRunStatus();
        status.Should().NotBeNull();
        status!.ProjectId.Should().Be(project.Id);
        status.StopReasonCode.Should().BeNull();
        status.AutoRunLastMessage.Should().Contain(project.Name);
    }

    [Fact]
    public async Task ExecuteAutoRunOnceAsync_WhenAutoRunCameraIdBlank_ShouldFallbackToActiveCameraId()
    {
        var project = new Project("FallbackCamTarget");
        var userRepo = Substitute.For<IUserRepository>();
        userRepo.IsInstallationCompletedAsync(Arg.Any<CancellationToken>()).Returns(true);
        var projectRepo = Substitute.For<IProjectRepository>();
        projectRepo.GetByIdFreshAsync(project.Id).Returns(project);
        var inspectionService = Substitute.For<IInspectionService>();
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var configService = CreateConfigService(new AppConfig
        {
            ActiveCameraId = "cam-active",
            Runtime = new RuntimeConfig
            {
                AutoRun = true,
                AutoRunProjectId = project.Id,
                AutoRunCameraId = "  "
            }
        });

        await using var provider = BuildProvider(userRepo, projectRepo, inspectionService);
        var hostedService = new AutoRunHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configService,
            coordinator,
            NullLogger<AutoRunHostedService>.Instance);

        await hostedService.ExecuteAutoRunOnceAsync(CancellationToken.None);

        await inspectionService.Received(1).StartRealtimeInspectionAsync(
            project.Id,
            "cam-active",
            ExecutionRequestAuthority.InternalSystem,
            Arg.Any<CancellationToken>(),
            Arg.Any<Action<InspectionResult>?>());
    }

    [Fact]
    public async Task ExecuteAutoRunOnceAsync_WhenDeviceNotReadyRejected_ShouldRecordDeviceNotReadyWithoutThrowing()
    {
        var project = new Project("DeviceNotReadyTarget");
        var userRepo = Substitute.For<IUserRepository>();
        userRepo.IsInstallationCompletedAsync(Arg.Any<CancellationToken>()).Returns(true);
        var projectRepo = Substitute.For<IProjectRepository>();
        projectRepo.GetByIdFreshAsync(project.Id).Returns(project);
        var inspectionService = Substitute.For<IInspectionService>();
        inspectionService.StartRealtimeInspectionAsync(
                project.Id,
                Arg.Any<string?>(),
                ExecutionRequestAuthority.InternalSystem,
                Arg.Any<CancellationToken>(),
                Arg.Any<Action<InspectionResult>?>())
            .Returns<Task>(_ => throw new ExecutionAdmissionService.ExecutionAdmissionRejectedException(
                ExecutionAdmissionResult.Reject("ADMISSION_DEVICE_NOT_READY", "相机未连接")));
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var configService = CreateConfigService(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                AutoRun = true,
                AutoRunProjectId = project.Id,
                AutoRunCameraId = "cam-1"
            }
        });

        await using var provider = BuildProvider(userRepo, projectRepo, inspectionService);
        var hostedService = new AutoRunHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configService,
            coordinator,
            NullLogger<AutoRunHostedService>.Instance);

        await hostedService.ExecuteAutoRunOnceAsync(CancellationToken.None);

        var status = coordinator.GetAutoRunStatus();
        status.Should().NotBeNull();
        status!.StopReasonCode.Should().Be(RuntimeStopReasonCodes.DeviceNotReady);
        status.AutoRunLastMessage.Should().Contain("相机未连接");
    }

    private static ServiceProvider BuildProvider(
        IUserRepository userRepo,
        IProjectRepository projectRepo,
        IInspectionService inspectionService)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => userRepo);
        services.AddScoped(_ => projectRepo);
        services.AddScoped(_ => inspectionService);
        return services.BuildServiceProvider();
    }

    private static IConfigurationService CreateConfigService(AppConfig config)
    {
        var service = Substitute.For<IConfigurationService>();
        service.GetCurrent().Returns(config);
        return service;
    }
}
