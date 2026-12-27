// HttpRequestOperator.cs
// HTTP 请求算子 - Sprint 3 Task 3.5a
// 调用 REST API，触发 MES/AGV 等外部服务

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// HTTP 请求算子 - 调用 REST API
/// 
/// 功能：
/// - 支持 GET/POST/PUT/DELETE/PATCH
/// - 支持自定义 Headers（字典与 JSON Object）
/// - 支持文本/JSON 请求体与显式字符集编码
/// - 支持严格超时与幂等重试控制
/// 
/// 使用场景：
/// - 调用 MES API 上报检测结果
/// - 触发 AGV 搬运指令
/// - 查询外部系统数据
/// </summary>
[OperatorMeta(
    DisplayName = "HTTP 请求",
    Description = "调用外部 REST API",
    CategoryId = OperatorCategoryId.Communication,
    IconName = "http",
    Version = "2.0.0"
)]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Services/HttpResourceBroker.cs")]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[AlgorithmInfo(
    Name = "受出站资源策略管控的 RESTful HTTP 客户端请求与幂等重试",
    CoreApi = "IHttpResourceBroker.SendAsync + OperatorScalarInputHelper + CancellationTokenSource 超时链接 + 幂等方法重试控制",
    ImplementationStrategy = "对声明输入端口 Body/Headers 执行大小写不敏感原位归一化与重键冲突拦截，执行与 ValidateParameters 同源的严格参数校验（URL Scheme/主机/无凭据、Method 合法性及 TimeoutMs/RetryCount/RetryDelayMs 无静默夹紧整数范围校验），委托 IHttpResourceBroker 发送受出站安全策略约束的异步请求；仅对 GET/HEAD/OPTIONS 等幂等只读方法按 RetryCount 与 RetryDelayMs 重试，非 2xx 错误信息截断正文预览并在输出中保留 StatusCode 与 Response。",
    TimeComplexity = "O(L_req + L_resp) 序列化与报文读取，受网络 RTT 主导",
    TypicalLatency = "局域网 MES/服务通常 5~100 ms（取决于远端接口响应与重试次数）",
    SpaceComplexity = "O(L_req + L_resp)",
    SuitableUseCases = new[] { "向工厂 MES、QMS 或立体库/AGV 调度系统上报检测结果 JSON 报文。", "通过 GET 接口查询工单配方参数、条码状态或工艺校验信息。" },
    UnsuitableUseCases = new[] { "毫秒级高频硬实时控制闭环（应使用工业以太网 PLC 协议或硬件 IO）。", "大体积原始图像或视频流的直接二进制分块上传。" },
    KnownLimitations = new[] { "为防止重复提交产生业务副作用，POST、PUT、DELETE、PATCH 等非幂等方法即使配置了 RetryCount > 0 也不会自动重试。", "远端返回非 2xx HTTP 状态码（如 400/500）时算子判定为执行失败，ErrorMessage 最多包含 512 字符的响应正文预览，同时保留 StatusCode、Response 与 IsSuccess=false 输出便于诊断。" }
)]
[InputPort("Body", "请求体", PortDataType.String, IsRequired = false, Description = "可选的 HTTP 请求正文文本（如序列化后的 JSON 字符串），通常在 POST/PUT/PATCH 请求中发送。")]
[InputPort("Headers", "请求头", PortDataType.Any, IsRequired = false, Description = "可选的自定义 HTTP 请求头键值集合（支持 IDictionary/IReadOnlyDictionary 与 JsonElement Object）。")]
[OutputPort("Response", "响应内容", PortDataType.String, Description = "远端 HTTP 服务端返回的响应正文字符串。")]
[OutputPort("StatusCode", "状态码", PortDataType.Integer, Description = "远端服务返回的标准 HTTP 整型状态码（如 200、201、204）。")]
[OutputPort("IsSuccess", "是否成功", PortDataType.Boolean, Description = "HTTP 响应状态码是否处于 200~299 成功区间。")]
[OperatorParameterRule("Url", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.NetworkEndpoint, ReasonCode = "HTTP_URL_REQUIRED")]
[OperatorParam("Url", "API 地址", "string", DefaultValue = "", Description = "目标 REST 接口的完整 http:// 或 https:// 绝对地址（不得包含用户名密码等内嵌凭据）。")]
[OperatorParam("Method", "方法", "enum", DefaultValue = "POST", Options = new[] { "GET|GET请求", "POST|POST提交", "PUT|PUT更新", "DELETE|DELETE删除", "PATCH|PATCH局部更新" }, Description = "HTTP 请求动作类型；其中仅 GET/HEAD/OPTIONS 等幂等只读请求允许在失败时触发自动重试，写请求不自动重试。")]
[OperatorParam("TimeoutMs", "超时(ms)", "int", DefaultValue = 10000, Min = 1000, Max = 60000, Description = "单次 HTTP 请求尝试的超时时间（毫秒，范围 1000~60000）。")]
[OperatorParam("RetryCount", "最大重试", "int", DefaultValue = 0, Min = 0, Max = 5, Description = "GET 等幂等请求失败或超时后的最大额外重试次数（0~5）；POST/PUT/DELETE/PATCH 忽略此配置。")]
[OperatorParam("ContentType", "内容类型", "string", DefaultValue = "application/json", Description = "发送请求体时声明的 MIME 内容类型标头（例如 application/json 或 text/plain; charset=gbk）。")]
[OperatorParam("RetryDelayMs", "重试延迟(ms)", "int", DefaultValue = 1000, Min = 0, Max = 10000, Description = "相邻两次自动重试之间的异步等待间隔时间（毫秒，范围 0~10000）。")]
public class HttpRequestOperator : OperatorBase
{
    private const int DefaultTimeoutMs = 10000;
    private const int MinTimeoutMs = 1000;
    private const int MaxTimeoutMs = 60000;
    private const int DefaultRetryCount = 0;
    private const int MinRetryCount = 0;
    private const int MaxRetryCount = 5;
    private const int DefaultRetryDelayMs = 1000;
    private const int MinRetryDelayMs = 0;
    private const int MaxRetryDelayMs = 10000;
    private const int MaxErrorResponsePreviewLength = 512;

