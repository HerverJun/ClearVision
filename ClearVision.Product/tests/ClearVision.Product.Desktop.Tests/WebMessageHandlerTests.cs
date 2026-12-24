using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Application.Security;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Contracts.Messages;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Handlers;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
[Collection(ProjectSaveCoordinatorTestCollections.ProjectSaveCoordinatorState)]
public class WebMessageHandlerTests
{
    [Fact]
    public void CreateInspectionCompletedMessage_ShouldAvoidDuplicatingRawJsonPayloads()
    {
        var projectId = Guid.NewGuid();
        var result = new InspectionResult(projectId);
        result.SetResult(InspectionStatus.OK, processingTimeMs: 42);
        result.SetOutputDataJson("{\"BlobCount\":3}");
        result.SetAnalysisDataJson("{\"Cards\":[{\"Title\":\"ok\"}]}");
        result.SetOutputImage(new byte[] { 1, 2, 3 });

        var outputData = new Dictionary<string, object> { ["BlobCount"] = 3 };
        var analysisData = new Dictionary<string, object> { ["Summary"] = "OK" };

        var message = WebMessageHandler.CreateInspectionCompletedMessage(
            result,
            projectId,
            outputData,
            analysisData);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(message));
        var root = doc.RootElement;

        root.GetProperty("messageType").GetString().Should().Be("inspectionCompleted");
        root.GetProperty("outputImage").GetString().Should().Be(Convert.ToBase64String(new byte[] { 1, 2, 3 }));
        root.GetProperty("outputData").GetProperty("BlobCount").GetInt32().Should().Be(3);
        root.GetProperty("analysisData").GetProperty("Summary").GetString().Should().Be("OK");
        root.TryGetProperty("outputDataJson", out _).Should().BeFalse();
        root.TryGetProperty("analysisDataJson", out _).Should().BeFalse();
    }

    [Fact]
    public void CreateInspectionCompletedMessage_WithImageId_ShouldOmitInlineOutputImage()
    {
        var projectId = Guid.NewGuid();
        var imageId = Guid.NewGuid();
        var result = new InspectionResult(projectId, imageId);
        result.SetResult(InspectionStatus.OK, processingTimeMs: 42);
        result.SetOutputImage(new byte[] { 1, 2, 3 });

        var message = WebMessageHandler.CreateInspectionCompletedMessage(
            result,
            projectId,
            outputData: null,
            analysisData: null);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(message));
        var root = doc.RootElement;

        root.GetProperty("imageId").GetGuid().Should().Be(imageId);
        root.GetProperty("outputImage").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void PendingWebMessageQueue_ShouldDropOldestMessagesWhenCapacityIsExceeded()
    {
        var operatorFactory = new OperatorFactory();
        using var serviceProvider = BuildServiceProvider(_ => { });
        var handler = CreateHandler(serviceProvider, operatorFactory);

        var enqueueMethod = typeof(WebMessageHandler).GetMethod(
            "TryEnqueuePendingWebMessage",
            BindingFlags.Instance | BindingFlags.NonPublic);
        enqueueMethod.Should().NotBeNull();

        for (var index = 0; index < 520; index++)
        {
            var enqueued = (bool)enqueueMethod!.Invoke(handler, [$"message-{index}", null])!;
            enqueued.Should().BeTrue();
        }

        var countField = typeof(WebMessageHandler).GetField(
            "_pendingWebMessageCount",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var droppedField = typeof(WebMessageHandler).GetField(
            "_droppedWebMessageCount",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var queueField = typeof(WebMessageHandler).GetField(
            "_pendingWebMessages",
            BindingFlags.Instance | BindingFlags.NonPublic);

        countField.Should().NotBeNull();
        droppedField.Should().NotBeNull();
        queueField.Should().NotBeNull();

        countField!.GetValue(handler).Should().Be(512);
        droppedField!.GetValue(handler).Should().Be(8L);
        var queue = queueField!.GetValue(handler).Should().BeOfType<ConcurrentQueue<PendingWebMessage>>().Subject;
        queue.Should().HaveCount(512);
        queue.First().Json.Should().Be("message-8");
        queue.Last().Json.Should().Be("message-519");
    }

    [Theory]
    [InlineData("http://app.local")]
    [InlineData("https://app.local:444")]
    [InlineData("https://app.local.evil.example")]
    [InlineData("https://localhost")]
    [InlineData("file:///index.html")]
    public async Task DispatchWebMessageAsync_WrongOrigin_ShouldRejectBeforeTokenValidation(string source)
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService(("token-a", "user-a", UserRole.Engineer.ToString()));
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.DispatchWebMessageAsync(
            CreateAuthenticatedEnvelope("planar2d:solve", "token-a", new { }),
            source);

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.Forbidden);
        await authService.DidNotReceive().GetSessionAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid-token")]
    [InlineData("logged-out-token")]
    public async Task DispatchWebMessageAsync_MissingInvalidOrLoggedOutToken_ShouldReturnAuthRequired(string token)
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService();
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.DispatchWebMessageAsync(
            CreateAuthenticatedEnvelope("planar2d:solve", token, new { }),
            WebMessageAdmissionService.TrustedOrigin);

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.AuthRequired);
        if (!string.IsNullOrEmpty(token))
        {
            GetPendingMessages(handler).Should().OnlyContain(message =>
                !message.Contains(token, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task DispatchWebMessageAsync_InsufficientPolicy_ShouldNotInvokeFilePickerBusinessHandler()
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService(("operator-token", "operator-user", UserRole.Operator.ToString()));
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.DispatchWebMessageAsync(
            CreateAuthenticatedEnvelope(
                nameof(PickFileCommand),
                "operator-token",
                new { parameterName = "modelPath", filter = "All Files|*.*" }),
            WebMessageAdmissionService.TrustedOrigin);

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.Forbidden);
        var pending = GetPendingMessages(handler);
        pending.Should().ContainSingle();
        pending.Single().Should().Contain("WebMessageRejected");
        pending.Single().Should().NotContain(nameof(FilePickedEvent));
    }

    [Fact]
    public async Task HandleAsync_ActiveCommand_ShouldNotBypassOriginTokenAdmission()
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService(("token-a", "user-a", UserRole.Engineer.ToString()));
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.HandleAsync(new WebMessage
        {
            Type = "planar2d:solve",
            Id = "alternate-entry",
            Payload = JsonSerializer.Serialize(new
            {
                bridge = new { token = "token-a", bindingId = "forged-binding", navigationEpoch = 1 }
            })
        });

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.Forbidden);
        await authService.DidNotReceive().GetSessionAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task DispatchWebMessageAsync_UnknownCommand_ShouldDefaultDenyWithoutValidatingToken()
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService(("token-a", "user-a", UserRole.Admin.ToString()));
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.DispatchWebMessageAsync(
            CreateAuthenticatedEnvelope("UnlistedDangerousCommand", "token-a", new { }),
            WebMessageAdmissionService.TrustedOrigin);

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.Forbidden);
        await authService.DidNotReceive().GetSessionAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(nameof(ExecuteOperatorCommand))]
    [InlineData(nameof(UpdateFlowCommand))]
    [InlineData(nameof(StartInspectionCommand))]
    [InlineData(nameof(StopInspectionCommand))]
    public async Task DispatchWebMessageAsync_LegacyExecutionCommands_ShouldRemainStableForbidden(string messageType)
    {
        var operatorFactory = new OperatorFactory();
        var authService = CreateAuthService(("token-a", "user-a", UserRole.Admin.ToString()));
        await using var serviceProvider = BuildServiceProvider(services => services.AddSingleton(authService));
        using var handler = CreateHandler(serviceProvider, operatorFactory);

        var response = await handler.DispatchWebMessageAsync(
            CreateAuthenticatedEnvelope(messageType, "token-a", new { }),
            WebMessageAdmissionService.TrustedOrigin);

        response.Success.Should().BeFalse();
        GetResponseCode(response).Should().Be(WebMessageErrorCodes.Forbidden);
        response.Error.Should().Be("Legacy execution WebMessage is disabled.");
        await authService.DidNotReceive().GetSessionAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task FilePickerMessageHandler_ShouldHonorMultiselect_AndEmitFilePathsArray()
    {
        var client = new RecordingWebMessageClient();
        var capturedCommands = new List<PickFileCommand>();
        var capturedEvents = client.FilePickedEvents;

        var handler = new FilePickerMessageHandler(
            client,
            NullLogger<FilePickerMessageHandler>.Instance,
            cmd =>
            {
                capturedCommands.Add(cmd);
                return Task.FromResult<(string?, string[]?, bool)>(cmd.Multiselect
                    ? (@"D:\samples\base.png", [@"D:\samples\base.png", @"D:\samples\compare.png"], false)
                    : (@"D:\samples\single.png", [@"D:\samples\single.png"], false));
            });
        var binding = new WebMessageDeliveryBinding(1, "owner-1", "client-1", 1);

        // 1. multiselect=true：原样透传 Multiselect，并返回完整 FilePaths 与首项 FilePath
        var multiPayload = JsonSerializer.Serialize(new
        {
            messageType = nameof(PickFileCommand),
            payload = new { parameterName = "aiV2SampleImage-1", filter = "Image Files|*.png", multiselect = true }
        });
        await handler.HandleAsync(multiPayload, binding);

        capturedCommands.Should().HaveCount(1);
        capturedCommands[0].Multiselect.Should().BeTrue();
        capturedEvents.Should().HaveCount(1);
        capturedEvents[0].FilePath.Should().Be(@"D:\samples\base.png");
        capturedEvents[0].FilePaths.Should().Equal(@"D:\samples\base.png", @"D:\samples\compare.png");
        capturedEvents[0].IsCancelled.Should().BeFalse();

        // 2. 未指定 multiselect 时默认保持单选，兼容既有属性面板调用方
        var singlePayload = JsonSerializer.Serialize(new
        {
            messageType = nameof(PickFileCommand),
            payload = new { parameterName = "FilePath", filter = "Image Files|*.png" }
        });
        await handler.HandleAsync(singlePayload, binding);

        capturedCommands.Should().HaveCount(2);
        capturedCommands[1].Multiselect.Should().BeFalse();
        capturedEvents[1].FilePath.Should().Be(@"D:\samples\single.png");
        capturedEvents[1].FilePaths.Should().Equal(@"D:\samples\single.png");
    }

    private static IAuthService CreateAuthService(
        params (string Token, string UserId, string Role)[] sessions)
    {
        var authService = Substitute.For<IAuthService>();
        authService.GetSessionAsync(Arg.Any<string>())
            .Returns(Task.FromResult<ClearVision.Product.Application.Services.UserSession?>(null));
        foreach (var session in sessions)
        {
            authService.GetSessionAsync(session.Token)
                .Returns(Task.FromResult<ClearVision.Product.Application.Services.UserSession?>(new()
                {
                    UserId = session.UserId,
                    Username = session.UserId,
                    Role = session.Role
                }));
        }

        return authService;
    }

    private static string CreateAuthenticatedEnvelope(
        string messageType,
        string token,
        object payload,
        string bindingId = "binding-test",
        long navigationEpoch = 1,
        string? envelopeRequestId = null) =>
        JsonSerializer.Serialize(new
        {
            messageType,
            requestId = envelopeRequestId ?? $"wm-{Guid.NewGuid():N}",
            payload,
            bridge = new
            {
                token,
                bindingId,
                navigationEpoch
            }
        });

    private static string GetResponseCode(WebMessageResponse response)
    {
        response.Data.Should().NotBeNullOrWhiteSpace();
        using var document = JsonDocument.Parse(response.Data!);
        return document.RootElement.GetProperty("code").GetString()!;
    }

    private static IReadOnlyList<string> GetPendingMessages(WebMessageHandler handler)
    {
        var queueField = typeof(WebMessageHandler).GetField(
            "_pendingWebMessages",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var queue = queueField.GetValue(handler)
            .Should()
            .BeOfType<ConcurrentQueue<PendingWebMessage>>()
            .Subject;
        return queue.Select(message => message.Json).ToList();
    }

    private static WebMessageHandler CreateHandler(ServiceProvider serviceProvider, OperatorFactory operatorFactory)
    {
        var eventStore = new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance);
        var eventBus = new InMemoryInspectionEventBus(NullLogger<InMemoryInspectionEventBus>.Instance, eventStore);

        return new WebMessageHandler(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            operatorFactory,
            eventBus,
            NullLogger<WebMessageHandler>.Instance,
            NullLoggerFactory.Instance);
    }

    private static ServiceProvider BuildServiceProvider(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure(services);
        return services.BuildServiceProvider();
    }

    private sealed class RecordingWebMessageClient : IWebMessageClient
    {
        public List<FilePickedEvent> FilePickedEvents { get; } = [];
        public void SendEvent<T>(T eventData) { }
        public void SendProgressMessage(string type, object payload) { }
        public void SendBoundEvent<T>(T eventData, WebMessageDeliveryBinding binding)
        {
            if (eventData is FilePickedEvent picked) FilePickedEvents.Add(picked);
        }
        public void SendBoundProgressMessage(string type, object payload, WebMessageDeliveryBinding binding) { }
        public void NotifyInspectionResult(ClearVision.Product.Core.Entities.InspectionResult result, Guid projectId) { }
    }
}
