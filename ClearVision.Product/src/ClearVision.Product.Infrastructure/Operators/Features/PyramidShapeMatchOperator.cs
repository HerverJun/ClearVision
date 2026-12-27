using System.Security.Cryptography;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using MatcherResult = ClearVision.Product.Infrastructure.ImageProcessing.ShapeMatchResult;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(DisplayName = "金字塔形状匹配", Description = "基于 LINEMOD 的金字塔模板匹配。", CategoryId = OperatorCategoryId.MatchingAndLocalization, IconName = "pyramid-match", Version = "1.2.0")]
[OperatorImageContractProvider(typeof(PyramidShapeMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(PyramidShapeMatchCore))]
[OperatorGenerationDependency(typeof(PyramidShapeMatchImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(TemplateMatcher))]
[OperatorGenerationDependency(typeof(LineModShapeMatcher))]
[OperatorGenerationDependency(typeof(ShapeDescriptorMatcher))]
[OperatorGenerationDependency(typeof(MatcherResult))]
[OperatorGenerationDependency(typeof(ResourceFingerprint))]
[OperatorParameterRule("TemplatePath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ResourceKind = OperatorResourceKind.TemplateResource, SatisfiedByInputPorts = new[] { "Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_RESOURCE_OPTIONAL")]
[OperatorParameterRule("AngleRange", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("AngleStep", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("PyramidLevels", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("MagnitudeThreshold", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("WeakThreshold", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("StrongThreshold", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("NumFeatures", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("SpreadT", DisabledWhenAll = new[] { "MatchMode!=Template" }, HiddenWhenAll = new[] { "MatchMode!=Template" }, IgnoredWhenAll = new[] { "MatchMode!=Template" }, ReasonCode = "PYRAMID_SHAPE_MATCH_TEMPLATE_ONLY")]
[OperatorParameterRule("DescriptorTypes", DisabledWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, HiddenWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, IgnoredWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, ReasonCode = "PYRAMID_SHAPE_MATCH_SHAPE_DESCRIPTOR_ONLY")]
[OperatorParameterRule("PreFilterArea", DisabledWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, HiddenWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, IgnoredWhenAll = new[] { "MatchMode!=ShapeDescriptor" }, ReasonCode = "PYRAMID_SHAPE_MATCH_SHAPE_DESCRIPTOR_ONLY")]
[OperatorParameterRule("AreaTolerance", DisabledWhenAny = new[] { "MatchMode!=ShapeDescriptor", "PreFilterArea==false" }, HiddenWhenAny = new[] { "MatchMode!=ShapeDescriptor", "PreFilterArea==false" }, IgnoredWhenAny = new[] { "MatchMode!=ShapeDescriptor", "PreFilterArea==false" }, ReasonCode = "PYRAMID_SHAPE_MATCH_AREA_TOLERANCE_REQUIRES_PREFILTER")]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持灰度图或彩色图。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数训练 LINEMOD 或形状描述符匹配器。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了检出目标矩形框、中心十字、匹配百分比分数及旋转角度叠加信息的可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "主匹配目标在场景图像中的像素位置坐标（注意模板模式与形状描述符模式的位置语义不同）。")]
[OutputPort("Angle", "旋转角度", PortDataType.Float, Description = "主匹配目标相对于模板的估计旋转角度（单位：°）。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "是否至少检出 1 个得分不低于 MinScore 百分比阈值的有效匹配目标。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "主匹配目标的形状相似度百分比得分（单位：%，范围 0~100）。")]
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", IsRequired = false, Description = "离线模板图像文件路径；未连接 Template 端口时按文件元数据指纹加载并缓存匹配器（上限 8 项）。")]
[OperatorParam("MinScore", "最小分数(%)", "double", DefaultValue = 80.0, Min = 0.0, Max = 100.0, Description = "判定目标匹配有效的最低百分比得分阈值（0.0~100.0%）。")]
[OperatorParam("AngleRange", "角度范围(度)", "int", DefaultValue = 180, Min = 0, Max = 180, Description = "Template 模式下旋转模板训练的对称角度半范围（单位：°，0~180）。")]
[OperatorParam("AngleStep", "角度步长", "int", DefaultValue = 5, Min = 1, Max = 45, Description = "Template 模式下构建旋转模板库的角度采样间隔（单位：°，1~45）。")]
[OperatorParam("PyramidLevels", "金字塔层数", "int", DefaultValue = 3, Min = 1, Max = 5, Description = "Template 模式下 LINEMOD 多分辨率搜索构建的图像金字塔层数（1~5 层）。")]
[OperatorParam("MagnitudeThreshold", "梯度阈值", "int", DefaultValue = 30, Min = 0, Max = 255, Description = "Template 模式历史兼容梯度阈值（0~255）；当前 LINEMOD 主路径以 WeakThreshold/StrongThreshold 为准。")]
[OperatorParam("WeakThreshold", "弱梯度阈值", "double", DefaultValue = 30.0, Min = 0.0, Max = 255.0, Description = "LINEMOD 梯度方向量化阶段保留候选边缘像素的弱梯度幅值下限（0.0~255.0）。")]
[OperatorParam("StrongThreshold", "强梯度阈值", "double", DefaultValue = 60.0, Min = 0.0, Max = 255.0, Description = "LINEMOD 模板特征筛选阶段提取显著结构特征点的强梯度幅值阈值（0.0~255.0）。")]
[OperatorParam("NumFeatures", "特征点数量", "int", DefaultValue = 150, Min = 50, Max = 8191, Description = "Template 模式下单个旋转模板最多提取的稀疏梯度方向特征点数量（50~8191）。")]
[OperatorParam("SpreadT", "方向扩展范围", "int", DefaultValue = 4, Min = 1, Max = 16, Description = "LINEMOD 响应图计算中对邻域梯度方向做空间或运算扩散的邻域步长半径（1~16 px）。")]
[OperatorParam("MaxMatches", "最大匹配数", "int", DefaultValue = 10, Min = 1, Max = 100, Description = "单帧场景中最多返回并写入 Matches 列表的有效匹配目标上限（1~100）。")]
[OperatorParam("MatchMode", "匹配模式", "enum", DefaultValue = "Template", Options = new[] { "Template|模板匹配", "ShapeDescriptor|形状描述符匹配" }, Description = "匹配引擎选择：Template 使用 LINEMOD 金字塔梯度方向匹配，ShapeDescriptor 使用轮廓矩/傅里叶描述符匹配。")]
[OperatorParam("DescriptorTypes", "描述符类型", "enum", DefaultValue = "Hu+Fourier", Options = new[] { "Hu|Hu矩", "Fourier|傅里叶描述符", "Hu+Fourier|全部" }, Description = "ShapeDescriptor 模式下参与轮廓形状相似度计算的描述符组合（Hu 矩、傅里叶描述符或两者融合）。")]
[OperatorParam("PreFilterArea", "面积预筛选", "bool", DefaultValue = true, Description = "ShapeDescriptor 模式诊断标记：指示是否启用候选轮廓相对模板面积的比例预筛选。")]
[OperatorParam("AreaTolerance", "面积容差", "double", DefaultValue = 0.3, Min = 0.0, Max = 1.0, Description = "ShapeDescriptor 模式下候选轮廓面积相对模板面积允许的最大相对偏差比例（0.0~1.0，如 0.3 为 ±30%）。")]
[AlgorithmInfo(
    Name = "LINEMOD 金字塔与形状描述符匹配",
    CoreApi = "基于 OpenCvSharp.Mat 的 TemplateMatcher (LINEMOD) 或 ShapeDescriptorMatcher (Hu矩/傅里叶描述符)",
    ImplementationStrategy = "根据 MatchMode 从模板图像训练并缓存（容量上限 8）LINEMOD 多层梯度方向量化模板匹配器或轮廓形状描述符匹配器，按配置的金字塔层数、角度采样与梯度阈值在场景中检索目标，输出主匹配位姿、Matches 列表及 MatcherDiagnostics 诊断字典。",
    TimeComplexity = "Template 模式约为 O(L*A*P)（L 为金字塔层数，A 为角度采样数，P 为搜索像素数）；ShapeDescriptor 模式取决于场景提取的候选轮廓数量。",
    TypicalLatency = "PyramidShapeMatchContractRunner 基准：合成契约图像 24 个用例全部通过，平均耗时约 4.4 ms。",
    SpaceComplexity = "O(P + F)，用于图像金字塔、方向扩散响应图、旋转模板特征及最多 8 项引用计数缓存。",
    SuitableUseCases = new[] { "边缘梯度方向比原始灰度亮度更稳定的刚性轮廓零件快速粗定位。", "消费匹配分数、角度、目标计数及 MatcherDiagnostics 的有无检测或粗引导任务。", "在受控阈值下对比 LINEMOD 梯度模板匹配与闭合轮廓描述符匹配效果。" },
    UnsuitableUseCases = new[] { "边缘梯度微弱、无法提取足够稳定方向特征点的低对比模板。", "强遮挡或背景连通粘连严重的 ShapeDescriptor 模式（轮廓分割破碎会导致描述符失真）。", "要求亚像素中心或精密尺寸测量的计量任务（应交由下游卡尺或亚像素边缘算子承担）。" },
    KnownLimitations = new[] { "Template 模式与 ShapeDescriptor 模式的 Position 参考点语义不同，下游流程应结合 MatcherDiagnostics 区分消费。", "当前契约锁定粗定位容差范围，尚未提供统一的亚像素几何中心重拟合契约。", "LINEMOD 路径实际以 WeakThreshold 与 StrongThreshold 控制梯度筛选，MagnitudeThreshold 保留用于兼容诊断。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class PyramidShapeMatchOperator : OperatorBase, IDisposable
{
    private const int MaxMatcherCacheEntries = 8;
    private readonly RefCountedResourceCache<string, IShapeMatcher> _matcherCache = new(
        defaultCapacity: MaxMatcherCacheEntries, disposeResource: static matcher => matcher.Dispose(), comparer: StringComparer.Ordinal);
    private readonly RefCountedResourceCache<string, CachedPyramidOfflineTemplate> _offlineTemplateCache = new(
        defaultCapacity: MaxMatcherCacheEntries, disposeResource: static entry => entry.Dispose(), comparer: StringComparer.Ordinal);
    private int _offlineTemplateDecodeCount;

    internal int CachedMatcherCount => _matcherCache.Count;
    internal int CachedOfflineTemplateCount => _offlineTemplateCache.Count;
    internal int OfflineTemplateDecodeCount => Volatile.Read(ref _offlineTemplateDecodeCount);
    public override OperatorType OperatorType => OperatorType.PyramidShapeMatch;

    public PyramidShapeMatchOperator(ILogger<PyramidShapeMatchOperator> logger) : base(logger) { }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!PyramidShapeMatchCore.TryNormalizeInputPorts(inputs, out var portError))
            return OperatorExecutionOutput.Failure(portError);
        if (!PyramidShapeMatchCore.TryParseAndValidateParameters(@operator, out var p, out var validationError))
            return OperatorExecutionOutput.Failure(validationError);
        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
            return OperatorExecutionOutput.Failure(contractError);

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return OperatorExecutionOutput.Failure("未提供输入图像");

        var srcImage = imageWrapper.GetMat();
        if (srcImage.Empty())
            return OperatorExecutionOutput.Failure("未提供有效输入图像");
        if (srcImage.Width > PyramidShapeMatchCore.MaxCanvasDimension || srcImage.Height > PyramidShapeMatchCore.MaxCanvasDimension)
            return OperatorExecutionOutput.Failure($"搜索图像尺寸超出上限 {PyramidShapeMatchCore.MaxCanvasDimension}px: {srcImage.Width}x{srcImage.Height}");

        using var templateFromInput = TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null
            ? templateWrapper.GetMat().Clone() : null;
        if (templateFromInput != null && templateFromInput.Empty())
            return OperatorExecutionOutput.Failure("输入模板图像为空");
        if (templateFromInput != null &&
            (templateFromInput.Width > PyramidShapeMatchCore.MaxCanvasDimension || templateFromInput.Height > PyramidShapeMatchCore.MaxCanvasDimension))
            return OperatorExecutionOutput.Failure($"模板图像尺寸超出上限 {PyramidShapeMatchCore.MaxCanvasDimension}px: {templateFromInput.Width}x{templateFromInput.Height}");
        if (templateFromInput == null && (string.IsNullOrWhiteSpace(p.TemplatePath) || !File.Exists(p.TemplatePath)))
            return OperatorExecutionOutput.Failure("未提供模板图像或路径");

        try
        {
            return await RunCpuBoundWork(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                RefCountedResourceCache<string, CachedPyramidOfflineTemplate>.Lease? offlineLease = null;
                string? offlineFileKey = null;
                Mat? searchWorking = null;
                Mat? ownedTemplateWorking = null;
                try
                {
                    Mat templateWorking;
                    string workingTemplateHash;
                    if (templateFromInput == null)
                    {
                        offlineFileKey = BuildTemplateFileKey(p.TemplatePath);
                        if (!TryAcquireOfflineTemplate(p.TemplatePath, offlineFileKey, out offlineLease, out var templateError))
                            return OperatorExecutionOutput.Failure(templateError);
                        (searchWorking, templateWorking, ownedTemplateWorking, workingTemplateHash) =
                            PrepareWorkingImagePairWithCachedOffline(srcImage, offlineLease!.Resource);
                    }
                    else
                    {
                        (searchWorking, ownedTemplateWorking) = PrepareWorkingImagePair(srcImage, templateFromInput);
                        templateWorking = ownedTemplateWorking;
                        workingTemplateHash = ResourceFingerprint.ComputeMatPixelHash(templateWorking);
                    }

                    {
                        var templateKey = offlineFileKey != null
                            ? $"{offlineFileKey}|work8u:{workingTemplateHash}"
                            : $"input:{workingTemplateHash}";
                        var cacheKey = PyramidShapeMatchCore.BuildCacheKey(p, templateKey);

                        string? failureMessage = null;
                        RefCountedResourceCache<string, IShapeMatcher>.Lease? matcherLease = null;
                        try
                        {
                            matcherLease = _matcherCache.GetOrAdd(cacheKey, _ =>
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                IShapeMatcher? created = null;
                                try
                                {
                                    created = p.IsShapeDescriptorMode
                                        ? new PyramidShapeDescriptorAdapter(p.UseHuMoments, p.UseFourierDescriptors, p.PreFilterArea, p.AreaTolerance)
                                        : CreateAdaptiveTemplateMatcher(templateWorking, p, cancellationToken);
                                    if (!created.Train(templateWorking))
                                    {
                                        failureMessage = "模板训练失败";
                                        throw new InvalidOperationException("__PYR_FAIL__");
                                    }
                                    return created;
                                }
                                catch { created?.Dispose(); throw; }
                            });
                        }
                        catch (InvalidOperationException ex) when (ex.Message == "__PYR_FAIL__" && failureMessage != null)
                        {
                            matcherLease?.Dispose();
                            return OperatorExecutionOutput.Failure(failureMessage);
                        }

                        using (matcherLease)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var matcher = matcherLease.Resource;
                            var matches = matcher is PyramidShapeDescriptorAdapter descAdapter
                                ? descAdapter.Match(searchWorking, (float)p.MinScore, p.MaxMatches, cancellationToken)
                                : matcher.Match(searchWorking, (float)p.MinScore, p.MaxMatches);

                            cancellationToken.ThrowIfCancellationRequested();
                            Mat? resultImage = null;
                            try
                            {
                                resultImage = srcImage.Depth() == MatType.CV_8U
                                    ? OperatorImageDepthHelper.EnsureBgrColor(srcImage)
                                    : OperatorImageDepthHelper.EnsureBgrColor(searchWorking);
                                var (primaryMatch, allMatches) = DrawShapeMatchResults(resultImage, matches, (float)p.MinScore);
                                var matcherConfig = matcher.GetConfig();
                                var effectiveLevels = matcherConfig.TryGetValue("PyramidLevels", out var lvlObj) && lvlObj is int lvl ? lvl : p.PyramidLevels;

                                var outputData = new Dictionary<string, object>
                                {
                                    ["IsMatch"] = primaryMatch.IsValid, ["Score"] = primaryMatch.Score,
                                    ["Position"] = primaryMatch.Position, ["X"] = primaryMatch.Position.X, ["Y"] = primaryMatch.Position.Y,
                                    ["Angle"] = primaryMatch.Angle, ["MatchCount"] = allMatches.Count, ["MatchMode"] = p.MatchMode,
                                    ["ScoreScale"] = "Percent", ["MatcherConfig"] = matcherConfig,
                                    ["MatcherDiagnostics"] = PyramidShapeMatchCore.BuildMatcherDiagnostics(p, effectiveLevels)
                                };

                                var matchList = new List<Dictionary<string, object>>();
                                for (var i = 0; i < allMatches.Count && i < p.MaxMatches; i++)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    var match = allMatches[i];
                                    matchList.Add(new Dictionary<string, object>
                                    {
                                        ["Position"] = match.Position, ["X"] = match.Position.X, ["Y"] = match.Position.Y,
                                        ["Score"] = match.Score, ["Angle"] = match.Angle, ["Scale"] = match.Scale,
                                        ["Metadata"] = new Dictionary<string, object>(match.Metadata) { ["ScoreScale"] = "Percent" }
                                    });
                                    (outputData[$"Match{i}_X"], outputData[$"Match{i}_Y"], outputData[$"Match{i}_Score"], outputData[$"Match{i}_Angle"]) =
                                        (match.Position.X, match.Position.Y, match.Score, match.Angle);
                                }
                                outputData["Matches"] = matchList;
                                return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, outputData));
                            }
                            catch { resultImage?.Dispose(); throw; }
                        }
                    }
                }
                finally { ownedTemplateWorking?.Dispose(); searchWorking?.Dispose(); offlineLease?.Dispose(); }
            }, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return OperatorExecutionOutput.Failure($"金字塔形状匹配失败: {ex.Message}"); }
    }

    private static bool TryValidateOfflineTemplateMat(Mat template, out string error)
    {
        error = string.Empty;
        if (template.Width > PyramidShapeMatchCore.MaxCanvasDimension || template.Height > PyramidShapeMatchCore.MaxCanvasDimension)
        {
            error = $"模板图像尺寸超出上限 {PyramidShapeMatchCore.MaxCanvasDimension}px: {template.Width}x{template.Height}";
            return false;
        }

        var depth = template.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_16S && depth != MatType.CV_32F && depth != MatType.CV_64F)
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: 离线模板位深不受支持 (Depth={depth})";
            return false;
        }

        var channels = template.Channels();
        if (channels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: 离线模板通道数不受支持 (Channels={channels})";
            return false;
        }

        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(template, quiet: true))
        {
            error = "IMAGE_NONFINITE_INPUT: 离线模板包含 NaN 或 Infinity";
            return false;
        }

        return true;
    }

    private static (Mat Search, Mat Template) PrepareWorkingImagePair(Mat searchSrc, Mat templateSrc)
    {
        var searchDepth = searchSrc.Depth();
        var templateDepth = templateSrc.Depth();

        if (searchDepth == MatType.CV_8U && templateDepth == MatType.CV_8U)
        {
            return (EnsureWorking8U(searchSrc), EnsureWorking8U(templateSrc));
        }

        if (searchDepth != MatType.CV_8U && searchDepth == templateDepth)
        {
            using var searchSingle = EnsureDepthSafeSingleChannelGray(searchSrc);
            using var templateSingle = EnsureDepthSafeSingleChannelGray(templateSrc);
            Cv2.MinMaxLoc(searchSingle, out double minS, out double maxS);
            Cv2.MinMaxLoc(templateSingle, out double minT, out double maxT);
            var jointMin = Math.Min(minS, minT);
            var jointMax = Math.Max(maxS, maxT);
            var search8 = ScaleSingleChannelToByte(searchSingle, jointMin, jointMax);
            Mat? template8 = null;
            try
            {
                template8 = ScaleSingleChannelToByte(templateSingle, jointMin, jointMax);
                return (search8, template8);
            }
            catch
            {
                search8.Dispose();
                template8?.Dispose();
                throw;
            }
        }

        var searchNorm = searchDepth == MatType.CV_8U
            ? EnsureWorking8U(searchSrc)
            : ConvertNon8UToByteSingleChannel(searchSrc);
        Mat? templateNorm = null;
        try
        {
            templateNorm = templateDepth == MatType.CV_8U
                ? EnsureWorking8U(templateSrc)
                : ConvertNon8UToByteSingleChannel(templateSrc);
            return (searchNorm, templateNorm);
        }
        catch
        {
            searchNorm.Dispose();
            templateNorm?.Dispose();
            throw;
        }
    }

    private static Mat EnsureWorking8U(Mat src)
    {
        if (src.Channels() == 4)
        {
            var bgr = new Mat();
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }

        return src.Clone();
    }

    private static Mat ConvertNon8UToByteSingleChannel(Mat src)
    {
        using var single = EnsureDepthSafeSingleChannelGray(src);
        Cv2.MinMaxLoc(single, out double minVal, out double maxVal);
        return ScaleSingleChannelToByte(single, minVal, maxVal);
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

    private static Mat ScaleSingleChannelToByte(Mat luma, double minVal, double maxVal)
    {
        var gray8 = new Mat();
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

        using var half = new Mat();
        luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
        var halfMin = minVal * 0.5;
        var halfRange = (maxVal * 0.5) - halfMin;
        var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
        if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
        {
            half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
        }
        else
        {
            Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
        }

        return gray8;
    }

    private static TemplateMatcher CreateAdaptiveTemplateMatcher(Mat templateMat, in PyramidShapeMatchCore.PyramidShapeMatchParameters p, CancellationToken cancellationToken)
    {
        var effectiveLevels = PyramidShapeMatchCore.ResolveEffectivePyramidLevels(p.PyramidLevels, templateMat.Width, templateMat.Height);
        if (effectiveLevels > 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var probe = new LineModShapeMatcher { PyramidLevels = effectiveLevels, WeakThreshold = (float)p.WeakThreshold, StrongThreshold = (float)p.StrongThreshold, NumFeatures = p.NumFeatures, SpreadT = p.SpreadT };
            var countsByLevel = new int[effectiveLevels];
            foreach (var tmpl in probe.Train(templateMat, null, angleRange: 0, angleStep: 1))
                if (tmpl.PyramidLevel >= 0 && tmpl.PyramidLevel < effectiveLevels) countsByLevel[tmpl.PyramidLevel] = tmpl.Features.Count;
            effectiveLevels = PyramidShapeMatchCore.ResolveEffectivePyramidLevelsFromFeatureCounts(effectiveLevels, countsByLevel);
        }
        return new TemplateMatcher(new TemplateMatcherConfig
        {
            PyramidLevels = effectiveLevels, AngleRange = p.AngleRange, AngleStep = p.AngleStep,
            WeakThreshold = (float)p.WeakThreshold, StrongThreshold = (float)p.StrongThreshold,
            NumFeatures = p.NumFeatures, SpreadT = p.SpreadT, MagnitudeThreshold = p.MagnitudeThreshold
        });
    }

    private static string BuildTemplateFileKey(string path)
    {
        using var stream = File.OpenRead(path);
        var sha = Convert.ToHexString(SHA256.HashData(stream));
        return $"{ResourceFingerprint.BuildFileMetadataKey(path)}|{sha}";
    }

    private static Mat? ReadTemplateImage(string path)
    {
        try { var bytes = File.ReadAllBytes(path); return bytes.Length == 0 ? null : Cv2.ImDecode(bytes, ImreadModes.Unchanged); }
        catch { return null; }
    }

    private static (MatcherResult primary, List<MatcherResult> all) DrawShapeMatchResults(Mat image, List<MatcherResult> matches, float minScore)
    {
        var validMatches = matches.Where(m => m.IsValid).ToList();
        var primaryMatch = validMatches.FirstOrDefault() ?? new MatcherResult { IsValid = false };
        for (var i = 0; i < validMatches.Count; i++)
        {
            var match = validMatches[i];
            var color = i == 0 ? new Scalar(0, 255, 0) : new Scalar(255, 255, 0);
            var (halfW, halfH) = (Math.Max(1, match.TemplateWidth / 2), Math.Max(1, match.TemplateHeight / 2));
            var (topLeft, bottomRight) = (new Point(match.Position.X - halfW, match.Position.Y - halfH), new Point(match.Position.X + halfW, match.Position.Y + halfH));
            DrawSafeRectangle(image, topLeft, bottomRight, color, 2);
            DrawSafeCross(image, match.Position, 10, color, 2);
            DrawSafeText(image, $"{match.Score:F1}%", new Point(topLeft.X, topLeft.Y - 5), HersheyFonts.HersheySimplex, 0.5, color, 1);
            if (Math.Abs(match.Angle) > 0.1f)
                DrawSafeText(image, $"{match.Angle:F1}deg", new Point(topLeft.X, topLeft.Y + 15), HersheyFonts.HersheySimplex, 0.4, color, 1);
        }
        var statusColor = primaryMatch.IsValid ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
        DrawSafeText(image, primaryMatch.IsValid ? $"OK: found {validMatches.Count} match(es)" : $"NG: no match >= {minScore:F1}%", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, statusColor, 2);
        if (primaryMatch.IsValid)
            DrawSafeText(image, $"Best ({primaryMatch.Position.X}, {primaryMatch.Position.Y}) score={primaryMatch.Score:F1}%", new Point(10, 55), HersheyFonts.HersheySimplex, 0.5, statusColor, 1);
        return (primaryMatch, validMatches);
    }

    private static void DrawSafeRectangle(Mat canvas, Point topLeft, Point bottomRight, Scalar color, int thickness)
    {
        DrawSafeLineSegment(canvas, topLeft.X, topLeft.Y, bottomRight.X, topLeft.Y, color, thickness);
        DrawSafeLineSegment(canvas, bottomRight.X, topLeft.Y, bottomRight.X, bottomRight.Y, color, thickness);
        DrawSafeLineSegment(canvas, bottomRight.X, bottomRight.Y, topLeft.X, bottomRight.Y, color, thickness);
        DrawSafeLineSegment(canvas, topLeft.X, bottomRight.Y, topLeft.X, topLeft.Y, color, thickness);
    }

    private static void DrawSafeCross(Mat canvas, Point center, int halfSize, Scalar color, int thickness)
    {
        DrawSafeLineSegment(canvas, center.X - halfSize, center.Y, center.X + halfSize, center.Y, color, thickness);
        DrawSafeLineSegment(canvas, center.X, center.Y - halfSize, center.X, center.Y + halfSize, color, thickness);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        foreach (var seg in PyramidShapeMatchCore.BisectLineSegment(x1, y1, x2, y2))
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

    private static void DrawSafeText(
        Mat canvas,
        string text,
        Point origin,
        HersheyFonts fontFace,
        double fontScale,
        Scalar color,
        int thickness)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var textSize = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness * 2);
        var minX = Math.Max(0, origin.X - pad);
        var minY = Math.Max(0, origin.Y - textSize.Height - pad);
        var maxX = Math.Min(canvas.Width, origin.X + textSize.Width + pad);
        var maxY = Math.Min(canvas.Height, origin.Y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
            return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(origin.X - minX, origin.Y - minY), fontFace, fontScale, color, thickness);
    }

    public override ValidationResult ValidateParameters(Operator @operator) => PyramidShapeMatchCore.ValidateParameters(@operator);
    private bool TryAcquireOfflineTemplate(
        string templatePath,
        string offlineFileKey,
        out RefCountedResourceCache<string, CachedPyramidOfflineTemplate>.Lease? lease,
        out string error)
    {
        lease = null;
        error = string.Empty;
        if (_offlineTemplateCache.TryAcquire(offlineFileKey, out var hitLease))
        {
            lease = hitLease;
            return true;
        }

        string? failure = null;
        try
        {
            lease = _offlineTemplateCache.GetOrAdd(offlineFileKey, _ =>
            {
                Interlocked.Increment(ref _offlineTemplateDecodeCount);
                var loaded = ReadTemplateImage(templatePath);
                if (loaded == null || loaded.Empty())
                {
                    loaded?.Dispose();
                    failure = $"无法加载模板图像: {templatePath}";
                    throw new InvalidOperationException("__PYR_OFFLINE_FAIL__");
                }

                if (!TryValidateOfflineTemplateMat(loaded, out var validationErr))
                {
                    loaded.Dispose();
                    failure = validationErr;
                    throw new InvalidOperationException("__PYR_OFFLINE_FAIL__");
                }

                return BuildCachedOfflineTemplate(loaded);
            });
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message == "__PYR_OFFLINE_FAIL__" && failure != null)
        {
            error = failure;
            return false;
        }
    }

    private static CachedPyramidOfflineTemplate BuildCachedOfflineTemplate(Mat rawOwned)
    {
        Mat? working8U = null;
        Mat? luma = null;
        try
        {
            var depth = rawOwned.Depth();
            if (depth == MatType.CV_8U)
            {
                working8U = EnsureWorking8U(rawOwned);
                rawOwned.Dispose();
                var hash = ResourceFingerprint.ComputeMatPixelHash(working8U);
                var res = new CachedPyramidOfflineTemplate(depth, null, 0.0, 255.0, working8U, hash);
                working8U = null;
                return res;
            }

            luma = EnsureDepthSafeSingleChannelGray(rawOwned);
            rawOwned.Dispose();
            Cv2.MinMaxLoc(luma, out double minT, out double maxT);
            working8U = ScaleSingleChannelToByte(luma, minT, maxT);
            var indepHash = ResourceFingerprint.ComputeMatPixelHash(working8U);
            var entry = new CachedPyramidOfflineTemplate(depth, luma, minT, maxT, working8U, indepHash);
            luma = null;
            working8U = null;
            return entry;
        }
        catch
        {
            working8U?.Dispose();
            luma?.Dispose();
            rawOwned.Dispose();
            throw;
        }
    }

    private static (Mat SearchWorking, Mat TemplateWorking, Mat? OwnedTemplateWorking, string WorkingTemplateHash)
        PrepareWorkingImagePairWithCachedOffline(Mat searchSrc, CachedPyramidOfflineTemplate cached)
    {
        var searchDepth = searchSrc.Depth();
        if (searchDepth != MatType.CV_8U && searchDepth == cached.OriginalDepth && cached.SingleChannelLuma != null)
        {
            using var searchSingle = EnsureDepthSafeSingleChannelGray(searchSrc);
            Cv2.MinMaxLoc(searchSingle, out double minS, out double maxS);
            var jointMin = Math.Min(minS, cached.LumaMin);
            var jointMax = Math.Max(maxS, cached.LumaMax);
            var search8 = ScaleSingleChannelToByte(searchSingle, jointMin, jointMax);
            Mat? jointTemplate8 = null;
            try
            {
                jointTemplate8 = ScaleSingleChannelToByte(cached.SingleChannelLuma, jointMin, jointMax);
                var hash = ResourceFingerprint.ComputeMatPixelHash(jointTemplate8);
                return (search8, jointTemplate8, jointTemplate8, hash);
            }
            catch
            {
                search8.Dispose();
                jointTemplate8?.Dispose();
                throw;
            }
        }

        var searchNorm = searchDepth == MatType.CV_8U
            ? EnsureWorking8U(searchSrc)
            : ConvertNon8UToByteSingleChannel(searchSrc);
        return (searchNorm, cached.IndependentWorking8U, null, cached.IndependentWorking8UHash);
    }

    private sealed class CachedPyramidOfflineTemplate(
        MatType originalDepth,
        Mat? singleChannelLuma,
        double lumaMin,
        double lumaMax,
        Mat independentWorking8U,
        string independentWorking8UHash) : IDisposable
    {
        public MatType OriginalDepth { get; } = originalDepth;
        public Mat? SingleChannelLuma { get; } = singleChannelLuma;
        public double LumaMin { get; } = lumaMin;
        public double LumaMax { get; } = lumaMax;
        public Mat IndependentWorking8U { get; } = independentWorking8U;
        public string IndependentWorking8UHash { get; } = independentWorking8UHash;

        public void Dispose()
        {
            IndependentWorking8U.Dispose();
            SingleChannelLuma?.Dispose();
        }
    }

    public void Dispose() { _matcherCache.Dispose(); _offlineTemplateCache.Dispose(); GC.SuppressFinalize(this); }

    private sealed class PyramidShapeDescriptorAdapter : IShapeMatcher
    {
        private const int MinContourPoints = 10;
        private readonly bool _useHu, _useFourier, _preFilterArea;
        private readonly double _areaTolerance;
        private ContourDescriptor? _templateDescriptor;
        private bool _isTrained;

        public PyramidShapeDescriptorAdapter(bool useHu, bool useFourier, bool preFilterArea, double areaTolerance) =>
            (_useHu, _useFourier, _preFilterArea, _areaTolerance) = (useHu, useFourier, preFilterArea, areaTolerance);

        public string Name => "ShapeDescriptorMatcher";

        public bool Train(Mat template, Rect? roi = null)
        {
            if (template.Empty()) return false;
            using var roiMat = roi.HasValue ? new Mat(template, roi.Value) : template.Clone();
            var contours = ExtractContours(roiMat, null, CancellationToken.None);
            if (contours.Count == 0) return false;
            _templateDescriptor = contours.OrderByDescending(c => c.Area).ThenByDescending(c => c.Perimeter).First();
            return _isTrained = true;
        }

        public List<MatcherResult> Match(Mat searchImage, float minScore, int maxMatches) =>
            Match(searchImage, minScore, maxMatches, CancellationToken.None);

        public List<MatcherResult> Match(Mat searchImage, float minScore, int maxMatches, CancellationToken cancellationToken)
        {
            var results = new List<MatcherResult>();
            if (!_isTrained || _templateDescriptor == null || searchImage.Empty()) return results;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var candidates = ExtractContours(searchImage, _templateDescriptor, cancellationToken);
            var scored = new List<(ContourDescriptor Contour, double Score, double HuDist, double FourierDist)>();
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var huDist = _useHu ? PyramidShapeMatchCore.ComputeHuDistance(_templateDescriptor.HuMoments, candidate.HuMoments) : 0.0;
                var fourierDist = _useFourier ? PyramidShapeMatchCore.ComputeFourierDistance(_templateDescriptor.FourierDescriptors, candidate.FourierDescriptors) : 0.0;
                var score = PyramidShapeMatchCore.ComputeShapeDescriptorScore(_useHu, _useFourier, huDist, fourierDist);
                if (score >= minScore) scored.Add((candidate, score, huDist, fourierDist));
            }
            stopwatch.Stop();

            foreach (var item in scored.OrderByDescending(m => m.Score).Take(maxMatches))
            {
                var scale = PyramidShapeMatchCore.ComputeSafeScaleRatio(_templateDescriptor.Area, item.Contour.Area, _templateDescriptor.Perimeter, item.Contour.Perimeter);
                results.Add(new MatcherResult
                {
                    IsValid = true, Position = new Point((int)Math.Round(item.Contour.Centroid.X), (int)Math.Round(item.Contour.Centroid.Y)),
                    Score = (float)item.Score, Angle = 0f, Scale = scale,
                    TemplateWidth = Math.Max(1, (int)Math.Round(_templateDescriptor.BoundingBox.Width * scale)),
                    TemplateHeight = Math.Max(1, (int)Math.Round(_templateDescriptor.BoundingBox.Height * scale)),
                    MatchTimeMs = stopwatch.ElapsedMilliseconds,
                    Metadata = new Dictionary<string, object> { { "MatchMode", "ShapeDescriptor" }, { "Area", item.Contour.Area }, { "Circularity", item.Contour.Circularity }, { "HuDistance", item.HuDist }, { "FourierDistance", item.FourierDist } }
                });
            }
            return results;
        }

        public Dictionary<string, object> GetConfig() => new()
        {
            { "Name", Name }, { "Mode", "ShapeDescriptor" }, { "UseHuMoments", _useHu }, { "UseFourierDescriptors", _useFourier },
            { "FourierDescriptorCount", PyramidShapeMatchCore.DefaultFourierDescriptorCount },
            { "PreFilterArea", _preFilterArea }, { "AreaTolerance", _areaTolerance }, { "IsTrained", _isTrained }
        };

        public void Dispose() { _templateDescriptor = null; _isTrained = false; }

        private List<ContourDescriptor> ExtractContours(Mat image, ContourDescriptor? preFilterReference, CancellationToken cancellationToken)
        {
            var descriptors = new List<ContourDescriptor>();
            using var gray = image.Channels() switch { 1 => image.Clone(), 4 => image.CvtColor(ColorConversionCodes.BGRA2GRAY), _ => image.CvtColor(ColorConversionCodes.BGR2GRAY) };
            using var edges = new Mat();
            Cv2.Canny(gray, edges, 50, 150);
            Cv2.FindContours(edges, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);

            foreach (var contour in contours)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (contour.Length < MinContourPoints) continue;
                var area = Cv2.ContourArea(contour);
                if (preFilterReference != null && !PyramidShapeMatchCore.IsCandidateAreaAccepted(preFilterReference.Area, area, _preFilterArea, _areaTolerance))
                    continue;
                var built = BuildContourDescriptor(contour, area, Cv2.ArcLength(contour, true));
                if (built != null) descriptors.Add(built);
            }
            return descriptors;
        }

        private ContourDescriptor? BuildContourDescriptor(Point[] contour, double area, double perimeter)
        {
            var (bbox, moments) = (Cv2.BoundingRect(contour), Cv2.Moments(contour));
            var centroid = moments.M00 > 1e-9
                ? new Point2f((float)(moments.M10 / moments.M00), (float)(moments.M01 / moments.M00))
                : new Point2f((float)contour.Average(p => p.X), (float)contour.Average(p => p.Y));

            var fourier = Array.Empty<double>();
            if (_useFourier)
            {
                var pts = new (double X, double Y)[contour.Length];
                for (var i = 0; i < contour.Length; i++) pts[i] = (contour[i].X, contour[i].Y);
                if (!PyramidShapeMatchCore.TryComputeFourierDescriptors(pts, PyramidShapeMatchCore.DefaultFourierDescriptorCount, out fourier))
                    return null;
            }

            var bboxArea = (double)bbox.Width * bbox.Height;
            return new ContourDescriptor
            {
                Contour = contour, Area = area, Perimeter = perimeter, BoundingBox = bbox, Centroid = centroid,
                Circularity = perimeter > 1e-9 ? 4.0 * Math.PI * area / (perimeter * perimeter) : 0.0,
                Rectangularity = bboxArea > 0.0 ? area / bboxArea : 0.0,
                HuMoments = _useHu ? PyramidShapeMatchCore.TransformHuMoments(moments.HuMoments()) : new double[7],
                FourierDescriptors = fourier
            };
        }
    }
}