    private static readonly string[] DeclaredInputPorts = ["Body", "Headers"];
    private static readonly string[] ValidMethods = ["GET", "POST", "PUT", "DELETE", "PATCH"];

    public override OperatorType OperatorType => OperatorType.HttpRequest;

    private readonly IHttpResourceBroker _httpResourceBroker;

    public HttpRequestOperator(
        ILogger<HttpRequestOperator> logger,
        IHttpResourceBroker httpResourceBroker)
        : base(logger)
    {
        _httpResourceBroker = httpResourceBroker ?? throw new ArgumentNullException(nameof(httpResourceBroker));
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, DeclaredInputPorts, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        // 构建请求体
        string? body = null;
        if (inputs != null && inputs.TryGetValue("Body", out var bodyObj) && bodyObj != null)
        {
            body = ExtractBodyText(bodyObj);
        }

        // 构建 Headers
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (inputs != null && inputs.TryGetValue("Headers", out var headersObj) && headersObj != null)
        {
            if (!TryExtractHeaders(headersObj, out headers, out var headersError))
            {
                return OperatorExecutionOutput.Failure(headersError);
            }
        }

        var maxAttempts = IsAutomaticRetryAllowed(parameters.Method) ? parameters.RetryCount : 0;

        // 执行请求（带重试）
        for (var attempt = 0; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(parameters.TimeoutMs));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);

                var result = await ExecuteRequestAsync(
                    parameters.Url,
                    parameters.Method,
                    body,
                    parameters.ContentType,
                    headers,
                    linkedCts.Token);

                if (result.IsSuccess)
                {
                    return OperatorExecutionOutput.Success(result.OutputData);
                }

                // 如果不是最后一次尝试，等待后重试
                if (attempt < maxAttempts)
                {
                    Logger.LogWarning("[HttpRequest] 请求失败，{Delay}ms 后重试 ({Attempt}/{RetryCount})",
                        parameters.RetryDelayMs, attempt + 1, maxAttempts);
                    await DelayBeforeRetryAsync(parameters.RetryDelayMs, cancellationToken);
                }
                else
                {
                    var failure = OperatorExecutionOutput.Failure(result.ErrorMessage ?? "HTTP 请求失败");
                    failure.OutputData = result.OutputData;
                    return failure;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 超时
                if (attempt < maxAttempts)
                {
                    Logger.LogWarning("[HttpRequest] 请求超时，{Delay}ms 后重试 ({Attempt}/{RetryCount})",
                        parameters.RetryDelayMs, attempt + 1, maxAttempts);
                    await DelayBeforeRetryAsync(parameters.RetryDelayMs, cancellationToken);
                }
                else
                {
                    return OperatorExecutionOutput.Failure($"HTTP 请求超时 ({parameters.TimeoutMs}ms)");
                }
            }
            catch (HttpResourceBrokerException ex)
            {
                Logger.LogWarning(
                    "[HttpRequest] outbound resource policy rejected request: {Code}",
                    ex.Code);
                return OperatorExecutionOutput.Failure($"{ex.Code}: {ex.Message}");
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "[HttpRequest] 请求异常");

