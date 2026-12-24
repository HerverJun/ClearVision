using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "标定加载",
    Description = "从 CalibrationBundleV2 JSON 文件加载标定数据并输出强类型结果。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "file-open",
    Keywords = new[] { "calibration", "bundle", "json", "v2" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "CalibrationBundleV2 标定包加载与契约反序列化",
    CoreApi = "File.ReadAllTextAsync -> CalibrationBundleV2Json.TryDeserialize",
    ImplementationStrategy = "从本地磁盘读取 UTF-8 JSON 标定包文件，校验并反序列化为强类型 CalibrationBundleV2 对象，同时输出原始 JSON 文本、强类型标定包与质量门禁通过标记（Quality.Accepted）。",
    TimeComplexity = "O(L)（L 为标定 JSON 文件字节长度）",
    TypicalLatency = "< 1 ms（本地小文件同步读取与 JSON 解析）",
    SpaceComplexity = "O(L)（存储原始 JSON 字符串与反序列化标定包对象）",
    SuitableUseCases = new[] { "在运行时视觉检测流程中加载离线生成的相机内参、鱼眼、双目、平面二维或手眼标定包。", "多算子共享同一份 CalibrationBundleV2 标定资产的入口节点。" },
    UnsuitableUseCases = new[] { "直接解析旧版非 CalibrationBundleV2 契约的自定义标定文件或第三方原始 YAML/XML 标定文件。" },
    KnownLimitations = new[] { "仅验证 JSON Schema 与字段合法性，不强制阻断 Quality.Accepted 为 false 的预览包（需由下游算子或 Accepted 端口判定）。", "每次执行直接读取磁盘文件，未内置跨帧内存文件缓存。" },
    Dependencies = new[] { "System.Text.Json" }
)]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "符合 CalibrationBundleV2 契约的原始 JSON 标定数据字符串，可直接连入去畸变或坐标变换算子。")]
[OutputPort("CalibrationBundle", "标定包对象", PortDataType.Any, Description = "反序列化后的 CalibrationBundleV2 强类型实例，包含标定类型、变换矩阵、畸变参数与质量元数据。")]
[OutputPort("Accepted", "质量达标", PortDataType.Boolean, Description = "标定包内 Quality.Accepted 质量验收标记；仅当为 true 时才允许被下游坐标变换或去畸变算子正式使用。")]
[OperatorParam("FilePath", "Calibration File Path", "file", DefaultValue = "", Description = "待加载的 CalibrationBundleV2 格式标定 JSON 文件本地路径，不能为空且文件必须存在。")]
public class CalibrationLoaderOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CalibrationLoader;

    public CalibrationLoaderOperator(ILogger<CalibrationLoaderOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var filePath = GetStringParam(@operator, "FilePath", string.Empty);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return OperatorExecutionOutput.Failure("FilePath is required.");
        }

        if (!File.Exists(filePath))
        {
            return OperatorExecutionOutput.Failure($"Calibration file not found: {filePath}");
        }

        try
        {
            var json = await File.ReadAllTextAsync(filePath, cancellationToken);
            if (!CalibrationBundleV2Json.TryDeserialize(json, out var bundle, out var error))
            {
                return OperatorExecutionOutput.Failure($"Invalid CalibrationBundleV2: {error}");
            }

            var output = new Dictionary<string, object>
            {
                ["CalibrationData"] = json,
                ["CalibrationBundle"] = bundle,
                ["Accepted"] = bundle.Quality.Accepted
            };

            return OperatorExecutionOutput.Success(output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load calibration bundle from {FilePath}", filePath);
            return OperatorExecutionOutput.Failure($"Failed to load calibration bundle: {ex.Message}");
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var filePath = GetStringParam(@operator, "FilePath", string.Empty);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return ValidationResult.Invalid("FilePath is required.");
        }

        return ValidationResult.Valid();
    }
}
