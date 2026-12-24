using System.Collections.ObjectModel;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection(RuntimeConcurrencyCollection.Name)]
public class HttpRequestOperatorTests
{
    [Fact]
    public void OperatorType_ShouldBeHttpRequest()
    {
        var executor = new HttpRequestOperator(
            Substitute.For<ILogger<HttpRequestOperator>>(),
            Substitute.For<IHttpResourceBroker>());

        executor.OperatorType.Should().Be(OperatorType.HttpRequest);
    }

    [Fact]
    public void ValidateParameters_WithInvalidMethod_ShouldReturnInvalid()
    {
        var executor = CreateWithoutTransport();
        var op = new Operator("test", OperatorType.HttpRequest, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Url", "https://service.example/api", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "TRACE", "string"));

        executor.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://service.example/file")]
    [InlineData("https://user:secret@service.example/api")]
    [InlineData("http://./")]
    [InlineData("not-an-absolute-uri")]
    public void ValidateParameters_WithUnsafeDestination_ShouldReturnInvalid(string url)
    {
        var executor = CreateWithoutTransport();
        var op = new Operator("test", OperatorType.HttpRequest, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Url", url, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "GET", "string"));

        executor.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_WithDefaultEmptyUrl_ShouldReturnInvalid()
    {
        var executor = CreateWithoutTransport();
        var op = new Operator("test", OperatorType.HttpRequest, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Url", "", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", "GET", "string"));

        var validation = executor.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
    }

    [Fact]
    public void OperatorFactory_DefaultHttpRequestUrl_ShouldBeEmptyInsteadOfLocalhostPlaceholder()
    {
        var factory = new OperatorFactory();
        var op = factory.CreateOperator(OperatorType.HttpRequest, "http", 0, 0);

        op.Parameters.Single(p => p.Name == "Url").Value.Should().Be(string.Empty);
    }

    [Fact]
    public async Task ExecuteAsync_WithBrokerTransport_ShouldExposeDeclaredOutputKeysOnly()
    {
        CapturedRequest? captured = null;
        var handler = new CaptureHandler(async (request, cancellationToken) =>
        {
            captured = new CapturedRequest(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.Content == null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.ToDictionary(
                    header => header.Key,
                    header => string.Join(",", header.Value),
                    StringComparer.OrdinalIgnoreCase));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}")
            };
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);

        var op = CreateOperator("POST", "https://service.example/ingest");
        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = "{\"job\":\"demo\"}",
            ["Headers"] = new Dictionary<string, object>
            {
                ["X-Correlation-Id"] = "abc-123"
            }
        });

        result.IsSuccess.Should().BeTrue("operator returned {0}", result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        result.OutputData!.Keys.Should().BeEquivalentTo(["Response", "StatusCode", "IsSuccess"]);
        result.OutputData["StatusCode"].Should().Be(200);
        result.OutputData["IsSuccess"].Should().Be(true);
        result.OutputData["Response"].Should().Be("{\"ok\":true}");
        result.OutputData.Should().NotContainKey("IsSuccessStatusCode");
        result.OutputData.Should().NotContainKey("ResponseBody");
        captured.Should().NotBeNull();
        captured!.Method.Should().Be("POST");
        captured.Path.Should().Be("/ingest");
        captured.Body.Should().Be("{\"job\":\"demo\"}");
        captured.Headers["X-Correlation-Id"].Should().Be("abc-123");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task MethodContract_ShouldSupportPatchInMetadataValidationAndExecutionWithoutRetry()
    {
        var methodParam = typeof(HttpRequestOperator)
            .GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .Single(attr => attr.Name == "Method");
        methodParam.Options.Should().NotBeNull();
        methodParam.Options!.Should().Contain(option => option.StartsWith("PATCH|", StringComparison.Ordinal));

        CapturedRequest? captured = null;
        var handler = new CaptureHandler(async (request, cancellationToken) =>
        {
            captured = new CapturedRequest(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.Content == null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.ToDictionary(
                    header => header.Key,
                    header => string.Join(",", header.Value),
                    StringComparer.OrdinalIgnoreCase));
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("patch-failed")
            };
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);

        var op = CreateOperator("PATCH", "https://service.example/items/42", retryCount: 3, retryDelayMs: 0);
        executor.ValidateParameters(op).IsValid.Should().BeTrue();

        var result = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = "{\"state\":\"ready\"}"
        });

        result.IsSuccess.Should().BeFalse();
        captured.Should().NotBeNull();
        captured!.Method.Should().Be("PATCH");
        captured.Body.Should().Be("{\"state\":\"ready\"}");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenGetHitsDnsRebindingThroughSocketsHttpHandler_ShouldNotRetry()
    {
        var resolveCalls = 0;
        var resolver = new SequenceDnsResolver((_, _) =>
        {
            var current = Interlocked.Increment(ref resolveCalls);
            IPAddress address = current == 1
                ? IPAddress.Parse("93.184.216.34")
                : IPAddress.Loopback;
            return Task.FromResult<IReadOnlyList<IPAddress>>([address]);
        });
        var options = Options.Create(new HttpResourceBrokerOptions());
        using var transport = new SecureHttpResourceTransport(resolver, options);
        var broker = new ServerHttpResourceBroker(resolver, transport, options);
        var executor = new HttpRequestOperator(
            Substitute.For<ILogger<HttpRequestOperator>>(),
            broker);

        var op = CreateOperator("GET", "http://rebind.example/status", retryCount: 3, retryDelayMs: 0);
        var result = await executor.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("HTTP_DESTINATION_CIDR_FORBIDDEN");
        resolveCalls.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_WithCompatibleHeaderTypesAndCaseInsensitivePorts_ShouldForwardHeaders()
    {
        var observedHeaders = new List<Dictionary<string, string>>();
        var observedBodies = new List<string>();
        var handler = new CaptureHandler(async (request, cancellationToken) =>
        {
            observedHeaders.Add(request.Headers.ToDictionary(
                header => header.Key,
                header => string.Join(",", header.Value),
                StringComparer.OrdinalIgnoreCase));
            observedBodies.Add(request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ok")
            };
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);
        var op = CreateOperator("POST", "https://service.example/headers");

        // 1. Dictionary<string, string> + lowercase port names
        var r1 = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["body"] = "payload-1",
            ["headers"] = new Dictionary<string, string>
            {
                ["X-Source"] = "dict-string-string"
            }
        });
        r1.IsSuccess.Should().BeTrue(r1.ErrorMessage);

        // 2. ReadOnlyDictionary<string, string>
        var r2 = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = "payload-2",
            ["Headers"] = new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string> { ["X-Source"] = "ro-string" })
        });
        r2.IsSuccess.Should().BeTrue(r2.ErrorMessage);

        // 3. ReadOnlyDictionary<string, object>
        var r3 = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = "payload-3",
            ["Headers"] = new ReadOnlyDictionary<string, object>(
                new Dictionary<string, object> { ["X-Source"] = "ro-object", ["X-Count"] = 7 })
        });
        r3.IsSuccess.Should().BeTrue(r3.ErrorMessage);

        // 4. JsonElement (Object) + JsonValue scalar Body
        using var headerDoc = JsonDocument.Parse("{\"X-Source\":\"json-element\",\"X-Retry\":2}");
        var r4 = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = JsonValue.Create("payload-4")!,
            ["Headers"] = headerDoc.RootElement
        });
        r4.IsSuccess.Should().BeTrue(r4.ErrorMessage);

        observedBodies.Should().Equal("payload-1", "payload-2", "payload-3", "payload-4");
        observedHeaders[0]["X-Source"].Should().Be("dict-string-string");
        observedHeaders[1]["X-Source"].Should().Be("ro-string");
        observedHeaders[2]["X-Source"].Should().Be("ro-object");
        observedHeaders[2]["X-Count"].Should().Be("7");
        observedHeaders[3]["X-Source"].Should().Be("json-element");
        observedHeaders[3]["X-Retry"].Should().Be("2");
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseInsensitiveDuplicatePortKeys_ShouldFailBeforeDispatching()
    {
        var handler = new CaptureHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);
        var op = CreateOperator("POST", "https://service.example/ingest");

        var duplicateBodyResult = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Body"] = "a",
            ["body"] = "b"
        });
        duplicateBodyResult.IsSuccess.Should().BeFalse();

        var duplicateHeadersResult = await executor.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Headers"] = new Dictionary<string, string> { ["X-A"] = "1" },
            ["headers"] = new Dictionary<string, string> { ["X-B"] = "2" }
        });
        duplicateHeadersResult.IsSuccess.Should().BeFalse();

        handler.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("Url", "")]
    [InlineData("Url", "ftp://service.example/api")]
    [InlineData("Url", "https://user:secret@service.example/api")]
    [InlineData("Url", "http://./")]
    [InlineData("Method", "")]
    [InlineData("Method", "TRACE")]
    [InlineData("TimeoutMs", 999)]
    [InlineData("TimeoutMs", 60001)]
    [InlineData("TimeoutMs", "abc")]
    [InlineData("TimeoutMs", 1500.5)]
    [InlineData("RetryCount", -1)]
    [InlineData("RetryCount", 6)]
    [InlineData("RetryCount", "1.5")]
    [InlineData("RetryDelayMs", -1)]
    [InlineData("RetryDelayMs", 10001)]
    [InlineData("RetryDelayMs", "bad")]
    public async Task ExecuteAsync_WithInvalidParameters_ShouldFailStrictlyWithoutClampingOrDispatching(
        string invalidParamName,
        object invalidValue)
    {
        var handler = new CaptureHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);

        var op = new Operator("request", OperatorType.HttpRequest, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter(
            "Url",
            invalidParamName == "Url" ? invalidValue : "https://service.example/api",
            "string"));
        op.AddParameter(TestHelpers.CreateParameter(
            "Method",
            invalidParamName == "Method" ? invalidValue : "GET",
            "string"));
        op.AddParameter(TestHelpers.CreateParameter(
            "TimeoutMs",
            invalidParamName == "TimeoutMs" ? invalidValue : 10000,
            "int"));
        op.AddParameter(TestHelpers.CreateParameter(
            "RetryCount",
            invalidParamName == "RetryCount" ? invalidValue : 0,
            "int"));
        op.AddParameter(TestHelpers.CreateParameter("ContentType", "application/json", "string"));
        op.AddParameter(TestHelpers.CreateParameter(
            "RetryDelayMs",
            invalidParamName == "RetryDelayMs" ? invalidValue : 1000,
            "int"));

        executor.ValidateParameters(op).IsValid.Should().BeFalse();

        var result = await executor.ExecuteAsync(op);
        result.IsSuccess.Should().BeFalse();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WhenServerReturnsLongNon2xxBody_ShouldTruncateErrorMessageAndPreserveDiagnosticOutput()
    {
        var longBody = new string('E', 2000);
        var handler = new CaptureHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(longBody)
            }));
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);

        var op = CreateOperator("POST", "https://service.example/error");
        var result = await executor.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNull();
        result.ErrorMessage!.Should().StartWith($"HTTP 500: {new string('E', 512)}");
        result.ErrorMessage!.Should().Contain("truncated");
        result.ErrorMessage!.Length.Should().BeLessThan(650);
        result.OutputData.Should().NotBeNull();
        result.OutputData!.Keys.Should().BeEquivalentTo(["Response", "StatusCode", "IsSuccess"]);
        result.OutputData["StatusCode"].Should().Be(500);
        result.OutputData["IsSuccess"].Should().Be(false);
        result.OutputData["Response"].Should().Be(longBody);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task ExecuteFlowAsync_WithoutBodyPortValue_ShouldNotSendInjectedParameters(string method)
    {
        CapturedRequest? captured = null;
        var handler = new CaptureHandler(async (request, cancellationToken) =>
        {
            captured = new CapturedRequest(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.Content == null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.ToDictionary(
                    header => header.Key,
                    header => string.Join(",", header.Value),
                    StringComparer.OrdinalIgnoreCase));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}")
            };
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);
        var flow = new OperatorFlow("http-no-body");
        var op = CreateOperator(method, "https://service.example/no-body");
        op.AddInputPort("Body", PortDataType.String, false);
        op.AddInputPort("Headers", PortDataType.Any, false);
        op.AddOutputPort("Response", PortDataType.String);
        flow.AddOperator(op);
        using var service = new FlowExecutionService(
            [executor],
            Substitute.For<ILogger<FlowExecutionService>>(),
            Substitute.For<IVariableContext>());

        var result = await service.ExecuteFlowAsync(
            flow,
            new Dictionary<string, object>
            {
                ["Headers"] = new Dictionary<string, object> { ["X-Test"] = "header-only" }
            });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.Method.Should().Be(method);
        captured.Body.Should().BeEmpty();
        captured.Headers.Should().NotContainKey("Content-Type");
        captured.Headers["X-Test"].Should().Be("header-only");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAlreadyCancelled_ShouldNotDispatchHandler()
    {
        var handler = new CaptureHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var executor = CreateWithTransport(transport);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var action = () => executor.ExecuteAsync(
            CreateOperator("POST", "https://service.example/ingest"),
            cancellationToken: cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        handler.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("HEAD", true)]
    [InlineData("OPTIONS", true)]
    [InlineData("POST", false)]
    [InlineData("PUT", false)]
    [InlineData("DELETE", false)]
    [InlineData("PATCH", false)]
    public void AutomaticRetryPolicy_ShouldOnlyRetrySafeMethods(string method, bool expected)
    {
        var helper = typeof(HttpRequestOperator).GetMethod(
            "IsAutomaticRetryAllowed",
            BindingFlags.NonPublic | BindingFlags.Static);

        helper.Should().NotBeNull();
        var actual = (bool)helper!.Invoke(null, new object[] { method })!;
        actual.Should().Be(expected);
    }

    private static HttpRequestOperator CreateWithoutTransport() => new(
        Substitute.For<ILogger<HttpRequestOperator>>(),
        Substitute.For<IHttpResourceBroker>());

    private static HttpRequestOperator CreateWithTransport(IHttpResourceTransport transport)
    {
        var resolver = new FixedDnsResolver(IPAddress.Parse("93.184.216.34"));
        var broker = new ServerHttpResourceBroker(
            resolver,
            transport,
            Options.Create(new HttpResourceBrokerOptions()));
        return new HttpRequestOperator(
            Substitute.For<ILogger<HttpRequestOperator>>(),
            broker);
    }

    private static Operator CreateOperator(
        string method,
        string url,
        int retryCount = 0,
        int retryDelayMs = 1000)
    {
        var op = new Operator("request", OperatorType.HttpRequest, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Url", url, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", method, "string"));
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", 10000, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RetryCount", retryCount, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ContentType", "application/json", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RetryDelayMs", retryDelayMs, "int"));
        return op;
    }

    private sealed class FixedDnsResolver(params IPAddress[] addresses) : IHttpResourceDnsResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(
            string host,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<IPAddress>>(addresses);
        }
    }

    private sealed class SequenceDnsResolver(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolveAsync)
        : IHttpResourceDnsResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(
            string host,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return resolveAsync(host, cancellationToken);
        }
    }

    private sealed class CaptureHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        : HttpMessageHandler
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return sendAsync(request, cancellationToken);
        }
    }

    private sealed record CapturedRequest(
        string Method,
        string Path,
        string Body,
        Dictionary<string, string> Headers);
}
