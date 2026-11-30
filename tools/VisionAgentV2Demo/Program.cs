using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenCvSharp;

Console.OutputEncoding = Encoding.UTF8;

var repoRoot = FindRepoRoot(Directory.GetCurrentDirectory());
var configDir = GetArg(args, "--config-dir")
    ?? Path.Combine(repoRoot, "ClearVision.Product", "src", "ClearVision.Product.Desktop", "bin", "Debug", "net8.0-windows", "win-x64");
var modelIdArg = GetArg(args, "--model-id");
var modelOverride = GetArg(args, "--model");
var wireApiOverride = GetArg(args, "--wire-api");
var listModelsOnly = args.Any(a => string.Equals(a, "--list-models", StringComparison.OrdinalIgnoreCase));
var probeModels = args.Any(a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase));
var upsertFromEnv = args.Any(a => string.Equals(a, "--upsert-active-from-env", StringComparison.OrdinalIgnoreCase));
var outputDir = Path.GetFullPath(GetArg(args, "--output-dir")
    ?? Path.Combine(repoRoot, ".tmp", "agent-v2-demo"));

Directory.CreateDirectory(outputDir);

// 1. 生成确定性双图零件计数样图（带可复现小噪点误检）
var sample1Path = Path.Combine(outputDir, "sample_1_6parts_with_noise.png");
var sample2Path = Path.Combine(outputDir, "sample_2_9parts_with_noise.png");
GeneratePartsSample(sample1Path, partCount: 6, noiseCount: 4, seed: 20261129);
GeneratePartsSample(sample2Path, partCount: 9, noiseCount: 5, seed: 20261130);

Console.WriteLine("============================================================");
Console.WriteLine("ClearVision AgentV2 阶段 1 最小闭环演示（双图零件计数）");
Console.WriteLine("============================================================");
Console.WriteLine($"配置目录 : {configDir}");
Console.WriteLine($"输出目录 : {outputDir}");
Console.WriteLine($"样图 1   : {sample1Path} (真实零件=6, 背景小噪点=4)");
Console.WriteLine($"样图 2   : {sample2Path} (真实零件=9, 背景小噪点=5)");

// 2. 加载现有桌面端已配置模型（复用 AiConfigStore + DPAPI，不打印密钥）
var configStore = new AiConfigStore(
    Options.Create(new AiGenerationOptions()),
    NullLogger<AiConfigStore>.Instance,
    configDir);

