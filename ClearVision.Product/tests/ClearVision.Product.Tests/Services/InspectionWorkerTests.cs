using System.Collections.Concurrent;
using System.Reflection;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Continuous;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Metrics;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public class InspectionWorkerTests
{
    [Fact]
    public async Task TryStartRunAsync_WhenSnapshotValidationFails_ShouldRejectBeforeStateEventOrDeviceWork()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());
        flowExecution.ValidateSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult
        {
            IsValid = false,
            Errors = ["ADMISSION_TEST_REJECTED"]
        }));
        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = Substitute.For<IInspectionRuntimeCoordinator>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            new AnalysisDataBuilder());
        var observedStateEvents = 0;
        using var subscription = bus.Subscribe<InspectionStateChangedEvent>((_, _) =>
        {
            Interlocked.Increment(ref observedStateEvents);
            return Task.CompletedTask;
        });

        var started = await worker.TryStartRunAsync(
            Guid.NewGuid(),
            CreateExecutionSnapshot(Guid.NewGuid(), new OperatorFlow("Rejected")),
            "untrusted-camera");

        started.Should().BeFalse();
        observedStateEvents.Should().Be(0);
        coordinator.DidNotReceiveWithAnyArgs().UpdateSessionStatus(default, default, default);
        await imageAcquisition.DidNotReceiveWithAnyArgs().AcquireFromCameraAsync(default!, default);
        await flowExecution.DidNotReceiveWithAnyArgs().ExecuteWithSnapshotAsync(
            default!,
            default,
            default,
            default);
    }

    [Fact]
    public async Task StopAsync_CancelsRunningTask_AndPublishesStoppedState()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => WaitForCancellationAsync(callInfo.ArgAt<CancellationToken>(3)));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var resultRepository = Substitute.For<IInspectionResultRepository>();
        var projectRepository = Substitute.For<IProjectRepository>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            resultRepository,
            projectRepository);

        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var analysisDataBuilder = new AnalysisDataBuilder();
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            analysisDataBuilder);

        var stateChanges = new ConcurrentQueue<InspectionStateChangedEvent>();
        using var subscription = bus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
        {
            stateChanges.Enqueue(evt);
            return Task.CompletedTask;
        });

        var projectId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        (await coordinator.TryStartAsync(projectId, sessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            sessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("Test")),
            null)).Should().BeTrue();

        await WaitUntilAsync(
            () => stateChanges.Any(evt => evt.NewState == "Running"),
            TimeSpan.FromSeconds(2));

        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));

        await WaitUntilAsync(
            () => stateChanges.Any(evt => evt.NewState == "Stopped"),
            TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task StopAsync_WhenStoppedEventSubscriberThrows_ShouldStillReleaseRunState()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => WaitForCancellationAsync(callInfo.ArgAt<CancellationToken>(3)));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var resultRepository = Substitute.For<IInspectionResultRepository>();
        var projectRepository = Substitute.For<IProjectRepository>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            resultRepository,
            projectRepository);

        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        var stateChanges = new ConcurrentQueue<InspectionStateChangedEvent>();
        using var captureSubscription = bus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
        {
            stateChanges.Enqueue(evt);
            return Task.CompletedTask;
        });
        using var throwingSubscription = bus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
            evt.NewState == "Stopped"
                ? Task.FromException(new InvalidOperationException("subscriber failed"))
                : Task.CompletedTask);

        var projectId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        (await coordinator.TryStartAsync(projectId, sessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            sessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("Test")),
            null)).Should().BeTrue();

        await WaitUntilAsync(
            () => stateChanges.Any(evt => evt.NewState == "Running"),
            TimeSpan.FromSeconds(2));

        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));

        (await worker.WaitForRunExitAsync(projectId, sessionId, TimeSpan.FromSeconds(2))).Should().BeTrue();
        coordinator.GetState(projectId)?.Status.Should().Be(RuntimeStatus.Stopped);
        await WaitUntilAsync(
            () => coordinator.GetState(projectId) == null,
            TimeSpan.FromSeconds(2));
        stateChanges.Should().Contain(evt => evt.NewState == "Stopped");
    }

    [Fact]
    public async Task TryStartRunAsync_ShouldRegisterRunBeforeBackgroundExecutionPublishesRunning()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => WaitForCancellationAsync(callInfo.ArgAt<CancellationToken>(3)));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var resultRepository = Substitute.For<IInspectionResultRepository>();
        var projectRepository = Substitute.For<IProjectRepository>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            resultRepository,
            projectRepository);

        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        var projectId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var runningObserved = false;
        using var runningSubscription = bus.Subscribe<InspectionStateChangedEvent>(async (evt, _) =>
        {
            if (evt.NewState != "Running")
            {
                return;
            }

            runningObserved = true;
            (await worker.WaitForRunExitAsync(projectId, sessionId, TimeSpan.FromMilliseconds(25)))
                .Should()
                .BeFalse("the run must already be registered before background execution publishes Running");
        });

        (await coordinator.TryStartAsync(projectId, sessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            sessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("Registered-Before-Running")),
            null)).Should().BeTrue();

        await WaitUntilAsync(() => runningObserved, TimeSpan.FromSeconds(2));
        (await coordinator.TryStopAsync(projectId, CancellationToken.None)).Should().BeTrue();
        (await worker.WaitForRunExitAsync(projectId, sessionId, TimeSpan.FromSeconds(2))).Should().BeTrue();
    }

    [Fact]
    public async Task WaitForRunExitAsync_WhenProjectHasReplacementSession_TreatsOriginalSessionAsExited()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo => WaitForCancellationAsync(callInfo.ArgAt<CancellationToken>(3)));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var resultRepository = Substitute.For<IInspectionResultRepository>();
        var projectRepository = Substitute.For<IProjectRepository>();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            resultRepository,
            projectRepository);

        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var analysisDataBuilder = new AnalysisDataBuilder();
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            analysisDataBuilder);

        var projectId = Guid.NewGuid();
        var firstSessionId = Guid.NewGuid();
        var secondSessionId = Guid.NewGuid();

        (await coordinator.TryStartAsync(projectId, firstSessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            firstSessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("First")),
            null)).Should().BeTrue();

        await WaitUntilAsync(
            () => coordinator.GetState(projectId)?.Status == RuntimeStatus.Running,
            TimeSpan.FromSeconds(2));

        (await coordinator.TryStopAsync(projectId, CancellationToken.None)).Should().BeTrue();
        (await worker.WaitForRunExitAsync(projectId, firstSessionId, TimeSpan.FromSeconds(2))).Should().BeTrue();

        await WaitUntilAsync(
            () => coordinator.GetState(projectId) == null,
            TimeSpan.FromSeconds(2));

        (await coordinator.TryStartAsync(projectId, secondSessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            secondSessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("Second")),
            null)).Should().BeTrue();

        await WaitUntilAsync(
            () => coordinator.GetState(projectId)?.SessionId == secondSessionId
                && coordinator.GetState(projectId)?.Status == RuntimeStatus.Running,
            TimeSpan.FromSeconds(2));

        (await worker.WaitForRunExitAsync(projectId, firstSessionId, TimeSpan.FromMilliseconds(100))).Should().BeTrue();

        (await coordinator.TryStopAsync(projectId, CancellationToken.None)).Should().BeTrue();
        (await worker.WaitForRunExitAsync(projectId, secondSessionId, TimeSpan.FromSeconds(2))).Should().BeTrue();
    }

    [Fact]
    public async Task RunWithScopeAsync_WhenRegistrySessionIsReplaced_CurrentRunKeepsOldSessionAndNextRunGetsMigratedSession()
    {
        var registry = new ProjectVariableSessionRegistry();
        var sessionId = Guid.NewGuid();
        var variableId = Guid.NewGuid();
        var flowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFlowToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ProjectVariableExecutionContext? capturedContext = null;

        var schema = CreateProjectVariableSchema(variableId, 1);
        var project = new Project("demo");
        var projectId = project.Id;
        project.UpdateGlobalVariables(schema);

        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<ProjectVariableExecutionContext>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                capturedContext = callInfo.ArgAt<ProjectVariableExecutionContext>(2);
                flowStarted.SetResult();
                await allowFlowToFinish.Task.WaitAsync(callInfo.ArgAt<CancellationToken>(4));
                return new FlowExecutionResult
                {
                    IsSuccess = true,
                    ExecutionTimeMs = 1,
                    OutputData = new Dictionary<string, object> { ["Status"] = "OK" }
                };
            });

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        resultChannelWriter.WriteAsync(Arg.Any<InspectionResult>(), Arg.Any<CancellationToken>()).Returns(ValueTask.CompletedTask);
        var resultRepository = Substitute.For<IInspectionResultRepository>();
        var projectRepository = Substitute.For<IProjectRepository>();
        projectRepository.GetByIdAsync(projectId).Returns(project);
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            resultRepository,
            projectRepository,
            projectVariableSessionRegistry: registry);

        var store = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var bus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, store);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            bus,
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        (await coordinator.TryStartAsync(projectId, sessionId, CancellationToken.None)).Should().Be(StartResult.Success);
        (await worker.TryStartRunAsync(
            sessionId,
            CreateExecutionSnapshot(projectId, new OperatorFlow("Test"), project.GlobalVariables),
            null)).Should().BeTrue();
        await flowStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        capturedContext.Should().NotBeNull();
        registry.TryPublishSchemaAndPersist(projectId, CreateProjectVariableSchema(variableId, 5), out var newSession, out var publishError)
            .Should()
            .BeTrue(publishError);

        capturedContext!.Session.SetValue(variableId, 2L, ProjectVariableUpdatedBy.VariableWrite);
        capturedContext.Session.TryGetSnapshot(variableId, out var oldSnapshot).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(oldSnapshot.Value).Should().Be(2L);

        registry.GetOrCreate(projectId, CreateProjectVariableSchema(variableId, 5)).Should().BeSameAs(newSession);
        newSession.TryGetSnapshot(variableId, out var newSnapshot).Should().BeTrue();
        ProjectVariableValueConverter.ToObject(newSnapshot.Value).Should().Be(1L);

        allowFlowToFinish.SetResult();
        (await coordinator.TryStopAsync(projectId, CancellationToken.None)).Should().BeTrue();
        (await worker.WaitForRunExitAsync(projectId, sessionId, TimeSpan.FromSeconds(10))).Should().BeTrue();
        coordinator.GetState(projectId)?.Status.Should().Be(RuntimeStatus.Stopped);
    }

    [Fact]
    public void IsFrameDrivenExecution_WithPipeDelimitedCameraSource_ShouldUseBindingTriggerMode()
    {
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(new List<CameraBindingConfig>
        {
            new()
            {
                Id = "cam-1",
                TriggerMode = "External"
            }
        });

        var services = new ServiceCollection();
        services.AddSingleton(cameraManager);
        using var serviceProvider = services.BuildServiceProvider();

        var flow = new OperatorFlow("FrameDrivenFlow");
        var acquisition = new Operator("Acquire", OperatorType.ImageAcquisition, 0, 0);
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "SourceType", "SourceType", string.Empty, "enum", "Camera|相机"));
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "CameraId", "CameraId", string.Empty, "cameraBinding", "cam-1"));
        flow.AddOperator(acquisition);

        InvokeIsFrameDrivenExecution(flow, null, serviceProvider).Should().BeTrue();
    }

    [Fact]
    public void IsBlockingSoftwareTriggerExecution_WithSerialPhotoelectricCamera_ShouldReturnTrue()
    {
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(new List<CameraBindingConfig>
        {
            new()
            {
                Id = "cam-serial",
                TriggerMode = "Software",
                SoftwareTriggerSource = "SerialPhotoelectric",
                SerialPhotoelectricPortName = "COM3"
            }
        });

        var services = new ServiceCollection();
        services.AddSingleton(cameraManager);
        using var serviceProvider = services.BuildServiceProvider();

        InvokeIsBlockingSoftwareTriggerExecution(new OperatorFlow("SerialTriggerFlow"), "cam-serial", serviceProvider)
            .Should()
            .BeTrue();
    }

    [Fact]
    public void IsBlockingSoftwareTriggerExecution_WithFlowCameraOperator_ShouldUseBindingTriggerMode()
    {
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns(new List<CameraBindingConfig>
        {
            new()
            {
                Id = "cam-flow-serial",
                TriggerMode = "Software",
                SoftwareTriggerSource = "SerialPhotoelectric",
                SerialPhotoelectricPortName = "COM5"
            }
        });

        var services = new ServiceCollection();
        services.AddSingleton(cameraManager);
        using var serviceProvider = services.BuildServiceProvider();

        var flow = new OperatorFlow("FlowCameraSerialTrigger");
        var acquisition = new Operator("Acquire", OperatorType.ImageAcquisition, 0, 0);
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "SourceType", "SourceType", string.Empty, "enum", "Camera|相机"));
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "CameraId", "CameraId", string.Empty, "cameraBinding", "cam-flow-serial"));
        flow.AddOperator(acquisition);

        InvokeIsBlockingSoftwareTriggerExecution(flow, null, serviceProvider).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteCycleAsync_WithCameraPreload_ShouldPassCancellationTokenToImageAcquisition()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object>()
            });

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var observedToken = CancellationToken.None;
        imageAcquisition.AcquireFromCameraAsync("cam-ct", Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                observedToken = callInfo.ArgAt<CancellationToken>(1);
                return Task.FromResult(new ImageDto
                {
                    Id = Guid.NewGuid(),
                    DataBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 })
                });
            });
        imageAcquisition.ReleaseImageAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            new InMemoryInspectionEventBus(
                NullLogger<InMemoryInspectionEventBus>.Instance,
                new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance)),
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        using var cts = new CancellationTokenSource();
        var result = await InvokeExecuteCycleAsync(
            worker,
            new OperatorFlow("TokenFlow"),
            "cam-ct",
            flowExecution,
            imageAcquisition,
            cts.Token);

        observedToken.Should().Be(cts.Token);
        result.Status.Should().Be(InspectionStatus.NotInspected);
        result.ErrorMessage.Should().BeNull();
        result.GetOutcome().Execution.Should().Be(ExecutionOutcome.Succeeded);
        result.GetOutcome().Decision.Should().Be(DecisionOutcome.Undetermined);
        await imageAcquisition.Received(1).AcquireFromCameraAsync("cam-ct", cts.Token);
    }

    [Fact]
    public async Task ExecuteCycleAsync_WithFileSourceFlow_ShouldSkipCameraPreload()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        Dictionary<string, object>? executedInputs = null;
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                executedInputs = callInfo.ArgAt<Dictionary<string, object>?>(1);
                return Task.FromResult(new FlowExecutionResult
                {
                    IsSuccess = true,
                    ExecutionTimeMs = 1,
                    OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
                });
            });

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var flow = new OperatorFlow("FileSourceFlow");
        var acquisition = new Operator("Acquire", OperatorType.ImageAcquisition, 0, 0);
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "SourceType", "SourceType", string.Empty, "enum", "File"));
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "FilePath", "FilePath", string.Empty, "file", @"C:\images\latest.png"));
        acquisition.AddParameter(new Parameter(Guid.NewGuid(), "CameraId", "CameraId", string.Empty, "cameraBinding", "stale-camera"));
        flow.AddOperator(acquisition);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            new InMemoryInspectionEventBus(
                NullLogger<InMemoryInspectionEventBus>.Instance,
                new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance)),
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        await InvokeExecuteCycleAsync(
            worker,
            flow,
            "cam-stale",
            flowExecution,
            imageAcquisition,
            CancellationToken.None);

        executedInputs.Should().NotBeNull();
        executedInputs!.Should().NotContainKey("Image");
        _ = imageAcquisition.DidNotReceive().AcquireFromCameraAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteCycleAsync_WithNgOutputImage_ShouldPersistResultImage()
    {
        var outputImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 5, 6, 7, 8 };
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object>
                {
                    ["JudgmentResult"] = "NG",
                    ["Image"] = outputImage
                }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var imageCache = Substitute.For<IImageCacheRepository>();
        imageCache.AddResultAsync(
                Arg.Any<byte[]>(),
                Arg.Any<string>(),
                Arg.Any<ResultImageCacheAuthority>())
            .Returns(Task.FromResult(Guid.NewGuid()));
        var imagePersistence = Substitute.For<IInspectionImagePersistenceService>();
        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            new InMemoryInspectionEventBus(
                NullLogger<InMemoryInspectionEventBus>.Instance,
                new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance)),
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            imageCache,
            new AnalysisDataBuilder(),
            imagePersistence);

        var result = await InvokeExecuteCycleAsync(
            worker,
            CreateDecisionFlow("NgOutputImageFlow", "JudgmentResult"),
            null,
            flowExecution,
            imageAcquisition,
            CancellationToken.None);

        result.Status.Should().Be(InspectionStatus.NG);
        await imagePersistence.Received(1).PersistAsync(
            Arg.Is<InspectionResult>(item =>
                item.Status == InspectionStatus.NG &&
                item.OutputImage != null &&
                item.OutputImage.SequenceEqual(outputImage)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteCycleAsync_WithMeasurementOutput_ShouldPersistAcquisitionInputImage()
    {
        var inputImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 10, 11, 12 };
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                InputImage = inputImage,
                OutputData = new Dictionary<string, object>
                {
                    ["JudgmentResult"] = "OK",
                    ["Width"] = 24,
                    ["Height"] = 16,
                    ["BlobCount"] = 2
                }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var imageCache = Substitute.For<IImageCacheRepository>();
        imageCache.AddResultAsync(
                Arg.Any<byte[]>(),
                Arg.Any<string>(),
                Arg.Any<ResultImageCacheAuthority>())
            .Returns(Task.FromResult(Guid.NewGuid()));
        var imagePersistence = Substitute.For<IInspectionImagePersistenceService>();
        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            new InMemoryInspectionEventBus(
                NullLogger<InMemoryInspectionEventBus>.Instance,
                new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance)),
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            imageCache,
            new AnalysisDataBuilder(),
            imagePersistence);

        var result = await InvokeExecuteCycleAsync(
            worker,
            CreateDecisionFlow("MeasurementOutputFlow", "JudgmentResult"),
            null,
            flowExecution,
            imageAcquisition,
            CancellationToken.None);

        result.Status.Should().Be(InspectionStatus.OK);
        result.OutputDataJson.Should().Contain("BlobCount");
        await imagePersistence.Received(1).PersistAsync(
            Arg.Is<InspectionResult>(item =>
                item.OutputImage != null &&
                item.OutputImage.SequenceEqual(inputImage)),
            Arg.Any<CancellationToken>());
        await imageCache.Received(1).AddResultAsync(
            Arg.Is<byte[]>(bytes => bytes.SequenceEqual(inputImage)),
            Arg.Any<string>(),
            Arg.Is<ResultImageCacheAuthority>(authority =>
                authority.ProjectId == result.ProjectId &&
                authority.ResultId == result.Id));
    }

    [Fact]
    public async Task ExecuteCycleAsync_WithDeepLearningDetectionList_ShouldPersistCanonicalDefects()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object>
                {
                    ["JudgmentResult"] = "NG",
                    ["DetectionList"] = new DetectionList(
                    [
                        new ClearVision.Product.Core.ValueObjects.DetectionResult(
                            "worker-wire-swap", 0.88f, 21f, 22f, 23f, 24f)
                    ])
                }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var imagePersistence = Substitute.For<IInspectionImagePersistenceService>();
        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>());

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            new InMemoryInspectionEventBus(
                NullLogger<InMemoryInspectionEventBus>.Instance,
                new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance)),
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            Substitute.For<IImageCacheRepository>(),
            new AnalysisDataBuilder(),
            imagePersistence);

        var result = await InvokeExecuteCycleAsync(
            worker,
            CreateDecisionFlow("DeepLearningDetectionListFlow", "JudgmentResult"),
            null,
            flowExecution,
            imageAcquisition,
            CancellationToken.None);

        result.Status.Should().Be(InspectionStatus.NG);
        result.Defects.Should().ContainSingle();
        result.Defects.Single().Description.Should().Be("worker-wire-swap");
        result.Defects.Single().ConfidenceScore.Should().BeApproximately(0.88, 0.0001);
        result.Defects.Single().X.Should().BeApproximately(21, 0.0001);
        await imagePersistence.Received(1).PersistAsync(Arg.Is<InspectionResult>(persisted =>
            persisted.Defects.Count == 1 &&
            persisted.Defects.Single().Description == "worker-wire-swap"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunRealtimeLoopAsync_WithDefaultRuntimeProtection_DoesNotStopAfterSixConsecutiveNg()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object>
                {
                    ["JudgmentResult"] = "NG"
                }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 0
            }
        });

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>(),
            configurationService);

        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var resultCount = 0;
        using var subscription = eventBus.Subscribe<InspectionResultEvent>((_, _) =>
        {
            if (Interlocked.Increment(ref resultCount) >= 6)
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        });

        await Task.Run(async () => await InvokeRunRealtimeLoopAsync(
            worker,
            CreateDecisionFlow("ConsecutiveNg", "JudgmentResult"),
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            configurationService,
            cts.Token)).WaitAsync(TimeSpan.FromSeconds(15));

        resultCount.Should().BeGreaterThanOrEqualTo(6);
    }

    [Fact]
    public async Task RunRealtimeLoopAsync_WhenFrameDrivenExecutionStops_ShouldReleaseIdleCameraStream()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object>
                {
                    ["JudgmentResult"] = "OK"
                }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        imageAcquisition.AcquireFromCameraAsync("cam-release", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ImageDto
            {
                Id = Guid.NewGuid(),
                DataBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 })
            }));
        imageAcquisition.ReleaseImageAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);

        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        resultChannelWriter.WriteAsync(Arg.Any<InspectionResult>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.CompletedTask);
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig());
        var streamCoordinator = Substitute.For<ICameraFrameStreamCoordinator>();
        streamCoordinator.ReleaseIdleStreamAsync("cam-release").Returns(Task.CompletedTask);

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>(),
            configurationService);

        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance),
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var subscription = eventBus.Subscribe<InspectionProgressEvent>((_, _) =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        });

        await InvokeRunRealtimeLoopAsync(
            worker,
            CreateDecisionFlow("FrameDrivenRelease", "JudgmentResult"),
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            configurationService,
            cts.Token,
            streamCoordinator,
            "cam-release").WaitAsync(TimeSpan.FromSeconds(5));

        await streamCoordinator.Received(1).ReleaseIdleStreamAsync("cam-release");
    }

    [Fact]
    public async Task ExecuteCycleAsync_ReusedSnapshot_ShouldKeepIdentityAndIgnoreLaterFlowMutation()
    {
        var sourceFlow = CreateDecisionFlow("snapshot-primary", "JudgmentResult");
        var snapshot = CreateExecutionSnapshot(Guid.NewGuid(), sourceFlow);
        sourceFlow.AddOperator(new Operator("late-mutation", OperatorType.TextSave, 0, 0));
        var observedOperatorCounts = new List<int>();
        var flowExecution = Substitute.For<IFlowExecutionService>();
        ConfigureValidSnapshotAuthority(flowExecution);
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                observedOperatorCounts.Add(call.ArgAt<ExecutionSnapshot>(0).CreateExecutionFlow().Operators.Count);
                return Task.FromResult(new FlowExecutionResult
                {
                    IsSuccess = true,
                    OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
                });
            });
        var worker = CreateCycleWorker();
        var imageAcquisition = Substitute.For<IImageAcquisitionService>();

        var first = await InvokeExecuteCycleAsync(
            worker, sourceFlow, null, flowExecution, imageAcquisition, CancellationToken.None, snapshot);
        var second = await InvokeExecuteCycleAsync(
            worker, sourceFlow, null, flowExecution, imageAcquisition, CancellationToken.None, snapshot);

        first.ExecutionSnapshotId.Should().Be(snapshot.SnapshotId);
        second.ExecutionSnapshotId.Should().Be(snapshot.SnapshotId);
        first.FlowVersionHash.Should().Be(snapshot.FlowHash);
        second.FlowVersionHash.Should().Be(snapshot.FlowHash);
        first.ProjectPersistenceRevision.Should().Be(snapshot.PersistenceRevision);
        second.ProjectPersistenceRevision.Should().Be(snapshot.PersistenceRevision);
        observedOperatorCounts.Should().OnlyContain(count => count == snapshot.CreateExecutionFlow().Operators.Count);
    }

    [Fact]
    public async Task ExecuteCycleAsync_ShadowCandidate_ShouldUseSameInputAndKeepBaselineProductionResult()
    {
        var projectId = Guid.NewGuid();
        var primaryFlow = CreateDecisionFlow("shadow-primary", "JudgmentResult");
        var candidateFlow = CreateDecisionFlow("shadow-candidate", "JudgmentResult");
        var primarySnapshot = CreateExecutionSnapshot(
            projectId,
            primaryFlow,
            externalCameraBindingId: "cam-shadow");
        var candidateSnapshot = new ExecutionSnapshot(
            projectId,
            candidateFlow,
            persistenceRevision: 9,
            ExecutionSnapshotSource.ShadowCandidate,
            ExecutionRunMode.ShadowCandidate,
            shadowRole: ShadowExecutionRole.Candidate);
        candidateSnapshot.FlowHash.Should().NotBe(primarySnapshot.FlowHash);

        var flowExecution = Substitute.For<IFlowExecutionService>();
        ConfigureValidSnapshotAuthority(flowExecution);
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
            }));
        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        imageAcquisition.AcquireFromCameraAsync("cam-shadow", Arg.Any<CancellationToken>())
            .Returns(new ImageDto { DataBase64 = Convert.ToBase64String([1, 2, 3, 4]) });
        var persistence = Substitute.For<IInspectionImagePersistenceService>();
        var worker = CreateCycleWorker(persistence);

        var result = await InvokeExecuteCycleAsync(
            worker,
            primaryFlow,
            "cam-shadow",
            flowExecution,
            imageAcquisition,
            CancellationToken.None,
            primarySnapshot,
            candidateSnapshot,
            ContinuousInspectionMode.Shadow);

        result.ExecutionSnapshotId.Should().Be(primarySnapshot.SnapshotId);
        result.Status.Should().Be(InspectionStatus.OK);
        await flowExecution.Received(2).ExecuteWithSnapshotAsync(
            Arg.Any<ExecutionSnapshot>(),
            Arg.Is<Dictionary<string, object>?>(inputs => inputs != null && inputs.ContainsKey("Image")),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
        await persistence.Received(1).PersistAsync(result, Arg.Any<CancellationToken>());
        result.OutputDataJson.Should().Contain("\"Comparable\":true");
        result.OutputDataJson.Should().Contain("\"Matched\":true");
        result.OutputDataJson.Should().Contain(candidateSnapshot.SnapshotId.ToString("D"));
        result.OutputDataJson.Should().Contain("image:");
    }

    [Fact]
    public async Task ExecuteCycleAsync_ShadowWithoutCandidate_ShouldRunBaselineOnceAndPublishNoFakeComparison()
    {
        var flow = CreateDecisionFlow("shadow-disabled", "JudgmentResult");
        var snapshot = CreateExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            externalCameraBindingId: "cam-shadow");
        var flowExecution = Substitute.For<IFlowExecutionService>();
        ConfigureValidSnapshotAuthority(flowExecution);
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
            }));
        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        imageAcquisition.AcquireFromCameraAsync("cam-shadow", Arg.Any<CancellationToken>())
            .Returns(new ImageDto { DataBase64 = Convert.ToBase64String([5, 6, 7]) });
        var persistence = Substitute.For<IInspectionImagePersistenceService>();
        var worker = CreateCycleWorker(persistence);

        var result = await InvokeExecuteCycleAsync(
            worker,
            flow,
            "cam-shadow",
            flowExecution,
            imageAcquisition,
            CancellationToken.None,
            snapshot,
            mode: ContinuousInspectionMode.Shadow);

        await flowExecution.Received(1).ExecuteWithSnapshotAsync(
            Arg.Any<ExecutionSnapshot>(),
            Arg.Any<Dictionary<string, object>?>(),
            Arg.Any<bool>(),
            Arg.Any<CancellationToken>());
        await persistence.Received(1).PersistAsync(result, Arg.Any<CancellationToken>());
        result.OutputDataJson.Should().NotContain("ShadowComparison");
        result.ExecutionSnapshotId.Should().Be(snapshot.SnapshotId);
    }

    private static InspectionWorker CreateCycleWorker(
        IInspectionImagePersistenceService? persistence = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        using var provider = services.BuildServiceProvider();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(CancellationToken.None);
        return new InspectionWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IInspectionRuntimeCoordinator>(),
            Substitute.For<IInspectionEventBus>(),
            NullLogger<InspectionWorker>.Instance,
            lifetime,
            new InspectionMetrics(),
            Substitute.For<IImageCacheRepository>(),
            new AnalysisDataBuilder(),
            persistence);
    }

    private static void ConfigureValidSnapshotAuthority(IFlowExecutionService flowExecution)
    {
        flowExecution.ValidateSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
    }

    private static async Task<FlowExecutionResult> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return new FlowExecutionResult { IsSuccess = true };
    }

    private static OperatorFlow CreateDecisionFlow(string name, string outputName)
    {
        var flow = new OperatorFlow(name);
        var op = new Operator(Guid.NewGuid(), "Decision", OperatorType.ResultOutput, 0, 0);
        flow.AddOperator(op);
        return flow.BindStringDecision(op, outputName);
    }

    private static ServiceProvider BuildScopedServices(
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        IInspectionResultChannelWriter resultChannelWriter,
        IInspectionResultRepository resultRepository,
        IProjectRepository projectRepository,
        IConfigurationService? configurationService = null,
        ProjectVariableSessionRegistry? projectVariableSessionRegistry = null)
    {
        flowExecution.ValidateSnapshot(Arg.Any<ExecutionSnapshot>()).Returns(new FlowValidationResult
        {
            IsValid = true
        });
        flowExecution.ValidateSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => flowExecution);
        services.AddScoped(_ => imageAcquisition);
        services.AddScoped(_ => resultChannelWriter);
        services.AddScoped(_ => resultRepository);
        services.AddScoped(_ => projectRepository);
        if (configurationService != null)
        {
            services.AddScoped(_ => configurationService);
        }

        if (projectVariableSessionRegistry != null)
        {
            services.AddSingleton(projectVariableSessionRegistry);
        }

        return services.BuildServiceProvider();
    }

    private static ProjectGlobalVariableSchema CreateProjectVariableSchema(Guid variableId, long initialValue)
    {
        return new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = variableId,
                    Name = "counter",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = System.Text.Json.JsonSerializer.SerializeToElement(initialValue),
                    ManualWriteAllowed = true
                }
            ]
        };
    }

    private static bool InvokeIsFrameDrivenExecution(
        OperatorFlow flow,
        string? cameraId,
        IServiceProvider serviceProvider)
    {
        var method = typeof(InspectionWorker).GetMethod(
            "IsFrameDrivenExecution",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();
        return (bool)method!.Invoke(null, new object?[] { flow, cameraId, serviceProvider })!;
    }

    private static bool InvokeIsBlockingSoftwareTriggerExecution(
        OperatorFlow flow,
        string? cameraId,
        IServiceProvider serviceProvider)
    {
        var method = typeof(InspectionWorker).GetMethod(
            "IsBlockingSoftwareTriggerExecution",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Should().NotBeNull();
        return (bool)method!.Invoke(null, new object?[] { flow, cameraId, serviceProvider })!;
    }

    [Fact]
    public async Task RunRealtimeLoopAsync_WhenConsecutiveNgExceedsThreshold_ShouldStopWriteOutputAndPublishStopReason()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ValidateSnapshotAsync(Arg.Any<ExecutionSnapshot>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 1,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "NG" }
            }));

        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var stopWriter = Substitute.For<IProtectionStopOutputWriter>();
        stopWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ProtectionStopOutputResult(true, true, "OK")));
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 2,
                ProtectionStopPlcProfileId = "plc-1",
                ProtectionStopPlcAddress = "D100",
                ProtectionStopPlcValue = "1"
            }
        });

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>(),
            configurationService);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var stateEvents = new ConcurrentQueue<InspectionStateChangedEvent>();
        var resultEvents = new ConcurrentQueue<InspectionResultEvent>();
        using var sub = eventBus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
        {
            stateEvents.Enqueue(evt);
            return Task.CompletedTask;
        });
        using var resultSub = eventBus.Subscribe<InspectionResultEvent>((evt, _) =>
        {
            resultEvents.Enqueue(evt);
            return Task.CompletedTask;
        });

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        var flow = CreateDecisionFlow("NgStop", "JudgmentResult");
        var snapshot = CreateExecutionSnapshot(Guid.NewGuid(), flow);
        await coordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

        await Task.Run(async () => await InvokeRunRealtimeLoopAsync(
            worker,
            flow,
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            configurationService,
            CancellationToken.None,
            stopOutputWriter: stopWriter,
            snapshotOverride: snapshot)).WaitAsync(TimeSpan.FromSeconds(30));

        resultEvents.Count(evt => evt.Status == "NG").Should().Be(2);
        await stopWriter.Received(1).TryWriteProtectionStopAsync(
            Arg.Is<ProtectionStopOutputRequest>(req =>
                req.PlcProfileId == "plc-1" &&
                req.PlcAddress == "D100" &&
                req.StopReasonCode == RuntimeStopReasonCodes.ProtectionConsecutiveNg),
            Arg.Any<CancellationToken>());
        stateEvents.Should().Contain(evt =>
            evt.NewState == "Stopped" &&
            evt.StopReasonCode == RuntimeStopReasonCodes.ProtectionConsecutiveNg &&
            evt.ConsecutiveNgCount == 2 &&
            evt.ProtectionStopOutputStatus == ProtectionStopOutputStatuses.Succeeded);
    }

    [Theory]
    [InlineData(ProtectionStopOutputStatuses.Failed, "仅软件已停机，PLC 停机输出写入失败（点位只读）")]
    [InlineData(ProtectionStopOutputStatuses.Unknown, "保护停机 PLC 写入超时 (5000ms)，实际设备停机状态未知")]
    public async Task RunRealtimeLoopAsync_WhenProtectionStopPlcOutputNotConfirmed_ShouldSurfaceStatusInEventAndTerminalState(
        string expectedOutputStatus,
        string expectedOutputMessage)
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ValidateSnapshotAsync(Arg.Any<ExecutionSnapshot>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
        flowExecution.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 4,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "NG" }
            }));

        var stopWriter = Substitute.For<IProtectionStopOutputWriter>();
        stopWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: false,
                Message: expectedOutputMessage,
                Status: expectedOutputStatus)));

        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 1,
                ProtectionStopPlcProfileId = "plc-1",
                ProtectionStopPlcAddress = "D100",
                ProtectionStopPlcValue = "1"
            }
        });

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            Substitute.For<IImageAcquisitionService>(),
            Substitute.For<IInspectionResultChannelWriter>(),
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>(),
            configurationService);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var stateEvents = new ConcurrentQueue<InspectionStateChangedEvent>();
        using var sub = eventBus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
        {
            stateEvents.Enqueue(evt);
            return Task.CompletedTask;
        });

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        var flow = CreateDecisionFlow("NgPlcFail", "JudgmentResult");
        var snapshot = CreateExecutionSnapshot(Guid.NewGuid(), flow);
        await coordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

        await Task.Run(async () => await InvokeRunRealtimeLoopAsync(
            worker,
            flow,
            flowExecution,
            Substitute.For<IImageAcquisitionService>(),
            Substitute.For<IInspectionResultChannelWriter>(),
            configurationService,
            CancellationToken.None,
            stopOutputWriter: stopWriter,
            snapshotOverride: snapshot)).WaitAsync(TimeSpan.FromSeconds(15));

        stateEvents.Should().Contain(evt =>
            evt.NewState == "Stopped" &&
            evt.StopReasonCode == RuntimeStopReasonCodes.ProtectionConsecutiveNg &&
            evt.ProtectionStopOutputStatus == expectedOutputStatus &&
            evt.ProtectionStopOutputMessage == expectedOutputMessage &&
            evt.RecoveryAction != null &&
            evt.RecoveryAction.Contains("现场人工确认", StringComparison.Ordinal));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (coordinator.GetState(snapshot.ProjectId) != null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        var terminal = coordinator.GetLastTerminalState(snapshot.ProjectId);
        terminal.Should().NotBeNull();
        terminal!.ProtectionStopOutputStatus.Should().Be(expectedOutputStatus);
        terminal.ProtectionStopOutputMessage.Should().Be(expectedOutputMessage);
    }

    [Fact]
    public async Task RunRealtimeLoopAsync_WhenTriggerTimesOut_ShouldNotWriteErrorResultAndStopAfterMissingMaterialTimeout()
    {
        var flowExecution = Substitute.For<IFlowExecutionService>();
        flowExecution.ValidateSnapshotAsync(Arg.Any<ExecutionSnapshot>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
        var imageAcquisition = Substitute.For<IImageAcquisitionService>();
        imageAcquisition.AcquireFromCameraAsync("cam-1", Arg.Any<CancellationToken>())
            .Returns(async Task<ImageDto> (callInfo) =>
            {
                await Task.Delay(120, callInfo.Arg<CancellationToken>());
                throw new TimeoutException("trigger timeout");
            });

        var resultChannelWriter = Substitute.For<IInspectionResultChannelWriter>();
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                MissingMaterialTimeoutSeconds = 1
            }
        });

        using var serviceProvider = BuildScopedServices(
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            Substitute.For<IInspectionResultRepository>(),
            Substitute.For<IProjectRepository>(),
            configurationService);
        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var stateEvents = new List<InspectionStateChangedEvent>();
        eventBus.Subscribe<InspectionStateChangedEvent>((evt, _) =>
        {
            stateEvents.Add(evt);
            return Task.CompletedTask;
        });

        var worker = new InspectionWorker(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        var flow = CreateDecisionFlow("TriggerTimeout", "JudgmentResult");
        var snapshot = CreateExecutionSnapshot(Guid.NewGuid(), flow, externalCameraBindingId: "cam-1");
        await coordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

        await Task.Run(async () => await InvokeRunRealtimeLoopAsync(
            worker,
            flow,
            flowExecution,
            imageAcquisition,
            resultChannelWriter,
            configurationService,
            CancellationToken.None,
            cameraId: "cam-1",
            frameDrivenExecution: true,
            snapshotOverride: snapshot)).WaitAsync(TimeSpan.FromSeconds(10));

        await resultChannelWriter.DidNotReceiveWithAnyArgs().WriteAsync(default!, default);
        stateEvents.Should().Contain(evt =>
            evt.NewState == "Stopped" &&
            evt.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial &&
            evt.MissingMaterialElapsedSeconds >= 0.9);
    }

    private static async Task<InspectionResult> InvokeExecuteCycleAsync(
        InspectionWorker worker,
        OperatorFlow flow,
        string? cameraId,
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        CancellationToken cancellationToken,
        ExecutionSnapshot? executionSnapshot = null,
        ExecutionSnapshot? shadowCandidateSnapshot = null,
        ContinuousInspectionMode mode = ContinuousInspectionMode.Disabled,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        IConfigurationService? configurationService = null)
    {
        var method = typeof(InspectionWorker).GetMethod(
            "ExecuteCycleAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();
        var snapshot = executionSnapshot ?? CreateExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            externalCameraBindingId: ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow)
                ? null
                : cameraId);

        var task = (Task<InspectionResult>)method!.Invoke(
            worker,
            new object?[]
            {
                snapshot,
                shadowCandidateSnapshot,
                Guid.NewGuid(),
                cameraId,
                mode,
                streamCoordinator,
                flowExecution,
                imageAcquisition,
                configurationService,
                null,
                null,
                null,
                null,
                cancellationToken
        })!;
        return await task;
    }

    private static Task InvokeRunRealtimeLoopAsync(
        InspectionWorker worker,
        OperatorFlow flow,
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        IInspectionResultChannelWriter resultChannelWriter,
        IConfigurationService configurationService,
        CancellationToken cancellationToken,
        ICameraFrameStreamCoordinator? streamCoordinator = null,
        string? cameraId = null,
        bool frameDrivenExecution = true,
        IProtectionStopOutputWriter? stopOutputWriter = null,
        ExecutionSnapshot? snapshotOverride = null)
    {
        var method = typeof(InspectionWorker).GetMethod(
            "RunRealtimeLoopAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();
        var snapshot = snapshotOverride ?? CreateExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            externalCameraBindingId: ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow)
                ? null
                : cameraId);

        return (Task)method!.Invoke(
            worker,
            new object?[]
            {
                snapshot,
                null,
                snapshot.SessionId,
                cameraId,
                ContinuousInspectionMode.Disabled,
                streamCoordinator,
                frameDrivenExecution,
                false,
                flowExecution,
                imageAcquisition,
                resultChannelWriter,
                configurationService,
                stopOutputWriter,
                null,
                null,
                null,
                null,
                cancellationToken
            })!;
    }

    private static ExecutionSnapshot CreateExecutionSnapshot(
        Guid projectId,
        OperatorFlow flow,
        ProjectGlobalVariableSchema? globalVariables = null,
        string? externalCameraBindingId = null) =>
        new(
            projectId,
            flow,
            persistenceRevision: 7,
            ExecutionSnapshotSource.PersistedProject,
            ExecutionRunMode.FormalPrimary,
            resourceBindings: ExecutionResourceBindingManifest.Build(
                flow,
                "StoredProject",
                new Dictionary<string, string> { ["ProjectRevision"] = "7" },
                string.IsNullOrWhiteSpace(externalCameraBindingId)
                    ? null
                    : new ExecutionExternalResourceManifest(externalCameraBindingId)),
            globalVariables: globalVariables,
            externalCapabilities: string.IsNullOrWhiteSpace(externalCameraBindingId)
                ? ExecutionSideEffect.None
                : ExecutionSideEffect.DeviceRead);

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var started = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - started > timeout)
            {
                throw new TimeoutException("Condition was not met within the expected timeout.");
            }

            await Task.Delay(25);
        }
    }
}
