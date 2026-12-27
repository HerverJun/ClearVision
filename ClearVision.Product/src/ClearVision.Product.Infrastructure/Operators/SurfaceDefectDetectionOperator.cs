using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "表面缺陷检测",
    Description = "使用梯度、配准后的参考差分或局部对比度检测表面缺陷。",
    CategoryId = OperatorCategoryId.DefectDetection,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "基于梯度、参考差分和局部对比度的传统缺陷候选，需要现场样本调参与误检验证。",
    IconName = "surface-defect",
    Keywords = new[] { "surface defect", "scratch", "stain", "traditional detection" },
    Tags = new[] { "experimental", "industrial-remediation", "surface-defect" },
    Version = "2.0.1"
)]
[AlgorithmInfo(
    Name = "多模式传统表面缺陷响应增强与连通域精筛",
    CoreApi = "OpenCvSharp (Sobel 梯度幅值 / PhaseCorrelate 平移配准差分 / CLAHE + 高斯背景差分) + Otsu/稳健统计阈值 + 形态学与形状响应多级过滤",
    ImplementationStrategy = "支持三种缺陷响应构建路径：GradientMagnitude（背景归一化后计算 Sobel 梯度幅值并按原始截断/极值/分位数映射为 8 位响应）、ReferenceDiff（对无缺陷参考图做相位相关亚像素平移配准与差值改善校验后求归一化绝对差）及 LocalContrast（可选 CLAHE 增强后与大核高斯背景求绝对差）；随后经手动、Otsu 或参考均值/MAD 稳健统计阈值分割与形态学清理，并按面积、区域响应门限、细长比、紧凑纹理圆度/填充率及局部环形响应显著度筛除背景纹理伪影。",
    TimeComplexity = "GradientMagnitude/LocalContrast 约为 O(W*H*K)（高斯背景滤波与连通域统计）；ReferenceDiff 另加相位相关 FFT 开销 O(W*H log(W*H))",
    TypicalLatency = "通常 3~25 ms（取决于图像分辨率、BackgroundKernelSize 核尺寸及候选连通域数量）",
    SpaceComplexity = "O(W*H)，用于归一化灰度图、8 位响应图、二值掩膜及配准中间缓冲",
    SuitableUseCases = new[]
    {
        "金属、玻璃、薄膜、注塑件等均匀或缓变背景表面的划痕、脏污、凹坑、异物检测。",
        "具备标准无缺陷 Golden 模板且仅存在刚性纯平移偏移的配准差分检测（ReferenceDiff + PhaseCorrelation）。",
        "存在微弱颗粒背景噪声、需利用细长比与紧凑圆度/局部环形显著度保留细划痕并抑制噪点的场景。"
    },
    UnsuitableUseCases = new[]
    {
        "待检图与参考图之间存在明显旋转、缩放或非刚性形变的 ReferenceDiff 模式（PhaseCorrelation 仅补偿纯平移）。",
        "背景本身含有复杂随机图案或高语义类别差异、传统灰度梯度难以区分的缺陷（宜结合深度学习缺陷分割）。"
    },
    KnownLimitations = new[]
    {
        "ReferenceDiff 模式必须提供有效 Reference 图像；若相位相关配准响应异常、平移超限或配准后平均差值反而恶化，算子会直接返回执行失败并给出拒绝原因。",
        "Auto 阈值模式在 ReferenceDiff 下自动解析为 ReferenceStats（均值/稳健中位数 + Sigma 倍标准差并以 Threshold 为保底下限），在其余两种方法下自动解析为 Otsu。",
        "非 8 位高比特输入图像在内部经 OperatorImageDepthHelper 统一转换至单通道灰度处理，响应图最终输出为 8 位单通道图像。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SurfaceDefectDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(SurfaceDefectDetectionCore))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(MatPool))]
[InputPort("Image", "待检图像", PortDataType.Image, IsRequired = true, Description = "待检测表面缺陷的输入图像，支持灰度图、彩色图及高比特位深图像。")]
[InputPort("Reference", "参考图像", PortDataType.Image, IsRequired = false, Description = "无缺陷标准参考图像；在 Method 为 ReferenceDiff 时必填，尺寸不一致时内部自动缩放对齐。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "在彩色化原图上以红色矩形框标注检出缺陷区域并叠加缺陷数、面积、生效阈值与配准分的可视化图像。")]
[OutputPort("DefectMask", "缺陷掩膜", PortDataType.Image, Description = "检出有效缺陷连通域填充为白色（255）、背景为黑色（0）的 8 位单通道二值掩膜图像。")]
[OutputPort("ResponseImage", "Response Image", PortDataType.Image, Description = "阈值分割前生成的 8 位单通道缺陷显著性响应灰度图像，便于观察缺陷信噪比与调参。")]
[OutputPort("DefectCount", "缺陷数量", PortDataType.Integer, Description = "通过面积区间及响应/形状多级筛选后保留的有效表面缺陷连通域数量。")]
[OutputPort("DefectArea", "缺陷总面积", PortDataType.Float, Description = "所有保留有效缺陷轮廓的累计像素总面积（单位：px²）。")]
[OutputPort("AlignmentScore", "Alignment Score", PortDataType.Float, Description = "ReferenceDiff 模式下相位相关平移配准响应得分（未启用配准时为 1.0，非差分模式为 0）。")]
[OutputPort("RejectedReason", "Rejected Reason", PortDataType.String, Description = "配准或校验拒绝原因说明字符串（正常通过时为空字符串；差分模式拒绝时会直接触发算子失败）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "包含实际生效阈值、配准偏移量、形态学前后像素面积及各级连通域剔除计数的完整诊断字典。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "GradientMagnitude", Options = new[] { "GradientMagnitude|梯度幅值", "ReferenceDiff|参考图差分", "LocalContrast|局部对比度" }, Description = "表面缺陷响应构建方法：梯度幅值适合边缘陡峭划痕，参考图差分适合固定图案，局部对比度适合斑块脏污。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 35.0, Min = 0.0, Max = 255.0, Description = "缺陷响应二值化灰度阈值（0~255）；Manual 模式下直接作为分割阈值，ReferenceStats 下作为最低保底阈值。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 20, Min = 0, Max = 10000000, Description = "判定为有效表面缺陷连通域的最小轮廓像素面积下限（单位：px²，须不大于 MaxArea）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 1000000, Min = 0, Max = 10000000, Description = "判定为有效表面缺陷连通域的最大轮廓像素面积上限（单位：px²，须大于 0 且不小于 MinArea）。")]
[OperatorParam("MorphCleanSize", "Morph Clean Size", "int", DefaultValue = 3, Min = 1, Max = 301, Description = "二值掩膜形态学去噪与桥接的矩形结构元素核尺寸（1~301 px，偶数会自动向上取奇数）。")]
[OperatorParam("MorphMode", "Morph Mode", "enum", DefaultValue = "OpenClose", Options = new[] { "None|不启用", "OpenClose|先开后闭", "CloseOpen|先闭后开", "CloseOnly|仅闭运算" }, Description = "阈值分割后二值掩膜的形态学清理顺序：先开后闭适合去散点噪点，先闭后开或仅闭运算适合连接断续细划痕。")]
[OperatorParam("AlignmentMode", "Alignment Mode", "enum", DefaultValue = "PhaseCorrelation", Options = new[] { "None|不配准", "PhaseCorrelation|相位相关平移配准" }, Description = "仅 ReferenceDiff 模式生效：差分前对参考图执行的平移对齐方式，PhaseCorrelation 支持亚像素平移配准与恶化拦截。")]
[OperatorParam("NormalizationMode", "Normalization Mode", "enum", DefaultValue = "LocalMean", Options = new[] { "None|不归一化", "LocalMean|局部高斯背景差分", "ClaheLocalMean|CLAHE增强+局部背景差分" }, Description = "光照背景归一化模式：通过减去高斯模糊背景抑制缓变光照不均，ClaheLocalMean 先做局部自适应对比度增强。")]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动推导", "Manual|手动固定阈值", "Otsu|Otsu大津法", "ReferenceStats|响应统计自适应" }, Description = "响应图分割阈值策略：Auto 在参考差分下用响应统计自适应、其余方法下用 Otsu，也可显式指定手动或统计阈值。")]
[OperatorParam("BackgroundKernelSize", "Background Kernel Size", "int", DefaultValue = 31, Min = 3, Max = 301, Description = "估计局部平滑背景的高斯模糊核尺寸（3~301 px，应明显大于目标缺陷宽度，偶数自动取奇数）。")]
[OperatorParam("ClaheClipLimit", "CLAHE Clip Limit", "double", DefaultValue = 2.0, Min = 0.1, Max = 40.0, Description = "仅 ClaheLocalMean 模式生效：CLAHE 局部直方图均衡对比度限制阈值（0.1~40.0），过大易放大背景底噪。")]
[OperatorParam("ClaheTileGridSize", "CLAHE Tile Grid Size", "int", DefaultValue = 8, Min = 2, Max = 64, Description = "仅 ClaheLocalMean 模式生效：CLAHE 图像分块网格边长数量（2~64，构建 N×N 局部均衡网格）。")]
[OperatorParam("ReferenceStatsSigma", "Reference Stats Sigma", "double", DefaultValue = 2.5, Min = 0.1, Max = 10.0, Description = "ReferenceStats 阈值模式下叠加在响应均值（或稳健中位数）之上的标准差倍数系数（0.1~10.0）。")]
[OperatorParam("RobustReferenceStats", "Robust Reference Stats", "bool", DefaultValue = false, Description = "ReferenceStats 阈值模式下是否改用直方图中位数与 MAD 稳健标准差估计，防止大面积缺陷拉高自适应阈值。")]
[OperatorParam("ResponseNormalizeMode", "Response Normalize Mode", "enum", DefaultValue = "RawClamp", Options = new[] { "RawClamp|原始截断(0-255)", "MinMax|全局极值拉伸", "PercentileClip|1%-99%分位数拉伸" }, Description = "仅 GradientMagnitude 模式生效：将 32 位浮点 Sobel 梯度幅值转换为 8 位响应灰度图的归一化方式。")]
[OperatorParam("ComponentFilterMode", "Component Filter Mode", "enum", DefaultValue = "AreaOnly", Options = new[] { "AreaOnly|仅面积过滤", "ResponseStats|面积+响应强度统计", "ShapeAndResponseStats|面积+形状与局部显著度" }, Description = "候选连通域精筛级别：支持仅按面积过滤、叠加区域均值/峰值响应门限，或进一步启用细长比与紧凑纹理噪点剔除。")]
[OperatorParam("SmallNoiseAreaMax", "Small Noise Area Max", "int", DefaultValue = 0, Min = 0, Max = 10000000, Description = "仅 ShapeAndResponseStats 模式生效：需校验最小细长比的小面积连通域上限（px²，0 表示禁用细小非细长噪点剔除）。")]
[OperatorParam("MinElongationForSmallComponent", "Min Elongation For Small Component", "double", DefaultValue = 0.0, Min = 0.0, Max = 50.0, Description = "仅 ShapeAndResponseStats 模式生效：面积不大于 SmallNoiseAreaMax 的小连通域保留所需的最小长宽细长比（0~50）。")]
[OperatorParam("CompactNoiseAreaMax", "Compact Noise Area Max", "int", DefaultValue = 0, Min = 0, Max = 10000000, Description = "仅 ShapeAndResponseStats 模式生效：参与紧凑圆形纹理噪点剔除与局部环形显著度检验的最大面积上限（px²，0 为禁用）。")]
[OperatorParam("CompactNoiseCircularityMin", "Compact Noise Circularity Min", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "仅 ShapeAndResponseStats 模式生效：判定小连通域为紧凑纹理伪影的最小圆度阈值（0.0~1.0，与填充率同时达标时剔除）。")]
[OperatorParam("CompactNoiseFillRatioMin", "Compact Noise Fill Ratio Min", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "仅 ShapeAndResponseStats 模式生效：判定小连通域为紧凑纹理伪影的最小外接旋转矩形填充率阈值（0.0~1.0）。")]
[OperatorParam("MinLocalResponseProminence", "Min Local Response Prominence", "double", DefaultValue = 0.0, Min = 0.0, Max = 255.0, Description = "仅 ShapeAndResponseStats 模式生效：面积不超 CompactNoiseAreaMax 的候选峰值相对周围膨胀环均值的最小显著度差值（0~255）。")]
[OperatorParam("EnableCandidateProfile", "Enable Candidate Profile", "bool", DefaultValue = false, Description = "是否启用预设候选参数配置方案（开启并选定 taxonomy_v2 时自动覆盖为局部对比度与形状响应精筛组合）。")]
[OperatorParam("CandidateProfile", "Candidate Profile", "enum", DefaultValue = "default", Options = new[] { "default|默认配置", "taxonomy_v2|表面缺陷分类配置v2" }, Description = "预设表面缺陷候选参数方案：taxonomy_v2 针对微弱纹理表面启用 CLAHE 局部对比度与多维形状显著度去噪。")]
// CNF 规则语义：OperatorParameterConditionSet 按 ALL(All) && ANY(Any) 求值。
// 当 EnableCandidateProfile==false 时，Disabled 等价于 (ThresholdMode==Otsu) || (ThresholdMode==Auto && Method!=ReferenceDiff)，
// 与 ResolveThresholdMode(method, thresholdMode) == "Otsu" 严格一致（显式 Manual 与 ReferenceStats 在所有 Method 下均可用）。
[OperatorParameterRule(
    "Threshold",
    DisabledWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "EnableCandidateProfile==false", "ThresholdMode!=Manual", "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode==Otsu", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_THRESHOLD_IGNORED_IN_OTSU")]
[OperatorParameterRule(
    "MorphCleanSize",
    DisabledWhenAll = new[] { "MorphMode==None" },
    HiddenWhenAll = new[] { "MorphMode==None" },
    IgnoredWhenAll = new[] { "MorphMode==None" },
    ReasonCode = "SURFACE_DEFECT_MORPH_CLEAN_SIZE_ONLY_WITH_MORPH")]
[OperatorParameterRule(
    "AlignmentMode",
    DisabledWhenAll = new[] { "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_ALIGNMENT_ONLY_IN_REFERENCE_DIFF")]
[OperatorParameterRule(
    "BackgroundKernelSize",
    DisabledWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    HiddenWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    IgnoredWhenAll = new[] { "NormalizationMode==None", "Method!=LocalContrast" },
    ReasonCode = "SURFACE_DEFECT_BG_KERNEL_ONLY_WITH_LOCAL_NORMALIZATION")]
[OperatorParameterRule(
    "ClaheClipLimit",
    DisabledWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    HiddenWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    IgnoredWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    ReasonCode = "SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION")]
[OperatorParameterRule(
    "ClaheTileGridSize",
    DisabledWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    HiddenWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    IgnoredWhenAll = new[] { "NormalizationMode!=ClaheLocalMean" },
    ReasonCode = "SURFACE_DEFECT_CLAHE_ONLY_IN_CLAHE_NORMALIZATION")]
// CNF 规则语义：Disabled = (ThresholdMode!=ReferenceStats) && (ThresholdMode!=Auto || Method!=ReferenceDiff)，
// 取反得 Active = (ThresholdMode==ReferenceStats) || (ThresholdMode==Auto && Method==ReferenceDiff)，
// 与 ResolveThresholdMode(method, thresholdMode) == "ReferenceStats" 严格一致。
[OperatorParameterRule(
    "ReferenceStatsSigma",
    DisabledWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE")]
[OperatorParameterRule(
    "RobustReferenceStats",
    DisabledWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    DisabledWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    HiddenWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    HiddenWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    IgnoredWhenAll = new[] { "ThresholdMode!=ReferenceStats" },
    IgnoredWhenAny = new[] { "ThresholdMode!=Auto", "Method!=ReferenceDiff" },
    ReasonCode = "SURFACE_DEFECT_REFERENCE_STATS_ONLY_IN_REFERENCE_STATS_MODE")]
[OperatorParameterRule(
    "ResponseNormalizeMode",
    DisabledWhenAll = new[] { "Method!=GradientMagnitude" },
    HiddenWhenAll = new[] { "Method!=GradientMagnitude" },
    IgnoredWhenAll = new[] { "Method!=GradientMagnitude" },
    ReasonCode = "SURFACE_DEFECT_RESPONSE_NORMALIZE_ONLY_IN_GRADIENT_MAGNITUDE")]
[OperatorParameterRule(
    "SmallNoiseAreaMax",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "MinElongationForSmallComponent",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseAreaMax",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseCircularityMin",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CompactNoiseFillRatioMin",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "MinLocalResponseProminence",
    DisabledWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    HiddenWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    IgnoredWhenAll = new[] { "ComponentFilterMode!=ShapeAndResponseStats" },
    ReasonCode = "SURFACE_DEFECT_SHAPE_FILTER_ONLY_IN_SHAPE_AND_RESPONSE_STATS")]
[OperatorParameterRule(
    "CandidateProfile",
    DisabledWhenAll = new[] { "EnableCandidateProfile==false" },
    HiddenWhenAll = new[] { "EnableCandidateProfile==false" },
    IgnoredWhenAll = new[] { "EnableCandidateProfile==false" },
    ReasonCode = "SURFACE_DEFECT_CANDIDATE_PROFILE_ONLY_WHEN_ENABLED")]
public class SurfaceDefectDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.SurfaceDefectDetection;

    public SurfaceDefectDetectionOperator(ILogger<SurfaceDefectDetectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var validation = ValidateParameters(@operator);
        if (!validation.IsValid)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid surface defect detection parameters."));
        }

        var method = GetStringParam(@operator, "Method", "GradientMagnitude");
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 35.0, out var manualThreshold);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MinArea", 20, out var minArea);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MaxArea", 1_000_000, out var maxArea);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MorphCleanSize", 3, out var cleanSize);
        var morphMode = GetStringParam(@operator, "MorphMode", "OpenClose");
        var alignmentMode = GetStringParam(@operator, "AlignmentMode", "PhaseCorrelation");
        var normalizationMode = GetStringParam(@operator, "NormalizationMode", "LocalMean");
        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Auto");
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "BackgroundKernelSize", 31, out var backgroundKernelSize);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ClaheClipLimit", 2.0, out var claheClipLimit);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "ClaheTileGridSize", 8, out var claheTileGridSize);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ReferenceStatsSigma", 2.5, out var referenceStatsSigma);
        var robustReferenceStats = GetBoolParam(@operator, "RobustReferenceStats", false);
        var responseNormalizeMode = GetStringParam(@operator, "ResponseNormalizeMode", "RawClamp");
        var componentFilterMode = GetStringParam(@operator, "ComponentFilterMode", "AreaOnly");
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "SmallNoiseAreaMax", 0, out var smallNoiseAreaMax);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinElongationForSmallComponent", 0.0, out var minElongationForSmallComponent);
        _ = SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "CompactNoiseAreaMax", 0, out var compactNoiseAreaMax);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseCircularityMin", 0.0, out var compactNoiseCircularityMin);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseFillRatioMin", 0.0, out var compactNoiseFillRatioMin);
        _ = SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinLocalResponseProminence", 0.0, out var minLocalResponseProminence);
        var candidateProfile = ResolveCandidateProfile(@operator);

        if (candidateProfile.Enabled && candidateProfile.Profile == SurfaceDefectDetectionCore.CandidateProfileTaxonomyV2)
        {
            method = "LocalContrast";
            thresholdMode = "Manual";
            manualThreshold = Math.Max(manualThreshold, SurfaceDefectDetectionCore.TaxonomyV2ManualThresholdFloor);
            minArea = Math.Max(minArea, 6);
            maxArea = Math.Max(maxArea, minArea);
            cleanSize = Math.Max(cleanSize, 3);
            morphMode = "CloseOpen";
            normalizationMode = "ClaheLocalMean";
            backgroundKernelSize = 21;
            claheClipLimit = 1.5;
            claheTileGridSize = 8;
            responseNormalizeMode = "RawClamp";
            componentFilterMode = "ShapeAndResponseStats";
            smallNoiseAreaMax = Math.Max(smallNoiseAreaMax, 32);
            minElongationForSmallComponent = Math.Max(minElongationForSmallComponent, 2.5);
            compactNoiseAreaMax = Math.Max(compactNoiseAreaMax, 64);
            compactNoiseCircularityMin = Math.Max(compactNoiseCircularityMin, 0.68);
            compactNoiseFillRatioMin = Math.Max(compactNoiseFillRatioMin, 0.45);
            minLocalResponseProminence = Math.Max(minLocalResponseProminence, 4.0);
            candidateProfile = candidateProfile with { Applied = true };
        }

        Mat? gray = null;
        Mat? response = null;
        Mat? binary = null;
        Mat? resultImage = null;
        Mat? defectMask = null;
        ImageWrapper? defectMaskWrapper = null;
        ImageWrapper? responseImageWrapper = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            gray = EnsureSingleChannelGrayPooled(src);

            response = BuildResponseMap(
                method,
                gray,
                inputs,
                alignmentMode,
                normalizationMode,
                responseNormalizeMode,
                backgroundKernelSize,
                claheClipLimit,
                claheTileGridSize,
                out var alignmentScore,
                out var alignmentShift,
                out var rejectedReason);

            if (method.Equals("ReferenceDiff", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(rejectedReason))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(rejectedReason));
            }

            if (response is null || response.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Failed to compute defect response map"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            binary = MatPool.Shared.Rent(response.Width, response.Height, response.Type());
            var appliedThreshold = ApplyThreshold(response, binary, method, thresholdMode, manualThreshold, referenceStatsSigma, robustReferenceStats);
            var candidateAreaBeforeMorph = Cv2.CountNonZero(binary);

            var oddKernel = SurfaceDefectDetectionCore.ComputeOddKernelSize(cleanSize, 1);
            if (oddKernel > 1 && !morphMode.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(oddKernel, oddKernel));
                ApplyMorphology(binary, kernel, morphMode);
            }

            var candidateAreaAfterMorph = Cv2.CountNonZero(binary);

            Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            resultImage = EnsureBgrColorPooled(src);
            defectMask = MatPool.Shared.Rent(binary.Width, binary.Height, MatType.CV_8UC1);
            defectMask.SetTo(Scalar.Black);

            var defectCount = 0;
            var defectArea = 0.0;
            var componentResponseRejectedCount = 0;
            var componentShapeRejectedCount = 0;
            var componentCompactNoiseRejectedCount = 0;
            var componentLocalProminenceRejectedCount = 0;
            Cv2.MeanStdDev(response, out var responseMean, out var responseStdDev);
            var responseStatsFilter =
                componentFilterMode.Equals("ResponseStats", StringComparison.OrdinalIgnoreCase) ||
                componentFilterMode.Equals("ShapeAndResponseStats", StringComparison.OrdinalIgnoreCase);
            var shapeStatsFilter = componentFilterMode.Equals("ShapeAndResponseStats", StringComparison.OrdinalIgnoreCase);
            var (componentMeanGate, componentPeakGate) = SurfaceDefectDetectionCore.ComputeComponentResponseGates(
                responseStatsFilter,
                appliedThreshold,
                responseMean.Val0,
                responseStdDev.Val0);

            using var localProminenceKernel =
                shapeStatsFilter && compactNoiseAreaMax > 0 && minLocalResponseProminence > 0.0
                    ? Cv2.GetStructuringElement(MorphShapes.Rect, new Size(9, 9))
                    : null;

            foreach (var contour in contours)
            {
                var area = Cv2.ContourArea(contour);
                if (area < minArea || area > maxArea)
                {
                    continue;
                }

                if (responseStatsFilter &&
                    !AcceptComponentByResponseStats(response, contour, componentMeanGate, componentPeakGate, out _, out _))
                {
                    componentResponseRejectedCount++;
                    continue;
                }

                if (shapeStatsFilter &&
                    !AcceptComponentByShapeStats(
                        contour,
                        area,
                        smallNoiseAreaMax,
                        minElongationForSmallComponent,
                        compactNoiseAreaMax,
                        compactNoiseCircularityMin,
                        compactNoiseFillRatioMin,
                        out _,
                        out _,
                        out _,
                        out var shapeRejectReason))
                {
                    if (shapeRejectReason == "CompactTextureNoise")
                    {
                        componentCompactNoiseRejectedCount++;
                    }

                    componentShapeRejectedCount++;
                    continue;
                }

                if (localProminenceKernel is not null &&
                    !AcceptComponentByLocalResponseProminence(
                        response,
                        contour,
                        area,
                        compactNoiseAreaMax,
                        minLocalResponseProminence,
                        localProminenceKernel,
                        out _,
                        out _,
                        out _))
                {
                    componentLocalProminenceRejectedCount++;
                    continue;
                }

                defectCount++;
                defectArea += area;

                Cv2.DrawContours(defectMask, new[] { contour }, -1, Scalar.White, -1);
                var rect = Cv2.BoundingRect(contour);
                Cv2.Rectangle(resultImage, rect, new Scalar(0, 0, 255), 2);
            }

            Cv2.PutText(resultImage, $"Defects:{defectCount} Area:{defectArea:F1}", new Point(8, 24), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 2);
            Cv2.PutText(resultImage, $"Thr:{appliedThreshold:F1} Align:{alignmentScore:F2}", new Point(8, 48), HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 255, 0), 1);

            var diagnostics = new Dictionary<string, object>
            {
                { "Method", method },
                { "AlignmentMode", alignmentMode },
                { "NormalizationMode", normalizationMode },
                { "ResponseNormalizeMode", responseNormalizeMode },
                { "ComponentFilterMode", componentFilterMode },
                { "ThresholdMode", SurfaceDefectDetectionCore.ResolveThresholdMode(method, thresholdMode) },
                { "AppliedThreshold", appliedThreshold },
                { "ClaheClipLimit", claheClipLimit },
                { "ClaheTileGridSize", claheTileGridSize },
                { "RobustReferenceStats", robustReferenceStats },
                { "MorphMode", morphMode },
                { "CandidateAreaBeforeMorph", candidateAreaBeforeMorph },
                { "CandidateAreaAfterMorph", candidateAreaAfterMorph },
                { "AlignmentScore", alignmentScore },
                { "AlignmentShiftX", alignmentShift.X },
                { "AlignmentShiftY", alignmentShift.Y },
                { "CandidateCount", contours.Length },
                { "AcceptedCount", defectCount },
                { "ComponentRejectedCount", componentResponseRejectedCount + componentShapeRejectedCount + componentLocalProminenceRejectedCount },
                { "ComponentResponseRejectedCount", componentResponseRejectedCount },
                { "ComponentShapeRejectedCount", componentShapeRejectedCount },
                { "ComponentCompactNoiseRejectedCount", componentCompactNoiseRejectedCount },
                { "ComponentLocalProminenceRejectedCount", componentLocalProminenceRejectedCount },
                { "ComponentMeanGate", componentMeanGate },
                { "ComponentPeakGate", componentPeakGate },
                { "SmallNoiseAreaMax", smallNoiseAreaMax },
                { "MinElongationForSmallComponent", minElongationForSmallComponent },
                { "CompactNoiseAreaMax", compactNoiseAreaMax },
                { "CompactNoiseCircularityMin", compactNoiseCircularityMin },
                { "CompactNoiseFillRatioMin", compactNoiseFillRatioMin },
                { "MinLocalResponseProminence", minLocalResponseProminence },
                { "CandidateProfileEnabled", candidateProfile.Enabled },
                { "CandidateProfile", candidateProfile.Profile },
                { "CandidateProfileApplied", candidateProfile.Applied },
                { "RejectedReason", rejectedReason },
                { "ResponseMean", responseMean.Val0 },
                { "ResponseStdDev", responseStdDev.Val0 }
            };

            cancellationToken.ThrowIfCancellationRequested();

            defectMaskWrapper = new ImageWrapper(defectMask);
            defectMask = null;
            responseImageWrapper = new ImageWrapper(response);
            response = null;

            var additional = new Dictionary<string, object>
            {
                { "DefectMask", defectMaskWrapper },
                { "ResponseImage", responseImageWrapper },
                { "DefectCount", defectCount },
                { "DefectArea", defectArea },
                { "AlignmentScore", alignmentScore },
                { "RejectedReason", rejectedReason },
                { "Diagnostics", diagnostics }
            };

            var output = CreateImageOutput(resultImage, additional);
            resultImage = null;
            defectMaskWrapper = null;
            responseImageWrapper = null;

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            ReturnMat(binary);
            ReturnMat(response);
            ReturnMat(gray);
            ReturnMat(resultImage);
            ReturnMat(defectMask);
            defectMaskWrapper?.Dispose();
            responseImageWrapper?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!seenParams.Add(param.Name))
            {
                return ValidationResult.Invalid($"Duplicate parameter '{param.Name}' with differing casing is not allowed.");
            }
        }

        var method = GetStringParam(@operator, "Method", "GradientMagnitude");
        var validMethods = new[] { "GradientMagnitude", "ReferenceDiff", "LocalContrast" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be GradientMagnitude, ReferenceDiff or LocalContrast");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "Threshold", 35.0, out var manualThreshold) ||
            !double.IsFinite(manualThreshold) || manualThreshold < 0.0 || manualThreshold > 255.0)
        {
            return ValidationResult.Invalid("Threshold must be between 0 and 255.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MinArea", 20, out var minArea) ||
            !SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MaxArea", 1_000_000, out var maxArea) ||
            minArea < 0 || maxArea <= 0 || minArea > maxArea)
        {
            return ValidationResult.Invalid("Invalid MinArea/MaxArea range");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "MorphCleanSize", 3, out var cleanSize) ||
            cleanSize < 1 || cleanSize > 301)
        {
            return ValidationResult.Invalid("MorphCleanSize must be between 1 and 301.");
        }

        var alignmentMode = GetStringParam(@operator, "AlignmentMode", "PhaseCorrelation");
        var validAlignmentModes = new[] { "None", "PhaseCorrelation" };
        if (!validAlignmentModes.Contains(alignmentMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("AlignmentMode must be None or PhaseCorrelation");
        }

        var normalizationMode = GetStringParam(@operator, "NormalizationMode", "LocalMean");
        var validNormalizationModes = new[] { "None", "LocalMean", "ClaheLocalMean" };
        if (!validNormalizationModes.Contains(normalizationMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("NormalizationMode must be None, LocalMean or ClaheLocalMean");
        }

        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Auto");
        var validThresholdModes = new[] { "Auto", "Manual", "Otsu", "ReferenceStats" };
        if (!validThresholdModes.Contains(thresholdMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdMode must be Auto, Manual, Otsu or ReferenceStats");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "BackgroundKernelSize", 31, out var backgroundKernelSize) ||
            backgroundKernelSize < 3 || backgroundKernelSize > 301)
        {
            return ValidationResult.Invalid("BackgroundKernelSize must be between 3 and 301.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ReferenceStatsSigma", 2.5, out var referenceStatsSigma) ||
            !double.IsFinite(referenceStatsSigma) || referenceStatsSigma < 0.1 || referenceStatsSigma > 10.0)
        {
            return ValidationResult.Invalid("ReferenceStatsSigma must be between 0.1 and 10.");
        }

        var morphMode = GetStringParam(@operator, "MorphMode", "OpenClose");
        var validMorphModes = new[] { "None", "OpenClose", "CloseOpen", "CloseOnly" };
        if (!validMorphModes.Contains(morphMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("MorphMode must be None, OpenClose, CloseOpen or CloseOnly");
        }

        var responseNormalizeMode = GetStringParam(@operator, "ResponseNormalizeMode", "RawClamp");
        var validResponseNormalizeModes = new[] { "RawClamp", "MinMax", "PercentileClip" };
        if (!validResponseNormalizeModes.Contains(responseNormalizeMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ResponseNormalizeMode must be RawClamp, MinMax or PercentileClip");
        }

        var componentFilterMode = GetStringParam(@operator, "ComponentFilterMode", "AreaOnly");
        var validComponentFilterModes = new[] { "AreaOnly", "ResponseStats", "ShapeAndResponseStats" };
        if (!validComponentFilterModes.Contains(componentFilterMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ComponentFilterMode must be AreaOnly, ResponseStats or ShapeAndResponseStats");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "SmallNoiseAreaMax", 0, out var smallNoiseAreaMax) ||
            smallNoiseAreaMax < 0)
        {
            return ValidationResult.Invalid("SmallNoiseAreaMax must be non-negative.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinElongationForSmallComponent", 0.0, out var minElongationForSmallComponent) ||
            !double.IsFinite(minElongationForSmallComponent) || minElongationForSmallComponent < 0.0 || minElongationForSmallComponent > 50.0)
        {
            return ValidationResult.Invalid("MinElongationForSmallComponent must be between 0 and 50.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "CompactNoiseAreaMax", 0, out var compactNoiseAreaMax) ||
            compactNoiseAreaMax < 0)
        {
            return ValidationResult.Invalid("CompactNoiseAreaMax must be non-negative.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseCircularityMin", 0.0, out var compactNoiseCircularityMin) ||
            !double.IsFinite(compactNoiseCircularityMin) || compactNoiseCircularityMin < 0.0 || compactNoiseCircularityMin > 1.0)
        {
            return ValidationResult.Invalid("CompactNoiseCircularityMin must be between 0 and 1.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "CompactNoiseFillRatioMin", 0.0, out var compactNoiseFillRatioMin) ||
            !double.IsFinite(compactNoiseFillRatioMin) || compactNoiseFillRatioMin < 0.0 || compactNoiseFillRatioMin > 1.0)
        {
            return ValidationResult.Invalid("CompactNoiseFillRatioMin must be between 0 and 1.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "MinLocalResponseProminence", 0.0, out var minLocalResponseProminence) ||
            !double.IsFinite(minLocalResponseProminence) || minLocalResponseProminence < 0.0 || minLocalResponseProminence > 255.0)
        {
            return ValidationResult.Invalid("MinLocalResponseProminence must be between 0 and 255.");
        }

        var candidateProfile = ResolveCandidateProfile(@operator);
        if (!SurfaceDefectDetectionCore.IsSupportedCandidateProfile(candidateProfile.Profile))
        {
            return ValidationResult.Invalid("CandidateProfile must be 'default' or 'taxonomy_v2'.");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictDoubleParam(@operator, "ClaheClipLimit", 2.0, out var claheClipLimit) ||
            !double.IsFinite(claheClipLimit) || claheClipLimit <= 0 || claheClipLimit > 40)
        {
            return ValidationResult.Invalid("ClaheClipLimit must be in (0, 40].");
        }

        if (!SurfaceDefectDetectionCore.TryReadStrictIntParam(@operator, "ClaheTileGridSize", 8, out var claheTileGridSize) ||
            claheTileGridSize < 2 || claheTileGridSize > 64)
        {
            return ValidationResult.Invalid("ClaheTileGridSize must be between 2 and 64.");
        }

        return ValidationResult.Valid();
    }

    private Mat? BuildResponseMap(
        string method,
        Mat gray,
        Dictionary<string, object>? inputs,
        string alignmentMode,
        string normalizationMode,
        string responseNormalizeMode,
        int backgroundKernelSize,
        double claheClipLimit,
        int claheTileGridSize,
        out double alignmentScore,
        out Point2d alignmentShift,
        out string rejectedReason)
    {
        alignmentScore = 0;
        alignmentShift = new Point2d(0, 0);
        rejectedReason = string.Empty;

        switch (method.ToLowerInvariant())
        {
            case "gradientmagnitude":
            {
                Mat? normalized = null;
                Mat? gradX = null;
                Mat? gradY = null;
                Mat? magnitude = null;
                try
                {
                    normalized = NormalizeForComparison(gray, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
                    gradX = MatPool.Shared.Rent(normalized.Width, normalized.Height, MatType.CV_32FC1);
                    gradY = MatPool.Shared.Rent(normalized.Width, normalized.Height, MatType.CV_32FC1);
                    magnitude = MatPool.Shared.Rent(normalized.Width, normalized.Height, MatType.CV_32FC1);
                    Cv2.Sobel(normalized, gradX, MatType.CV_32FC1, 1, 0, 3);
                    Cv2.Sobel(normalized, gradY, MatType.CV_32FC1, 0, 1, 3);
                    Cv2.Magnitude(gradX, gradY, magnitude);
                    return NormalizeResponseToByte(magnitude, responseNormalizeMode);
                }
                finally
                {
                    ReturnMat(magnitude);
                    ReturnMat(gradY);
                    ReturnMat(gradX);
                    ReturnMat(normalized);
                }
            }

            case "referencediff":
            {
                if (!TryGetInputImage(inputs, "Reference", out var referenceWrapper) || referenceWrapper == null)
                {
                    rejectedReason = "Reference image is required in ReferenceDiff mode";
                    return null;
                }

                var reference = referenceWrapper.GetMat();
                if (reference.Empty())
                {
                    rejectedReason = "Reference image is invalid";
                    return null;
                }

                Mat? referenceGray = null;
                Mat? resized = null;
                Mat? aligned = null;
                Mat? normalizedSource = null;
                Mat? normalizedReference = null;
                Mat? result = null;
                try
                {
                    referenceGray = EnsureSingleChannelGrayPooled(reference);
                    resized = EnsureSizePooled(referenceGray, gray.Size());
                    aligned = AlignReferenceToSource(gray, resized, alignmentMode, out alignmentScore, out alignmentShift, out rejectedReason);
                    if (!string.IsNullOrWhiteSpace(rejectedReason) || aligned is null)
                    {
                        return null;
                    }

                    normalizedSource = NormalizeForComparison(gray, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
                    normalizedReference = NormalizeForComparison(aligned, normalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);

                    result = MatPool.Shared.Rent(normalizedSource.Width, normalizedSource.Height, normalizedSource.Type());
                    Cv2.Absdiff(normalizedSource, normalizedReference, result);
                    if (alignmentMode.Equals("PhaseCorrelation", StringComparison.OrdinalIgnoreCase) &&
                        (Math.Abs(alignmentShift.X) > 0.5 || Math.Abs(alignmentShift.Y) > 0.5))
                    {
                        ClearReplicatedAlignmentBorders(result, alignmentShift.X, alignmentShift.Y);
                    }
                    var output = result;
                    result = null;
                    return output;
                }
                finally
                {
                    ReturnMat(result);
                    ReturnMat(normalizedReference);
                    ReturnMat(normalizedSource);
                    ReturnMat(aligned);
                    ReturnMat(resized);
                    ReturnMat(referenceGray);
                }
            }

            case "localcontrast":
            {
                var localNormalizationMode = normalizationMode.Equals("None", StringComparison.OrdinalIgnoreCase)
                    ? "LocalMean"
                    : normalizationMode;
                return NormalizeForComparison(gray, localNormalizationMode, backgroundKernelSize, claheClipLimit, claheTileGridSize);
            }

            default:
                throw new InvalidOperationException("Unsupported defect detection method");
        }
    }

    private static Mat EnsureSizePooled(Mat source, Size size)
    {
        if (source.Size() == size)
        {
            return RentAndCopy(source);
        }

        Mat? resized = MatPool.Shared.Rent(size.Width, size.Height, source.Type());
        try
        {
            Cv2.Resize(source, resized, size);
            var output = resized;
            resized = null;
            return output;
        }
        finally
        {
            ReturnMat(resized);
        }
    }

    private static void ApplyMorphology(Mat binary, Mat kernel, string morphMode)
    {
        if (morphMode.Equals("CloseOnly", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
            return;
        }

        if (morphMode.Equals("CloseOpen", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
            Cv2.MorphologyEx(binary, binary, MorphTypes.Open, kernel);
            return;
        }

        Cv2.MorphologyEx(binary, binary, MorphTypes.Open, kernel);
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
    }

    private static Mat NormalizeResponseToByte(Mat response32, string responseNormalizeMode)
    {
        Mat? result = MatPool.Shared.Rent(response32.Width, response32.Height, MatType.CV_8UC1);
        Mat? normalized = null;
        try
        {
            if (responseNormalizeMode.Equals("RawClamp", StringComparison.OrdinalIgnoreCase))
            {
                response32.ConvertTo(result, MatType.CV_8UC1);
            }
            else if (responseNormalizeMode.Equals("MinMax", StringComparison.OrdinalIgnoreCase))
            {
                normalized = MatPool.Shared.Rent(response32.Width, response32.Height, response32.Type());
                Cv2.Normalize(response32, normalized, 0, 255, NormTypes.MinMax);
                normalized.ConvertTo(result, MatType.CV_8UC1);
            }
            else
            {
                var (low, high) = EstimateFloatPercentiles(response32, 0.01, 0.99);
                if (!SurfaceDefectDetectionCore.TryComputeLinearByteMapping(low, high, out var scale, out var shift))
                {
                    normalized = MatPool.Shared.Rent(response32.Width, response32.Height, response32.Type());
                    Cv2.Normalize(response32, normalized, 0, 255, NormTypes.MinMax);
                    normalized.ConvertTo(result, MatType.CV_8UC1);
                }
                else
                {
                    response32.ConvertTo(result, MatType.CV_8UC1, scale, shift);
                }
            }

            var output = result;
            result = null;
            return output;
        }
        finally
        {
            ReturnMat(normalized);
            ReturnMat(result);
        }
    }

    internal static unsafe (double Low, double High) EstimateFloatPercentiles(
        Mat values32f,
        double lowPercentile,
        double highPercentile)
    {
        if (values32f.Type() != MatType.CV_32FC1)
        {
            throw new ArgumentException("Expected a single-channel 32-bit float image.", nameof(values32f));
        }

        var rows = values32f.Rows;
        var cols = values32f.Cols;
        if (rows <= 0 || cols <= 0 || values32f.Data == IntPtr.Zero)
        {
            return (double.NaN, double.NaN);
        }

        var stride = SurfaceDefectDetectionCore.ComputeSamplingStride(rows, cols);
        var sampledRows = (rows + stride - 1) / stride;
        var sampledCols = (cols + stride - 1) / stride;
        var estimatedCount = (int)Math.Min((long)sampledRows * sampledCols, 1_048_576L);
        var values = new List<float>(Math.Max(0, estimatedCount));

        for (var y = 0; y < rows; y += stride)
        {
            var rowSpan = new ReadOnlySpan<float>(values32f.Ptr(y).ToPointer(), cols);
            if (stride == 1)
            {
                for (var x = 0; x < rowSpan.Length; x++)
                {
                    var value = rowSpan[x];
                    if (float.IsFinite(value))
                    {
                        values.Add(value);
                    }
                }
            }
            else
            {
                for (var x = 0; x < rowSpan.Length; x += stride)
                {
                    var value = rowSpan[x];
                    if (float.IsFinite(value))
                    {
                        values.Add(value);
                    }
                }
            }
        }

        GC.KeepAlive(values32f);
        return SurfaceDefectDetectionCore.ComputeFloatPercentiles(values, lowPercentile, highPercentile);
    }

    private static Mat NormalizeForComparison(
        Mat gray,
        string normalizationMode,
        int backgroundKernelSize,
        double claheClipLimit,
        int claheTileGridSize)
    {
        if (normalizationMode.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return RentAndCopy(gray);
        }

        Mat? comparisonSource = null;
        Mat? background = null;
        Mat? normalized = null;
        try
        {
            comparisonSource = CreateComparisonSource(gray, normalizationMode, claheClipLimit, claheTileGridSize);
            var kernelSize = SurfaceDefectDetectionCore.ComputeOddKernelSize(backgroundKernelSize, 3);

            background = MatPool.Shared.Rent(comparisonSource.Width, comparisonSource.Height, comparisonSource.Type());
            Cv2.GaussianBlur(comparisonSource, background, new Size(kernelSize, kernelSize), 0);

            normalized = MatPool.Shared.Rent(comparisonSource.Width, comparisonSource.Height, comparisonSource.Type());
            Cv2.Absdiff(comparisonSource, background, normalized);

            var output = normalized;
            normalized = null;
            return output;
        }
        finally
        {
            ReturnMat(normalized);
            ReturnMat(background);
            ReturnMat(comparisonSource);
        }
    }

    private static Mat CreateComparisonSource(Mat gray, string normalizationMode, double claheClipLimit, int claheTileGridSize)
    {
        if (!normalizationMode.Equals("ClaheLocalMean", StringComparison.OrdinalIgnoreCase))
        {
            return RentAndCopy(gray);
        }

        Mat? gray8 = null;
        Mat? enhanced = null;
        try
        {
            Mat claheInput;
            if (gray.Depth() == MatType.CV_8U)
            {
                claheInput = gray;
            }
            else
            {
                gray8 = ConvertSingleChannelToBytePooled(gray);
                claheInput = gray8;
            }

            using var clahe = Cv2.CreateCLAHE(
                Math.Clamp(claheClipLimit, 0.1, 40.0),
                new Size(Math.Clamp(claheTileGridSize, 2, 64), Math.Clamp(claheTileGridSize, 2, 64)));
            enhanced = MatPool.Shared.Rent(claheInput.Width, claheInput.Height, MatType.CV_8UC1);
            clahe.Apply(claheInput, enhanced);

            var output = enhanced;
            enhanced = null;
            return output;
        }
        finally
        {
            ReturnMat(enhanced);
            ReturnMat(gray8);
        }
    }

    private static bool AcceptComponentByResponseStats(
        Mat response,
        Point[] contour,
        double componentMeanGate,
        double componentPeakGate,
        out double componentMean,
        out double componentPeak)
    {
        var bounds = Cv2.BoundingRect(contour);
        var (rx, ry, rw, rh) = SurfaceDefectDetectionCore.ComputePaddedRoi(
            bounds.X, bounds.Y, bounds.Width, bounds.Height, response.Width, response.Height, 0);
        if (rw <= 0 || rh <= 0)
        {
            componentMean = 0.0;
            componentPeak = 0.0;
            return false;
        }

        var roiRect = new Rect(rx, ry, rw, rh);
        using var responseRoi = new Mat(response, roiRect);
        using var mask = new Mat(roiRect.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1, LineTypes.Link8, null, int.MaxValue, new Point(-rx, -ry));
        componentMean = Cv2.Mean(responseRoi, mask).Val0;
        Cv2.MinMaxLoc(responseRoi, out _, out componentPeak, out _, out _, mask);
        return SurfaceDefectDetectionCore.AcceptComponentByResponseStats(
            componentMean, componentPeak, componentMeanGate, componentPeakGate);
    }

    private static bool AcceptComponentByShapeStats(
        Point[] contour,
        double area,
        int smallNoiseAreaMax,
        double minElongationForSmallComponent,
        int compactNoiseAreaMax,
        double compactNoiseCircularityMin,
        double compactNoiseFillRatioMin,
        out double elongation,
        out double fillRatio,
        out double circularity,
        out string rejectReason)
    {
        var minAreaRect = Cv2.MinAreaRect(contour);
        var perimeter = Cv2.ArcLength(contour, true);
        return SurfaceDefectDetectionCore.EvaluateComponentShapeStats(
            area,
            minAreaRect.Size.Width,
            minAreaRect.Size.Height,
            perimeter,
            smallNoiseAreaMax,
            minElongationForSmallComponent,
            compactNoiseAreaMax,
            compactNoiseCircularityMin,
            compactNoiseFillRatioMin,
            out elongation,
            out fillRatio,
            out circularity,
            out rejectReason);
    }

    private static bool AcceptComponentByLocalResponseProminence(
        Mat response,
        Point[] contour,
        double area,
        int compactNoiseAreaMax,
        double minLocalResponseProminence,
        Mat ringDilateKernel,
        out double componentMean,
        out double ringMean,
        out double peakProminence)
    {
        componentMean = 0.0;
        ringMean = 0.0;
        peakProminence = 0.0;
        if (compactNoiseAreaMax <= 0 || minLocalResponseProminence <= 0.0 || area > compactNoiseAreaMax)
        {
            return true;
        }

        var bounds = Cv2.BoundingRect(contour);
        var (rx, ry, rw, rh) = SurfaceDefectDetectionCore.ComputePaddedRoi(
            bounds.X, bounds.Y, bounds.Width, bounds.Height, response.Width, response.Height, 4);
        if (rw <= 0 || rh <= 0)
        {
            return true;
        }

        var roiRect = new Rect(rx, ry, rw, rh);
        using var responseRoi = new Mat(response, roiRect);
        using var mask = new Mat(roiRect.Size, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1, LineTypes.Link8, null, int.MaxValue, new Point(-rx, -ry));
        componentMean = Cv2.Mean(responseRoi, mask).Val0;
        Cv2.MinMaxLoc(responseRoi, out _, out var componentPeak, out _, out _, mask);

        using var dilated = new Mat();
        Cv2.Dilate(mask, dilated, ringDilateKernel);
        using var ring = new Mat();
        Cv2.Subtract(dilated, mask, ring);
        if (Cv2.CountNonZero(ring) <= 0)
        {
            return true;
        }

        ringMean = Cv2.Mean(responseRoi, ring).Val0;
        return SurfaceDefectDetectionCore.EvaluateLocalResponseProminence(
            area,
            compactNoiseAreaMax,
            minLocalResponseProminence,
            componentPeak,
            ringMean,
            out peakProminence);
    }

    private sealed record CandidateProfileState(bool Enabled, string Profile, bool Applied = false);

    private CandidateProfileState ResolveCandidateProfile(Operator @operator)
    {
        return new CandidateProfileState(
            GetBoolParam(@operator, "EnableCandidateProfile", false),
            SurfaceDefectDetectionCore.NormalizeCandidateProfile(
                GetStringParam(@operator, "CandidateProfile", SurfaceDefectDetectionCore.CandidateProfileDefault)));
    }

    private static Mat? AlignReferenceToSource(
        Mat sourceGray,
        Mat referenceGray,
        string alignmentMode,
        out double alignmentScore,
        out Point2d alignmentShift,
        out string rejectedReason)
    {
        alignmentScore = 1.0;
        alignmentShift = new Point2d(0, 0);
        rejectedReason = string.Empty;

        if (alignmentMode.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return RentAndCopy(referenceGray);
        }

        Mat? source32 = null;
        Mat? reference32 = null;
        Mat? aligned = null;
        try
        {
            source32 = MatPool.Shared.Rent(sourceGray.Width, sourceGray.Height, MatType.CV_32FC1);
            reference32 = MatPool.Shared.Rent(referenceGray.Width, referenceGray.Height, MatType.CV_32FC1);
            sourceGray.ConvertTo(source32, MatType.CV_32FC1);
            referenceGray.ConvertTo(reference32, MatType.CV_32FC1);

            using var window = new Mat();
            var rawShift = Cv2.PhaseCorrelate(source32, reference32, window, out var response);
            // PhaseCorrelate reports the shift from source toward reference; invert it because we warp the reference onto the source.
            var shift = new Point2d(-rawShift.X, -rawShift.Y);
            alignmentScore = double.IsFinite(response) ? response : 0.0;
            alignmentShift = double.IsFinite(shift.X) && double.IsFinite(shift.Y) ? shift : new Point2d(0, 0);

            if (!double.IsFinite(response) || !double.IsFinite(shift.X) || !double.IsFinite(shift.Y))
            {
                rejectedReason = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
                    shift.X, shift.Y, response, sourceGray.Width, sourceGray.Height, 0.0, 0.0);
                return null;
            }

            using var transform = new Mat(2, 3, MatType.CV_64FC1, Scalar.All(0));
            transform.Set(0, 0, 1.0);
            transform.Set(1, 1, 1.0);
            transform.Set(0, 2, shift.X);
            transform.Set(1, 2, shift.Y);

            aligned = MatPool.Shared.Rent(sourceGray.Width, sourceGray.Height, referenceGray.Type());
            Cv2.WarpAffine(referenceGray, aligned, transform, sourceGray.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);

            var baselineDifference = ComputeMeanAbsoluteDifference(sourceGray, referenceGray);
            var alignedDifference = ComputeMeanAbsoluteDifference(sourceGray, aligned);

            rejectedReason = SurfaceDefectDetectionCore.EvaluatePhaseCorrelationAlignment(
                shift.X,
                shift.Y,
                response,
                sourceGray.Width,
                sourceGray.Height,
                baselineDifference,
                alignedDifference);

            if (!string.IsNullOrEmpty(rejectedReason))
            {
                return null;
            }

            var result = aligned;
            aligned = null;
            return result;
        }
        catch (Exception ex)
        {
            alignmentScore = 0.0;
            alignmentShift = new Point2d(0, 0);
            rejectedReason = $"Alignment failed: {ex.Message}";
            return null;
        }
        finally
        {
            ReturnMat(aligned);
            ReturnMat(reference32);
            ReturnMat(source32);
        }
    }

    private static void ClearReplicatedAlignmentBorders(Mat target, double shiftX, double shiftY)
    {
        var width = target.Width;
        var height = target.Height;
        var left = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, shiftX)), 0, width);
        var right = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, -shiftX)), 0, width);
        var top = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, shiftY)), 0, height);
        var bottom = Math.Clamp((int)Math.Ceiling(Math.Max(0.0, -shiftY)), 0, height);

        if (left > 0)
        {
            using var strip = new Mat(target, new Rect(0, 0, left, height));
            strip.SetTo(Scalar.All(0));
        }

        if (right > 0)
        {
            using var strip = new Mat(target, new Rect(width - right, 0, right, height));
            strip.SetTo(Scalar.All(0));
        }

        if (top > 0)
        {
            using var strip = new Mat(target, new Rect(0, 0, width, top));
            strip.SetTo(Scalar.All(0));
        }

        if (bottom > 0)
        {
            using var strip = new Mat(target, new Rect(0, height - bottom, width, bottom));
            strip.SetTo(Scalar.All(0));
        }
    }

    private static double ComputeMeanAbsoluteDifference(Mat first, Mat second)
    {
        Mat? diff = MatPool.Shared.Rent(first.Width, first.Height, first.Type());
        try
        {
            Cv2.Absdiff(first, second, diff);
            return Cv2.Mean(diff).Val0;
        }
        finally
        {
            ReturnMat(diff);
        }
    }

    private static double ApplyThreshold(
        Mat response,
        Mat binary,
        string method,
        string thresholdMode,
        double manualThreshold,
        double referenceStatsSigma,
        bool robustReferenceStats)
    {
        var resolvedMode = SurfaceDefectDetectionCore.ResolveThresholdMode(method, thresholdMode);
        switch (resolvedMode.ToLowerInvariant())
        {
            case "manual":
                Cv2.Threshold(response, binary, manualThreshold, 255, ThresholdTypes.Binary);
                return manualThreshold;
            case "otsu":
                Cv2.MinMaxLoc(response, out double minVal, out double maxVal);
                if (maxVal <= minVal)
                {
                    if (binary.Type() != MatType.CV_8UC1 || binary.Width != response.Width || binary.Height != response.Height)
                    {
                        binary.Create(response.Size(), MatType.CV_8UC1);
                    }

                    binary.SetTo(Scalar.Black);
                    return minVal;
                }

                return Cv2.Threshold(response, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            case "referencestats":
                var computed = robustReferenceStats
                    ? ComputeRobustReferenceStatsThreshold(response, manualThreshold, referenceStatsSigma)
                    : ComputeReferenceStatsThreshold(response, manualThreshold, referenceStatsSigma);
                Cv2.Threshold(response, binary, computed, 255, ThresholdTypes.Binary);
                return computed;
            default:
                Cv2.Threshold(response, binary, manualThreshold, 255, ThresholdTypes.Binary);
                return manualThreshold;
        }
    }

    private static double ComputeReferenceStatsThreshold(Mat response, double manualFloor, double sigma)
    {
        Cv2.MeanStdDev(response, out var mean, out var stddev);
        return SurfaceDefectDetectionCore.ComputeReferenceStatsThreshold(mean.Val0, stddev.Val0, manualFloor, sigma);
    }

    private static double ComputeRobustReferenceStatsThreshold(Mat response, double manualFloor, double sigma)
    {
        Mat? converted = null;
        try
        {
            Mat responseByte;
            if (response.Depth() == MatType.CV_8U)
            {
                responseByte = response;
            }
            else
            {
                converted = ConvertSingleChannelToBytePooled(response);
                responseByte = converted;
            }

            var histogram = BuildByteHistogram(responseByte);
            var computedByte = SurfaceDefectDetectionCore.ComputeRobustReferenceStatsThresholdByte(histogram, manualFloor, sigma);

            return response.Depth() == MatType.CV_8U
                ? computedByte
                : OperatorImageDepthHelper.ResolveThresholdToNativeRange(response, computedByte);
        }
        finally
        {
            ReturnMat(converted);
        }
    }

    private static Mat EnsureSingleChannelGrayPooled(Mat src)
    {
        var channels = src.Channels();
        Mat? gray = MatPool.Shared.Rent(src.Width, src.Height, MatType.MakeType(src.Depth(), 1));
        try
        {
            if (channels == 1)
            {
                src.CopyTo(gray);
            }
            else if (channels == 3)
            {
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            }
            else if (channels == 4)
            {
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
            }

            var output = gray;
            gray = null;
            return output;
        }
        finally
        {
            ReturnMat(gray);
        }
    }

    private static Mat EnsureBgrColorPooled(Mat src)
    {
        var channels = src.Channels();
        Mat? color = MatPool.Shared.Rent(src.Width, src.Height, MatType.MakeType(src.Depth(), 3));
        try
        {
            if (channels == 3)
            {
                src.CopyTo(color);
            }
            else if (channels == 1)
            {
                Cv2.CvtColor(src, color, ColorConversionCodes.GRAY2BGR);
            }
            else if (channels == 4)
            {
                Cv2.CvtColor(src, color, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.");
            }

            var output = color;
            color = null;
            return output;
        }
        finally
        {
            ReturnMat(color);
        }
    }

    private static Mat ConvertSingleChannelToBytePooled(Mat src)
    {
        if (src.Channels() != 1)
        {
            throw new ArgumentException("Expected a single-channel image.", nameof(src));
        }

        Cv2.MinMaxLoc(src, out double minValue, out double maxValue);
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            throw new InvalidOperationException("Image contains non-finite values and cannot be normalized to 8-bit.");
        }

        Mat? converted = MatPool.Shared.Rent(src.Width, src.Height, MatType.CV_8UC1);
        try
        {
            if (src.Depth() == MatType.CV_8U)
            {
                src.CopyTo(converted);
            }
            else if (maxValue <= minValue)
            {
                src.ConvertTo(converted, MatType.CV_8UC1, 0.0, 0.0);
            }
            else
            {
                var scale = 255.0 / (maxValue - minValue);
                var shift = -minValue * scale;
                src.ConvertTo(converted, MatType.CV_8UC1, scale, shift);
            }

            var output = converted;
            converted = null;
            return output;
        }
        finally
        {
            ReturnMat(converted);
        }
    }

    private static Mat RentAndCopy(Mat source)
    {
        Mat? copy = MatPool.Shared.Rent(source.Width, source.Height, source.Type());
        try
        {
            source.CopyTo(copy);
            var output = copy;
            copy = null;
            return output;
        }
        finally
        {
            ReturnMat(copy);
        }
    }

    private static void ReturnMat(Mat? mat)
    {
        if (mat is not null)
        {
            MatPool.Shared.Return(mat);
        }
    }

    internal static unsafe int[] BuildByteHistogram(Mat image)
    {
        if (image.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException("Expected a single-channel 8-bit image.", nameof(image));
        }

        var histogram = new int[256];
        var rows = image.Rows;
        var cols = image.Cols;
        if (rows <= 0 || cols <= 0 || image.Data == IntPtr.Zero)
        {
            return histogram;
        }

        if (image.IsContinuous())
        {
            var ptr = (byte*)image.Data.ToPointer();
            var total = (long)rows * cols;
            for (long i = 0; i < total; i++)
            {
                histogram[ptr[i]]++;
            }
        }
        else
        {
            for (var y = 0; y < rows; y++)
            {
                var row = (byte*)image.Ptr(y).ToPointer();
                for (var x = 0; x < cols; x++)
                {
                    histogram[row[x]]++;
                }
            }
        }

        GC.KeepAlive(image);
        return histogram;
    }
}