if (upsertFromEnv)
{
    var envModel = Environment.GetEnvironmentVariable("CV_MODEL")?.Trim();
    var envBaseUrl = Environment.GetEnvironmentVariable("CV_BASE_URL")?.Trim();
    var envWireApi = Environment.GetEnvironmentVariable("CV_WIRE_API")?.Trim() ?? AiModelConfig.WireApiResponses;
    var envApiKey = Environment.GetEnvironmentVariable("CV_API_KEY")?.Trim();
    var envDisplayName = Environment.GetEnvironmentVariable("CV_MODEL_NAME")?.Trim() ?? envModel ?? "custom-model";
    var envHeaderKey = Environment.GetEnvironmentVariable("CV_EXTRA_HEADER_KEY")?.Trim();
    var envHeaderVal = Environment.GetEnvironmentVariable("CV_EXTRA_HEADER_VAL")?.Trim();

    if (string.IsNullOrWhiteSpace(envModel) || string.IsNullOrWhiteSpace(envBaseUrl) || string.IsNullOrWhiteSpace(envApiKey))
    {
        Console.Error.WriteLine("错误：--upsert-active-from-env 需要设置 CV_MODEL、CV_BASE_URL、CV_API_KEY 环境变量。");
        return 1;
    }

    var extraHeaders = !string.IsNullOrWhiteSpace(envHeaderKey) && !string.IsNullOrWhiteSpace(envHeaderVal)
        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [envHeaderKey] = envHeaderVal }
        : null;

    var existing = configStore.GetAll().FirstOrDefault(m =>
        string.Equals(m.Model, envModel, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(m.BaseUrl?.TrimEnd('/'), envBaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    var targetConfig = new AiModelConfig
    {
        Name = envDisplayName,
        DisplayName = envDisplayName,
        Provider = "OpenAI",
        Protocol = AiModelConfig.ProtocolOpenAiCompatible,
        WireApi = envWireApi,
        AuthMode = AiModelConfig.AuthModeBearer,
        AuthHeaderName = "Authorization",
        Model = envModel,
        BaseUrl = envBaseUrl,
        ApiKey = envApiKey,
        TimeoutMs = 120_000,
        IsEnabled = true,
        IsActive = true,
        ExtraHeaders = extraHeaders,
        RoleBindings = [AiModelConfig.RoleGeneration, AiModelConfig.RolePlanner],
        ModelRole = AiModelConfig.RoleGeneration
    };

    AiModelConfig saved;
    if (existing != null)
    {
        targetConfig.Id = existing.Id;
        saved = configStore.Update(existing.Id, targetConfig, AiApiKeyUpdateMode.Replace)
            ?? throw new InvalidOperationException("更新模型配置失败。");
    }
    else
    {
        saved = configStore.Add(targetConfig);
    }

    configStore.SetActive(saved.Id);
    Console.WriteLine($"已安全写入并激活模型（密钥经 DPAPI 加密存盘）: id={saved.Id}, name={saved.Name}, model={saved.Model}, wireApi={saved.WireApi}, endpoint={saved.BaseUrl}");
}

var models = configStore.GetAll();
AiModelConfig? selectedModel = !string.IsNullOrWhiteSpace(modelIdArg)
    ? models.FirstOrDefault(m => string.Equals(m.Id, modelIdArg, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(m.Name, modelIdArg, StringComparison.OrdinalIgnoreCase))
    : models.FirstOrDefault(m => m.IsActive && m.IsEnabled)
      ?? models.FirstOrDefault(m => m.IsEnabled);

if (selectedModel == null)
{
    Console.Error.WriteLine($"错误：在 {configDir} 中未找到可用的已启用 AI 模型配置。");
    return 1;
}

if (!string.IsNullOrWhiteSpace(modelOverride))
{
    selectedModel.Model = modelOverride.Trim();
}

if (!string.IsNullOrWhiteSpace(wireApiOverride))
{
    selectedModel.WireApi = wireApiOverride.Trim();
}

if (listModelsOnly)
{
    var endpoint = AgentV2ChatClientFactory.NormalizeOpenAiBaseEndpoint(selectedModel.BaseUrl);
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint.ToString().TrimEnd('/') + "/models"));
    if (!string.IsNullOrWhiteSpace(selectedModel.ApiKey))
    {
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", selectedModel.ApiKey.Trim());
    }
    using var resp = await http.SendAsync(req);
    var body = await resp.Content.ReadAsStringAsync();
    Console.WriteLine($"GET {req.RequestUri} -> {(int)resp.StatusCode}");
    try
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : item.ToString();
                var owner = item.TryGetProperty("owned_by", out var owProp) ? owProp.GetString() : "";
                Console.WriteLine($"  - {id} ({owner})");
            }
        }
        else
        {
            Console.WriteLine(body);
        }
    }
    catch
    {
        Console.WriteLine(body);
    }
    return 0;
}

