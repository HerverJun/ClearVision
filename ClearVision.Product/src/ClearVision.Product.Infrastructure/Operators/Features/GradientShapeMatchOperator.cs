using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "梯度形状匹配",
    Description = "基于梯度方向特征的形状匹配，支持可选 ROI 搜索。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "shape-match",
    Version = "1.2.0"
)]
[OperatorGenerationDependency(typeof(GradientShapeMatchCore))]
[OperatorGenerationDependency(typeof(GradientShapeMatcher))]
[OperatorGenerationDependency(typeof(ResourceFingerprint))]
[OperatorParameterRule("TemplatePath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ResourceKind = OperatorResourceKind.TemplateResource, SatisfiedByInputPorts = new[] { "Template" }, ReasonCode = "GRADIENT_SHAPE_MATCH_TEMPLATE_FROM_PORT_OR_FILE")]
[OperatorParameterRule("RoiX", DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiY", DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiWidth", RequiredWhenAll = new[] { "UseRoi==true" }, DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("RoiHeight", RequiredWhenAll = new[] { "UseRoi==true" }, DisabledWhenAll = new[] { "UseRoi==false" }, HiddenWhenAll = new[] { "UseRoi==false" }, IgnoredWhenAll = new[] { "UseRoi==false" }, ReasonCode = "TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED")]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持灰度图或彩色图，可通过 UseRoi 限定局部搜索窗口。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数训练旋转梯度模板库。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "标注了各匹配目标中心十字、旋转包围框、匹配分数百分比与旋转角的可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "最优匹配目标在场景图像中的中心像素坐标 Position(X, Y)；未匹配时输出 (0, 0)。")]
[OutputPort("Angle", "旋转角度", PortDataType.Float, Description = "最优匹配目标相对于模板的估计旋转角度（单位：°）。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "场景中是否至少检出 1 个达到 MinScore 分数阈值的有效目标。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "最优匹配目标的梯度方向一致率得分（单位：%，范围 0~100）。")]
[OutputPort("Matches", "匹配列表", PortDataType.Any, Description = "按分数排序的有效匹配字典列表，每项包含 Position、X、Y、Angle、Score、BoundingBox 与 Corners 字段。")]
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", Description = "离线模板图像文件路径；仅在未连接 Template 输入端口时加载，支持文件指纹缓存刷新。")]
[OperatorParam("MinScore", "最小分数(%)", "double", DefaultValue = 80.0, Min = 0.0, Max = 100.0, Description = "判定有效匹配的最低梯度方向一致率百分比阈值（0~100%）。")]
[OperatorParam("TopK", "返回候选数", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "经过方向椭圆非极大值抑制（NMS）后最多返回的高分匹配目标数量（1~10）。")]
[OperatorParam("AngleRange", "角度范围(度)", "int", DefaultValue = 180, Min = 0, Max = 180, Description = "对称旋转搜索半范围（单位：°，0~180），实际训练与搜索区间为 [-AngleRange, +AngleRange]。")]
[OperatorParam("AngleStep", "角度步长", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "构建旋转梯度模板库的角度采样间隔（单位：°，1~10），步长越小角度越准但模板数越多。")]
[OperatorParam("MagnitudeThreshold", "梯度阈值", "int", DefaultValue = 30, Min = 0, Max = 255, Description = "提取有效边缘梯度特征点的最小梯度幅值阈值（0~255），用于滤除平坦区域噪声。")]
[OperatorParam("EnableCache", "启用缓存", "bool", DefaultValue = true, Description = "是否启用基于模板内容哈希与角度参数索引的引用计数 LRU 匹配器缓存（最多 8 项）。")]
[OperatorParam("UseRoi", "使用 ROI", "bool", DefaultValue = false, Description = "是否仅在由 RoiX、RoiY、RoiWidth、RoiHeight 指定的矩形区域内执行匹配搜索。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时，搜索区域左上角在场景图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时，搜索区域左上角在场景图像中的 Y 像素坐标（单位：px）。")]
[OperatorParam("RoiWidth", "ROI Width", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时搜索区域的像素宽度（单位：px，启用 ROI 时必须大于 0）。")]
[OperatorParam("RoiHeight", "ROI Height", "int", DefaultValue = 0, Min = 0, Max = 100000, Description = "启用 UseRoi 时搜索区域的像素高度（单位：px，启用 ROI 时必须大于 0）。")]
[AlgorithmInfo(
    Name = "梯度方向量化形状匹配",
    CoreApi = "GradientShapeMatchCore + OpenCvSharp.Cv2.Sobel（8 方向区间量化、零点锚定旋转模板库、由粗到精峰值搜索与方向椭圆 NMS）",
    ImplementationStrategy = "将模板边缘梯度方向量化为 8 个方向区间，围绕 (W-1)*0.5 几何中心按包含 0° 基准的对称角度网格预训练旋转模板库，在全图或裁剪后的有效 ROI 子图内按方向一致率检索峰值并还原至原图坐标；支持 TopK 方向椭圆 NMS 以及基于 SHA256 指纹的引用计数 LRU 模板缓存。",
    TimeComplexity = "O(T * R * S)，其中 T 为模板梯度特征数，R 为旋转模板数量，S 为待搜索区域像素数",
    TypicalLatency = "GradientShapeMatchGoldenRunner 基准：512x384 合成图像 130 个用例全部通过，平均耗时约 92 ms。",
    SpaceComplexity = "O(R * T) 旋转模板特征存储，另加最多 8 个条目的引用计数 LRU 缓存",
    SuitableUseCases = new[]
    {
        "中等光照变化下轮廓边缘清晰的刚性零件或标识定位。",
        "目标具有明确梯度结构且旋转对称性可控的旋转不变匹配。",
        "配合 TopK 与方向椭圆 NMS 的同视野多实例（含窄长目标）形状检出。"
    },
    UnsuitableUseCases = new[]
    {
        "有效梯度特征点少于 10 个的空白或极低纹理模板。",
        "存在显著尺度缩放变化的场景（本算子仅支持固定尺度匹配）。",
        "要求亚像素位姿与亚度级旋转拟合的高精度计量流程。"
    },
    KnownLimitations = new[]
    {
        "Score 为匹配方向一致率百分比（一致特征数 / 模板总特征数 * 100），而非灰度归一化相关系数。",
        "进程内匹配器缓存容量上限为 8 个条目，超出后按 LRU 策略淘汰回收。",
        "低特征模板（有效梯度特征少于 10 个）会直接触发 InvalidTemplate 硬失败。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class GradientShapeMatchOperator : OperatorBase, IDisposable
{
    private const int MaxMatcherCacheEntries = 8;
    private readonly RefCountedResourceCache<string, CachedMatcherEntry> _matcherCache = new(
        defaultCapacity: MaxMatcherCacheEntries,
        disposeResource: static entry => entry.Dispose(),
        comparer: StringComparer.Ordinal);

    internal int CachedMatcherCount => _matcherCache.Count;
    internal int RetiredCacheEntryCount => _matcherCache.RetiredCount;

    public override OperatorType OperatorType => OperatorType.GradientShapeMatch;

    public GradientShapeMatchOperator(ILogger<GradientShapeMatchOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        if (!GradientShapeMatchCore.TryParseParameters(@operator, out var p, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));

        var srcImage = imageWrapper.GetMat();
        if (srcImage.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("输入图像为空"));
        if (!GradientShapeMatchCore.TryResolveSearchRoi(p.UseRoi, p.RoiX, p.RoiY, p.RoiWidth, p.RoiHeight, srcImage.Width, srcImage.Height, out var searchRoi, out var roiError))
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));

        Mat? templateFromInput = null;
        if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
        {
            templateFromInput = templateWrapper.GetMat();
            if (templateFromInput.Empty())
                return Task.FromResult(OperatorExecutionOutput.Failure("输入模板图像为空"));
        }
        if (templateFromInput == null && (string.IsNullOrWhiteSpace(p.TemplatePath) || !File.Exists(p.TemplatePath)))
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像或路径"));

        try
        {
            using var lease = GetOrCreateModel(p, templateFromInput, cancellationToken);
            if (lease == null)
                return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像或路径"));
            if (!GradientShapeMatchCore.TryValidateSearchRegionForModel(searchRoi, lease.Entry.Model, out var fitError))
                return Task.FromResult(OperatorExecutionOutput.Failure(fitError));

            short[] sceneGx, sceneGy;
            Mat? roiSubMat = null;
            try
            {
                var searchMat = p.UseRoi
                    ? (roiSubMat = new Mat(srcImage, new Rect(searchRoi.X, searchRoi.Y, searchRoi.Width, searchRoi.Height)))
                    : srcImage;
                ExtractSobelGradients(searchMat, out sceneGx, out sceneGy);
            }
            finally
            {
                roiSubMat?.Dispose();
            }

            var restored = GradientShapeMatchCore.SearchScene(
                    sceneGx, sceneGy, searchRoi.Width, searchRoi.Height,
                    lease.Entry.Model, p.MagnitudeThreshold, p.MinScore, p.TopK, cancellationToken)
                .Select(c => GradientShapeMatchCore.RestoreSceneMatch(c, searchRoi, lease.Entry.TemplateWidth, lease.Entry.TemplateHeight))
                .ToList();

            var isMatch = restored.Count > 0;
            var best = isMatch ? restored[0] : default;
            var resultImage = ConvertToVisualizationBgr(srcImage);
            try
            {
                DrawVisualization(resultImage, restored, isMatch, p.UseRoi, searchRoi);
                var position = isMatch ? new Position(best.SceneX, best.SceneY) : new Position(0, 0);
                return Task.FromResult(OperatorExecutionOutput.Success(
                    CreateImageOutput(resultImage, BuildOutputDictionary(p, lease.Entry, searchRoi, restored, isMatch, best, position))));
            }
            catch
            {
                resultImage.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (GradientShapeMatchException ex) when (ex.FailureReason == "InvalidTemplate")
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(ex.Message));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"梯度形状匹配失败: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => GradientShapeMatchCore.ValidateParameters(@operator);

    private MatcherLease? GetOrCreateModel(GradientParsedParameters p, Mat? templateFromInput, CancellationToken cancellationToken)
    {
        if (!p.EnableCache)
        {
            var uncached = CreateTrainedModelEntry(p, templateFromInput, cancellationToken);
            return uncached == null ? null : new MatcherLease(null, uncached);
        }

        var cacheKey = BuildCacheKey(p, templateFromInput);
        if (_matcherCache.TryAcquire(cacheKey, out var cachedLease))
            return new MatcherLease(cachedLease, null);

        var lease = _matcherCache.GetOrAdd(cacheKey, _ =>
            CreateTrainedModelEntry(p, templateFromInput, cancellationToken) ?? throw new InvalidOperationException("__MISSING_TEMPLATE__"));
        return new MatcherLease(lease, null);
    }

    private static CachedMatcherEntry? CreateTrainedModelEntry(GradientParsedParameters p, Mat? templateFromInput, CancellationToken cancellationToken)
    {
        Mat? decodedTemplate = null;
        try
        {
            var templateImage = templateFromInput;
            if (templateImage == null)
            {
                if (string.IsNullOrWhiteSpace(p.TemplatePath) || !File.Exists(p.TemplatePath))
                    return null;
                decodedTemplate = Cv2.ImDecode(File.ReadAllBytes(p.TemplatePath), ImreadModes.Unchanged);
                templateImage = decodedTemplate;
            }
            if (templateImage == null || templateImage.Empty())
                return null;

            ExtractSobelGradients(templateImage, out var gx, out var gy);
            return new CachedMatcherEntry(GradientShapeMatchCore.TrainModel(
                gx, gy, templateImage.Width, templateImage.Height, p.MagnitudeThreshold, p.AngleRange, p.AngleStep, cancellationToken));
        }
        finally
        {
            decodedTemplate?.Dispose();
        }
    }

    private static void ExtractSobelGradients(Mat source, out short[] gx, out short[] gy)
    {
        Mat? convertedGray = null;
        try
        {
            var gray = source.Channels() switch
            {
                1 => source,
                3 => convertedGray = ConvertColor(source, ColorConversionCodes.BGR2GRAY),
                4 => convertedGray = ConvertColor(source, ColorConversionCodes.BGRA2GRAY),
                _ => throw new NotSupportedException($"不支持的图像通道数: {source.Channels()}")
            };
            using var gradX = new Mat();
            using var gradY = new Mat();
            Cv2.Sobel(gray, gradX, MatType.CV_16S, 1, 0, 3);
            Cv2.Sobel(gray, gradY, MatType.CV_16S, 0, 1, 3);
            gx = CopyShortMat(gradX, gray.Width, gray.Height);
            gy = CopyShortMat(gradY, gray.Width, gray.Height);
        }
        finally
        {
            convertedGray?.Dispose();
        }
    }

    private static short[] CopyShortMat(Mat mat, int width, int height)
    {
        var buffer = new short[width * height];
        var stepBytes = (long)mat.Step();
        if (mat.IsContinuous() && stepBytes == width * sizeof(short))
        {
            Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }
        var baseAddr = (long)mat.Data;
        for (var y = 0; y < height; y++)
            Marshal.Copy((nint)(baseAddr + (y * stepBytes)), buffer, y * width, width);
        return buffer;
    }

    private static Mat ConvertToVisualizationBgr(Mat src) => src.Channels() switch
    {
        1 => ConvertColor(src, ColorConversionCodes.GRAY2BGR),
        4 => ConvertColor(src, ColorConversionCodes.BGRA2BGR),
        _ => src.Clone()
    };

    private static Mat ConvertColor(Mat src, ColorConversionCodes code)
    {
        var dst = new Mat();
        Cv2.CvtColor(src, dst, code);
        return dst;
    }

    private static void DrawVisualization(Mat resultImage, IReadOnlyList<GradientRestoredMatch> matches, bool isMatch, bool useRoi, GradientSearchRoi roi)
    {
        if (useRoi)
            Cv2.Rectangle(resultImage, new Rect(roi.X, roi.Y, roi.Width, roi.Height), new Scalar(255, 200, 0), 1);

        var boxColor = isMatch ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
        foreach (var m in matches)
        {
            var poly = m.Corners.Select(static c => new Point((int)Math.Floor(c.X + 0.5), (int)Math.Floor(c.Y + 0.5))).ToArray();
            Cv2.Polylines(resultImage, new[] { poly }, isClosed: true, boxColor, 2);
            Cv2.DrawMarker(resultImage, new Point(m.SceneX, m.SceneY), boxColor, MarkerTypes.Cross, 20, 2);
            Cv2.PutText(resultImage, $"{m.Score:F1}% A={m.Angle:F0}", new Point(Math.Max(2, m.BoundingX), Math.Max(16, m.BoundingY - 5)), HersheyFonts.HersheySimplex, 0.5, boxColor, 1);
        }
        Cv2.PutText(resultImage, $"{(isMatch ? "OK" : "NG")}: Count={matches.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, boxColor, 2);
    }

    private static Dictionary<string, object> BuildOutputDictionary(
        GradientParsedParameters p, CachedMatcherEntry entry, GradientSearchRoi searchRoi,
        IReadOnlyList<GradientRestoredMatch> matches, bool isMatch, GradientRestoredMatch best, Position position)
    {
        static Dictionary<string, object> ToBox(GradientRestoredMatch m) =>
            new() { ["X"] = m.BoundingX, ["Y"] = m.BoundingY, ["Width"] = m.BoundingWidth, ["Height"] = m.BoundingHeight };
        static List<Position> ToCorners(GradientRestoredMatch m) =>
            m.Corners.Select(static c => new Position(c.X, c.Y)).ToList();

        var output = new Dictionary<string, object>
        {
            ["IsMatch"] = isMatch,
            ["Score"] = isMatch ? best.Score : 0.0,
            ["Position"] = position,
            ["X"] = position.X,
            ["Y"] = position.Y,
            ["Angle"] = isMatch ? best.Angle : 0.0,
            ["TemplateWidth"] = entry.TemplateWidth,
            ["TemplateHeight"] = entry.TemplateHeight,
            ["DisplayWidth"] = entry.TemplateWidth,
            ["DisplayHeight"] = entry.TemplateHeight,
            ["CacheEnabled"] = p.EnableCache,
            ["TopK"] = p.TopK,
            ["MatchCount"] = matches.Count,
            ["Matches"] = matches.Select(m => new Dictionary<string, object>
            {
                ["Position"] = new Position(m.SceneX, m.SceneY),
                ["X"] = m.SceneX,
                ["Y"] = m.SceneY,
                ["Angle"] = m.Angle,
                ["Score"] = m.Score,
                ["BoundingBox"] = ToBox(m),
                ["Corners"] = ToCorners(m)
            }).ToList(),
            ["SearchRegion"] = new Dictionary<string, object>
            {
                ["Enabled"] = p.UseRoi, ["X"] = searchRoi.X, ["Y"] = searchRoi.Y, ["Width"] = searchRoi.Width, ["Height"] = searchRoi.Height
            }
        };

        if (isMatch)
        {
            output["BoundingBox"] = ToBox(best);
            output["Corners"] = ToCorners(best);
        }
        else
        {
            output["Message"] = "No gradient shape match above threshold.";
        }
        return output;
    }

    private static string BuildCacheKey(GradientParsedParameters p, Mat? templateFromInput)
    {
        if (templateFromInput != null && !templateFromInput.Empty())
        {
            var hash = ResourceFingerprint.ComputeMatPixelHash(templateFromInput);
            return $"input:{templateFromInput.Width}x{templateFromInput.Height}x{(int)templateFromInput.Type()}:{hash}:{p.AngleRange}:{p.AngleStep}:{p.MagnitudeThreshold}";
        }
        using var stream = File.OpenRead(p.TemplatePath);
        var sha = Convert.ToHexString(SHA256.HashData(stream));
        return $"{ResourceFingerprint.BuildFileMetadataKey(p.TemplatePath)}|{sha}:{p.AngleRange}:{p.AngleStep}:{p.MagnitudeThreshold}";
    }

    public void Dispose()
    {
        _matcherCache.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class CachedMatcherEntry(GradientTrainedModel model) : IDisposable
    {
        private int _disposed;
        public GradientTrainedModel Model { get; } = model;
        public int TemplateWidth => Model.TemplateWidth;
        public int TemplateHeight => Model.TemplateHeight;
        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }

    private sealed class MatcherLease(
        RefCountedResourceCache<string, CachedMatcherEntry>.Lease? cacheLease,
        CachedMatcherEntry? standaloneEntry) : IDisposable
    {
        private RefCountedResourceCache<string, CachedMatcherEntry>.Lease? _cacheLease = cacheLease;
        private CachedMatcherEntry? _standaloneEntry = standaloneEntry;
        public CachedMatcherEntry Entry { get; } = cacheLease != null ? cacheLease.Resource : standaloneEntry!;
        public void Dispose()
        {
            Interlocked.Exchange(ref _cacheLease, null)?.Dispose();
            Interlocked.Exchange(ref _standaloneEntry, null)?.Dispose();
        }
    }
}
