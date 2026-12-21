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
    Version = "1.3.0"
)]
[OperatorImageContractProvider(typeof(GradientShapeMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(GradientShapeMatchCore))]
[OperatorGenerationDependency(typeof(GradientShapeMatcher))]
[OperatorGenerationDependency(typeof(GradientShapeMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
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
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", IsRequired = false, Description = "离线模板图像文件路径；仅在未连接 Template 输入端口时加载，支持文件指纹缓存刷新。")]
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
    private readonly RefCountedResourceCache<string, CachedOfflineTemplate> _offlineTemplateCache = new(
        defaultCapacity: MaxMatcherCacheEntries,
        disposeResource: static entry => entry.Dispose(),
        comparer: StringComparer.Ordinal);
    private int _offlineTemplateDecodeCount;

    internal int CachedMatcherCount => _matcherCache.Count;
    internal int CachedOfflineTemplateCount => _offlineTemplateCache.Count;
    internal int OfflineTemplateDecodeCount => Volatile.Read(ref _offlineTemplateDecodeCount);
    internal int RetiredCacheEntryCount => _matcherCache.RetiredCount;

    public override OperatorType OperatorType => OperatorType.GradientShapeMatch;

    public GradientShapeMatchOperator(ILogger<GradientShapeMatchOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GradientShapeMatchCore.TryNormalizeInputPorts(inputs, out var normalizeError))
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        if (!GradientShapeMatchCore.TryParseParameters(@operator, out var p, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));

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

        OfflineTemplateLease? offlineTemplateLease = null;
        try
        {
            if (templateFromInput == null)
            {
                if (string.IsNullOrWhiteSpace(p.TemplatePath) || !File.Exists(p.TemplatePath))
                    return Task.FromResult(OperatorExecutionOutput.Failure("未提供模板图像或路径"));
                if (!TryAcquireOfflineTemplate(p.TemplatePath, p.EnableCache, out offlineTemplateLease, out var offlineError))
                    return Task.FromResult(OperatorExecutionOutput.Failure(offlineError));
            }

            var (searchGray8, templateGray8, ownedTemplateGray8, precomputedTemplateHash) = offlineTemplateLease != null
                ? PrepareMatchImagePairWithCachedOffline(srcImage, offlineTemplateLease.Entry)
                : PrepareMatchImagePairWithInput(srcImage, templateFromInput!);
            try
            {
                using var lease = GetOrCreateModel(p, templateGray8, precomputedTemplateHash, cancellationToken);
                if (!GradientShapeMatchCore.TryValidateSearchRegionForModel(searchRoi, lease.Entry.Model, out var fitError))
                    return Task.FromResult(OperatorExecutionOutput.Failure(fitError));

                short[] sceneGx, sceneGy;
                Mat? roiSubMat = null;
                try
                {
                    var searchMat = p.UseRoi
                        ? (roiSubMat = new Mat(searchGray8, new Rect(searchRoi.X, searchRoi.Y, searchRoi.Width, searchRoi.Height)))
                        : searchGray8;
                    ExtractSobelGradientsFromGray8(searchMat, out sceneGx, out sceneGy);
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
                var resultImage = EnsureDepthSafeBgr8Canvas(srcImage, searchGray8);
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
            finally
            {
                searchGray8.Dispose();
                ownedTemplateGray8?.Dispose();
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
        finally
        {
            offlineTemplateLease?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => GradientShapeMatchCore.ValidateParameters(@operator);

    private MatcherLease GetOrCreateModel(
        GradientParsedParameters p,
        Mat templateGray8,
        string? precomputedTemplateHash,
        CancellationToken cancellationToken)
    {
        if (!p.EnableCache)
        {
            var uncached = CreateTrainedModelEntry(p, templateGray8, cancellationToken);
            return new MatcherLease(null, uncached);
        }

        var cacheKey = BuildCacheKey(p, templateGray8, precomputedTemplateHash);
        if (_matcherCache.TryAcquire(cacheKey, out var cachedLease))
            return new MatcherLease(cachedLease, null);

        var lease = _matcherCache.GetOrAdd(cacheKey, _ =>
            CreateTrainedModelEntry(p, templateGray8, cancellationToken));
        return new MatcherLease(lease, null);
    }

    private bool TryAcquireOfflineTemplate(
        string templatePath,
        bool enableCache,
        out OfflineTemplateLease? lease,
        out string error)
    {
        lease = null;
        error = string.Empty;

        if (!enableCache)
        {
            if (!TryDecodeOfflineTemplateEntry(templatePath, out var standalone, out error))
                return false;
            lease = new OfflineTemplateLease(null, standalone);
            return true;
        }

        string fileKey;
        try
        {
            fileKey = BuildOfflineTemplateFileKey(templatePath);
        }
        catch (Exception ex)
        {
            error = $"离线模板读取失败: {ex.Message}";
            return false;
        }

        if (_offlineTemplateCache.TryAcquire(fileKey, out var hitLease))
        {
            lease = new OfflineTemplateLease(hitLease, null);
            return true;
        }

        string? decodeFailure = null;
        try
        {
            var cacheLease = _offlineTemplateCache.GetOrAdd(fileKey, _ =>
            {
                if (!TryDecodeOfflineTemplateEntry(templatePath, out var entry, out var err))
                {
                    decodeFailure = err;
                    throw new InvalidOperationException("__GRAD_OFFLINE_DECODE_FAIL__");
                }

                return entry!;
            });
            lease = new OfflineTemplateLease(cacheLease, null);
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message == "__GRAD_OFFLINE_DECODE_FAIL__" && decodeFailure != null)
        {
            error = decodeFailure;
            return false;
        }
    }

    private bool TryDecodeOfflineTemplateEntry(
        string templatePath,
        out CachedOfflineTemplate? entry,
        out string error)
    {
        entry = null;
        Mat? decoded = null;
        Mat? luma = null;
        Mat? independentGray8 = null;
        try
        {
            var bytes = File.ReadAllBytes(templatePath);
            if (bytes.Length == 0)
            {
                error = "离线模板图像解码失败或为空";
                return false;
            }

            Interlocked.Increment(ref _offlineTemplateDecodeCount);
            decoded = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
            if (decoded.Empty())
            {
                error = "离线模板图像解码失败或为空";
                return false;
            }

            if (!TryValidateOfflineTemplateMat(decoded, out error))
                return false;

            var originalDepth = decoded.Depth();
            luma = EnsureDepthSafeSingleChannelGray(decoded);
            decoded.Dispose();
            decoded = null;

            if (originalDepth == MatType.CV_8U)
            {
                var hash = ResourceFingerprint.ComputeMatPixelHash(luma);
                entry = new CachedOfflineTemplate(originalDepth, luma, 0.0, 255.0, luma, hash, ownsIndependentGray8: false);
                luma = null;
                return true;
            }

            Cv2.MinMaxLoc(luma, out double minT, out double maxT);
            independentGray8 = QuantizeLumaTo8U(luma, minT, maxT);
            var independentHash = ResourceFingerprint.ComputeMatPixelHash(independentGray8);
            entry = new CachedOfflineTemplate(originalDepth, luma, minT, maxT, independentGray8, independentHash, ownsIndependentGray8: true);
            luma = null;
            independentGray8 = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"离线模板图像解码失败: {ex.Message}";
            return false;
        }
        finally
        {
            independentGray8?.Dispose();
            luma?.Dispose();
            decoded?.Dispose();
        }
    }

    private static string BuildOfflineTemplateFileKey(string path)
    {
        using var stream = File.OpenRead(path);
        var sha = Convert.ToHexString(SHA256.HashData(stream));
        return $"{ResourceFingerprint.BuildFileMetadataKey(path)}|{sha}";
    }

    private static (Mat SearchGray8, Mat TemplateGray8, Mat? OwnedTemplateGray8, string? PrecomputedTemplateHash)
        PrepareMatchImagePairWithInput(Mat searchSrc, Mat templateSrc)
    {
        var (search8, template8) = PrepareMatchImagePair(searchSrc, templateSrc);
        return (search8, template8, template8, null);
    }

    private static (Mat SearchGray8, Mat TemplateGray8, Mat? OwnedTemplateGray8, string? PrecomputedTemplateHash)
        PrepareMatchImagePairWithCachedOffline(Mat searchSrc, CachedOfflineTemplate cachedTemplate)
    {
        var searchDepth = searchSrc.Depth();
        using var searchLuma = EnsureDepthSafeSingleChannelGray(searchSrc);

        if (searchDepth != MatType.CV_8U && searchDepth == cachedTemplate.OriginalDepth)
        {
            Cv2.MinMaxLoc(searchLuma, out double minS, out double maxS);
            var jointMin = Math.Min(minS, cachedTemplate.LumaMin);
            var jointMax = Math.Max(maxS, cachedTemplate.LumaMax);
            var search8 = QuantizeLumaTo8U(searchLuma, jointMin, jointMax);
            try
            {
                var jointTemplate8 = QuantizeLumaTo8U(cachedTemplate.SingleChannelLuma, jointMin, jointMax);
                return (search8, jointTemplate8, jointTemplate8, null);
            }
            catch
            {
                search8.Dispose();
                throw;
            }
        }

        var independentSearch8 = ConvertLumaTo8U(searchLuma);
        return (independentSearch8, cachedTemplate.IndependentGray8, null, cachedTemplate.IndependentGray8Hash);
    }

    private static CachedMatcherEntry CreateTrainedModelEntry(GradientParsedParameters p, Mat templateGray8, CancellationToken cancellationToken)
    {
        ExtractSobelGradientsFromGray8(templateGray8, out var gx, out var gy);
        return new CachedMatcherEntry(GradientShapeMatchCore.TrainModel(
            gx, gy, templateGray8.Width, templateGray8.Height, p.MagnitudeThreshold, p.AngleRange, p.AngleStep, cancellationToken));
    }

    private static bool TryValidateOfflineTemplateMat(Mat mat, out string error)
    {
        var channels = mat.Channels();
        if (channels != 1 && channels != 3 && channels != 4)
        {
            error = $"[IMAGE_CHANNELS_UNSUPPORTED] 离线模板图像不支持 {channels} 通道（仅支持 1/3/4 通道）";
            return false;
        }

        var depth = mat.Depth();
        var supportedDepth = depth == MatType.CV_8U ||
                             depth == MatType.CV_16U ||
                             depth == MatType.CV_16S ||
                             depth == MatType.CV_32F ||
                             depth == MatType.CV_64F;
        if (!supportedDepth)
        {
            error = $"[IMAGE_DEPTH_UNSUPPORTED] 离线模板图像不支持位深 {depth}";
            return false;
        }

        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(mat, quiet: true))
        {
            error = "[IMAGE_NONFINITE_INPUT] 离线模板浮点图像包含 NaN 或 Infinity";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static (Mat SearchGray8, Mat TemplateGray8) PrepareMatchImagePair(Mat searchSrc, Mat templateSrc)
    {
        var searchDepth = searchSrc.Depth();
        var templateDepth = templateSrc.Depth();

        Mat? searchLuma = null;
        Mat? templateLuma = null;
        try
        {
            searchLuma = EnsureDepthSafeSingleChannelGray(searchSrc);
            templateLuma = EnsureDepthSafeSingleChannelGray(templateSrc);

            if (searchDepth != MatType.CV_8U && searchDepth == templateDepth)
            {
                Cv2.MinMaxLoc(searchLuma, out double minS, out double maxS);
                Cv2.MinMaxLoc(templateLuma, out double minT, out double maxT);
                var jointMin = Math.Min(minS, minT);
                var jointMax = Math.Max(maxS, maxT);

                var search8 = QuantizeLumaTo8U(searchLuma, jointMin, jointMax);
                try
                {
                    var template8 = QuantizeLumaTo8U(templateLuma, jointMin, jointMax);
                    return (search8, template8);
                }
                catch
                {
                    search8.Dispose();
                    throw;
                }
            }

            var independentSearch8 = ConvertLumaTo8U(searchLuma);
            try
            {
                var independentTemplate8 = ConvertLumaTo8U(templateLuma);
                return (independentSearch8, independentTemplate8);
            }
            catch
            {
                independentSearch8.Dispose();
                throw;
            }
        }
        finally
        {
            searchLuma?.Dispose();
            templateLuma?.Dispose();
        }
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat ConvertLumaTo8U(Mat luma)
    {
        if (luma.Type() == MatType.CV_8UC1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        return QuantizeLumaTo8U(luma, minVal, maxVal);
    }

    private static Mat QuantizeLumaTo8U(Mat luma, double minVal, double maxVal)
    {
        var gray8 = new Mat();
        try
        {
            if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
                return gray8;
            }

            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
                return gray8;
            }

            // Overflow-safe half-scaling for extreme CV_64F dynamic ranges (e.g. ±1e308).
            using var half = new Mat();
            luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (double.IsFinite(halfRange) && double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
            {
                half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                return gray8;
            }

            Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
            return gray8;
        }
        catch
        {
            gray8.Dispose();
            throw;
        }
    }

    private static void ExtractSobelGradientsFromGray8(Mat gray8, out short[] gx, out short[] gy)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        Cv2.Sobel(gray8, gradX, MatType.CV_16S, 1, 0, 3);
        Cv2.Sobel(gray8, gradY, MatType.CV_16S, 0, 1, 3);
        gx = CopyShortMat(gradX, gray8.Width, gray8.Height);
        gy = CopyShortMat(gradY, gray8.Width, gray8.Height);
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

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src, Mat searchGray8)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        return OperatorImageDepthHelper.EnsureBgrColor(searchGray8);
    }

    private static void DrawVisualization(Mat resultImage, IReadOnlyList<GradientRestoredMatch> matches, bool isMatch, bool useRoi, GradientSearchRoi roi)
    {
        if (useRoi)
            DrawSafeRectangle(resultImage, new Rect(roi.X, roi.Y, roi.Width, roi.Height), new Scalar(255, 200, 0), 1);

        var boxColor = isMatch ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
        foreach (var m in matches)
        {
            var poly = m.Corners.Select(static c => new Point((int)Math.Floor(c.X + 0.5), (int)Math.Floor(c.Y + 0.5))).ToArray();
            for (var i = 0; i < poly.Length; i++)
            {
                var p1 = poly[i];
                var p2 = poly[(i + 1) % poly.Length];
                DrawSafeLineSegment(resultImage, p1.X, p1.Y, p2.X, p2.Y, boxColor, 2);
            }

            DrawSafeCross(resultImage, new Point(m.SceneX, m.SceneY), 10, boxColor, 2);
            DrawSafeText(
                resultImage,
                $"{m.Score:F1}% A={m.Angle:F0}",
                new Point(Math.Max(2, m.BoundingX), Math.Max(16, m.BoundingY - 5)),
                HersheyFonts.HersheySimplex,
                0.5,
                boxColor,
                1);
        }

        DrawSafeText(resultImage, $"{(isMatch ? "OK" : "NG")}: Count={matches.Count}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, boxColor, 2);
    }

    private static void DrawSafeRectangle(Mat canvas, Rect rect, Scalar color, int thickness)
    {
        var x1 = rect.X;
        var y1 = rect.Y;
        var x2 = rect.X + Math.Max(0, rect.Width - 1);
        var y2 = rect.Y + Math.Max(0, rect.Height - 1);
        DrawSafeLineSegment(canvas, x1, y1, x2, y1, color, thickness);
        DrawSafeLineSegment(canvas, x2, y1, x2, y2, color, thickness);
        DrawSafeLineSegment(canvas, x2, y2, x1, y2, color, thickness);
        DrawSafeLineSegment(canvas, x1, y2, x1, y1, color, thickness);
    }

    private static void DrawSafeCross(Mat canvas, Point center, int halfSize, Scalar color, int thickness)
    {
        DrawSafeLineSegment(canvas, center.X - halfSize, center.Y, center.X + halfSize, center.Y, color, thickness);
        DrawSafeLineSegment(canvas, center.X, center.Y - halfSize, center.X, center.Y + halfSize, color, thickness);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        foreach (var seg in GradientShapeMatchCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var pad = Math.Max(2, thickness);
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Width, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Height, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY)
                continue;

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static void DrawSafeText(Mat canvas, string text, Point org, HersheyFonts fontFace, double fontScale, Scalar color, int thickness)
    {
        var size = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness + 2);
        var minX = Math.Max(0, org.X - pad);
        var minY = Math.Max(0, org.Y - size.Height - pad);
        var maxX = Math.Min(canvas.Width, org.X + size.Width + pad);
        var maxY = Math.Min(canvas.Height, org.Y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
            return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(org.X - minX, org.Y - minY), fontFace, fontScale, color, thickness);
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

    private static string BuildCacheKey(GradientParsedParameters p, Mat templateGray8, string? precomputedHash)
    {
        var hash = precomputedHash ?? ResourceFingerprint.ComputeMatPixelHash(templateGray8);
        return $"gray8:{templateGray8.Width}x{templateGray8.Height}x{(int)templateGray8.Type()}:{hash}:{p.AngleRange}:{p.AngleStep}:{p.MagnitudeThreshold}";
    }

    public void Dispose()
    {
        _matcherCache.Dispose();
        _offlineTemplateCache.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class CachedOfflineTemplate(
        MatType originalDepth,
        Mat singleChannelLuma,
        double lumaMin,
        double lumaMax,
        Mat independentGray8,
        string independentGray8Hash,
        bool ownsIndependentGray8) : IDisposable
    {
        public MatType OriginalDepth { get; } = originalDepth;
        public Mat SingleChannelLuma { get; } = singleChannelLuma;
        public double LumaMin { get; } = lumaMin;
        public double LumaMax { get; } = lumaMax;
        public Mat IndependentGray8 { get; } = independentGray8;
        public string IndependentGray8Hash { get; } = independentGray8Hash;

        public void Dispose()
        {
            if (ownsIndependentGray8)
            {
                IndependentGray8.Dispose();
            }

            SingleChannelLuma.Dispose();
        }
    }

    private sealed class OfflineTemplateLease(
        RefCountedResourceCache<string, CachedOfflineTemplate>.Lease? cacheLease,
        CachedOfflineTemplate? standaloneEntry) : IDisposable
    {
        private RefCountedResourceCache<string, CachedOfflineTemplate>.Lease? _cacheLease = cacheLease;
        private CachedOfflineTemplate? _standaloneEntry = standaloneEntry;
        public CachedOfflineTemplate Entry { get; } = cacheLease != null ? cacheLease.Resource : standaloneEntry!;

        public void Dispose()
        {
            Interlocked.Exchange(ref _cacheLease, null)?.Dispose();
            Interlocked.Exchange(ref _standaloneEntry, null)?.Dispose();
        }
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
