// ResultOutputOperator.cs
// 结果输出算子执行器
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exports;
using ClearVision.Product.Core.Operators;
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
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "工位多路结果汇聚、有界集合归一化渲染与安全防注入文本导出",
    CoreApi = "ResultOutputCore.NormalizeForExport 有界集合截断 + JsonSerializer / CsvSanitizer.FormatField + IResultOutputStorage.Save",
    ImplementationStrategy = "合并并引用安全地透传 Image、Result、Text、Data 及其他动态输入键（仅对 4 个声明端口做大小写归一化与重复冲突拦截，保留全部上游动态键）；将检测列表、坐标点及图像尺寸元数据归一化为可序列化快照（对超长集合按上限截断并标记 OmittedCount，带深度限制与循环引用保护），渲染为缩进 JSON、防公式注入的 CSV 或键值对纯文本，开启 SaveToFile 时委托存储服务落盘（磁盘异常降级记录 SaveError 而不阻塞主流程输出）。",
    TimeComplexity = "O(M)，M 为参与格式化导出的字段与受限集合元素总数（单集合上限 MaxFormattedCollectionItems）",
    TypicalLatency = "纯内存汇总 < 0.5 ms；开启文件落盘通常 1~8 ms",
    SpaceComplexity = "O(M)",
    SuitableUseCases = new[] { "作为视觉检测工作流的汇聚终点节点，统一向上位机 UI 看板、运行日志与运行包导出工位最终结果及结果图。", "生成防超大列表爆内存、防 CSV 表格公式注入的标准归档摘要快照。" },
    UnsuitableUseCases = new[] { "需要自定义指定落盘文件路径与文件名模板的定制化报表导出（应使用文本保存 TextSave 算子）。", "要求磁盘写入失败时立即令整个工位流程报错中断的强事务归档（本算子对本地落盘异常采用软降级告警策略）。" },
    KnownLimitations = new[] { "格式化文本导出会自动跳过顶层 Image 二进制像素数据（嵌套的 ImageWrapper 仅导出宽高与通道数元数据）。", "当 SaveToFile=true 但文件系统不可写时，算子仍返回成功并将 FilePath 置空、在输出字典附加 SaveError 错误说明。" }
)]
[OperatorImageContractProvider(typeof(ResultOutputImageContractProvider))]
[OperatorGenerationDependency(typeof(ResultOutputCore))]
[OperatorGenerationDependency(typeof(ResultOutputImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Application/Exports/CsvSanitizer.cs")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!ResultOutputCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!ResultOutputCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var output = new Dictionary<string, object>();

        if (inputs?.TryGetValue(ResultOutputCore.ImagePortName, out var image) == true)
            output[ResultOutputCore.ImagePortName] = PreserveOutputValue(image);

        if (inputs?.TryGetValue(ResultOutputCore.ResultPortName, out var result) == true)
            output[ResultOutputCore.ResultPortName] = PreserveOutputValue(result);

        if (inputs?.TryGetValue(ResultOutputCore.TextPortName, out var text) == true)
            output[ResultOutputCore.TextPortName] = text?.ToString() ?? string.Empty;

        if (inputs?.TryGetValue(ResultOutputCore.DataPortName, out var data) == true)
            output[ResultOutputCore.DataPortName] = PreserveOutputValue(data);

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

        var formattedText = ResultOutputCore.BuildFormattedOutput(
            output,
            parameters.Format,
            parameters.MaxFormattedCollectionItems,
            NormalizeNativeObjectForExport);

        if (!string.IsNullOrWhiteSpace(formattedText))
        {
            output["Output"] = formattedText;
            if (!output.ContainsKey(ResultOutputCore.TextPortName))
            {
                output[ResultOutputCore.TextPortName] = formattedText;
            }

            if (parameters.SaveToFile)
            {
                try
                {
                    var filePath = _outputStorage.Save(formattedText, parameters.Format);
                    output["FilePath"] = filePath;
                }
                catch (Exception ex)
                {
                    // Result output should remain usable even if the local filesystem is unavailable
                    // (e.g. restricted CI environments or temp folder issues).
                    Logger.LogWarning(ex, "Failed to save formatted output to file. Format={Format}", parameters.Format);
                    output["FilePath"] = string.Empty;
                    output["SaveError"] = ex.Message;
                }
            }
        }
        else if (output.TryGetValue(ResultOutputCore.ResultPortName, out var resultValue))
        {
            output["Output"] = resultValue;
        }
        else if (output.TryGetValue(ResultOutputCore.DataPortName, out var dataValue))
        {
            output["Output"] = dataValue;
        }
        else if (output.TryGetValue(ResultOutputCore.TextPortName, out var textValue))
        {
            output["Output"] = textValue;
        }
        else if (output.TryGetValue(ResultOutputCore.ImagePortName, out var imageValue))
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

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ResultOutputCore.ValidateParameters(@operator);

    private static object? NormalizeNativeObjectForExport(object value) => value switch
    {
        ImageWrapper wrapper => NormalizeImageWrapperForExport(wrapper),
        Mat mat => NormalizeMatForExport(mat),
        PointCloud.PointCloud pointCloud => NormalizePointCloudForExport(pointCloud),
        Point point => new { point.X, point.Y },
        Point2f point2f => new
        {
            X = ResultOutputCore.NormalizeFloatForExport(point2f.X),
            Y = ResultOutputCore.NormalizeFloatForExport(point2f.Y)
        },
        Point2d point2d => new
        {
            X = ResultOutputCore.NormalizeDoubleForExport(point2d.X),
            Y = ResultOutputCore.NormalizeDoubleForExport(point2d.Y)
        },
        Point3f point3f => new
        {
            X = ResultOutputCore.NormalizeFloatForExport(point3f.X),
            Y = ResultOutputCore.NormalizeFloatForExport(point3f.Y),
            Z = ResultOutputCore.NormalizeFloatForExport(point3f.Z)
        },
        Point3d point3d => new
        {
            X = ResultOutputCore.NormalizeDoubleForExport(point3d.X),
            Y = ResultOutputCore.NormalizeDoubleForExport(point3d.Y),
            Z = ResultOutputCore.NormalizeDoubleForExport(point3d.Z)
        },
        _ => null
    };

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
}
