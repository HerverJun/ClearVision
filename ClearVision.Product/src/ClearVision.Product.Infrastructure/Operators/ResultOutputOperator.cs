// ResultOutputOperator.cs
// 结果输出算子执行器
// 作者：蘅芜君
using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exports;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 透传并汇总结果，支持生成文本化输出并按需落盘。
/// </summary>
[OperatorMeta(
    DisplayName = "结果输出",
    Description = "汇总检测结果并输出，支持 JSON/CSV/Text 格式，可选保存到文件",
    CategoryId = OperatorCategoryId.OutputAndAuxiliary,
    IconName = "output",
    Keywords = new[] { "输出", "结果", "结束", "呈现", "记录", "Output", "Result", "Display" },
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "工位多路结果汇聚、有界集合归一化渲染与安全防注入文本导出",
    CoreApi = "NormalizeForExport 有界集合截断 + JsonSerializer / CsvSanitizer.FormatField + IResultOutputStorage.Save",
    ImplementationStrategy = "合并并引用安全地透传 Image、Result、Text、Data 及其他动态输入键，将检测列表、坐标点及图像尺寸元数据归一化为可序列化快照（对超长集合按上限截断并标记 OmittedCount），渲染为缩进 JSON、防公式注入的 CSV 或键值对纯文本，开启 SaveToFile 时委托存储服务落盘（磁盘异常降级记录 SaveError 而不阻塞主流程输出）。",
    TimeComplexity = "O(M)，M 为参与格式化导出的字段与受限集合元素总数（单集合上限 MaxFormattedCollectionItems）",
    TypicalLatency = "纯内存汇总 < 0.5 ms；开启文件落盘通常 1~8 ms",
    SpaceComplexity = "O(M)",
    SuitableUseCases = new[] { "作为视觉检测工作流的汇聚终点节点，统一向上位机 UI 看板、运行日志与运行包导出工位最终结果及结果图。", "生成防超大列表爆内存、防 CSV 表格公式注入的标准归档摘要快照。" },
    UnsuitableUseCases = new[] { "需要自定义指定落盘文件路径与文件名模板的定制化报表导出（应使用文本保存 TextSave 算子）。", "要求磁盘写入失败时立即令整个工位流程报错中断的强事务归档（本算子对本地落盘异常采用软降级告警策略）。" },
    KnownLimitations = new[] { "格式化文本导出会自动跳过顶层 Image 二进制像素数据（嵌套的 ImageWrapper 仅导出宽高与通道数元数据）。", "当 SaveToFile=true 但文件系统不可写时，算子仍返回成功并将 FilePath 置空、在输出字典附加 SaveError 错误说明。" }
)]
[OperatorParameterRule("SaveToFile", ResourceKind = OperatorResourceKind.OutputFile, ReasonCode = "RESULT_OUTPUT_OPTIONAL_INTERNAL_FILE_WRITE")]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = false, Description = "可选的结果可视化图像（如带检测框的标注图），自动增加引用计数供 UI 画布呈现。")]
[InputPort("Result", "结果", PortDataType.Any, IsRequired = false, Description = "可选的核心业务判定结果（如 OK/NG 结论、布尔状态或检测列表）。")]
[InputPort("Text", "文本", PortDataType.String, IsRequired = false, Description = "可选的自定义摘要文本；在 Text 格式模式下非空时直接作为主格式化输出文本。")]
[InputPort("Data", "数据", PortDataType.Any, IsRequired = false, Description = "可选的附加结构化测量数据字典、坐标或统计负载。")]
[OutputPort("Output", "输出", PortDataType.Any, Description = "按 Format 渲染生成的汇总文本字符串；当无任何可格式化字段时按 Result/Data/Text/Image 优先级回退透传。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "原样引用透传的输入结果图像（未连接 Image 输入时不包含此输出键）。")]
[OutputPort("Result", "结果", PortDataType.Any, Description = "原样透传的 Result 输入值（未连接 Result 输入时不包含此输出键）。")]
[OutputPort("Text", "文本", PortDataType.String, Description = "上游传入的 Text 文本；若上游未传入 Text 则自动填充本次渲染生成的格式化汇总字符串。")]
[OutputPort("Data", "数据", PortDataType.Any, Description = "原样透传的 Data 附加数据（未连接 Data 输入时不包含此输出键）。")]
[OutputPort("FilePath", "文件路径", PortDataType.String, Description = "启用 SaveToFile 后由内部结果存储服务落盘生成的实际文件路径（未启用或写入降级失败时为空或缺失）。")]
[OperatorParam("Format", "输出格式", "enum", DefaultValue = "JSON", Options = new[] { "JSON|JSON结构化", "CSV|CSV表格", "Text|纯文本" }, Description = "汇总结果文本的序列化格式：缩进 JSON、Key/Value 双列防注入 CSV 或按行拼接的键值对纯文本。")]
[OperatorParam("SaveToFile", "保存到文件", "bool", DefaultValue = false, Description = "是否同时通过内部结果输出存储服务将本次格式化后的汇总文本持久化落盘。")]
[OperatorParam("MaxFormattedCollectionItems", "最大格式化集合项数", "int", DefaultValue = 256, Min = 1, Max = 10000, Description = "格式化导出列表或检测框集合时保留的最大元素条数（1~10000），超出部分自动截断并附带 TotalCount 与 OmittedCount。")]
public class ResultOutputOperator : OperatorBase
{
    private const int DefaultMaxFormattedCollectionItems = 256;
    private const int MaxExportNormalizationDepth = 8;

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    private readonly IResultOutputStorage _outputStorage;

    public override OperatorType OperatorType => OperatorType.ResultOutput;

    public ResultOutputOperator(ILogger<ResultOutputOperator> logger)
        : this(logger, new ResultOutputStorage())
    {
    }

    public ResultOutputOperator(ILogger<ResultOutputOperator> logger, IResultOutputStorage outputStorage)
        : base(logger)
    {
        _outputStorage = outputStorage ?? throw new ArgumentNullException(nameof(outputStorage));
    }

    public ResultOutputStorageHealth GetOutputStorageHealth() => _outputStorage.GetHealth();

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var format = GetStringParam(@operator, "Format", "JSON");
        var saveToFile = GetBoolParam(@operator, "SaveToFile", false);
        var maxFormattedCollectionItems = GetIntParam(
            @operator,
            "MaxFormattedCollectionItems",
            DefaultMaxFormattedCollectionItems,
            1,
            10000);

        var output = new Dictionary<string, object>();

        if (inputs?.TryGetValue("Image", out var image) == true)
            output["Image"] = PreserveOutputValue(image);

        if (inputs?.TryGetValue("Result", out var result) == true)
            output["Result"] = PreserveOutputValue(result);

        if (inputs?.TryGetValue("Text", out var text) == true)
            output["Text"] = text?.ToString() ?? string.Empty;

        if (inputs?.TryGetValue("Data", out var data) == true)
            output["Data"] = PreserveOutputValue(data);

        if (inputs != null)
        {
            foreach (var kvp in inputs)
            {
                if (!output.ContainsKey(kvp.Key))
                {
                    output[kvp.Key] = PreserveOutputValue(kvp.Value);
                }
            }
        }

        var formattedText = BuildFormattedOutput(output, format, maxFormattedCollectionItems);
        if (!string.IsNullOrWhiteSpace(formattedText))
        {
            output["Output"] = formattedText;
            if (!output.ContainsKey("Text"))
            {
                output["Text"] = formattedText;
            }

            if (saveToFile)
            {
                try
                {
                    var filePath = _outputStorage.Save(formattedText, format);
                    output["FilePath"] = filePath;
                }
                catch (Exception ex)
                {
                    // Result output should remain usable even if the local filesystem is unavailable
                    // (e.g. restricted CI environments or temp folder issues).
                    Logger.LogWarning(ex, "Failed to save formatted output to file. Format={Format}", format);
                    output["FilePath"] = string.Empty;
                    output["SaveError"] = ex.Message;
                }
            }
        }
        else if (output.TryGetValue("Result", out var resultValue))
        {
            output["Output"] = resultValue;
        }
        else if (output.TryGetValue("Data", out var dataValue))
        {
            output["Output"] = dataValue;
        }
        else if (output.TryGetValue("Text", out var textValue))
        {
            output["Output"] = textValue;
        }
        else if (output.TryGetValue("Image", out var imageValue))
        {
            output["Output"] = imageValue;
        }
        else
        {
            output["Output"] = string.Empty;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    private static object PreserveOutputValue(object value)
    {
        if (value is ImageWrapper wrapper)
            return wrapper.AddRef();
        return value;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var format = GetStringParam(@operator, "Format", "JSON");
        var validFormats = new[] { "JSON", "CSV", "Text" };
        return validFormats.Contains(format, StringComparer.OrdinalIgnoreCase)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid("Format must be JSON, CSV or Text.");
    }

    private static string BuildFormattedOutput(Dictionary<string, object> output, string format, int maxFormattedCollectionItems)
    {
        if (output.TryGetValue("Text", out var text) && text is string textValue && !string.IsNullOrWhiteSpace(textValue))
        {
            if (format.Equals("Text", StringComparison.OrdinalIgnoreCase))
            {
                return textValue;
            }
        }

        var exportPayload = new Dictionary<string, object?>();
        foreach (var (key, value) in output)
        {
            if (key.Equals("Image", StringComparison.OrdinalIgnoreCase)
                || key.Equals("Output", StringComparison.OrdinalIgnoreCase)
                || key.Equals("FilePath", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            exportPayload[key] = NormalizeForExport(value, maxFormattedCollectionItems);
        }

        if (exportPayload.Count == 0)
        {
            return string.Empty;
        }

        if (format.Equals("CSV", StringComparison.OrdinalIgnoreCase))
        {
            return BuildCsv(exportPayload);
        }

        if (format.Equals("Text", StringComparison.OrdinalIgnoreCase))
        {
            return string.Join(Environment.NewLine, exportPayload.Select(kvp => $"{kvp.Key}: {FormatFlatValue(kvp.Value)}"));
        }

        try
        {
            return JsonSerializer.Serialize(exportPayload, IndentedJsonOptions);
        }
        catch
        {
            var fallbackPayload = exportPayload.ToDictionary(
                kvp => kvp.Key,
                kvp => (object?)FormatFlatValue(kvp.Value));
            return JsonSerializer.Serialize(fallbackPayload, IndentedJsonOptions);
        }
    }

    /// <summary>
    /// 将单个值渲染为 CSV/Text 单元格文本。标量按原样 <c>ToString</c>；
    /// 结构化值（字典/集合，来自 <see cref="NormalizeForExport"/> 或上游结果对象）序列化为紧凑 JSON，
    /// 避免直接 <c>ToString</c> 输出 .NET 类型名（如 "System.Collections.Generic.Dictionary`2[...]"）。
    /// </summary>
    private static string FormatFlatValue(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;
            case string s:
                return s;
            case bool b:
                return b ? "true" : "false";
            case double d when !double.IsFinite(d):
                return FormatNonFiniteDouble(d);
            case float f when !float.IsFinite(f):
                return FormatNonFiniteFloat(f);
            default:
                if (value is IFormattable formattable)
                {
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                }

                // 字典 / 集合 / 匿名对象等结构化值：序列化为紧凑 JSON 而不是类型名。
                try
                {
                    return JsonSerializer.Serialize(value, CompactJsonOptions);
                }
                catch
                {
                    return SafeToString(value);
                }
        }
    }

    private static object? NormalizeForExport(object? value, int maxFormattedCollectionItems, int depth = 0)
    {
        if (value == null)
        {
            return null;
        }

        if (depth > MaxExportNormalizationDepth)
        {
            return SafeToString(value);
        }

        return value switch
        {
            string text => text,
            bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal or DateTime or DateTimeOffset or TimeSpan or Guid => value,
            double d => NormalizeDoubleForExport(d),
            float f => NormalizeFloatForExport(f),
            JsonElement jsonElement => jsonElement,
            byte[] bytes => new { ByteLength = bytes.Length },
            ImageWrapper wrapper => NormalizeImageWrapperForExport(wrapper),
            Mat mat => NormalizeMatForExport(mat),
            PointCloud.PointCloud pointCloud => NormalizePointCloudForExport(pointCloud),
            Region region => new
            {
                region.Area,
                region.IsEmpty,
                BoundingBox = new
                {
                    region.BoundingBox.X,
                    region.BoundingBox.Y,
                    region.BoundingBox.Width,
                    region.BoundingBox.Height
                },
                RunCount = region.RunLengths.Count
            },
            DetectionList detectionList => NormalizeEnumerableForExport(detectionList.Detections, maxFormattedCollectionItems, depth + 1),
            DetectionResult detection => new
            {
                detection.Label,
                Confidence = NormalizeFloatForExport(detection.Confidence),
                X = NormalizeFloatForExport(detection.X),
                Y = NormalizeFloatForExport(detection.Y),
                Width = NormalizeFloatForExport(detection.Width),
                Height = NormalizeFloatForExport(detection.Height),
                CenterX = NormalizeFloatForExport(detection.CenterX),
                CenterY = NormalizeFloatForExport(detection.CenterY),
                Area = NormalizeFloatForExport(detection.Area)
            },
            Position position => new
            {
                X = NormalizeDoubleForExport(position.X),
                Y = NormalizeDoubleForExport(position.Y)
            },
            Point point => new { point.X, point.Y },
            Point2f point2f => new
            {
                X = NormalizeFloatForExport(point2f.X),
                Y = NormalizeFloatForExport(point2f.Y)
            },
            Point2d point2d => new
            {
                X = NormalizeDoubleForExport(point2d.X),
                Y = NormalizeDoubleForExport(point2d.Y)
            },
            Point3f point3f => new
            {
                X = NormalizeFloatForExport(point3f.X),
                Y = NormalizeFloatForExport(point3f.Y),
                Z = NormalizeFloatForExport(point3f.Z)
            },
            Point3d point3d => new
            {
                X = NormalizeDoubleForExport(point3d.X),
                Y = NormalizeDoubleForExport(point3d.Y),
                Z = NormalizeDoubleForExport(point3d.Z)
            },
            IntPtr or UIntPtr or Delegate or Stream or WaitHandle or CancellationToken => SafeToString(value),
            IEnumerable<KeyValuePair<string, object>> dict => dict.ToDictionary(
                kvp => kvp.Key,
                kvp => NormalizeForExport(kvp.Value, maxFormattedCollectionItems, depth + 1)),
            IDictionary dictionary => NormalizeUntypedDictionaryForExport(dictionary, maxFormattedCollectionItems, depth + 1),
            IEnumerable enumerable => NormalizeEnumerableForExport(enumerable, maxFormattedCollectionItems, depth + 1),
            _ => value.GetType().IsEnum ? value.ToString() : value
        };
    }

    private static object NormalizeImageWrapperForExport(ImageWrapper wrapper)
    {
        try
        {
            return new { wrapper.Width, wrapper.Height, wrapper.Channels };
        }
        catch (ObjectDisposedException)
        {
            return new { IsDisposed = true };
        }
        catch
        {
            return new { Type = nameof(ImageWrapper) };
        }
    }

    private static object NormalizeMatForExport(Mat mat)
    {
        if (mat.IsDisposed)
        {
            return new { IsDisposed = true };
        }

        try
        {
            return new
            {
                Width = mat.Cols,
                Height = mat.Rows,
                Channels = mat.Channels(),
                Type = mat.Type().ToString(),
                IsEmpty = mat.Empty()
            };
        }
        catch
        {
            return new { Type = nameof(Mat) };
        }
    }

    private static object NormalizePointCloudForExport(PointCloud.PointCloud pointCloud)
    {
        if (pointCloud.IsDisposed)
        {
            return new { IsDisposed = true };
        }

        try
        {
            return new
            {
                pointCloud.Count,
                pointCloud.Width,
                pointCloud.Height,
                pointCloud.IsOrganized,
                HasColors = pointCloud.Colors != null,
                HasNormals = pointCloud.Normals != null
            };
        }
        catch
        {
            return new { Type = nameof(PointCloud.PointCloud) };
        }
    }

    private static Dictionary<string, object?> NormalizeUntypedDictionaryForExport(
        IDictionary dictionary,
        int maxFormattedCollectionItems,
        int depth)
    {
        var result = new Dictionary<string, object?>();
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = entry.Key?.ToString();
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            result[key] = NormalizeForExport(entry.Value, maxFormattedCollectionItems, depth);
        }

        return result;
    }

    private static object NormalizeEnumerableForExport(IEnumerable values, int maxFormattedCollectionItems, int depth)
    {
        var items = new List<object?>(Math.Min(maxFormattedCollectionItems, 64));
        var totalCount = 0;

        foreach (var value in values)
        {
            totalCount++;
            if (items.Count < maxFormattedCollectionItems)
            {
                items.Add(NormalizeForExport(value, maxFormattedCollectionItems, depth));
            }
        }

        if (totalCount <= maxFormattedCollectionItems)
        {
            return items;
        }

        return new Dictionary<string, object?>
        {
            ["Items"] = items,
            ["TotalCount"] = totalCount,
            ["OmittedCount"] = totalCount - items.Count,
            ["Truncated"] = true
        };
    }

    private static object NormalizeDoubleForExport(double value) =>
        double.IsFinite(value) ? value : FormatNonFiniteDouble(value);

    private static object NormalizeFloatForExport(float value) =>
        float.IsFinite(value) ? value : FormatNonFiniteFloat(value);

    private static string FormatNonFiniteDouble(double value) =>
        double.IsPositiveInfinity(value)
            ? "Infinity"
            : double.IsNegativeInfinity(value)
                ? "-Infinity"
                : "NaN";

    private static string FormatNonFiniteFloat(float value) =>
        float.IsPositiveInfinity(value)
            ? "Infinity"
            : float.IsNegativeInfinity(value)
                ? "-Infinity"
                : "NaN";

    private static string SafeToString(object? value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        try
        {
            return value.ToString() ?? value.GetType().Name;
        }
        catch
        {
            return value.GetType().Name;
        }
    }

    private static string BuildCsv(Dictionary<string, object?> exportPayload)
    {
        var lines = new List<string> { "Key,Value" };
        foreach (var (key, value) in exportPayload)
        {
            var escapedKey = EscapeCsv(key);
            var escapedValue = EscapeCsv(FormatFlatValue(value));
            lines.Add($"{escapedKey},{escapedValue}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string EscapeCsv(string value)
    {
        return CsvSanitizer.FormatField(value);
    }
}