if (probeModels)
{
    var endpoint = AgentV2ChatClientFactory.NormalizeOpenAiBaseEndpoint(selectedModel.BaseUrl);
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    var candidates = new (string Model, string WireApi)[]
    {
        ("gpt-5.6-sol", "chat_completions"),
        ("gpt-5.6-sol", "responses"),
        ("gpt-6-sol", "chat_completions"),
        ("gpt-6-sol", "responses"),
        ("gpt-6-chat-thinking", "chat_completions"),
        ("claude-sonnet-5-5-high", "chat_completions"),
        ("gemini-4-neon-xhigh", "chat_completions"),
        ("gemini-3.8-flash-high", "chat_completions"),
        ("gpt-oss-120b-medium", "chat_completions")
    };
    foreach (var (mName, wApi) in candidates)
    {
        try
        {
            var url = wApi == "responses"
                ? endpoint.ToString().TrimEnd('/') + "/responses"
                : endpoint.ToString().TrimEnd('/') + "/chat/completions";
            object payload = wApi == "responses"
                ? new { model = mName, input = "Reply OK", store = false }
                : new { model = mName, messages = new[] { new { role = "user", content = "Reply OK" } }, max_tokens = 16 };
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(selectedModel.ApiKey))
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", selectedModel.ApiKey.Trim());
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var resp = await http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            var snippet = text.Replace("\r", " ").Replace("\n", " ");
            if (snippet.Length > 140) snippet = snippet[..140] + "...";
            Console.WriteLine($"  {mName,-26} [{wApi,-16}] -> HTTP {(int)resp.StatusCode} ({sw.ElapsedMilliseconds}ms) {snippet}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {mName,-26} [{wApi,-16}] -> EXC: {ex.GetType().Name}: {ex.Message}");
        }
    }
    return 0;
}

Console.WriteLine($"激活模型 : {selectedModel.Name} ({selectedModel.Model}) | protocol={selectedModel.Protocol} | wireApi={selectedModel.WireApi} | endpoint={selectedModel.BaseUrl}");
Console.WriteLine("------------------------------------------------------------");

// 3. 构建最小 DI 容器（仅加载执行核心与 157 算子，零数据库依赖）
var services = new ServiceCollection();
services.AddLogging(b => b.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning));
services.AddVisionRuntimeCoreServices();
await using var serviceProvider = services.BuildServiceProvider();

using var scope = serviceProvider.CreateScope();
var operatorFactory = scope.ServiceProvider.GetRequiredService<IOperatorFactory>();
var executionEngine = scope.ServiceProvider.GetRequiredService<IFlowExecutionEngine>();

// 4. 运行基于 Microsoft.Agents.AI ChatClientAgent 的阶段 1 最小闭环
var sessionState = new AgentV2SessionState(outputDir, sample1Path);
var runner = new VisionAgentV2Runner(operatorFactory, executionEngine);

var prompt = """
    请针对我上传的这张零件检测样本图，搭建一个统计图中大圆形金属零件数量的 ClearVision 视觉检测流程，并在样本图上真实试跑验证。
    注意：
    1. 先查算子并搭建初版流程（初次搭建请直接使用 BlobAnalysis 默认参数试跑），不要预先猜大阈值跳过首次运行；
    2. 试跑后请仔细查看系统返回的结果标注图和每个 Blob 的面积，检查是否有背景小噪点被误检框住；
    3. 如果发现误检，请使用 patch_node_parameters 调整参数并重新试跑，直到标注图上只框出真实的大圆形零件且计数准确。
    """;

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
var streamingStarted = false;

Console.WriteLine("[开始运行 AgentV2...]");
var summary = await runner.RunAsync(
    selectedModel,
    sessionState,
    prompt,
    sample1Path,
    maxToolIterations: 12,
    onProgress: ev =>
    {
        if (ev.Kind == "text_delta")
        {
            if (!streamingStarted)
            {
                Console.WriteLine("\n[模型流式输出]");
                streamingStarted = true;
            }
            Console.Write(ev.Message);
        }
        else
        {
            if (streamingStarted)
            {
                Console.WriteLine();
                streamingStarted = false;
            }
            Console.WriteLine($"  [{ev.Kind}] {ev.Message}");
        }
    },
    cancellationToken: cts.Token);

if (streamingStarted)
{
    Console.WriteLine();
}

// 5. 第二张已知答案样图（9 个零件 + 5 个噪点）同流程零改参复验
AgentV2SandboxRunRecord? sample2Verify = null;
if (summary.FinalFlow != null)
{
    Console.WriteLine("\n------------------------------------------------------------");
    Console.WriteLine("[使用同一最终流程（零改参）在样图 2 上复验...]");
    var sandbox = new AgentV2SandboxRunner(executionEngine);
    sample2Verify = await sandbox.RunAsync(
        sessionState,
        summary.FinalFlow,
        sample2Path,
        stopAtNodeId: null,
        enqueueVisualObservation: false,
        cancellationToken: cts.Token);
}

