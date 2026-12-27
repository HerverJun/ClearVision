// TextSaveOperator.cs
// 文本保存算子
// 将流程文本结果按格式写入文件系统
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exports;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "文本保存",
    Description = "将文本或结构化数据保存为 text/csv/json 文件。",
    CategoryId = OperatorCategoryId.OutputAndAuxiliary,
    IconName = "save-text",
    Keywords = new[] { "save text", "export csv", "log", "json export" },
    Version = "1.0.3"
)]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[AlgorithmInfo(
    Name = "基于固定分片文件锁条带与防公式注入的线程安全文本/CSV/JSON 异步落盘",
    CoreApi = "256 路哈希分片 SemaphoreSlim 文件锁 + CsvSanitizer.FormatField + JsonSerializer + 异步 FileStream/StreamWriter",
    ImplementationStrategy = "展开路径模板中的 {date}/{time} 占位符并规范化为绝对路径，按 Text/CSV（含单元格防注入清洗）/JSON 构造行文本并可选注入本地时间戳，自动创建父目录后，按规范化路径哈希映射至固定 256 路静态信号量条带串行加锁，以 UTF-8 或 GBK（代码页 936）编码异步追加或覆盖写入磁盘。",
    TimeComplexity = "O(L)，L 为格式化后的文本长度，受磁盘文件系统 I/O 与同条带并发锁等待约束",
    TypicalLatency = "单条记录异步追加落盘通常 0.5~5 ms",
    SpaceComplexity = "O(L) 文本缓冲 + 进程级恒定 256 个信号量对象（零动态路径键内存泄漏）",
    SuitableUseCases = new[] { "按日期（output_{date}.csv）将每周期测量数值、条码与判定结论逐行追加写入本地生产追溯 CSV 或日志文件。", "将结构化检测对象导出为 UTF-8 或兼容国产旧版 Excel 直开的 GBK 编码文本。" },
    UnsuitableUseCases = new[] { "在 AppendMode=true 追加模式下向同一 .json 文件反复写入（会生成多段并列 JSON 块而非单个合法根 JSON 数组）。", "高并发多客户端结构化事务查询与主键去重更新（应使用数据库写入算子）。" },
    KnownLimitations = new[] { "GBK 编码依赖运行环境已注册代码页 936 提供程序；若当前运行时未注册 936 代码页将自动安全回退为 UTF-8 编码。", "CSV 模式不会在新建文件时自动推断写入列头（Header），仅将传入的可枚举集合按逗号拼接为单行数据追加。" }
)]
[OperatorParameterRule("FilePath", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.OutputFile, ReasonCode = "TEXT_SAVE_FILE_PATH_REQUIRED")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "可选的结构化对象、字典或可枚举序列（CSV 模式下列表元素自动展开为一行逗号分隔单元格）。")]
[InputPort("Text", "Text", PortDataType.String, IsRequired = false, Description = "可选的纯文本输入；在 Text 格式下非空时优先写入该文本，在 JSON/CSV 下当 Data 为空时作为备用数据源。")]
[OutputPort("FilePath", "File Path", PortDataType.String, Description = "展开 {date}、{time} 占位符并解析为完整绝对路径后的实际写入文件路径。")]
[OutputPort("Success", "保存成功", PortDataType.Boolean, Description = "文本内容通过分片文件锁成功刷入磁盘文件时输出 true。")]
[OperatorParam("FilePath", "File Path", "file", DefaultValue = "output_{date}_{time}.txt", Description = "目标保存文件路径模板（必填），支持 {date}（yyyyMMdd）与 {time}（HHmmss）动态占位符，父目录自动创建。")]
[OperatorParam("Format", "Format", "enum", DefaultValue = "Text", Options = new[] { "Text|纯文本", "CSV|CSV表格", "JSON|JSON格式" }, Description = "落盘文件的数据组织格式：Text 按行输出文本，CSV 按单元格防注入转义拼接，JSON 输出缩进序列化对象。")]
[OperatorParam("AppendMode", "Append Mode", "bool", DefaultValue = true, Description = "为 true 时在已有文件末尾追加新行（适合连续日志与 CSV 台账）；为 false 时每次覆盖重写整个文件。")]
[OperatorParam("AddTimestamp", "Add Timestamp", "bool", DefaultValue = true, Description = "为 true 时自动附加本地时间（yyyy-MM-dd HH:mm:ss）：Text 加在行首方括号，CSV 作为首列写入，JSON 包裹在顶层 Timestamp 字段。")]
[OperatorParam("Encoding", "Encoding", "enum", DefaultValue = "UTF8", Options = new[] { "UTF8|UTF-8编码", "GBK|GBK中文编码" }, Description = "文件写入字符编码：跨平台通用推荐 UTF8，需在简体中文 Windows 旧版 Excel 直接双击打开 CSV 时可选 GBK。")]
public class TextSaveOperator : OperatorBase
{
    // A fixed stripe table gives every canonical path a stable serialization gate without retaining
    // attacker- or template-controlled path strings for the lifetime of the process.
    private const int FileLockStripeCount = 256;
    private static readonly SemaphoreSlim[] FileLockStripes = Enumerable
        .Range(0, FileLockStripeCount)
        .Select(static _ => new SemaphoreSlim(1, 1))
        .ToArray();

    internal static int RetainedFileLockCount => FileLockStripes.Length;

    private static readonly string[] ValidFormats = ["Text", "CSV", "JSON"];
    private static readonly string[] ValidEncodings = ["UTF8", "GBK"];
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    static TextSaveOperator()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public override OperatorType OperatorType => OperatorType.TextSave;