                if (attempt < maxAttempts)
                {
                    await DelayBeforeRetryAsync(parameters.RetryDelayMs, cancellationToken);
                }
                else
                {
                    return OperatorExecutionOutput.Failure($"HTTP 请求异常: {ex.Message}");
                }
            }
        }

        return OperatorExecutionOutput.Failure("HTTP 请求失败（超出重试次数）");
    }

    private static Task DelayBeforeRetryAsync(int retryDelayMs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return retryDelayMs > 0
            ? Task.Delay(retryDelayMs, cancellationToken)
            : Task.CompletedTask;
    }

    private static bool IsAutomaticRetryAllowed(string normalizedMethod)
    {
        return normalizedMethod switch
        {
            "GET" => true,
            "HEAD" => true,
            "OPTIONS" => true,
            _ => false
        };
    }

    private async Task<RequestResult> ExecuteRequestAsync(
        string url,
        string method,
        string? body,
        string contentType,
        Dictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var response = await _httpResourceBroker.SendAsync(
            new HttpResourceRequest(
                url,
                new HttpMethod(method),
                body,
                contentType,
                headers),
            cancellationToken);

        var outputData = new Dictionary<string, object>
        {
            ["Response"] = response.Body,
            ["StatusCode"] = (int)response.StatusCode,
            ["IsSuccess"] = response.IsSuccessStatusCode
        };

        if (response.IsSuccessStatusCode)
        {
            return new RequestResult { IsSuccess = true, OutputData = outputData };
        }

        return new RequestResult
        {
            IsSuccess = false,
            ErrorMessage = BuildHttpErrorMessage(response.StatusCode, response.Body),
            OutputData = outputData
        };
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private static string BuildHttpErrorMessage(HttpStatusCode statusCode, string? responseBody)
    {
        var code = (int)statusCode;
        if (string.IsNullOrEmpty(responseBody))
        {
            return $"HTTP {code}";
        }

        var sanitized = SanitizeErrorResponseBody(responseBody);
        if (sanitized.Length <= MaxErrorResponsePreviewLength)
        {
            return $"HTTP {code}: {sanitized}";
        }

        return $"HTTP {code}: {sanitized[..MaxErrorResponsePreviewLength]}... (truncated, total {responseBody.Length} chars)";
    }

    private static string SanitizeErrorResponseBody(string body)
    {
        var redacted = System.Text.RegularExpressions.Regex.Replace(
            body,
            @"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9\-._~+/]+=*",
            "$1 [REDACTED]");
        redacted = System.Text.RegularExpressions.Regex.Replace(
            redacted,
            @"(?i)(""?(?:api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|secret|password|passwd|token)""?\s*[:=]\s*""?)[^"",}\s]+",
            "$1[REDACTED]");
        return redacted;
    }

    private static string? ExtractBodyText(object rawBody) => FormatScalarOrJsonText(rawBody);

    private static bool TryExtractHeaders(
        object rawHeaders,
        out Dictionary<string, string> headers,
        out string error)
    {
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawHeaders);
        if (unwrapped is null)
        {
            return true;
        }

        switch (unwrapped)
        {
            case IEnumerable<KeyValuePair<string, string>> stringPairs when
                unwrapped is IDictionary<string, string> or IReadOnlyDictionary<string, string>:
                foreach (var (key, value) in stringPairs)
                {
                    headers[key] = value ?? string.Empty;
                }

                return true;

            case IEnumerable<KeyValuePair<string, object>> objPairs when
                unwrapped is IDictionary<string, object> or IReadOnlyDictionary<string, object>:
                foreach (var (key, value) in objPairs)
                {
                    headers[key] = FormatScalarOrJsonText(value) ?? string.Empty;
                }

                return true;

            case JsonElement element when element.ValueKind == JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    headers[property.Name] = FormatScalarOrJsonText(property.Value) ?? string.Empty;
                }

                return true;

            case JsonObject jsonObject:
                foreach (var (key, node) in jsonObject)
                {
                    headers[key] = FormatScalarOrJsonText(node) ?? string.Empty;
                }

                return true;

            default:
                error = "Headers 输入必须是键值字典或 JSON 对象。";
                return false;
        }
    }

    private static string? FormatScalarOrJsonText(object? rawValue)
    {
        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(rawValue);
        return unwrapped switch
        {
            null => null,
            string text => text,
            bool boolean => boolean ? "true" : "false",
            JsonElement element => element.GetRawText(),
            JsonNode node => node.ToJsonString(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => unwrapped.ToString()
        };
    }

    private static bool TryResolveParameters(
        Operator @operator,
        out ValidatedParameters parameters,
        out string error)
    {
        parameters = default;

        if (!TryResolveStringParam(@operator, "Url", "", out var url, out error))
        {
            return false;
        }

        url = url.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Url 不能为空";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !(uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Port is < 1 or > 65535 ||
            uri.HostNameType is not (
                UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            !IsValidNormalizedHost(uri.IdnHost))
        {
            error = "Url 必须是有效的 http/https 绝对地址，且不得包含用户凭据";
            return false;
        }

        if (!TryResolveStringParam(@operator, "Method", "POST", out var rawMethod, out error))
        {
            return false;
        }

        var normalizedMethod = OperatorEnumOptionHelper.StripLabel(rawMethod).Trim().ToUpperInvariant();
        if (!ValidMethods.Contains(normalizedMethod, StringComparer.Ordinal))
        {
            error = $"Method 必须是以下之一: {string.Join(", ", ValidMethods)}";
            return false;
        }

        if (!TryResolveStrictIntParam(@operator, "TimeoutMs", DefaultTimeoutMs, MinTimeoutMs, MaxTimeoutMs, out var timeoutMs, out error))
        {
            return false;
        }

        if (!TryResolveStrictIntParam(@operator, "RetryCount", DefaultRetryCount, MinRetryCount, MaxRetryCount, out var retryCount, out error))
        {
            return false;
        }

        if (!TryResolveStrictIntParam(@operator, "RetryDelayMs", DefaultRetryDelayMs, MinRetryDelayMs, MaxRetryDelayMs, out var retryDelayMs, out error))
        {
            return false;
        }

        if (!TryResolveStringParam(@operator, "ContentType", "application/json", out var contentType, out error))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(contentType))
        {
            contentType = "application/json";
        }

        parameters = new ValidatedParameters(
            url,
            normalizedMethod,
            contentType.Trim(),
            timeoutMs,
            retryCount,
            retryDelayMs);
        error = string.Empty;
        return true;
    }

    private static bool TryFindSingleParameter(
        Operator @operator,
        string paramName,
        out Parameter? matchedParam,
        out string error)
    {
        matchedParam = null;
        error = string.Empty;
        var matchCount = 0;

        foreach (var parameter in @operator.Parameters)
        {
            if (string.Equals(parameter.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                matchedParam = parameter;
                matchCount++;
            }
        }

        if (matchCount > 1)
        {
            error = $"参数 '{paramName}' 存在大小写重复冲突项。";
            return false;
        }

        return true;
    }

    private static bool IsValidNormalizedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim().TrimEnd('.');
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (IPAddress.TryParse(trimmed, out _))
        {
            return true;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(new IdnMapping().GetAscii(trimmed));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryResolveStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        if (parameter is null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (unwrapped is null)
        {
            return true;
        }

        value = unwrapped switch
        {
            string text => text,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => unwrapped.ToString() ?? string.Empty
        };
        return true;
    }

    private static bool TryResolveStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        if (parameter is null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(parameter.Value);
        if (unwrapped is null)
        {
            return true;
        }

        if (!TryParseStrictInt(unwrapped, paramName, out value, out error))
        {
            return false;
        }

        if (value < min || value > max)
        {
            error = $"{paramName} 必须是 {min} 到 {max} 之间的整数。";
            return false;
        }

        return true;
    }

    private static bool TryParseStrictInt(
        object rawValue,
        string paramName,
        out int value,
        out string error)
    {
        value = 0;
        error = string.Empty;

        switch (rawValue)
        {
            case int i:
                value = i;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string str when int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value):
                return true;
            default:
                error = $"{paramName} 必须是有效的整数。";
                return false;
        }
    }

    private readonly record struct ValidatedParameters(
        string Url,
        string Method,
        string ContentType,
        int TimeoutMs,
        int RetryCount,
        int RetryDelayMs);

    private sealed class RequestResult
    {
        public bool IsSuccess { get; set; }
        public string? ErrorMessage { get; set; }
        public Dictionary<string, object>? OutputData { get; set; }
    }
}