// 6. 打印结构化验收汇总
Console.WriteLine("\n============================================================");
Console.WriteLine("阶段 1 闭环实测汇总");
Console.WriteLine("============================================================");

if (summary.FinalFlow != null)
{
    Console.WriteLine($"最终流程节点 ({summary.FinalFlow.Operators.Count} 个):");
    foreach (var op in summary.FinalFlow.GetExecutionOrder())
    {
        var alias = sessionState.GetNodeAlias(op.Id);
        var keyParams = string.Join(", ", op.Parameters
            .Where(p => p.Name is "Threshold" or "UseOtsu" or "MinArea" or "MaxArea" or "Color" or "MinCircularity" or "Operation" or "KernelSize")
            .Select(p => $"{p.Name}={p.GetValue()}"));
        Console.WriteLine($"  - {alias}: {op.Name} ({op.Type}) {(string.IsNullOrEmpty(keyParams) ? "" : $"[{keyParams}]")}");
    }
}

Console.WriteLine($"\n沙盒执行轨迹 ({summary.RunHistory.Count} 次):");
foreach (var run in summary.RunHistory)
{
    var countInfo = ExtractCountSummary(run);
    var overlay = run.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay)
                  ?? run.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput);
    Console.WriteLine($"  Run #{run.RunIndex} | 样图={Path.GetFileName(run.SampleImagePath)} | 成功={run.IsSuccess} | 耗时={run.ExecutionTimeMs}ms | {countInfo}");
    if (overlay != null)
    {
        Console.WriteLine($"    结果图 [{overlay.Role}]: {overlay.FilePath}");
    }
    if (!string.IsNullOrWhiteSpace(run.ErrorMessage))
    {
        Console.WriteLine($"    错误: {run.ErrorMessage}");
    }
}

Console.WriteLine($"\n模型实际收到的结果图 ({summary.DeliveredVisualObservations.Count} 张):");
foreach (var img in summary.DeliveredVisualObservations)
{
    Console.WriteLine($"  - Run #{img.RunIndex} | role={img.Role} | node={img.NodeName}({img.NodeAlias}) | {img.FilePath}");
}

Console.WriteLine($"\n参数调整记录 ({summary.ParameterChanges.Count} 项):");
foreach (var ch in summary.ParameterChanges)
{
    Console.WriteLine($"  - Step #{ch.StepIndex}: {ch.NodeName}({ch.NodeAlias}).{ch.ParameterName}: {ch.OldValue} -> {ch.NewValue}");
}

if (sample2Verify != null)
{
    var s2Count = ExtractCountSummary(sample2Verify);
    var s2Overlay = sample2Verify.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay)
                    ?? sample2Verify.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput);
    Console.WriteLine($"\n样图 2 同流程零改参复验 (期望=9): 成功={sample2Verify.IsSuccess} | {s2Count}");
    if (s2Overlay != null)
    {
        Console.WriteLine($"  样图 2 结果图 [{s2Overlay.Role}]: {s2Overlay.FilePath}");
    }
}

// 写出机器可读摘要 JSON 便于核查
var reportPath = Path.Combine(outputDir, "demo_summary.json");
var reportObj = new
{
    model = new { selectedModel.Name, selectedModel.Model, selectedModel.Protocol, selectedModel.WireApi },
    sample1Path,
    sample2Path,
    runs = summary.RunHistory.Select(r => new
    {
        r.RunIndex,
        sample = Path.GetFileName(r.SampleImagePath),
        r.IsSuccess,
        r.ExecutionTimeMs,
        r.ErrorMessage,
        countSummary = ExtractCountSummary(r),
        images = r.Images.Select(i => new { i.ImageId, role = i.Role.ToString(), i.NodeAlias, i.NodeName, i.FilePath })
    }),
    deliveredVisualObservations = summary.DeliveredVisualObservations.Select(i => new { i.RunIndex, role = i.Role.ToString(), i.NodeAlias, i.NodeName, i.FilePath }),
    parameterChanges = summary.ParameterChanges,
    sample2Verification = sample2Verify == null ? null : new
    {
        sample2Verify.RunIndex,
        sample2Verify.IsSuccess,
        countSummary = ExtractCountSummary(sample2Verify),
        overlayPath = (sample2Verify.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay)
                       ?? sample2Verify.Images.LastOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput))?.FilePath
    },
    finalAssistantText = summary.FinalAssistantText
};
await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(reportObj, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"\n完整摘要已写入: {reportPath}");
return 0;