    public TextSaveOperator(ILogger<TextSaveOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, ["Text", "Data"], out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!TryResolveValidatedParameters(@operator, out var filePathTemplate, out var format, out var encodingName, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var appendMode = GetBoolParam(@operator, "AppendMode", true);
        var addTimestamp = GetBoolParam(@operator, "AddTimestamp", true);

        try
        {
            var now = DateTime.Now;
            var filePath = ResolvePath(filePathTemplate, now);
            var content = BuildContent(format, inputs, addTimestamp, now);
            if (addTimestamp && format.Equals("Text", StringComparison.OrdinalIgnoreCase))
            {
                content = $"[{now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}] {content}";
            }

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var encoding = ResolveEncoding(encodingName);
            await WriteContentThreadSafeAsync(filePath, content + Environment.NewLine, appendMode, encoding, cancellationToken);

            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "FilePath", filePath },
                { "Success", true }
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to save text.");
            return OperatorExecutionOutput.Failure($"Failed to save text: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TryResolveValidatedParameters(@operator, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private bool TryResolveValidatedParameters(
        Operator @operator,
        out string filePath,
        out string format,
        out string encoding,
        out string error)
    {
        filePath = GetStringParam(@operator, "FilePath", string.Empty);
        format = OperatorEnumOptionHelper.StripLabel(GetStringParam(@operator, "Format", "Text"));
        encoding = OperatorEnumOptionHelper.StripLabel(GetStringParam(@operator, "Encoding", "UTF8"));
        error = string.Empty;

        if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
        {
            error = $"Duplicate case-insensitive parameter '{duplicateParam}' is not allowed.";
            return false;
        }

        if (OperatorParameterValueSemantics.IsMissing(filePath))
        {
            error = "FilePath cannot be empty.";
            return false;
        }

        if (!ValidFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
        {
            error = "Format must be Text, CSV or JSON.";
            return false;
        }

        if (!ValidEncodings.Contains(encoding, StringComparer.OrdinalIgnoreCase))
        {
            error = "Encoding must be UTF8 or GBK.";
            return false;
        }

        return true;
    }

    private static bool HasDuplicateCaseInsensitiveParameter(Operator @operator, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seen.Add(param.Name))
            {
                duplicateName = param.Name;
                return true;
            }
        }

        duplicateName = string.Empty;
        return false;
    }

    private static string ResolvePath(string template, DateTime now)
    {
        var resolved = template
            .Replace("{date}", now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", now.ToString("HHmmss", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(resolved);
    }

    private static string BuildContent(string format, Dictionary<string, object>? inputs, bool addTimestamp, DateTime now)
    {
        inputs ??= new Dictionary<string, object>();
        inputs.TryGetValue("Text", out var textObj);
        inputs.TryGetValue("Data", out var dataObj);

        var text = textObj?.ToString() ?? string.Empty;
        var data = dataObj ?? textObj;
        var formattedTimestamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        switch (format.ToLowerInvariant())
        {
            case "json":
                object payload = addTimestamp
                    ? new Dictionary<string, object?>
                    {
                        ["Timestamp"] = formattedTimestamp,
                        ["Data"] = data ?? new { Text = text }
                    }
                    : (data ?? new { Text = text });
                return JsonSerializer.Serialize(payload, IndentedJsonOptions);

            case "csv":
            {
                var cells = new List<string>();
                if (addTimestamp)
                {
                    cells.Add(ToCsvCell(formattedTimestamp));
                }

                if (data is IEnumerable<object> enumerable && data is not string)
                {
                    cells.AddRange(enumerable.Select(ToCsvCell));
                }
                else if (data is System.Collections.IEnumerable legacyEnumerable && data is not string)
                {
                    cells.AddRange(legacyEnumerable.Cast<object?>().Select(ToCsvCell));
                }
                else
                {
                    cells.Add(ToCsvCell(data ?? text));
                }

                return string.Join(",", cells);
            }

            default:
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }

                return data?.ToString() ?? string.Empty;
        }
    }

    private static string ToCsvCell(object? value)
    {
        return CsvSanitizer.FormatField(value);
    }

    private static Encoding ResolveEncoding(string encodingName)
    {
        if (encodingName.Equals("GBK", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Encoding.GetEncoding(936);
            }
            catch
            {
                return Encoding.UTF8;
            }
        }

        return Encoding.UTF8;
    }

    private static async Task WriteContentThreadSafeAsync(
        string filePath,
        string content,
        bool appendMode,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        await ExecuteWithFileLockAsync(
            filePath,
            async token =>
            {
                var fileMode = appendMode ? FileMode.Append : FileMode.Create;
                await using var stream = new FileStream(
                    filePath,
                    fileMode,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 4096,
                    options: FileOptions.Asynchronous);
                await using var writer = new StreamWriter(stream, encoding);
                await writer.WriteAsync(content.AsMemory(), token);
            },
            cancellationToken);
    }

    internal static async Task ExecuteWithFileLockAsync(
        string filePath,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(action);

        var canonicalPath = Path.GetFullPath(filePath);
        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(canonicalPath);
        var stripeIndex = (int)((uint)hash % (uint)FileLockStripes.Length);
        var fileLock = FileLockStripes[stripeIndex];

        await fileLock.WaitAsync(cancellationToken);
        try
        {
            await action(cancellationToken);
        }
        finally
        {
            fileLock.Release();
        }
    }
}
