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
    Version = "1.1.0"
)]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持灰度图或彩色图，可通过 UseRoi 限定局部搜索窗口。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数训练旋转梯度模板库。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "标注了各匹配目标中心十字、矩形包围框、匹配分数百分比与旋转角的可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "最优匹配目标在场景图像中的中心像素坐标 Position(X, Y)；未匹配时输出 (0, 0)。")]
[OutputPort("Angle", "旋转角度", PortDataType.Float, Description = "最优匹配目标相对于模板的估计旋转角度（单位：°）。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "场景中是否至少检出 1 个达到 MinScore 分数阈值的有效目标。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "最优匹配目标的梯度方向一致率得分（单位：%，范围 0~100）。")]
[OutputPort("Matches", "匹配列表", PortDataType.Any, Description = "按分数排序的有效匹配字典列表，每项包含 Position、X、Y、Angle 与 Score 字段。")]
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", Description = "离线模板图像文件路径；仅在未连接 Template 输入端口时加载，支持文件指纹缓存刷新。")]
[OperatorParam("MinScore", "最小分数(%)", "double", DefaultValue = 80.0, Min = 0.0, Max = 100.0, Description = "判定有效匹配的最低梯度方向一致率百分比阈值（0~100%）。")]
[OperatorParam("TopK", "返回候选数", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "经过位置非极大值抑制（NMS）后最多返回的高分匹配目标数量（1~10）。")]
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
    CoreApi = "自研 GradientShapeMatcher（OpenCvSharp.Mat 梯度计算、8 方向区间量化、由粗到精峰值搜索与位置 NMS）",
    ImplementationStrategy = "将模板边缘梯度方向量化为 8 个方向区间并按角度步长预训练旋转模板库，在场景或 ROI 内按方向一致率打分检索峰值；支持 TopK 多目标位置 NMS 以及基于 SHA256 指纹的引用计数 LRU 模板缓存。",
    TimeComplexity = "O(T * R * S)，其中 T 为模板梯度特征数，R 为旋转模板数量，S 为待搜索区域像素数",
    TypicalLatency = "GradientShapeMatchGoldenRunner 基准：512x384 合成图像 130 个用例全部通过，平均耗时约 92 ms。",
    SpaceComplexity = "O(R * T) 旋转模板特征存储，另加最多 8 个条目的引用计数 LRU 缓存",
    SuitableUseCases = new[]
    {
        "中等光照变化下轮廓边缘清晰的刚性零件或标识定位。",
        "目标具有明确梯度结构且旋转对称性可控的旋转不变匹配。",
        "配合 TopK 与位置 NMS 的同视野多实例形状检出。"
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
        disposeResource: static entry => entry.Matcher.Dispose(),
        comparer: StringComparer.Ordinal);

    internal int CachedMatcherCount => _matcherCache.Count;
    internal int RetiredCacheEntryCount => _matcherCache.RetiredCount;

    public override OperatorType OperatorType => OperatorType.GradientShapeMatch;

    public GradientShapeMatchOperator(ILogger<GradientShapeMatchOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var templatePath = GetStringParam(@operator, "TemplatePath", "");
        var minScore = GetDoubleParam(@operator, "MinScore", 80.0, min: 0.0, max: 100.0);
        var angleRange = GetIntParam(@operator, "AngleRange", 180, min: 0, max: 180);
        var angleStep = GetIntParam(@operator, "AngleStep", 1, min: 1, max: 10);
        var magnitudeThreshold = GetIntParam(@operator, "MagnitudeThreshold", 30, min: 0, max: 255);
        var topK = GetIntParam(@operator, "TopK", 1, min: 1, max: 10);
        var enableCache = GetBoolParam(@operator, "EnableCache", true);
        var useRoi = GetBoolParam(@operator, "UseRoi", false);
        var roiX = GetIntParam(@operator, "RoiX", 0, min: 0);
        var roiY = GetIntParam(@operator, "RoiY", 0, min: 0);
        var roiWidth = GetIntParam(@operator, "RoiWidth", 0, min: 0);
        var roiHeight = GetIntParam(@operator, "RoiHeight", 0, min: 0);

        Mat? templateFromInput = null;
        if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
        {
            templateFromInput = templateWrapper.GetMat();
        }

        var srcImage = imageWrapper.GetMat();
        var searchRegion = BuildSearchRegion(useRoi, roiX, roiY, roiWidth, roiHeight, srcImage.Width, srcImage.Height);

        try
        {
            var cacheKey = BuildCacheKey(templatePath, templateFromInput, angleRange, angleStep, magnitudeThreshold);
            var lease = GetOrCreateMatcher(cacheKey, enableCache, templatePath, templateFromInput, angleRange, angleStep, magnitudeThreshold);
            if (lease == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像或路径"));
            }

            try
            {
                var results = topK > 1
                    ? lease.Entry.Matcher.MatchTopK(srcImage, minScore, searchRegion, topK)
                    : new List<ShapeMatchResult> { lease.Entry.Matcher.Match(srcImage, minScore, searchRegion) };

                var bestResult = results.FirstOrDefault();
                var isMatch = bestResult.IsValid;
                var resultImage = srcImage.Clone();
                var boxColor = isMatch ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);

                foreach (var r in results)
                {
                    if (!r.IsValid)
                        continue;
                    var halfWidth = Math.Max(1, lease.Entry.TemplateWidth / 2);
                    var halfHeight = Math.Max(1, lease.Entry.TemplateHeight / 2);
                    Cv2.Rectangle(
                        resultImage,
                        new Point(r.Position.X - halfWidth, r.Position.Y - halfHeight),
                        new Point(r.Position.X + halfWidth, r.Position.Y + halfHeight),
                        boxColor,
                        2);
                    Cv2.DrawMarker(resultImage, r.Position, boxColor, MarkerTypes.Cross, 20, 2);
                    Cv2.PutText(
                        resultImage,
                        $"{r.Score:F1}% A={r.Angle:F0}",
                        new Point(r.Position.X - halfWidth, Math.Max(16, r.Position.Y - halfHeight - 5)),
                        HersheyFonts.HersheySimplex,
                        0.5,
                        boxColor,
                        1);
                }

                Cv2.PutText(resultImage, $"{(isMatch ? "OK" : "NG")}: Count={results.Count(r => r.IsValid)}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, boxColor, 2);

                var position = isMatch ? new Position(bestResult.Position.X, bestResult.Position.Y) : new Position(0, 0);
                var output = new Dictionary<string, object>
                {
                    ["IsMatch"] = isMatch,
                    ["Score"] = bestResult.Score,
                    ["Position"] = position,
                    ["X"] = position.X,
                    ["Y"] = position.Y,
                    ["Angle"] = bestResult.Angle,
                    ["TemplateWidth"] = lease.Entry.TemplateWidth,
                    ["TemplateHeight"] = lease.Entry.TemplateHeight,
                    ["DisplayWidth"] = lease.Entry.TemplateWidth,
                    ["DisplayHeight"] = lease.Entry.TemplateHeight,
                    ["CacheEnabled"] = enableCache,
                    ["TopK"] = topK,
                    ["MatchCount"] = results.Count(r => r.IsValid),
                    ["Matches"] = results.Where(r => r.IsValid).Select(r => new Dictionary<string, object>
                    {
                        ["Position"] = new Position(r.Position.X, r.Position.Y),
                        ["X"] = r.Position.X,
                        ["Y"] = r.Position.Y,
                        ["Angle"] = r.Angle,
                        ["Score"] = r.Score
                    }).ToList(),
                    ["SearchRegion"] = new Dictionary<string, object>
                    {
                        ["Enabled"] = useRoi,
                        ["X"] = searchRegion.X,
                        ["Y"] = searchRegion.Y,
                        ["Width"] = searchRegion.Width,
                        ["Height"] = searchRegion.Height
                    }
                };

                if (!isMatch)
                {
                    output["Message"] = "No gradient shape match above threshold.";
                }

                return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output)));
            }
            finally
            {
                lease.Dispose();
            }
        }
        catch (InvalidOperationException ex) when (ex.Message == "__MISSING_TEMPLATE__")
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像或路径"));
        }
        catch (GradientShapeMatchException ex) when (ex.FailureReason == "InvalidTemplate")
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(ex.Message));
        }
        catch (Exception ex)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"梯度形状匹配失败: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var minScore = GetDoubleParam(@operator, "MinScore", 80.0);
        if (minScore < 0 || minScore > 100)
        {
            return ValidationResult.Invalid("最小分数必须在 0-100 之间");
        }

        var angleRange = GetIntParam(@operator, "AngleRange", 180);
        if (angleRange < 0 || angleRange > 180)
        {
            return ValidationResult.Invalid("角度范围必须在 0-180 之间");
        }

        if (GetBoolParam(@operator, "UseRoi", false))
        {
            var roiWidth = GetIntParam(@operator, "RoiWidth", 0);
            var roiHeight = GetIntParam(@operator, "RoiHeight", 0);
            if (roiWidth <= 0 || roiHeight <= 0)
            {
                return ValidationResult.Invalid("启用 ROI 时，RoiWidth 和 RoiHeight 必须大于 0");
            }
        }

        var topK = GetIntParam(@operator, "TopK", 1);
        if (topK < 1 || topK > 10)
        {
            return ValidationResult.Invalid("TopK 必须在 1-10 之间");
        }

        return ValidationResult.Valid();
    }

    private MatcherLease? GetOrCreateMatcher(
        string cacheKey,
        bool enableCache,
        string templatePath,
        Mat? templateFromInput,
        int angleRange,
        int angleStep,
        int magnitudeThreshold)
    {
        if (enableCache && _matcherCache.TryAcquire(cacheKey, out var cachedLease))
        {
            return new MatcherLease(cachedLease);
        }

        if (!enableCache)
        {
            var uncached = CreateTrainedMatcherEntry(templatePath, templateFromInput, angleRange, angleStep, magnitudeThreshold);
            return uncached == null ? null : new MatcherLease(uncached);
        }

        // Probe availability before entering cache factory to preserve null return when template is missing.
        if ((templateFromInput == null || templateFromInput.Empty()) &&
            (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath)))
        {
            return null;
        }

        var lease = _matcherCache.GetOrAdd(
            cacheKey,
            _ =>
            {
                var created = CreateTrainedMatcherEntry(templatePath, templateFromInput, angleRange, angleStep, magnitudeThreshold);
                if (created == null)
                {
                    throw new InvalidOperationException("__MISSING_TEMPLATE__");
                }

                return created;
            });

        return new MatcherLease(lease);
    }

    private static CachedMatcherEntry? CreateTrainedMatcherEntry(
        string templatePath,
        Mat? templateFromInput,
        int angleRange,
        int angleStep,
        int magnitudeThreshold)
    {
        Mat? templateImage = null;
        var shouldDispose = false;
        GradientShapeMatcher? matcher = null;
        try
        {
            if (templateFromInput != null)
            {
                templateImage = templateFromInput;
            }
            else if (!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))
            {
                templateImage = Cv2.ImRead(templatePath, ImreadModes.Color);
                shouldDispose = true;
            }

            if (templateImage == null || templateImage.Empty())
            {
                return null;
            }

            matcher = new GradientShapeMatcher(magnitudeThreshold, angleStep);
            matcher.Train(templateImage, angleRange);
            return new CachedMatcherEntry(matcher, templateImage.Width, templateImage.Height);
        }
        catch
        {
            matcher?.Dispose();
            throw;
        }
        finally
        {
            if (shouldDispose)
            {
                templateImage?.Dispose();
            }
        }
    }

    private static Rect BuildSearchRegion(bool useRoi, int roiX, int roiY, int roiWidth, int roiHeight, int imageWidth, int imageHeight)
    {
        if (!useRoi)
        {
            return new Rect(0, 0, imageWidth, imageHeight);
        }

        var x = Math.Clamp(roiX, 0, imageWidth);
        var y = Math.Clamp(roiY, 0, imageHeight);
        var width = Math.Clamp(roiWidth, 0, imageWidth - x);
        var height = Math.Clamp(roiHeight, 0, imageHeight - y);
        return new Rect(x, y, width, height);
    }

    private static string BuildCacheKey(string templatePath, Mat? templateFromInput, int angleRange, int angleStep, int magnitudeThreshold)
    {
        if (templateFromInput != null && !templateFromInput.Empty())
        {
            var hash = ResourceFingerprint.ComputeMatPixelHash(templateFromInput);
            return $"input:{templateFromInput.Width}x{templateFromInput.Height}x{(int)templateFromInput.Type()}:{hash}:{angleRange}:{angleStep}:{magnitudeThreshold}";
        }

        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
        {
            return $"path:{templatePath}:missing:{angleRange}:{angleStep}:{magnitudeThreshold}";
        }

        return $"{ResourceFingerprint.BuildFileMetadataKey(templatePath)}:{angleRange}:{angleStep}:{magnitudeThreshold}";
    }

    public void Dispose()
    {
        _matcherCache.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class CachedMatcherEntry
    {
        public CachedMatcherEntry(GradientShapeMatcher matcher, int templateWidth, int templateHeight)
        {
            Matcher = matcher;
            TemplateWidth = templateWidth;
            TemplateHeight = templateHeight;
        }

        public GradientShapeMatcher Matcher { get; }
        public int TemplateWidth { get; }
        public int TemplateHeight { get; }
    }

    private sealed class MatcherLease : IDisposable
    {
        private RefCountedResourceCache<string, CachedMatcherEntry>.Lease? _cacheLease;
        private CachedMatcherEntry? _standaloneEntry;

        public MatcherLease(RefCountedResourceCache<string, CachedMatcherEntry>.Lease cacheLease)
        {
            _cacheLease = cacheLease;
            Entry = cacheLease.Resource;
        }

        public MatcherLease(CachedMatcherEntry standaloneEntry)
        {
            _standaloneEntry = standaloneEntry;
            Entry = standaloneEntry;
        }

        public CachedMatcherEntry Entry { get; }

        public void Dispose()
        {
            Interlocked.Exchange(ref _cacheLease, null)?.Dispose();
            Interlocked.Exchange(ref _standaloneEntry, null)?.Matcher.Dispose();
        }
    }
}
