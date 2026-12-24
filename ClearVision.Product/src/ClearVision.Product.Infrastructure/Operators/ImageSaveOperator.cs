// ImageSaveOperator.cs
// 图像保存算子 - Sprint 3 Task 3.6b
// NG 图像存档，支持多种格式
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像保存算子
/// 
/// 功能：
/// - 保存图像到指定路径
/// - 支持 PNG/JPEG/BMP/TIFF 格式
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
    IconName = "save",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "带路径防穿越校验、位深安全编码与重名序号防覆盖保护的原子图像落盘",
    CoreApi = "OpenCvSharp.Cv2.ImEncode + 临时文件原子替换 (File.Move) + 时间戳/GUID 模板渲染",
    ImplementationStrategy = "展开文件名中的时间戳与 GUID 占位符，严格拦截含目录分隔符、盘符或 .. 的非法路径穿越文件名并校验目标路径 Containment，按目标格式原生编码能力决定直接编码或安全拆通道/防溢出线性归一化转 CV_8U，先在内存完成 OpenCV 图像编码再通过同目录临时文件原子落盘。",
    TimeComplexity = "O(W * H * C)，与图像像素总数和通道数呈线性关系，受编解码压缩与磁盘写入吞吐约束",
    TypicalLatency = "1080p JPEG 编码落盘通常 5~25 ms；无损 PNG 通常 15~60 ms",
    SpaceComplexity = "O(W * H * C) 编码字节缓冲区与可选临时位深转换缓冲",
    SuitableUseCases = new[] { "条件分支判定为 NG 后自动归档现场缺陷原图或带标注框的复判证据图。", "调试采图或算法验证阶段按时间戳与唯一 GUID 批量留存测试样本集。" },
    UnsuitableUseCases = new[] { "无节流全帧率连续同步保存高分辨率无损大图（易打满磁盘 IOPS 并拖慢主检测节拍）。", "需要保留 16 位/32 位浮点原始科学图像深度但模板后缀设为 .jpg 或 .bmp 的场景（会自动安全归一化为 8 位）。" },
    KnownLimitations = new[] { "FileNameTemplate 严格只允许纯文件名（不得包含子目录分隔符 /、\\、盘符或 ..），目录层级必须配置在 Directory 参数中。", "Quality 质量参数仅在最终保存格式为 .jpg / .jpeg 时生效，对 .png、.bmp 与 .tiff 格式无影响。" },
    Dependencies = new[] { "OpenCvSharp4" }
)]
[OperatorImageContractProvider(typeof(ImageSaveImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageSaveCore))]
[OperatorGenerationDependency(typeof(ImageSaveImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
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
[OperatorParam("FileNameTemplate", "命名规则", "string", DefaultValue = "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg", Description = "纯文件名模板（严禁含目录分隔符），支持 {yyyyMMdd_HHmmss}、{date}、{time}、{Guid} 占位符及 .jpg/.png/.bmp/.tiff 扩展名。")]
[OperatorParam("Quality", "质量", "int", DefaultValue = 90, Min = 1, Max = 100, Description = "JPEG 有损压缩编码质量（范围 1~100，数值越高画质越清晰且文件越大；仅对 jpg/jpeg 扩展名生效）。")]
public class ImageSaveOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageSave;

    public ImageSaveOperator(ILogger<ImageSaveOperator> logger) : base(logger) { }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageSaveCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        if (!ImageSaveCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (!TryGetInputImage(inputs, ImageSaveCore.ImagePortName, out var imageWrapper) || imageWrapper == null)
        {
            return OperatorExecutionOutput.Failure("未提供输入图像");
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return OperatorExecutionOutput.Failure(contractError);
        }

        var mat = imageWrapper.MatReadOnly;
        if (!ImageSaveCore.TryValidateDimensions(mat.Width, mat.Height, out var dimError))
        {
            return OperatorExecutionOutput.Failure(dimError);
        }

        string? tempPath = null;
        Mat? preparedMat = null;
        try
        {
            if (parameters.CreateFolder && !Directory.Exists(parameters.Directory))
            {
                Directory.CreateDirectory(parameters.Directory);
            }

            var expandedName = ImageSaveCore.ExpandFileNameTemplate(
                parameters.FileNameTemplate,
                timestampFormat: parameters.TimestampFormat);
            expandedName = ImageSaveCore.EnsureExtension(expandedName, parameters.Format);

            if (!ImageSaveCore.TryResolveContainedPath(parameters.Directory, expandedName, out _, out var pathError))
            {
                return OperatorExecutionOutput.Failure(pathError);
            }

            if (!ImageSaveCore.TryResolveUniqueOutputPath(
                    parameters.Directory,
                    expandedName,
                    parameters.Overwrite,
                    startCounter: 0,
                    out var actualFileName,
                    out var fullPath,
                    out var nextCounter,
                    out var uniqueError))
            {
                return OperatorExecutionOutput.Failure(uniqueError);
            }

            if (!ImageSaveCore.TryResolveContainedPath(parameters.Directory, actualFileName, out fullPath, out pathError))
            {
                return OperatorExecutionOutput.Failure(pathError);
            }

            var plan = ImageSaveCore.BuildEncodingPlan(parameters.Format, GetDepthName(mat.Depth()), mat.Channels());
            var formatParams = plan.NormalizedFormat == "jpg"
                ? new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, parameters.Quality) }
                : null;

            cancellationToken.ThrowIfCancellationRequested();

            var encodeMat = mat;
            if (plan.DropAlphaToBgr || plan.ConvertTo8Bit)
            {
                preparedMat = PrepareMatForEncoding(mat, plan);
                encodeMat = preparedMat;
            }

            var imageBytes = EncodeImage(plan.Extension, encodeMat, formatParams);

            var targetDir = Path.GetDirectoryName(fullPath) ?? parameters.Directory;
            var stagingPath = Path.Combine(targetDir, $".{actualFileName}.{Guid.NewGuid():N}.tmp");
            tempPath = stagingPath;
            await File.WriteAllBytesAsync(stagingPath, imageBytes, cancellationToken);

            if (parameters.Overwrite)
            {
                File.Move(stagingPath, fullPath, overwrite: true);
                tempPath = null;
            }
            else
            {
                var moved = false;
                while (!moved)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        File.Move(stagingPath, fullPath, overwrite: false);
                        tempPath = null;
                        moved = true;
                    }
                    catch (IOException) when (File.Exists(fullPath))
                    {
                        if (!ImageSaveCore.TryResolveUniqueOutputPath(
                                parameters.Directory,
                                expandedName,
                                overwrite: false,
                                startCounter: nextCounter,
                                out actualFileName,
                                out fullPath,
                                out nextCounter,
                                out uniqueError))
                        {
                            return OperatorExecutionOutput.Failure(uniqueError);
                        }

                        if (!ImageSaveCore.TryResolveContainedPath(parameters.Directory, actualFileName, out fullPath, out pathError))
                        {
                            return OperatorExecutionOutput.Failure(pathError);
                        }
                    }
                }
            }

            Logger.LogInformation("[ImageSave] 图像已保存: {Path}, 格式={Format}, 大小={Width}x{Height}",
                fullPath, parameters.Format, mat.Width, mat.Height);

            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "IsSuccess", true },
                { "Success", true },
                { "FilePath", fullPath },
                { "FileName", actualFileName },
                { "Format", parameters.Format },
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
        finally
        {
            preparedMat?.Dispose();

            if (tempPath != null)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort cleanup of temp file
                }
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ImageSaveCore.ValidateParameters(@operator);
    }

    private static string GetDepthName(int depth)
    {
        return depth switch
        {
            MatType.CV_8U => "CV_8U",
            MatType.CV_8S => "CV_8S",
            MatType.CV_16U => "CV_16U",
            MatType.CV_16S => "CV_16S",
            MatType.CV_32S => "CV_32S",
            MatType.CV_32F => "CV_32F",
            MatType.CV_64F => "CV_64F",
            _ => depth.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    private static Mat PrepareMatForEncoding(Mat source, ImageSaveEncodingPlan plan)
    {
        var sourceChannels = source.Channels();
        var targetChannels = plan.DropAlphaToBgr && sourceChannels == 4 ? 3 : sourceChannels;

        if (!plan.ConvertTo8Bit)
        {
            // Only dropping alpha (4 -> 3) on CV_8U
            var split = Cv2.Split(source);
            Mat? merged = null;
            try
            {
                merged = new Mat();
                Cv2.Merge(new[] { split[0], split[1], split[2] }, merged);
                var result = merged;
                merged = null;
                return result;
            }
            catch
            {
                merged?.Dispose();
                throw;
            }
            finally
            {
                foreach (var ch in split)
                {
                    ch.Dispose();
                }
            }
        }

        // Convert channels safely to CV_8U using Split/Merge with a shared global range
        // (prevents Cv2.CvtColor crashes on 16S/64F and preserves cross-channel color ratios).
        var channels = Cv2.Split(source);
        var convertedChannels = new Mat[targetChannels];
        try
        {
            ComputeGlobalChannelRange(channels, targetChannels, out var globalMin, out var globalMax);
            for (var i = 0; i < targetChannels; i++)
            {
                convertedChannels[i] = ConvertSingleChannelTo8U(channels[i], globalMin, globalMax);
            }

            if (targetChannels == 1)
            {
                var single = convertedChannels[0];
                convertedChannels[0] = null!;
                return single;
            }

            var output = new Mat();
            try
            {
                Cv2.Merge(convertedChannels, output);
                return output;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }
        finally
        {
            foreach (var ch in channels)
            {
                ch.Dispose();
            }

            foreach (var ch in convertedChannels)
            {
                ch?.Dispose();
            }
        }
    }

    private static void ComputeGlobalChannelRange(Mat[] channels, int count, out double globalMin, out double globalMax)
    {
        globalMin = double.PositiveInfinity;
        globalMax = double.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            Cv2.MinMaxLoc(channels[i], out double chMin, out double chMax);
            if (!double.IsFinite(chMin) || !double.IsFinite(chMax))
            {
                throw new InvalidOperationException("IMAGE_NONFINITE_INPUT: 图像包含 NaN 或 Infinity 像素值。");
            }

            if (chMin < globalMin)
            {
                globalMin = chMin;
            }

            if (chMax > globalMax)
            {
                globalMax = chMax;
            }
        }
    }

    private static Mat ConvertSingleChannelTo8U(Mat singleChannel, double minVal, double maxVal)
    {
        var depth = singleChannel.Depth();
        if (depth == MatType.CV_8U)
        {
            return singleChannel.Clone();
        }

        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
        {
            throw new InvalidOperationException("IMAGE_NONFINITE_INPUT: 图像包含 NaN 或 Infinity 像素值。");
        }

        var range = maxVal - minVal;
        if (!double.IsFinite(range))
        {
            // Extreme CV_64F range overflow protection: scale by 0.5 before computing span.
            var halfMin = minVal * 0.5;
            var halfMax = maxVal * 0.5;
            var halfRange = halfMax - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (!double.IsFinite(halfRange) || halfRange <= 0.0 || !double.IsFinite(halfScale))
            {
                var fill = (byte)Math.Clamp(Math.Round(minVal), 0.0, 255.0);
                return new Mat(singleChannel.Rows, singleChannel.Cols, MatType.CV_8UC1, new Scalar(fill));
            }

            var halfDst = new Mat();
            try
            {
                using var scaled = new Mat();
                singleChannel.ConvertTo(scaled, MatType.CV_64FC1, 0.5, -halfMin);
                scaled.ConvertTo(halfDst, MatType.CV_8UC1, halfScale, 0.0);
                return halfDst;
            }
            catch
            {
                halfDst.Dispose();
                throw;
            }
        }

        if (range <= 1e-12)
        {
            var fill = (byte)Math.Clamp(Math.Round(minVal), 0.0, 255.0);
            return new Mat(singleChannel.Rows, singleChannel.Cols, MatType.CV_8UC1, new Scalar(fill));
        }

        var alpha = 255.0 / range;
        var beta = -minVal * alpha;
        if (!double.IsFinite(alpha) || !double.IsFinite(beta))
        {
            var fill = (byte)Math.Clamp(Math.Round(minVal), 0.0, 255.0);
            return new Mat(singleChannel.Rows, singleChannel.Cols, MatType.CV_8UC1, new Scalar(fill));
        }

        var dst = new Mat();
        try
        {
            singleChannel.ConvertTo(dst, MatType.CV_8UC1, alpha, beta);
            return dst;
        }
        catch
        {
            dst.Dispose();
            throw;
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
}
