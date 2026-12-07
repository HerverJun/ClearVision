// TextSaveOperator.cs
// 文本保存算子
// 将流程文本结果按格式写入文件系统
// 作者：蘅芜君
using System.Text;
using System.Text.Json;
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
    Version = "1.0.2"
)]
[OperatorParameterRule("FilePath", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.OutputFile, ReasonCode = "TEXT_SAVE_FILE_PATH_REQUIRED")]
[InputPort("Data", "Data", PortDataType.Any, IsRequired = false)]
[InputPort("Text", "Text", PortDataType.String, IsRequired = false)]
[OutputPort("FilePath", "File Path", PortDataType.String)]
[OutputPort("Success", "Success", PortDataType.Boolean)]
[OperatorParam("FilePath", "File Path", "file", DefaultValue = "output_{date}_{time}.txt")]
[OperatorParam("Format", "Format", "enum", DefaultValue = "Text", Options = new[] { "Text|Text", "CSV|CSV", "JSON|JSON" })]
[OperatorParam("AppendMode", "Append Mode", "bool", DefaultValue = true)]
[OperatorParam("AddTimestamp", "Add Timestamp", "bool", DefaultValue = true)]
[OperatorParam("Encoding", "Encoding", "enum", DefaultValue = "UTF8", Options = new[] { "UTF8|UTF8", "GBK|GBK" })]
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

    public override OperatorType OperatorType => OperatorType.TextSave;

    public TextSaveOperator(ILogger<TextSaveOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var filePathTemplate = GetStringParam(@operator, "FilePath", "output_{date}_{time}.txt");
        var format = GetStringParam(@operator, "Format", "Text");
        var appendMode = GetBoolParam(@operator, "AppendMode", true);
        var addTimestamp = GetBoolParam(@operator, "AddTimestamp", true);
        var encodingName = GetStringParam(@operator, "Encoding", "UTF8");

        if (OperatorParameterValueSemantics.IsMissing(filePathTemplate))
        {
            return OperatorExecutionOutput.Failure("FilePath is required.");
        }

        try
        {
            var filePath = ResolvePath(filePathTemplate);
            var content = BuildContent(format, inputs, addTimestamp);
            if (addTimestamp && !format.Equals("JSON", StringComparison.OrdinalIgnoreCase))
            {
                content = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {content}";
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
        var filePath = GetStringParam(@operator, "FilePath", string.Empty);
        if (OperatorParameterValueSemantics.IsMissing(filePath))
        {
            return ValidationResult.Invalid("FilePath cannot be empty.");
        }

        var format = GetStringParam(@operator, "Format", "Text");
        var validFormats = new[] { "Text", "CSV", "JSON" };
        if (!validFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Format must be Text, CSV or JSON.");
        }

        var encoding = GetStringParam(@operator, "Encoding", "UTF8");
        var validEncodings = new[] { "UTF8", "GBK" };
        if (!validEncodings.Contains(encoding, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Encoding must be UTF8 or GBK.");
        }

        return ValidationResult.Valid();
    }

    private static string ResolvePath(string template)
    {
        var resolved = template
            .Replace("{date}", DateTime.Now.ToString("yyyyMMdd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", DateTime.Now.ToString("HHmmss"), StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(resolved);
    }

    private static string BuildContent(string format, Dictionary<string, object>? inputs, bool addTimestamp)
    {
        inputs ??= new Dictionary<string, object>();
        inputs.TryGetValue("Text", out var textObj);
        inputs.TryGetValue("Data", out var dataObj);

        var text = textObj?.ToString() ?? string.Empty;
        var data = dataObj ?? textObj;

        switch (format.ToLowerInvariant())
        {
            case "json":
                object payload = addTimestamp
                    ? new Dictionary<string, object?>
                    {
                        ["Timestamp"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        ["Data"] = data ?? new { Text = text }
                    }
                    : (data ?? new { Text = text });
                return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });

            case "csv":
                if (data is IEnumerable<object> enumerable && data is not string)
                {
                    return string.Join(",", enumerable.Select(ToCsvCell));
                }

                if (data is System.Collections.IEnumerable legacyEnumerable && data is not string)
                {
                    return string.Join(",", legacyEnumerable.Cast<object?>().Select(ToCsvCell));
                }

                return ToCsvCell(data ?? text);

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