static string ExtractCountSummary(AgentV2SandboxRunRecord run)
{
    var parts = new List<string>();
    foreach (var node in run.Nodes)
    {
        foreach (var key in new[] { "BlobCount", "Count", "ObjectCount", "ContourCount", "MatchCount" })
        {
            if (node.Outputs.TryGetValue(key, out var val) && val != null)
            {
                parts.Add($"{node.NodeAlias}.{key}={val}");
            }
        }
    }
    return parts.Count > 0 ? string.Join(", ", parts) : "无计数字段";
}

static void GeneratePartsSample(string outputPath, int partCount, int noiseCount, int seed)
{
    const int width = 800;
    const int height = 600;
    var rng = new Random(seed);

    using var img = new Mat(height, width, MatType.CV_8UC3, new Scalar(36, 38, 42));

    // 轻微工业台面纹理噪声
    using var noiseMat = new Mat(height, width, MatType.CV_8SC3);
    Cv2.Randn(noiseMat, new Scalar(0, 0, 0), new Scalar(4, 4, 4));
    using var img16 = new Mat();
    img.ConvertTo(img16, MatType.CV_16SC3);
    using var noise16 = new Mat();
    noiseMat.ConvertTo(noise16, MatType.CV_16SC3);
    Cv2.Add(img16, noise16, img16);
    img16.ConvertTo(img, MatType.CV_8UC3);

    var placed = new List<(int X, int Y, int R)>();

    // 放置大圆形金属零件（半径 28-31px，面积 ~2500-3000 px²）
    for (var i = 0; i < partCount; i++)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var r = rng.Next(28, 32);
            var x = rng.Next(90, width - 90);
            var y = rng.Next(85, height - 85);
            if (placed.All(p => double.Hypot(p.X - x, p.Y - y) > p.R + r + 38))
            {
                placed.Add((x, y, r));
                var brightness = rng.Next(215, 236);
                Cv2.Circle(img, new Point(x, y), r, new Scalar(brightness - 6, brightness, brightness + 4), -1, LineTypes.AntiAlias);
                Cv2.Circle(img, new Point(x - 6, y - 6), r / 3, new Scalar(245, 248, 250), -1, LineTypes.AntiAlias);
                break;
            }
        }
    }

    // 放置明显可见的背景反光小噪点（半径 7-9px，面积 ~155-255 px² > Blob 默认 MinArea=100）
    for (var i = 0; i < noiseCount; i++)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var r = rng.Next(7, 10);
            var x = rng.Next(60, width - 60);
            var y = rng.Next(60, height - 60);
            if (placed.All(p => double.Hypot(p.X - x, p.Y - y) > p.R + r + 35))
            {
                placed.Add((x, y, r));
                var brightness = rng.Next(205, 230);
                Cv2.Circle(img, new Point(x, y), r, new Scalar(brightness, brightness, brightness), -1, LineTypes.AntiAlias);
                break;
            }
        }
    }

    Cv2.GaussianBlur(img, img, new Size(3, 3), 0.6);
    Cv2.ImWrite(outputPath, img);
}

static string? GetArg(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }
    return null;
}

static string FindRepoRoot(string startDir)
{
    var dir = new DirectoryInfo(startDir);
    while (dir != null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "global.json")) &&
            Directory.Exists(Path.Combine(dir.FullName, "ClearVision.Product")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    return startDir;
}
