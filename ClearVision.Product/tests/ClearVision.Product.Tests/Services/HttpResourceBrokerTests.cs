using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection(RuntimeConcurrencyCollection.Name)]
public class HttpResourceBrokerTests
{
    private static readonly IPAddress PublicAddress = IPAddress.Parse("93.184.216.34");

    [Fact]
    public async Task SendAsync_WhenSchemeIsUnsupported_ShouldRejectBeforeDnsOrHandler()
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            Request("file:///etc/passwd"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_INVALID");
        resolver.Hosts.Should().BeEmpty();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenHostIsNotServerAllowlisted_ShouldRejectBeforeDnsOrHandler()
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions { AllowedHosts = ["approved.example"] });

        var action = () => broker.SendAsync(
            Request("https://unapproved.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_HOST_NOT_ALLOWED");
        resolver.Hosts.Should().BeEmpty();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenMethodIsNotAllowed_ShouldRejectBeforeDnsOrHandler()
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/api",
                new HttpMethod("CONNECT"),
                null,
                null),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_METHOD_NOT_ALLOWED");
        resolver.Hosts.Should().BeEmpty();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenDnsContainsForbiddenAddress_ShouldRejectBeforeHandler()
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(
                [PublicAddress, IPAddress.Loopback]));
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            Request("https://mixed.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
        resolver.Hosts.Should().ContainSingle().Which.Should().Be("mixed.example");
        handler.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("64:ff9b::169.254.169.254")]
    [InlineData("64:ff9b:1::10.0.0.1")]
    [InlineData("::ffff:0:127.0.0.1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    [InlineData("2001:10::1")]
    [InlineData("2001:20::1")]
    [InlineData("2001:2::1")]
    [InlineData("192.88.99.1")]
    public async Task SendAsync_WhenDnsResolvesToTransitionOrEmbeddedRanges_ShouldHardReject(string ipLiteral)
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse(ipLiteral)]));
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions
            {
                AdditionalAllowedCidrs = ["0.0.0.0/0", "::/0"]
            });

        var action = () => broker.SendAsync(
            Request("https://transition.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task HttpCidrBlock_TryParse_WithIpv4MappedIpv6_ShouldAdjustPrefixAndRejectMalformedPrefix()
    {
        HttpCidrBlock.TryParse("::ffff:10.0.0.0/104", out var validCidr).Should().BeTrue();
        validCidr.Should().NotBeNull();
        validCidr!.Network.Should().Be(IPAddress.Parse("10.0.0.0"));
        validCidr.PrefixLength.Should().Be(8);
        validCidr.Contains(IPAddress.Parse("10.20.30.40")).Should().BeTrue();
        validCidr.Contains(IPAddress.Parse("::ffff:10.20.30.40")).Should().BeTrue();
        validCidr.Contains(IPAddress.Parse("11.0.0.1")).Should().BeFalse();

        HttpCidrBlock.TryParse("::ffff:10.20.30.40/24", out var malformedShort).Should().BeFalse();
        malformedShort.Should().BeNull();
        HttpCidrBlock.TryParse("::ffff:10.20.30.40/95", out _).Should().BeFalse();
        HttpCidrBlock.TryParse("::ffff:10.20.30.40/129", out _).Should().BeFalse();

        var invalidPolicyAction = () => HttpResourcePolicy.Create(new HttpResourceBrokerOptions
        {
            AdditionalAllowedCidrs = ["::ffff:10.20.30.40/24"]
        });
        invalidPolicyAction.Should().Throw<InvalidOperationException>();

        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("10.20.30.40")]));
        var handler = SuccessHandler("mapped-ok");
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions
            {
                AdditionalAllowedCidrs = ["::ffff:10.0.0.0/104"]
            });

        var response = await broker.SendAsync(
            Request("https://internal.example/api"),
            CancellationToken.None);

        response.IsSuccessStatusCode.Should().BeTrue();
        response.Body.Should().Be("mapped-ok");
    }

    [Fact]
    public async Task SendAsync_WhenConnectCallbackRebindsToLoopback_ShouldUnwrapBrokerExceptionFromSocketsHttpHandler()
    {
        var resolveCount = 0;
        var resolver = new FakeDnsResolver((_, _) =>
        {
            var current = Interlocked.Increment(ref resolveCount);
            IPAddress address = current == 1 ? PublicAddress : IPAddress.Loopback;
            return Task.FromResult<IReadOnlyList<IPAddress>>([address]);
        });
        var options = Options.Create(new HttpResourceBrokerOptions());
        using var transport = new SecureHttpResourceTransport(resolver, options);
        var broker = new ServerHttpResourceBroker(resolver, transport, options);

        var action = () => broker.SendAsync(
            Request("http://rebind.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
        resolver.Hosts.Should().Equal("rebind.example", "rebind.example");
    }

    [Fact]
    public async Task SendAsync_WhenTransportWrapsBrokerExceptionInAggregateException_ShouldUnwrap()
    {
        var resolver = PublicResolver();
        using var transport = new ThrowingTransport(() => new AggregateException(
            new HttpRequestException(
                "Connection rejected by callback.",
                new HttpResourceBrokerException("HTTP_DESTINATION_CIDR_FORBIDDEN", "rebound to forbidden range"))));
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
    }

    [Fact]
    public async Task SendAsync_WithParameterizedContentTypeAndGbkEncoding_ShouldEncodeRequestAndDecodeResponseAccurately()
    {
        var resolver = PublicResolver();
        byte[]? capturedBytes = null;
        string? capturedContentType = null;

        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            capturedContentType = request.Content?.Headers.ContentType?.ToString();
            capturedBytes = request.Content == null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);

            var gbk = Encoding.GetEncoding("gbk");
            var responseContent = new ByteArrayContent(gbk.GetBytes("返回中文OK"));
            responseContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain; charset=gbk");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = responseContent
            };
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        // 1. Parameterized UTF-8 Content-Type should not throw FormatException
        var utf8Response = await broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/utf8",
                HttpMethod.Post,
                "{\"msg\":\"测试\"}",
                "application/json; charset=utf-8"),
            CancellationToken.None);

        utf8Response.IsSuccessStatusCode.Should().BeTrue();
        utf8Response.Body.Should().Be("返回中文OK");
        capturedContentType.Should().Be("application/json; charset=utf-8");
        capturedBytes.Should().Equal(Encoding.UTF8.GetBytes("{\"msg\":\"测试\"}"));

        // 2. Explicit GBK ContentType should encode body using GBK bytes
        var gbkEncoding = Encoding.GetEncoding("gbk");
        var gbkResponse = await broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/gbk",
                HttpMethod.Post,
                "视觉检测OK",
                "text/plain; charset=gbk"),
            CancellationToken.None);

        gbkResponse.IsSuccessStatusCode.Should().BeTrue();
        gbkResponse.Body.Should().Be("返回中文OK");
        capturedContentType.Should().Be("text/plain; charset=gbk");
        capturedBytes.Should().Equal(gbkEncoding.GetBytes("视觉检测OK"));
        capturedBytes.Should().NotEqual(Encoding.UTF8.GetBytes("视觉检测OK"));

        // 3. Header override Content-Type with GBK charset should encode body using GBK bytes
        var overrideResponse = await broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/gbk-override",
                HttpMethod.Post,
                "工单报文",
                "application/json",
                new Dictionary<string, string>
                {
                    ["Content-Type"] = "text/plain; charset=gbk"
                }),
            CancellationToken.None);

        overrideResponse.IsSuccessStatusCode.Should().BeTrue();
        capturedContentType.Should().Be("text/plain; charset=gbk");
        capturedBytes.Should().Equal(gbkEncoding.GetBytes("工单报文"));
    }

    [Theory]
    [InlineData("not a valid content type;;;")]
    [InlineData("text/plain; charset=unknown-charset-xyz")]
    [InlineData("application/json; charset=\"\"")]
    public async Task SendAsync_WithInvalidContentType_ShouldThrowControlledBrokerException(string invalidContentType)
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/api",
                HttpMethod.Post,
                "payload",
                invalidContentType),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_CONTENT_TYPE_INVALID");
        handler.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task SendAsync_WhenReadOnlyMethodHasEmptyBody_ShouldNotAttachContent(string method)
    {
        var resolver = PublicResolver();
        HttpContent? capturedContent = new StringContent("sentinel");
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            capturedContent = request.Content;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ok")
            });
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var response = await broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/api",
                new HttpMethod(method),
                string.Empty,
                "application/json"),
            CancellationToken.None);

        response.IsSuccessStatusCode.Should().BeTrue();
        capturedContent.Should().BeNull();
    }

    [Theory]
    [InlineData("http://./")]
    [InlineData("http://.../")]
    public async Task SendAsync_WhenHostIsDotsOnly_ShouldThrowDestinationInvalid(string url)
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(Request(url), CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_INVALID");
        resolver.Hosts.Should().BeEmpty();
        handler.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("X-Test", "value\r\nX-Injected: evil")]
    [InlineData("X-Test", "value\nline2")]
    [InlineData("X-Test", "value\0nul")]
    [InlineData("Bad Header", "value")]
    [InlineData("X-Bad\r\n", "value")]
    public async Task SendAsync_WhenHeaderContainsForbiddenCharsOrInvalidToken_ShouldRejectBeforeHandler(
        string headerName,
        string headerValue)
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/api",
                HttpMethod.Get,
                null,
                null,
                new Dictionary<string, string> { [headerName] = headerValue }),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_HEADER_INVALID");
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenForbiddenHopByHopHeadersProvided_ShouldStripBeforeDispatch()
    {
        var resolver = PublicResolver();
        Dictionary<string, string>? capturedHeaders = null;
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            capturedHeaders = request.Headers.ToDictionary(
                h => h.Key,
                h => string.Join(",", h.Value),
                StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("ok")
            });
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var response = await broker.SendAsync(
            new HttpResourceRequest(
                "https://service.example/api",
                HttpMethod.Get,
                null,
                null,
                new Dictionary<string, string>
                {
                    ["Host"] = "spoof.example",
                    ["Connection"] = "keep-alive",
                    ["Keep-Alive"] = "timeout=5",
                    ["TE"] = "trailers",
                    ["Trailer"] = "Expires",
                    ["Expect"] = "100-continue",
                    ["Accept-Encoding"] = "identity",
                    ["X-Allowed"] = "ok"
                }),
            CancellationToken.None);

        response.IsSuccessStatusCode.Should().BeTrue();
        capturedHeaders.Should().NotBeNull();
        capturedHeaders!.Keys.Should().ContainSingle().Which.Should().Be("X-Allowed");
        capturedHeaders["X-Allowed"].Should().Be("ok");
    }

    [Theory]
    [InlineData(HttpStatusCode.TemporaryRedirect, "POST", "{\"secret\":1}")]
    [InlineData(HttpStatusCode.TemporaryRedirect, "GET", null)]
    [InlineData(HttpStatusCode.PermanentRedirect, "POST", "{\"secret\":1}")]
    [InlineData(HttpStatusCode.Redirect, "PUT", "{\"secret\":1}")]
    public async Task SendAsync_WhenRedirectDowngradesHttpsToHttpWith307Or308OrBody_ShouldReject(
        HttpStatusCode statusCode,
        string method,
        string? body)
    {
        var resolver = PublicResolver();
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(statusCode);
            redirect.Headers.Location = new Uri("http://next.example/downgraded");
            return Task.FromResult(redirect);
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            new HttpResourceRequest(
                "https://start.example/api",
                new HttpMethod(method),
                body,
                body == null ? null : "application/json"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_REDIRECT_DOWNGRADE_FORBIDDEN");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_WhenRedirectTargetsLoopback_ShouldRejectBeforeSecondHandlerDispatch()
    {
        var resolver = new FakeDnsResolver((host, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(
                [IPAddress.TryParse(host, out var literal) ? literal : PublicAddress]));
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.Host.Equals("start.example", StringComparison.OrdinalIgnoreCase))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("http://127.0.0.1/private");
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            Request("https://start.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
        resolver.Hosts.Should().Equal("start.example", "127.0.0.1");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_WhenEveryRedirectDestinationIsAllowed_ShouldValidateEveryHop()
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([PublicAddress]));
        var observed = new ConcurrentQueue<(string Host, string Method, string? Authorization)>();
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            observed.Enqueue((
                request.RequestUri!.Host,
                request.Method.Method,
                request.Headers.Authorization?.ToString()));
            if (request.RequestUri.Host.Equals("start.example", StringComparison.OrdinalIgnoreCase))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                redirect.Headers.Location = new Uri("https://next.example/final");
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("accepted")
            });
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions
            {
                AllowedHosts = ["start.example", "next.example"],
                AllowedPorts = [443]
            });

        var response = await broker.SendAsync(
            new HttpResourceRequest(
                "https://start.example/api",
                HttpMethod.Post,
                "payload",
                "text/plain",
                new Dictionary<string, string> { ["Authorization"] = "Bearer secret" }),
            CancellationToken.None);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Body.Should().Be("accepted");
        response.FinalUri.Should().Be(new Uri("https://next.example/final"));
        response.RedirectCount.Should().Be(1);
        resolver.Hosts.Should().Equal("start.example", "next.example");
        handler.CallCount.Should().Be(2);
        observed.Should().Equal(
            ("start.example", "POST", "Bearer secret"),
            ("next.example", "POST", (string?)null));
    }

    [Fact]
    public async Task SendAsync_WhenRedirectUsesUnapprovedPort_ShouldRejectBeforeDnsOrSecondDispatch()
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([PublicAddress]));
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://service.example:8443/internal");
            return Task.FromResult(redirect);
        });
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions { AllowedPorts = [443] });

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_PORT_NOT_ALLOWED");
        resolver.Hosts.Should().ContainSingle().Which.Should().Be("service.example");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_WhenResponseExceedsBudget_ShouldFailClosed()
    {
        var resolver = PublicResolver();
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("0123456789")
            }));
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions { MaxResponseBodyBytes = 8 });

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_RESPONSE_BODY_TOO_LARGE");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_WhenCancelledBeforeCall_ShouldNotResolveOrDispatch()
    {
        var resolver = PublicResolver();
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        resolver.Hosts.Should().BeEmpty();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenCancelledDuringDnsPreflight_ShouldNotDispatchHandler()
    {
        using var cancellation = new CancellationTokenSource();
        var resolver = new FakeDnsResolver((_, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult<IReadOnlyList<IPAddress>>([PublicAddress]);
        });
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(resolver, transport);

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        resolver.Hosts.Should().ContainSingle();
        handler.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task SendAsync_WhenPrivateCidrIsServerApproved_ShouldPreserveIndustrialHttpIo()
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("10.20.30.40")]));
        var handler = SuccessHandler("industrial-ok");
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions
            {
                AllowedHosts = ["mes.production.local"],
                AllowedPorts = [8443],
                AdditionalAllowedCidrs = ["10.20.0.0/16"]
            });

        var response = await broker.SendAsync(
            Request("https://mes.production.local:8443/report"),
            CancellationToken.None);

        response.IsSuccessStatusCode.Should().BeTrue();
        response.Body.Should().Be("industrial-ok");
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task SendAsync_WhenServerCidrIsOverbroad_ShouldStillRejectLoopback()
    {
        var resolver = new FakeDnsResolver((_, _) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Loopback]));
        var handler = SuccessHandler();
        using var transport = new HttpMessageHandlerResourceTransport(handler);
        var broker = CreateBroker(
            resolver,
            transport,
            new HttpResourceBrokerOptions { AdditionalAllowedCidrs = ["0.0.0.0/0"] });

        var action = () => broker.SendAsync(
            Request("https://service.example/api"),
            CancellationToken.None);

        var failure = await action.Should().ThrowAsync<HttpResourceBrokerException>();
        failure.Which.Code.Should().Be("HTTP_DESTINATION_CIDR_FORBIDDEN");
        handler.CallCount.Should().Be(0);
    }

    private static ServerHttpResourceBroker CreateBroker(
        IHttpResourceDnsResolver resolver,
        IHttpResourceTransport transport,
        HttpResourceBrokerOptions? options = null) =>
        new(
            resolver,
            transport,
            Options.Create(options ?? new HttpResourceBrokerOptions()));

    private static HttpResourceRequest Request(string url) =>
        new(url, HttpMethod.Get, null, null);

    private static FakeDnsResolver PublicResolver() =>
        new((_, _) => Task.FromResult<IReadOnlyList<IPAddress>>([PublicAddress]));

    private static FakeHttpMessageHandler SuccessHandler(string body = "ok") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        }));

    private sealed class FakeDnsResolver(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolveAsync)
        : IHttpResourceDnsResolver
    {
        public ConcurrentQueue<string> Hosts { get; } = new();

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(
            string host,
            CancellationToken cancellationToken)
        {
            Hosts.Enqueue(host);
            return resolveAsync(host, cancellationToken);
        }
    }

    private sealed class FakeHttpMessageHandler(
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

    private sealed class ThrowingTransport(Func<Exception> exceptionFactory) : IHttpResourceTransport
    {
        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exceptionFactory());

        public void Dispose()
        {
        }
    }
}
