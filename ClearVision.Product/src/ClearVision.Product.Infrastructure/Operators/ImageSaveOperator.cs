// ImageSaveOperator.cs
// 图像保存算子 - Sprint 3 Task 3.6b
// NG 图像存档，支持多种格式
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像保存算子
/// 
/// 功能：
/// - 保存图像到指定路径
/// - 支持 PNG/JPEG/BMP 格式
/// - 支持自动创建目录
/// - 支持文件名模板（含时间戳）
/// 
/// 使用场景：
/// - NG 图像存档
/// - 检测结果保存
/// - 调试图像输出
/// </summary>
[OperatorMeta(
    DisplayName = "图像保存",
    Description = "保存检测图像到本地硬盘",
    CategoryId = OperatorCategoryId.OutputAndAuxiliary,
    IconName = "save"
)]
[AlgorithmInfo(
    Name = "带路径防穿越校验与重名序号防覆盖保护的异步图像编码落盘",
    CoreApi = "OpenCvSharp.Cv2.ImEncode + File.WriteAllBytesAsync + 时间戳/GUID 模板渲染",
    ImplementationStrategy = "展开文件名中的时间戳与 GUID 占位符，严格拦截含目录分隔符或 .. 的非法路径穿越文件名，从模板扩展名推导 PNG/JPEG/BMP 编码格式（默认不覆盖同名文件而是自动递增追加 _001 序号），先在内存完成 OpenCV 图像编码再异步写入磁盘。",
    TimeComplexity = "O(W * H * C)，与图像像素总数和通道数呈线性关系，受编解码压缩与磁盘写入吞吐约束",
    TypicalLatency = "1080p JPEG 编码落盘通常 5~25 ms；无损 PNG 通常 15~60 ms",
    SpaceComplexity = "O(W * H * C) 编码字节缓冲区",
    SuitableUseCases = new[] { "条件分支判定为 NG 后自动归档现场缺陷原图或带标注框的复判证据图。", "调试采图或算法验证阶段按时间戳与唯一 GUID 批量留存测试样本集。" },
    UnsuitableUseCases = new[] { "无节流全帧率连续同步保存高分辨率无损大图（易打满磁盘 IOPS 并拖慢主检测节拍）。", "需要保留 16 位/32 位浮点原始科学图像深度但模板后缀设为 .jpg 的场景（JPEG 仅支持 8 位有损压缩）。" },
    KnownLimitations = new[] { "FileNameTemplate 严格只允许纯文件名（不得包含子目录分隔符 /、\\、盘符或 ..），目录层级必须配置在 Directory 参数中。", "Quality 质量参数仅在最终保存格式为 .jpg / .jpeg 时生效，对 .png 与 .bmp 格式无影响。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[OperatorParameterRule("Directory", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ResourceKind = OperatorResourceKind.OutputFile, ReasonCode = "IMAGE_SAVE_DIRECTORY_REQUIRED")]
[OperatorParameterRule("FileNameTemplate", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = "IMAGE_SAVE_FILE_NAME_REQUIRED")]
[OperatorParameterRule("Quality", ReasonCode = "IMAGE_SAVE_QUALITY")]
[OperatorParameterRule("FolderPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "Directory", Deprecated = true, ResourceKind = OperatorResourceKind.OutputFile, ReasonCode = "IMAGE_SAVE_DIRECTORY_LEGACY_ALIAS")]
[OperatorParameterRule("FileName", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "FileNameTemplate", Deprecated = true, ReasonCode = "IMAGE_SAVE_FILE_NAME_LEGACY_ALIAS")]
[OperatorParameterRule("JpegQuality", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, AliasFor = "Quality", Deprecated = true, ReasonCode = "IMAGE_SAVE_QUALITY_LEGACY_ALIAS")]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待编码保存到本地磁盘的输入图像（支持原图或叠加检测框后的结果图）。")]
[OutputPort("FilePath", "保存路径", PortDataType.String, Description = "图像写入成功后的本地磁盘完整绝对文件路径（含重名防冲突自动递增序号后的实际文件名）。")]
[OutputPort("IsSuccess", "是否成功", PortDataType.Boolean, Description = "图像完成编码并成功写入目标文件时输出 true。")]
[OperatorParam("Directory", "目录", "string", DefaultValue = "C:\\ClearVision\\NG_Images", Description = "图像落盘保存的目标文件夹路径（必填，目录不存在时默认自动递归创建）。")]
[OperatorParam("FileNameTemplate", "命名规则", "string", DefaultValue = "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg", Description = "纯文件名模板（严禁含目录分隔符），支持 {yyyyMMdd_HHmmss}、{date}、{time}、{Guid} 占位符及 .jpg/.png/.bmp 扩展名。")]
[OperatorParam("Quality", "质量", "int", DefaultValue = 90, Min = 1, Max = 100, Description = "JPEG 有损压缩编码质量（范围 1~100，数值越高画质越清晰且文件越大；仅对 jpg/jpeg 扩展名生效）。")]
public class ImageSaveOperator : OperatorBase
{
    private const string MetadataDefaultFileNameTemplate = "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg";

    public override OperatorType OperatorType => OperatorType.ImageSave;

    public ImageSaveOperator(ILogger<ImageSaveOperator> logger) : base(logger) { }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        // 获取输入图像
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("未提供输入图像");
        }

        // 获取参数
        var folderPath = ResolveDirectory(@operator);
        var fileName = ResolveFileNameTemplate(@operator);
        var format = ResolveFormat(@operator, fileName);
        var jpegQuality = ResolveJpegQuality(@operator);
        var overwrite = GetBoolParam(@operator, "Overwrite", false);
        var createFolder = GetBoolParam(@operator, "CreateFolder", true);

        if (OperatorParameterValueSemantics.IsMissing(folderPath))
        {
            return OperatorExecutionOutput.Failure("Directory/FolderPath 参数不能为空");
        }

        try
        {
            // 创建目录
            if (createFolder && !Directory.Exists(folderPath))
            {
                Directory.CreateDirectory(folderPath);
            }

            // 替换文件名模板
            var actualFileName = ReplaceFileNameTemplate(fileName);

            // 确保扩展名正确
            var extension = format.ToLowerInvariant() switch
            {
                "jpg" or "jpeg" => ".jpg",
                "bmp" => ".bmp",
                _ => ".png"
            };

            if (!actualFileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                actualFileName = Path.ChangeExtension(actualFileName, extension);
            }

            if (!TryValidateFileName(actualFileName, out var fileNameError))
            {
                return OperatorExecutionOutput.Failure(fileNameError);
            }

            var fullPath = Path.Combine(folderPath, actualFileName);

            // 检查文件是否已存在
            if (File.Exists(fullPath) && !overwrite)
            {
                // 添加序号
                var dir = Path.GetDirectoryName(fullPath);
                var name = Path.GetFileNameWithoutExtension(fullPath);
                var ext = Path.GetExtension(fullPath);
                int counter = 1;

                do
                {
                    actualFileName = $"{name}_{counter:D3}{ext}";
                    fullPath = Path.Combine(dir!, actualFileName);
                    counter++;
                } while (File.Exists(fullPath));
            }

            // 获取 Mat 并保存
            var mat = imageWrapper.MatReadOnly;

            var formatParams = format.ToLowerInvariant() switch
            {
                "jpg" or "jpeg" => new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality) },
                _ => null
            };

            cancellationToken.ThrowIfCancellationRequested();
            var imageBytes = EncodeImage(extension, mat, formatParams);
            await File.WriteAllBytesAsync(fullPath, imageBytes, cancellationToken);

            Logger.LogInformation("[ImageSave] 图像已保存: {Path}, 格式={Format}, 大小={Width}x{Height}",
                fullPath, format, mat.Width, mat.Height);

            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "IsSuccess", true },
                { "Success", true },
                { "FilePath", fullPath },
                { "FileName", actualFileName },
                { "Format", format },
                { "Width", mat.Width },
                { "Height", mat.Height },
                { "FileSize", (long)imageBytes.Length }
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[ImageSave] 保存失败");
            return OperatorExecutionOutput.Failure($"图像保存失败: {ex.Message}");
        }
    }

    private static byte[] EncodeImage(string extension, Mat mat, ImageEncodingParam[]? formatParams)
    {
        byte[] imageBytes;
        if (formatParams != null)
        {
            Cv2.ImEncode(extension, mat, out imageBytes, formatParams);
        }
        else
        {
            Cv2.ImEncode(extension, mat, out imageBytes);
        }

        if (imageBytes.Length == 0)
        {
            throw new InvalidOperationException("Image encoding produced no output.");
        }

        return imageBytes;
    }

    /// <summary>
    /// 替换文件名模板
    /// </summary>
    private static string ReplaceFileNameTemplate(string template)
    {
        var result = template;
        var now = DateTime.Now;
        var guidToken = Guid.NewGuid().ToString("N");

        result = result.Replace("{timestamp}", now.ToString("yyyyMMdd_HHmmss"));
        result = result.Replace("{yyyyMMdd_HHmmss}", now.ToString("yyyyMMdd_HHmmss"));
        result = result.Replace("{date}", now.ToString("yyyyMMdd"));
        result = result.Replace("{time}", now.ToString("HHmmss"));
        result = result.Replace("{year}", now.Year.ToString());
        result = result.Replace("{month}", now.Month.ToString("D2"));
        result = result.Replace("{day}", now.Day.ToString("D2"));
        result = result.Replace("{Guid}", guidToken);
        result = result.Replace("{guid}", guidToken);

        return result;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var folderPath = ResolveDirectory(@operator);
        var format = ResolveFormat(@operator, ResolveFileNameTemplate(@operator));
        var jpegQuality = ResolveJpegQuality(@operator);

        if (OperatorParameterValueSemantics.IsMissing(folderPath))
        {
            return ValidationResult.Invalid("Directory/FolderPath 不能为空");
        }

        var validFormats = new[] { "png", "jpg", "jpeg", "bmp" };
        if (!validFormats.Contains(format.ToLowerInvariant()))
        {
            return ValidationResult.Invalid($"Format 必须是以下之一: {string.Join(", ", validFormats)}");
        }

        if (jpegQuality < 1 || jpegQuality > 100)
        {
            return ValidationResult.Invalid("JpegQuality 必须在 1-100 之间");
        }

        if (!TryValidateFileName(ResolveFileNameTemplate(@operator), out var fileNameError))
        {
            return ValidationResult.Invalid(fileNameError);
        }

        return ValidationResult.Valid();
    }

    private static bool TryValidateFileName(string fileName, out string error)
    {
        error = string.Empty;
        if (OperatorParameterValueSemantics.IsMissing(fileName))
        {
            error = "FileNameTemplate/FileName 不能为空";
            return false;
        }

        if (Path.IsPathRooted(fileName) ||
            fileName.Contains(Path.DirectorySeparatorChar) ||
            fileName.Contains(Path.AltDirectorySeparatorChar) ||
            fileName.Contains(Path.VolumeSeparatorChar) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            error = "FileNameTemplate/FileName 只允许文件名，不能包含绝对路径、目录分隔符或 .. 路径";
            return false;
        }

        if (fileName is "." or ".." ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "FileNameTemplate/FileName 包含非法文件名字符";
            return false;
        }

        return true;
    }

    private string ResolveDirectory(Operator @operator)
    {
        var directory = GetStringParam(@operator, "Directory", "");
        var legacyDirectory = GetStringParam(@operator, "FolderPath", "");

        if (IsExplicitlyConfigured(@operator, "Directory"))
        {
            return directory;
        }

        if (!string.IsNullOrWhiteSpace(legacyDirectory))
        {
            return legacyDirectory;
        }

        return directory;
    }

    private string ResolveFileNameTemplate(Operator @operator)
    {
        var hasTemplate = HasParameter(@operator, "FileNameTemplate");
        var hasLegacyTemplate = HasParameter(@operator, "FileName");
        var template = hasTemplate
            ? GetStringParam(@operator, "FileNameTemplate", MetadataDefaultFileNameTemplate)
            : string.Empty;
        var legacyTemplate = hasLegacyTemplate
            ? GetStringParam(@operator, "FileName", "")
            : string.Empty;

        if (IsExplicitlyConfigured(@operator, "FileNameTemplate"))
        {
            return template;
        }

        if (!string.IsNullOrWhiteSpace(legacyTemplate))
        {
            return legacyTemplate;
        }

        if (!string.IsNullOrWhiteSpace(template))
        {
            return template;
        }

        return MetadataDefaultFileNameTemplate;
    }

    private string ResolveFormat(Operator @operator, string fileNameTemplate)
    {
        var explicitFormat = GetStringParam(@operator, "Format", "");
        if (!string.IsNullOrWhiteSpace(explicitFormat))
        {
            return explicitFormat.Trim().TrimStart('.').ToLowerInvariant();
        }

        var metadataTemplateExplicit = IsExplicitlyConfigured(@operator, "FileNameTemplate");
        var metadataTemplate = HasParameter(@operator, "FileNameTemplate")
            ? GetStringParam(@operator, "FileNameTemplate", MetadataDefaultFileNameTemplate)
            : MetadataDefaultFileNameTemplate;
        var legacyTemplate = HasParameter(@operator, "FileName")
            ? GetStringParam(@operator, "FileName", "")
            : string.Empty;

        var metadataExtension = Path.GetExtension(metadataTemplate);
        if (metadataTemplateExplicit)
        {
            if (!string.IsNullOrWhiteSpace(metadataExtension))
            {
                return metadataExtension.TrimStart('.').ToLowerInvariant();
            }

            var resolvedExtension = Path.GetExtension(fileNameTemplate);
            if (!string.IsNullOrWhiteSpace(resolvedExtension))
            {
                return resolvedExtension.TrimStart('.').ToLowerInvariant();
            }

            return "png";
        }

        var legacyExtension = Path.GetExtension(legacyTemplate);
        if (!string.IsNullOrWhiteSpace(legacyExtension))
        {
            return legacyExtension.TrimStart('.').ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(metadataExtension))
        {
            return metadataExtension.TrimStart('.').ToLowerInvariant();
        }

        return "png";
    }

    private int ResolveJpegQuality(Operator @operator)
    {
        var metadataQuality = GetIntParam(@operator, "Quality", 90, 1, 100);
        var legacyQuality = GetIntParam(@operator, "JpegQuality", metadataQuality, 1, 100);

        if (IsExplicitlyConfigured(@operator, "Quality"))
        {
            return metadataQuality;
        }

        if (HasParameter(@operator, "JpegQuality"))
        {
            return legacyQuality;
        }

        return metadataQuality;
    }

    private static bool HasParameter(Operator @operator, string name)
    {
        return @operator.Parameters.Any(parameter =>
            string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExplicitlyConfigured(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

        if (parameter == null)
        {
            return false;
        }

        return !string.Equals(parameter.ValueJson, parameter.DefaultValueJson, StringComparison.Ordinal);
    }
}
