// CircleMeasurementOperator.cs
// 圆测量算子 - 霍夫圆检测与测量
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 圆测量算子 - 霍夫圆检测与测量
/// </summary>
[OperatorMeta(
    DisplayName = "圆测量",
    Description = "霍夫变换检测圆形并测量半径与圆心坐标，适用于孔径检测和圆形定位",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "circle-measure",
    Keywords = new[] { "圆", "半径", "圆心", "霍夫", "孔", "圆检测", "Circle", "Radius", "Hough", "CaliperFitV2" },
    Version = "1.3.0"
)]
[OperatorImageContractProvider(typeof(CircleMeasurementImageContractProvider))]
[AlgorithmInfo(
    Name = "多模式圆形检测与径向卡尺鲁棒几何圆计量",
    CoreApi = "CircleMeasurementCore, CircleCaliperFitV2Kernel.Fit（V2 径向卡尺圆拟合）, GeometryRefinementKernel, IndustrialCaliperKernel, MeasurementStatisticsHelper, MeasurementEvidenceFactory, Cv2.HoughCircles/FitEllipse",
    ImplementationStrategy = "支持三条圆测量路径：HoughCircle 执行高斯滤波与霍夫梯度圆搜索，并叠加环形径向卡尺亚像素重采样与单轮径向残差 MAD 离群剔除最小二乘精化；FitEllipse 基于双极性 Otsu 阈值轮廓拟合椭圆并剔除全画幅伪轮廓；CaliperFitV2 围绕种子圆心布置径向条带卡尺阵列，结合极性自适应、MAD/Huber 迭代离群剔除、有效卡尺与圆周角覆盖门禁及 Huber/Welsch 正交几何距离精化输出高精度圆参数与剖面证据。",
    TimeComplexity = "CaliperFitV2 为 O(C*S*T + I*C)（C 为卡尺数，S 为剖面采样数，T 为平均厚度，I 为精化迭代轮数）；HoughCircle/FitEllipse 为 O(W*H)",
    TypicalLatency = "CaliperFitV2（96 卡尺 × 129 采样）约 1.5~5 ms；HoughCircle 视分辨率与半径范围约 5~25 ms",
    SpaceComplexity = "O(W*H + C*S)（灰度/结果可视化图像缓冲及径向卡尺剖面证据缓冲）",
    SuitableUseCases = new[]
    {
        "精密机加工孔径、圆形法兰、定位销与环形台阶的亚像素圆心坐标及半径计量（推荐 CaliperFitV2 模式）。",
        "视野内位置未知的单个或多个圆形目标全局初定位与半径筛查（推荐 HoughCircle 模式）。"
    },
    UnsuitableUseCases = new[]
    {
        "有效圆弧角跨度极小（如小于 60°）且伴随强噪声干扰的无约束圆半径测量（圆心与半径强耦合易发散）。",
        "相机大倾角透视成像呈显著椭圆且需高精度三维真实圆参数的场景（CaliperFitV2 拟合二维正圆模型）。"
    },
    KnownLimitations = new[]
    {
        "CaliperFitV2 要求种子搜索圆心位于目标圆内部且真实圆边缘落在 [MinRadius, MaxRadius] 环形搜索带内，偏心较大时需由上游定位引导。",
        "FitEllipse 模式依赖全局双极性 Otsu 二值化，在强非均匀光照或目标与背景粘连时轮廓易失真。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(CircleMeasurementCore))]
[OperatorGenerationDependency(typeof(CircleMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(CircleCaliperFitV2Kernel))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(GeometryRefinementKernel))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(MeasurementEvidenceFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测与测量圆形特征的输入图像（支持单通道灰度图及 BGR/BGRA 彩色图像）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了拟合圆周、圆心及 V2 卡尺内点/离群点诊断标记的可视化图像。")]
[OutputPort("Radius", "半径", PortDataType.Float, Description = "最优候选圆的像素半径（px）；多圆检出时按残差 RMSE 升序与圆度降序取首位。")]
[OutputPort("Center", "圆心", PortDataType.Point, Description = "最优候选圆的圆心亚像素图像坐标（Position，单位 px）。")]
[OutputPort("Circle", "圆数据", PortDataType.CircleData, Description = "最优候选圆的结构化圆几何对象（CircleData，含圆心 X/Y 与半径 px）。")]
[OutputPort("CircleCount", "圆数量", PortDataType.Integer, Description = "满足半径范围与质量门禁的有效检出圆数量。")]
[OutputPort("Circularity", "圆度", PortDataType.Float, Description = "最优候选圆的圆度指标（范围 0~1，越接近 1 表示轮廓越接近理想正圆）。")]
[OutputPort("CircleDataList", "圆数据列表", PortDataType.Any, Description = "按拟合质量排序的全部有效候选圆列表（List<CircleData>，单位 px）。")]
[OutputPort("CaliperFitV2Result", "卡尺圆拟合 V2 结果", PortDataType.Any, Description = "CaliperFitV2 模式的结构化拟合结果对象（CircleCaliperFitV2Result，含圆心、半径、RMSE、覆盖率、有效卡尺数及失败码）。")]
[OutputPort("EdgePoints", "V2 边缘点", PortDataType.PointList, Description = "CaliperFitV2 各有效径向卡尺检出的全部候选亚像素边缘点坐标列表（List<Position>，px）。")]
[OutputPort("InlierPoints", "V2 内点", PortDataType.PointList, Description = "CaliperFitV2 经鲁棒离群剔除后参与最终圆拟合的内点坐标列表（List<Position>，px）。")]
[OutputPort("OutlierPoints", "V2 离群点", PortDataType.PointList, Description = "CaliperFitV2 被鲁棒离群门禁剔除的异常边缘点坐标列表（List<Position>，px）。")]
[OutputPort("CaliperDiagnostics", "V2 诊断", PortDataType.Any, Description = "CaliperFitV2 诊断条目集合（IReadOnlyList<CircleCaliperFitV2Diagnostic>，含诊断码 Code、说明 Message 与数值 Value）。")]
[OutputPort("CaliperProfileEvidence", "V2 剖面证据", PortDataType.Any, Description = "CaliperFitV2 抽样径向卡尺的一维灰度剖面证据集合（IReadOnlyList<CircleCaliperFitV2ProfileEvidence>，含扫描起止坐标、阈值、选中边缘位置及采样值）。")]
[OutputPort("MeasurementEvidence", "测量证据", PortDataType.Any, Description = "标准化测量证据对象（MeasurementEvidence，记录半径测量值 px、不确定度 UncertaintyPx、精化协方差与质量标记）。")]
[OperatorParam("Method", "检测方法", "enum", DefaultValue = "HoughCircle", Options = new[] { "HoughCircle|霍夫圆", "FitEllipse|拟合椭圆", "CaliperFitV2|卡尺圆拟合 V2" }, Description = "圆测量算法：HoughCircle 全局多圆搜索，FitEllipse 二值轮廓椭圆拟合，CaliperFitV2 径向卡尺高精度圆计量。")]
[OperatorParam("MinRadius", "最小半径", "int", DefaultValue = 10, Min = 0, Description = "允许检出或径向卡尺搜索的内界最小圆半径（px，0 表示不限制下界，CaliperFitV2 中定义径向扫描起点）。")]
[OperatorParam("MaxRadius", "最大半径", "int", DefaultValue = 200, Min = 0, Description = "允许检出或径向卡尺搜索的外界最大圆半径（px，须大于 MinRadius，CaliperFitV2 中定义径向扫描终点）。")]
[OperatorParam("Dp", "分辨率比", "double", DefaultValue = 1.0, Min = 0.5, Max = 4.0, Description = "HoughCircle 累加器分辨率与原图分辨率的反比（1.0 表示同分辨率，2.0 表示累加器宽高减半）。")]
[OperatorParam("MinDist", "最小圆距", "double", DefaultValue = 50.0, Min = 1.0, Description = "HoughCircle 模式下相邻检出圆圆心之间的最小像素距离（px），过小易产生同心重复检出。")]
[OperatorParam("Param1", "Canny阈值", "double", DefaultValue = 100.0, Min = 0.0, Max = 255.0, Description = "HoughCircle 内部 Canny 边缘检测的高阈值（灰度梯度 0~255），低阈值自动取其一半。")]
[OperatorParam("Param2", "累加器阈值", "double", DefaultValue = 30.0, Min = 0.0, Max = 255.0, Description = "HoughCircle 圆心累加器投票阈值，越小越易检出弱圆但误检增加，越大要求圆周边缘越完整。")]
[OperatorParam("SearchCenterMode", "V2 搜索中心模式", "enum", DefaultValue = "ImageCenter", Options = new[] { "ImageCenter|图像中心", "Explicit|显式中心" }, Description = "CaliperFitV2 径向扫描种子圆心来源：ImageCenter 取图像中心，Explicit 使用显式指定坐标。")]
[OperatorParam("SearchCenterX", "V2 搜索中心 X", "double", DefaultValue = 0.0, Description = "SearchCenterMode 为 Explicit 时径向卡尺阵列的种子搜索圆心 X 像素坐标（px）。")]
[OperatorParam("SearchCenterY", "V2 搜索中心 Y", "double", DefaultValue = 0.0, Description = "SearchCenterMode 为 Explicit 时径向卡尺阵列的种子搜索圆心 Y 像素坐标（px）。")]
[OperatorParam("NominalRadius", "V2 标称半径", "double", DefaultValue = 100.0, Min = 1.0, Description = "CaliperFitV2 期望标称圆半径（px，须位于 MinRadius 与 MaxRadius 之间），用于引导候选边缘优选。")]
[OperatorParam("CaliperCount", "V2 卡尺数量", "int", DefaultValue = 96, Min = 3, Max = CircleCaliperFitV2Request.MaxCaliperCountLimit, Description = "CaliperFitV2 沿 360° 圆周均匀布置的径向卡尺数量（3~720），数量越多抗局部缺口能力越强。")]
[OperatorParam("AveragingThickness", "V2 平均厚度", "double", DefaultValue = 5.0, Min = 1.0, Max = 128.0, Description = "单把径向卡尺沿圆周切向的平均投影条带厚度（px，1~128），增大可抑制图像随机噪声。")]
[OperatorParam("ProfileSampleCount", "V2 轮廓采样数", "int", DefaultValue = 129, Min = 16, Max = CircleCaliperFitV2Request.MaxProfileSampleCountLimit, Description = "单把径向卡尺在 [MinRadius, MaxRadius] 区间内的一维灰度剖面采样点数（16~4096）。")]
[OperatorParam("GaussianSigma", "V2 高斯 Sigma", "double", DefaultValue = 1.2, Min = 0.0, Max = 12.0, Description = "CaliperFitV2 径向一维剖面高斯导数平滑核标准差 σ（px，设为 0 时使用内核默认最小平滑）。")]
[OperatorParam("EdgePolarity", "V2 边缘极性", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动", "DarkToLight|暗到亮", "LightToDark|亮到暗" }, Description = "沿径向由圆心向外扫描的目标边缘灰度极性；Auto 会自动评估两种极性并择优拟合。")]
[OperatorParam("EdgeThreshold", "V2 边缘阈值", "double", DefaultValue = 0.0, Min = 0.0, Max = 255.0, Description = "CaliperFitV2 径向边缘梯度阈值（0~255）；设为 0 表示按每条剖面噪声水平自适应估计阈值。")]
[OperatorParam("MinEdgeStrength", "V2 最小边缘强度", "double", DefaultValue = 4.0, Min = 0.0, Max = 255.0, Description = "有效卡尺边缘必须达到的最小梯度对比度强度下限（0~255），用于过滤低对比度伪响应。")]
[OperatorParam("MinValidCalipers", "V2 最小有效卡尺", "int", DefaultValue = 24, Min = 3, Max = CircleCaliperFitV2Request.MaxCaliperCountLimit, Description = "CaliperFitV2 判定拟合有效所需的最少内点卡尺数量（至少为 3），低于此值返回 InsufficientEdges。")]
[OperatorParam("MinCoverageRatio", "V2 最小覆盖率", "double", DefaultValue = 0.35, Min = 0.0, Max = 1.0, Description = "有效卡尺数占总卡尺数 CaliperCount 的最小比例门禁（0~1），不足时因覆盖率过低拒绝拟合。")]
[OperatorParam("MinAngularCoverageDegrees", "V2 最小角覆盖", "double", DefaultValue = 180.0, Min = 0.0, Max = 360.0, Description = "有效内点沿圆周张开的最小角度覆盖跨度（°，0°~360°），防止仅凭短弧外推导致圆心漂移。")]
[OperatorParam("OutlierMode", "V2 离群模式", "enum", DefaultValue = "Mad", Options = new[] { "None|关闭", "Mad|MAD 中位数绝对偏差", "Huber|Huber 鲁棒权重" }, Description = "CaliperFitV2 径向残差离群点剔除策略：None 不剔除，Mad 按中位数绝对偏差裁剪，Huber 按鲁棒权重抑制。")]
[OperatorParam("RefinementLoss", "V2 正交精化损失", "enum", DefaultValue = "Legacy", Options = new[] { "Legacy|传统代数精化", "Huber|Huber 正交几何损失", "Welsch|Welsch 强抗差正交损失" }, Description = "CaliperFitV2 最终几何圆精化损失函数：Legacy 传统路径，Huber 或 Welsch 执行正交几何距离 IRLS 精化。")]
[OperatorParam("OutlierThreshold", "V2 离群阈值", "double", DefaultValue = 3.5, Min = 0.1, Max = 20.0, Description = "离群点判定的鲁棒标准差倍数阈值（σ 倍数，默认 3.5，仅在 OutlierMode 非 None 时生效）。")]
[OperatorParam("MaxOutlierIterations", "V2 最大离群迭代", "int", DefaultValue = 3, Min = 0, Max = 20, Description = "鲁棒离群剔除与正交几何 IRLS 精化的最大迭代轮数（0~20，设为 0 时跳过迭代剔除）。")]
[OperatorParam("MaxResidualRmse", "V2 最大残差 RMSE", "double", DefaultValue = 2.0, Min = 0.01, Max = 128.0, Description = "允许通过质量门禁的最大径向拟合残差均方根误差上限（px），超限时返回 ResidualTooHigh 失败。")]
[OperatorParameterRule("Dp", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("MinDist", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("Param1", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("Param2", DisabledWhenAll = new[] { "Method!=HoughCircle" }, HiddenWhenAll = new[] { "Method!=HoughCircle" }, IgnoredWhenAll = new[] { "Method!=HoughCircle" }, ReasonCode = "CIRCLE_HOUGH_PARAMS_ONLY_IN_HOUGH_MODE")]
[OperatorParameterRule("SearchCenterMode", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("SearchCenterX", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, ReasonCode = "CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE")]
[OperatorParameterRule("SearchCenterY", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "SearchCenterMode!=Explicit" }, ReasonCode = "CIRCLE_SEARCH_CENTER_COORDS_ONLY_IN_EXPLICIT_V2_MODE")]
[OperatorParameterRule("NominalRadius", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("CaliperCount", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("AveragingThickness", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("ProfileSampleCount", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("GaussianSigma", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("EdgePolarity", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("EdgeThreshold", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinEdgeStrength", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinValidCalipers", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinCoverageRatio", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("MinAngularCoverageDegrees", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("OutlierMode", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("RefinementLoss", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
[OperatorParameterRule("OutlierThreshold", DisabledWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, HiddenWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, IgnoredWhenAny = new[] { "Method!=CaliperFitV2", "OutlierMode==None" }, ReasonCode = "CIRCLE_OUTLIER_THRESHOLD_ONLY_WHEN_OUTLIER_ENABLED")]
[OperatorParameterRule("MaxOutlierIterations", EnabledWhenAll = new[] { "Method==CaliperFitV2" }, EnabledWhenAny = new[] { "OutlierMode!=None", "RefinementLoss!=Legacy" }, VisibleWhenAll = new[] { "Method==CaliperFitV2" }, VisibleWhenAny = new[] { "OutlierMode!=None", "RefinementLoss!=Legacy" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_OUTLIER_ITERATIONS_ONLY_WHEN_ITERATIVE_V2_ENABLED")]
[OperatorParameterRule("MaxResidualRmse", DisabledWhenAll = new[] { "Method!=CaliperFitV2" }, HiddenWhenAll = new[] { "Method!=CaliperFitV2" }, IgnoredWhenAll = new[] { "Method!=CaliperFitV2" }, ReasonCode = "CIRCLE_CALIPER_V2_PARAMS_ONLY_IN_V2_MODE")]
public class CircleMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CircleMeasurement;

    public CircleMeasurementOperator(ILogger<CircleMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!CircleMeasurementCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!TryGetInputImage(inputs, CircleMeasurementCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        if (!CircleMeasurementCore.TryParseMethod(@operator, out var method, out var normalizedMethod))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[InvalidParameter] Method must be HoughCircle, FitEllipse or CaliperFitV2"));
        }

        var isFitEllipse = method == CircleMeasurementMethod.FitEllipse;
        var isHoughCircle = method == CircleMeasurementMethod.HoughCircle;

        var minRadius = 10;
        var maxRadius = 200;
        var dp = 1.0;
        var minDist = 50.0;
        var param1 = 100.0;
        var param2 = 30.0;

        if (isHoughCircle)
        {
            if (!CircleMeasurementCore.TryParseHoughParams(@operator, out var houghParams, out var houghError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"[InvalidParameter] {houghError}"));
            }

            minRadius = houghParams.MinRadius;
            maxRadius = houghParams.MaxRadius;
            dp = houghParams.Dp;
            minDist = houghParams.MinDist;
            param1 = houghParams.Param1;
            param2 = houghParams.Param2;
        }
        else if (isFitEllipse)
        {
            if (!CircleMeasurementCore.TryParseEllipseParams(@operator, out var ellipseParams, out var ellipseError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"[InvalidParameter] {ellipseError}"));
            }

            minRadius = ellipseParams.MinRadius;
            maxRadius = ellipseParams.MaxRadius;
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (!CircleMeasurementCore.ValidateCanvasDimensions(src.Width, src.Height, out var dimensionError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(dimensionError));
        }

        // 转换为位深安全的单通道 CV_8UC1 灰度图（多通道 CV_16S/CV_64F 使用 BT.601 Split 合成）
        using var luma = EnsureDepthSafeSingleChannelGray(src);
        using var gray = EnsureWorkingGray8(luma);

        Mat? resultImage = EnsureDepthSafeBgr8Canvas(src, gray);
        try
        {
            var circleResults = new List<Dictionary<string, object>>();
            var circleDataList = new List<CircleData>();
            CircleCaliperFitV2Result? caliperFitV2Result = null;

            if (isFitEllipse)
            {
                if (!TryDetectByEllipse(gray, resultImage, minRadius, maxRadius, circleResults, circleDataList, out var failureReason))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"[NoFeature] FitEllipse: {failureReason}"));
                }
            }
            else if (isHoughCircle)
            {
                TryDetectByHough(gray, resultImage, minRadius, maxRadius, dp, minDist, param1, param2, circleResults, circleDataList, cancellationToken);
            }
            else
            {
                if (!TryBuildCaliperFitV2Request(@operator, gray.Size(), out var request, out var failureReason))
                {
                    var invalidOutput = CreateCaliperFitV2FailureOutput(
                        resultImage,
                        CircleCaliperFitV2FailureCode.InvalidInput,
                        failureReason,
                        normalizedMethod,
                        null);
                    resultImage = null;
                    return Task.FromResult(invalidOutput);
                }

                caliperFitV2Result = CircleCaliperFitV2Kernel.Fit(gray, request, cancellationToken);
                DrawCaliperFitV2Overlay(resultImage, request, caliperFitV2Result);
                if (!caliperFitV2Result.Success)
                {
                    var failureOutput = CreateCaliperFitV2FailureOutput(
                        resultImage,
                        caliperFitV2Result.FailureCode,
                        caliperFitV2Result.FailureMessage,
                        normalizedMethod,
                        caliperFitV2Result);
                    resultImage = null;
                    return Task.FromResult(failureOutput);
                }

                MapCaliperFitV2Success(caliperFitV2Result, circleResults, circleDataList);
            }

            SortCircleCandidates(circleResults, circleDataList);

            // P0: 使用ImageWrapper实现零拷贝输出
            // Sprint 1 Task 1.2: 添加 CircleData 输出端口
            var additionalData = new Dictionary<string, object>
            {
                { "Circles", circleResults },
                { "CircleCount", circleResults.Count },
                { "CircleDataList", circleDataList },
                { "Method", normalizedMethod }
            };

            if (caliperFitV2Result != null)
            {
                additionalData["CaliperFitV2Result"] = caliperFitV2Result;
                additionalData["EdgePoints"] = ToPositions(caliperFitV2Result.EdgePoints);
                additionalData["InlierPoints"] = ToPositions(caliperFitV2Result.InlierPoints);
                additionalData["OutlierPoints"] = ToPositions(caliperFitV2Result.OutlierPoints);
                additionalData["CaliperDiagnostics"] = caliperFitV2Result.Diagnostics;
                additionalData["CaliperProfileEvidence"] = caliperFitV2Result.ProfileEvidence;
            }

            if (circleResults.Count > 0)
            {
                var firstCircle = circleResults.FirstOrDefault();
                var firstCircleData = circleDataList.FirstOrDefault();
                if (firstCircle != null)
                {
                    // 使用统一的 Center 对象，不再输出 CenterX/CenterY 散落字段
                    additionalData["Center"] = firstCircle["Center"];
                    additionalData["Radius"] = firstCircle["Radius"];
                    additionalData["Circularity"] = firstCircle["Circularity"];
                    if (firstCircle.TryGetValue("ResidualRmse", out var residualRmse))
                    {
                        additionalData["ResidualRmse"] = residualRmse;
                    }

                    // Sprint 1 Task 1.2: 添加单个 CircleData 输出
                    if (firstCircleData != null)
                    {
                        additionalData["Circle"] = firstCircleData;
                    }
                }
            }

            var hasFeature = circleResults.Count > 0;
            if (caliperFitV2Result != null)
            {
                additionalData["StatusCode"] = "OK";
                additionalData["StatusMessage"] = "CaliperFitV2 success";
                additionalData["Confidence"] = caliperFitV2Result.Confidence;
                additionalData["UncertaintyPx"] = caliperFitV2Result.UncertaintyPx;
            }
            else
            {
                additionalData["StatusCode"] = hasFeature ? "OK" : "NoFeature";
                additionalData["StatusMessage"] = hasFeature ? "Success" : "No circle found";
                additionalData["Confidence"] = hasFeature ? 1.0 : 0.0;
                additionalData["UncertaintyPx"] = ResolveNonV2UncertaintyPx(hasFeature, circleResults);
            }

            if (hasFeature)
            {
                var radius = Convert.ToDouble(additionalData["Radius"], System.Globalization.CultureInfo.InvariantCulture);
                var sigma = Convert.ToDouble(additionalData["UncertaintyPx"], System.Globalization.CultureInfo.InvariantCulture);
                var covariance = caliperFitV2Result != null ? ExtractRefinementCovariance(caliperFitV2Result.Diagnostics) : Array.Empty<double>();
                var refinementLoss = caliperFitV2Result != null
                    ? (CircleMeasurementCore.TryReadStrictStringParam(@operator, "RefinementLoss", "Legacy", out var rawRefinementLoss)
                        ? rawRefinementLoss.Trim()
                        : "Legacy")
                    : string.Empty;
                var qualityFlags = BuildMeasurementQualityFlags(caliperFitV2Result, covariance, refinementLoss);

                additionalData["MeasurementEvidence"] = MeasurementEvidenceFactory.Create(
                    @operator,
                    radius,
                    "px",
                    "ImagePixel",
                    sigma,
                    covariance,
                    MeasurementEvidenceProvenance.Heuristic,
                    caliperFitV2Result != null ? $"CaliperFitV2/{refinementLoss}" : normalizedMethod,
                    qualityFlags);
            }

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    private static bool TryBuildCaliperFitV2Request(
        Operator @operator,
        Size imageSize,
        out CircleCaliperFitV2Request request,
        out string failureReason)
    {
        if (!CircleMeasurementCore.TryParseCaliperFitV2Params(
                @operator,
                imageSize.Width,
                imageSize.Height,
                out var v2Params,
                out failureReason))
        {
            request = new CircleCaliperFitV2Request();
            return false;
        }

        request = new CircleCaliperFitV2Request
        {
            SearchCenterX = v2Params.SearchCenterX,
            SearchCenterY = v2Params.SearchCenterY,
            MinRadius = v2Params.MinRadius,
            MaxRadius = v2Params.MaxRadius,
            NominalRadius = v2Params.NominalRadius,
            CaliperCount = v2Params.CaliperCount,
            AveragingThickness = v2Params.AveragingThickness,
            ProfileSampleCount = v2Params.ProfileSampleCount,
            GaussianSigma = v2Params.GaussianSigma,
            EdgePolarity = v2Params.EdgePolarity,
            EdgeThreshold = v2Params.EdgeThreshold,
            MinEdgeStrength = v2Params.MinEdgeStrength,
            MinValidCalipers = v2Params.MinValidCalipers,
            MinCoverageRatio = v2Params.MinCoverageRatio,
            MinAngularCoverageDegrees = v2Params.MinAngularCoverageDegrees,
            OutlierMode = v2Params.OutlierMode,
            RefinementLoss = v2Params.RefinementLoss,
            OutlierThreshold = v2Params.OutlierThreshold,
            MaxOutlierIterations = v2Params.MaxOutlierIterations,
            MaxResidualRmse = v2Params.MaxResidualRmse,
            IncludeProfileEvidence = true
        };

        return true;
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        return CircleMeasurementCore.TryReadStrictIntParam(@operator, paramName, defaultValue, out value);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        return CircleMeasurementCore.TryReadStrictDoubleParam(@operator, paramName, defaultValue, out value);
    }

    private static void MapCaliperFitV2Success(
        CircleCaliperFitV2Result result,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList)
    {
        var center = new Position(result.CenterX!.Value, result.CenterY!.Value);
        var radius = result.Radius!.Value;
        var circularity = Math.Clamp(1.0 - (result.ResidualRmse / Math.Max(radius, 1e-6)), 0.0, 1.0);

        circleResults.Add(new Dictionary<string, object>
        {
            { "Center", center },
            { "Radius", radius },
            { "Circularity", circularity },
            { "ResidualRmse", result.ResidualRmse },
            { "ResidualMax", result.ResidualMax },
            { "CoverageRatio", result.CoverageRatio },
            { "AngularCoverageDegrees", result.AngularCoverageDegrees },
            { "ValidCaliperCount", result.ValidCaliperCount },
            { "RejectedCaliperCount", result.RejectedCaliperCount },
            { "ResolvedPolarity", result.ResolvedPolarity.ToString() },
            { "ContractVersion", result.ContractVersion }
        });
        circleDataList.Add(new CircleData((float)center.X, (float)center.Y, (float)radius));
    }

    private OperatorExecutionOutput CreateCaliperFitV2FailureOutput(
        Mat resultImage,
        CircleCaliperFitV2FailureCode failureCode,
        string failureMessage,
        string normalizedMethod,
        CircleCaliperFitV2Result? result)
    {
        var boundedMessage = string.IsNullOrWhiteSpace(failureMessage)
            ? "CaliperFitV2 failed"
            : (failureMessage.Length <= 240 ? failureMessage : failureMessage[..240]);
        var outputData = CreateImageOutput(resultImage, new Dictionary<string, object>
        {
            { "Method", normalizedMethod },
            { "CaliperFitV2Result", result ?? new CircleCaliperFitV2Result
                {
                    Success = false,
                    FailureCode = failureCode,
                    FailureMessage = boundedMessage
                }
            },
            { "EdgePoints", result != null ? ToPositions(result.EdgePoints) : Array.Empty<Position>() },
            { "InlierPoints", result != null ? ToPositions(result.InlierPoints) : Array.Empty<Position>() },
            { "OutlierPoints", result != null ? ToPositions(result.OutlierPoints) : Array.Empty<Position>() },
            { "CaliperDiagnostics", result?.Diagnostics ?? Array.Empty<CircleCaliperFitV2Diagnostic>() },
            { "CaliperProfileEvidence", result?.ProfileEvidence ?? Array.Empty<CircleCaliperFitV2ProfileEvidence>() },
            { "StatusCode", failureCode.ToString() },
            { "StatusMessage", $"CaliperFitV2: {boundedMessage}" },
            { "Confidence", 0.0 },
            { "UncertaintyPx", double.NaN }
        });

        var failure = OperatorExecutionOutput.Failure($"[{failureCode}] CaliperFitV2: {boundedMessage}");
        failure.OutputData = outputData;
        return failure;
    }

    private void DrawCaliperFitV2Overlay(Mat image, CircleCaliperFitV2Request request, CircleCaliperFitV2Result result)
    {
        try
        {
            DrawSafeCircle(image, request.SearchCenterX, request.SearchCenterY, request.MinRadius, new Scalar(255, 180, 0), 1);
            DrawSafeCircle(image, request.SearchCenterX, request.SearchCenterY, request.MaxRadius, new Scalar(255, 180, 0), 1);

            foreach (var point in result.EdgePoints)
            {
                var angle = point.AngleDegrees * Math.PI / 180.0;
                var dirX = Math.Cos(angle);
                var dirY = Math.Sin(angle);
                var startX = RoundCoord(request.SearchCenterX + (request.MinRadius * dirX));
                var startY = RoundCoord(request.SearchCenterY + (request.MinRadius * dirY));
                var endX = RoundCoord(request.SearchCenterX + (request.MaxRadius * dirX));
                var endY = RoundCoord(request.SearchCenterY + (request.MaxRadius * dirY));
                DrawSafeLineSegment(image, startX, startY, endX, endY, new Scalar(80, 80, 80), 1);
            }

            foreach (var point in result.InlierPoints)
            {
                DrawSafeCircleMarker(image, RoundCoord(point.X), RoundCoord(point.Y), 2, new Scalar(0, 255, 0), -1);
            }

            foreach (var point in result.OutlierPoints)
            {
                DrawSafeCircleMarker(image, RoundCoord(point.X), RoundCoord(point.Y), 3, new Scalar(0, 0, 255), 1);
            }

            if (result.Success && result.CenterX.HasValue && result.CenterY.HasValue && result.Radius.HasValue)
            {
                DrawSafeCircle(image, result.CenterX.Value, result.CenterY.Value, result.Radius.Value, new Scalar(0, 255, 255), 2);
                DrawSafeCircleMarker(image, RoundCoord(result.CenterX.Value), RoundCoord(result.CenterY.Value), 3, new Scalar(255, 0, 255), -1);
            }

            var summary = result.Success
                ? $"CaliperFitV2 OK r={result.Radius:F2} rmse={result.ResidualRmse:F2} cov={result.CoverageRatio:F2}"
                : $"CaliperFitV2 {result.FailureCode}";
            DrawSafeText(
                image,
                summary,
                8,
                24,
                HersheyFonts.HersheySimplex,
                0.55,
                new Scalar(255, 255, 255),
                2);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[CircleMeasurement] CaliperFitV2 overlay drawing failed: {ErrorMessage}", ex.Message);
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

    private static Mat EnsureWorkingGray8(Mat luma)
    {
        if (luma.Depth() == MatType.CV_8U && luma.Channels() == 1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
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
        }
        else
        {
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
        }

        return gray8;
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }

    private static int RoundCoord(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        return (int)Math.Clamp(Math.Round(value), -1_000_000.0, 1_000_000.0);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        var pad = Math.Max(2, thickness);
        foreach (var seg in CircleMeasurementCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Width, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Height, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY)
            {
                continue;
            }

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static void DrawSafeCircleMarker(Mat canvas, int cx, int cy, int radius, Scalar color, int thickness)
    {
        if (radius <= 0)
        {
            return;
        }

        var pad = Math.Max(2, radius + Math.Max(1, thickness));
        var minX = Math.Max(0, cx - pad);
        var minY = Math.Max(0, cy - pad);
        var maxX = Math.Min(canvas.Width, cx + pad + 1);
        var maxY = Math.Min(canvas.Height, cy + pad + 1);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.Circle(local, new Point(cx - minX, cy - minY), radius, color, thickness);
    }

    private static void DrawSafeCircle(Mat canvas, double centerX, double centerY, double radius, Scalar color, int thickness)
    {
        if (!double.IsFinite(centerX) || !double.IsFinite(centerY) || !double.IsFinite(radius) || radius <= 0.0)
        {
            return;
        }

        var intRadius = (int)Math.Round(radius);
        if (intRadius <= 0)
        {
            return;
        }

        if (intRadius <= 1024)
        {
            var cx = RoundCoord(centerX);
            var cy = RoundCoord(centerY);
            var pad = Math.Max(2, intRadius + Math.Max(1, thickness));
            var minX = Math.Max(0, cx - pad);
            var minY = Math.Max(0, cy - pad);
            var maxX = Math.Min(canvas.Width, cx + pad + 1);
            var maxY = Math.Min(canvas.Height, cy + pad + 1);
            if (maxX <= minX || maxY <= minY)
            {
                return;
            }

            // Use segmented polyline if local SubMat still can't contain circle with small relative coordinates
            var relCx = cx - minX;
            var relCy = cy - minY;
            if (Math.Abs(relCx) <= CircleMeasurementCore.DirectDrawSafeCoordinateLimit &&
                Math.Abs(relCy) <= CircleMeasurementCore.DirectDrawSafeCoordinateLimit)
            {
                using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
                Cv2.Circle(local, new Point(relCx, relCy), intRadius, color, thickness);
                return;
            }
        }

        var segments = CircleMeasurementCore.SampleCircleSegments(centerX, centerY, radius);
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            DrawSafeLineSegment(canvas, seg.X1, seg.Y1, seg.X2, seg.Y2, color, thickness);
        }
    }

    private static void DrawSafeEllipse(Mat canvas, RotatedRect ellipse, Scalar color, int thickness)
    {
        var maxAxis = Math.Max(ellipse.Size.Width, ellipse.Size.Height) * 0.5;
        if (maxAxis <= 1024.0)
        {
            var cx = RoundCoord(ellipse.Center.X);
            var cy = RoundCoord(ellipse.Center.Y);
            var pad = Math.Max(4, (int)Math.Ceiling(maxAxis) + Math.Max(1, thickness));
            var minX = Math.Max(0, cx - pad);
            var minY = Math.Max(0, cy - pad);
            var maxX = Math.Min(canvas.Width, cx + pad + 1);
            var maxY = Math.Min(canvas.Height, cy + pad + 1);
            if (maxX <= minX || maxY <= minY)
            {
                return;
            }

            var relCx = ellipse.Center.X - minX;
            var relCy = ellipse.Center.Y - minY;
            if (Math.Abs(relCx) <= CircleMeasurementCore.DirectDrawSafeCoordinateLimit &&
                Math.Abs(relCy) <= CircleMeasurementCore.DirectDrawSafeCoordinateLimit)
            {
                using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
                var localEllipse = new RotatedRect(new Point2f((float)relCx, (float)relCy), ellipse.Size, ellipse.Angle);
                Cv2.Ellipse(local, localEllipse, color, thickness);
                return;
            }
        }

        var segments = CircleMeasurementCore.SampleEllipseSegments(
            ellipse.Center.X,
            ellipse.Center.Y,
            ellipse.Size.Width,
            ellipse.Size.Height,
            ellipse.Angle);
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            DrawSafeLineSegment(canvas, seg.X1, seg.Y1, seg.X2, seg.Y2, color, thickness);
        }
    }

    private static void DrawSafeText(
        Mat canvas,
        string text,
        int x,
        int y,
        HersheyFonts fontFace,
        double fontScale,
        Scalar color,
        int thickness)
    {
        var textSize = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness + 2);
        var minX = Math.Max(0, x - pad);
        var minY = Math.Max(0, y - textSize.Height - pad);
        var maxX = Math.Min(canvas.Width, x + textSize.Width + pad);
        var maxY = Math.Min(canvas.Height, y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(x - minX, y - minY), fontFace, fontScale, color, thickness);
    }

    private static List<Position> ToPositions(IReadOnlyList<CircleCaliperFitV2Point> points)
    {
        return points.Select(static point => new Position(point.X, point.Y)).ToList();
    }

    internal static double ResolveNonV2UncertaintyPx(bool hasFeature, IReadOnlyList<Dictionary<string, object>> circleResults)
    {
        if (!hasFeature || circleResults.Count == 0)
        {
            return double.NaN;
        }

        if (circleResults[0].TryGetValue("ResidualRmse", out var rmse) && rmse != null)
        {
            var value = Convert.ToDouble(rmse, System.Globalization.CultureInfo.InvariantCulture);
            if (double.IsFinite(value) && value >= 0.0)
            {
                return value;
            }
        }

        return 0.5;
    }

    internal static List<string> BuildMeasurementQualityFlags(
        CircleCaliperFitV2Result? caliperFitV2Result,
        IReadOnlyList<double> covariance,
        string refinementLoss)
    {
        var qualityFlags = new List<string> { "HeuristicUncertainty" };
        if (covariance.Count > 0)
        {
            qualityFlags.Add("UncalibratedCovariance");
        }

        if (caliperFitV2Result != null)
        {
            if (caliperFitV2Result.OutlierPoints.Count > 0)
            {
                qualityFlags.Add("OutliersPresent");
            }

            if (refinementLoss.Equals("Legacy", StringComparison.OrdinalIgnoreCase))
            {
                qualityFlags.Add("LegacyCompatibility");
            }
        }

        return qualityFlags;
    }

    internal static void SortCircleCandidates(
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList)
    {
        if (circleResults.Count <= 1 || circleResults.Count != circleDataList.Count)
        {
            return;
        }

        var ordered = Enumerable.Range(0, circleResults.Count)
            .OrderBy(index =>
            {
                if (circleResults[index].TryGetValue("ResidualRmse", out var rmse) && rmse != null)
                {
                    var value = Convert.ToDouble(rmse, System.Globalization.CultureInfo.InvariantCulture);
                    return double.IsFinite(value) ? value : double.PositiveInfinity;
                }

                return double.PositiveInfinity;
            })
            .ThenByDescending(index =>
            {
                if (circleResults[index].TryGetValue("Circularity", out var circularity) && circularity != null)
                {
                    return Convert.ToDouble(circularity, System.Globalization.CultureInfo.InvariantCulture);
                }

                return 0.0;
            })
            .ToArray();

        var sortedResults = ordered.Select(index => circleResults[index]).ToList();
        var sortedCircles = ordered.Select(index => circleDataList[index]).ToList();
        circleResults.Clear();
        circleResults.AddRange(sortedResults);
        circleDataList.Clear();
        circleDataList.AddRange(sortedCircles);
    }

    private void TryDetectByHough(
        Mat gray,
        Mat resultImage,
        int minRadius,
        int maxRadius,
        double dp,
        double minDist,
        double param1,
        double param2,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList,
        CancellationToken cancellationToken)
    {
        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(9, 9), 2);
        var circles = Cv2.HoughCircles(blurred, HoughModes.Gradient, dp, minDist, param1, param2, minRadius, maxRadius);
        if (circles == null || circles.Length == 0)
        {
            return;
        }

        foreach (var circle in circles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refinedCenter = new Position(circle.Center.X, circle.Center.Y);
            double refinedRadius = circle.Radius;
            var residualRmse = double.NaN;
            var refinedEdgePointCount = 0;
            if (TryRefineCircleByCaliper(
                gray,
                circle.Center.X,
                circle.Center.Y,
                circle.Radius,
                minRadius,
                maxRadius,
                out var centerFromCaliper,
                out var radiusFromCaliper,
                out residualRmse,
                out refinedEdgePointCount,
                cancellationToken))
            {
                refinedCenter = centerFromCaliper;
                refinedRadius = radiusFromCaliper;
            }

            var center = new Point((int)Math.Round(refinedCenter.X), (int)Math.Round(refinedCenter.Y));
            var radius = (int)Math.Round(refinedRadius);
            if (radius > 0)
            {
                DrawSafeCircle(resultImage, refinedCenter.X, refinedCenter.Y, refinedRadius, new Scalar(0, 255, 0), 2);
            }
            DrawSafeCircleMarker(resultImage, center.X, center.Y, 3, new Scalar(0, 0, 255), -1);

            var circularity = CalculateCircularity(gray, center, radius);
            circleResults.Add(new Dictionary<string, object>
            {
                { "Center", refinedCenter },
                { "Radius", refinedRadius },
                { "Circularity", circularity },
                { "ResidualRmse", residualRmse },
                { "RefinedEdgePointCount", refinedEdgePointCount }
            });

            circleDataList.Add(new CircleData((float)refinedCenter.X, (float)refinedCenter.Y, (float)refinedRadius));
        }
    }

    private static bool TryDetectByEllipse(
        Mat gray,
        Mat resultImage,
        int minRadius,
        int maxRadius,
        List<Dictionary<string, object>> circleResults,
        List<CircleData> circleDataList,
        out string failureReason)
    {
        failureReason = string.Empty;
        using var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(5, 5), 1.5);
        var triedCandidateCount = 0;
        foreach (var thresholdType in new[] { ThresholdTypes.Binary | ThresholdTypes.Otsu, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu })
        {
            using var binary = new Mat();
            Cv2.Threshold(blurred, binary, 0, 255, thresholdType);
            Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            var candidates = contours
                .Where(c => c.Length >= 5)
                .Select(c => new
                {
                    Contour = c,
                    Bounds = Cv2.BoundingRect(c),
                    Area = Cv2.ContourArea(c),
                    Perimeter = Cv2.ArcLength(c, true)
                })
                .Where(x => x.Area > 1.0 && x.Perimeter > 1.0)
                .Where(x => !IsFrameSizedContour(x.Bounds, gray.Size()))
                .OrderByDescending(x => x.Area)
                .Select(x => new
                {
                    x.Area,
                    x.Perimeter,
                    Ellipse = Cv2.FitEllipse(x.Contour)
                })
                .Where(x => IsValidFittedEllipse(x.Ellipse))
                .ToList();
            triedCandidateCount += candidates.Count;

            foreach (var candidate in candidates)
            {
                var radius = (candidate.Ellipse.Size.Width + candidate.Ellipse.Size.Height) * 0.25;
                if (radius < minRadius || radius > maxRadius)
                {
                    continue;
                }

                var circularity = 4.0 * Math.PI * candidate.Area / (candidate.Perimeter * candidate.Perimeter);
                circularity = Math.Clamp(circularity, 0.0, 1.0);
                DrawSafeEllipse(resultImage, candidate.Ellipse, new Scalar(0, 255, 0), 2);
                var centerPoint = new Point((int)Math.Round(candidate.Ellipse.Center.X), (int)Math.Round(candidate.Ellipse.Center.Y));
                DrawSafeCircleMarker(resultImage, centerPoint.X, centerPoint.Y, 3, new Scalar(0, 0, 255), -1);

                circleResults.Add(new Dictionary<string, object>
                {
                    { "Center", new Position(candidate.Ellipse.Center.X, candidate.Ellipse.Center.Y) },
                    { "Radius", radius },
                    { "Circularity", circularity },
                    { "PolarityProfile", thresholdType.HasFlag(ThresholdTypes.BinaryInv) ? "dark-object" : "bright-object" }
                });
                circleDataList.Add(new CircleData((float)candidate.Ellipse.Center.X, (float)candidate.Ellipse.Center.Y, (float)radius));
            }
        }

        if (circleResults.Count == 0)
        {
            failureReason = triedCandidateCount == 0
                ? "Not enough contour points for ellipse fitting"
                : "No fitted ellipse passed radius constraints";
            return false;
        }

        return true;
    }

    internal static bool IsFrameSizedContour(Rect bounds, Size imageSize)
    {
        var touchesFrame = bounds.X <= 1 &&
            bounds.Y <= 1 &&
            bounds.Right >= imageSize.Width - 1 &&
            bounds.Bottom >= imageSize.Height - 1;
        var coversMostOfFrame = bounds.Width >= imageSize.Width * 0.9 &&
            bounds.Height >= imageSize.Height * 0.9;
        return touchesFrame && coversMostOfFrame;
    }

    internal static bool IsValidFittedEllipse(RotatedRect ellipse)
    {
        return float.IsFinite(ellipse.Center.X) &&
               float.IsFinite(ellipse.Center.Y) &&
               float.IsFinite(ellipse.Size.Width) &&
               float.IsFinite(ellipse.Size.Height) &&
               ellipse.Size.Width > 0f &&
               ellipse.Size.Height > 0f;
    }

    internal static bool TryComputeCircularityRoi(Size imageSize, Point center, int radius, out Rect roi)
    {
        roi = default;
        if (radius <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
        {
            return false;
        }

        var left = Math.Max(0, center.X - radius);
        var top = Math.Max(0, center.Y - radius);
        var right = Math.Min(imageSize.Width, center.X + radius);
        var bottom = Math.Min(imageSize.Height, center.Y + radius);
        var width = right - left;
        var height = bottom - top;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        roi = new Rect(left, top, width, height);
        return true;
    }

    private double CalculateCircularity(Mat grayImage, Point center, int radius)
    {
        try
        {
            if (!TryComputeCircularityRoi(grayImage.Size(), center, radius, out var roi))
            {
                return 0.0;
            }

            using var roiMat = new Mat(grayImage, roi);
            using var edges = new Mat();
            Cv2.Canny(roiMat, edges, 50, 150);

            Cv2.FindContours(edges, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

            if (contours.Length == 0)
            {
                return 0.0;
            }

            var mainContour = contours.OrderByDescending(c => Cv2.ContourArea(c)).First();
            double area = Cv2.ContourArea(mainContour);
            double perimeter = Cv2.ArcLength(mainContour, true);

            if (perimeter > 0)
            {
                double circularity = 4 * Math.PI * area / (perimeter * perimeter);
                return Math.Min(1.0, Math.Max(0.0, circularity));
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "[CircleMeasurement] 圆度计算异常: {ErrorMessage}", ex.Message);
        }

        return 0.0;
    }

    private static bool TryRefineCircleByCaliper(
        Mat gray,
        double seedCenterX,
        double seedCenterY,
        double seedRadius,
        int minRadius,
        int maxRadius,
        out Position refinedCenter,
        out double refinedRadius,
        out double rmse,
        out int pointCount,
        CancellationToken cancellationToken = default)
    {
        refinedCenter = new Position(seedCenterX, seedCenterY);
        refinedRadius = seedRadius;
        rmse = double.NaN;
        pointCount = 0;

        if (seedRadius < 8)
        {
            return false;
        }

        var searchHalfWidth = Math.Clamp(seedRadius * 0.20, 6.0, 18.0);
        var averagingThickness = Math.Clamp(seedRadius / 18.0, 3.0, 7.0);
        var sampleCount = Math.Clamp((int)Math.Ceiling(searchHalfWidth * 6.0), 33, 81);
        var angularSamples = Math.Clamp((int)Math.Ceiling(seedRadius * 1.5), 36, 120);
        var expectedPosition = (sampleCount - 1) * 0.5;
        var edgePoints = new List<Point2f>(angularSamples);

        for (var i = 0; i < angularSamples; i++)
        {
            var angle = i * (2.0 * Math.PI / angularSamples);
            var dirX = Math.Cos(angle);
            var dirY = Math.Sin(angle);
            var start = new Point2d(
                seedCenterX + ((seedRadius - searchHalfWidth) * dirX),
                seedCenterY + ((seedRadius - searchHalfWidth) * dirY));
            var end = new Point2d(
                seedCenterX + ((seedRadius + searchHalfWidth) * dirX),
                seedCenterY + ((seedRadius + searchHalfWidth) * dirY));

            var profile = IndustrialCaliperKernel.SampleBandProfile(gray, start, end, averagingThickness, sampleCount, cancellationToken);
            var threshold = IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 4.0);
            var edges = IndustrialCaliperKernel.DetectEdges(profile, threshold, "Both", sigma: 1.2);
            if (edges.Count == 0)
            {
                continue;
            }

            var bestEdge = edges
                .OrderBy(edge => Math.Abs(edge.Position - expectedPosition))
                .ThenByDescending(edge => edge.Strength)
                .First();

            var point = IndustrialCaliperKernel.InterpolatePosition(start, end, bestEdge.Position, sampleCount);
            edgePoints.Add(new Point2f((float)point.X, (float)point.Y));
        }

        return TryFitRefinedCircleFromCaliperPoints(
            edgePoints,
            seedCenterX,
            seedCenterY,
            seedRadius,
            minRadius,
            maxRadius,
            out refinedCenter,
            out refinedRadius,
            out rmse,
            out pointCount);
    }

    internal static bool TryFitRefinedCircleFromCaliperPoints(
        IReadOnlyList<Point2f> edgePoints,
        double seedCenterX,
        double seedCenterY,
        double seedRadius,
        int minRadius,
        int maxRadius,
        out Position refinedCenter,
        out double refinedRadius,
        out double rmse,
        out int inlierCount)
    {
        refinedCenter = new Position(seedCenterX, seedCenterY);
        refinedRadius = seedRadius;
        rmse = double.NaN;
        inlierCount = 0;

        if (edgePoints.Count < 8 || !double.IsFinite(seedRadius) || seedRadius <= 0)
        {
            return false;
        }

        var workingPoints = edgePoints.ToArray();
        var (cx, cy, radius) = FitCircleLeastSquares(workingPoints);
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 0)
        {
            return false;
        }

        // 单轮径向残差 MAD 离群剔除（防止局部反光/缺口边缘点将 Kåsa 拟合拉飞）
        if (workingPoints.Length >= 12)
        {
            var residuals = new double[workingPoints.Length];
            for (var i = 0; i < workingPoints.Length; i++)
            {
                var dx = workingPoints[i].X - cx;
                var dy = workingPoints[i].Y - cy;
                residuals[i] = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - radius);
            }

            var medianRes = MeasurementStatisticsHelper.ComputeMedian(residuals);
            var absDeviations = new double[residuals.Length];
            for (var i = 0; i < residuals.Length; i++)
            {
                absDeviations[i] = Math.Abs(residuals[i] - medianRes);
            }

            var mad = MeasurementStatisticsHelper.ComputeMedian(absDeviations);
            var sigma = Math.Max(0.35, mad * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor);
            var cutoff = medianRes + Math.Max(1.5, 3.0 * sigma);

            var inliers = new List<Point2f>(workingPoints.Length);
            for (var i = 0; i < workingPoints.Length; i++)
            {
                if (residuals[i] <= cutoff)
                {
                    inliers.Add(workingPoints[i]);
                }
            }

            var minRequiredInliers = Math.Max(8, (int)Math.Ceiling(workingPoints.Length * 0.60));
            if (inliers.Count >= minRequiredInliers && inliers.Count < workingPoints.Length)
            {
                var trimmedArray = inliers.ToArray();
                var (trimmedCx, trimmedCy, trimmedRadius) = FitCircleLeastSquares(trimmedArray);
                if (double.IsFinite(trimmedCx) && double.IsFinite(trimmedCy) && double.IsFinite(trimmedRadius) && trimmedRadius > 0)
                {
                    workingPoints = trimmedArray;
                    cx = trimmedCx;
                    cy = trimmedCy;
                    radius = trimmedRadius;
                }
            }
        }

        var maxDriftPx = Math.Max(4.0, seedRadius * 0.35);
        var centerDrift = Math.Sqrt(((cx - seedCenterX) * (cx - seedCenterX)) + ((cy - seedCenterY) * (cy - seedCenterY)));
        var radiusDrift = Math.Abs(radius - seedRadius);
        if (centerDrift > maxDriftPx || radiusDrift > maxDriftPx)
        {
            return false;
        }

        if (maxRadius > minRadius && minRadius >= 0)
        {
            var lowerBound = Math.Max(1.0, minRadius * 0.80);
            var upperBound = maxRadius * 1.20;
            if (radius < lowerBound || radius > upperBound)
            {
                return false;
            }
        }

        inlierCount = workingPoints.Length;
        refinedCenter = new Position(cx, cy);
        refinedRadius = radius;
        rmse = ComputeCircleRmse(workingPoints, cx, cy, radius);
        return true;
    }

    internal static (double cx, double cy, double r) FitCircleLeastSquares(Point2f[] points)
    {
        var n = points.Length;
        if (n < 3)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        var scale = points
            .Select(point => Math.Sqrt(Math.Pow(point.X - meanX, 2) + Math.Pow(point.Y - meanY, 2)))
            .DefaultIfEmpty(0.0)
            .Average();
        if (scale < 1e-9)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        double sumX = 0;
        double sumY = 0;
        double sumX2 = 0;
        double sumY2 = 0;
        double sumXY = 0;
        double sumX3 = 0;
        double sumY3 = 0;
        double sumX2Y = 0;
        double sumXY2 = 0;

        foreach (var point in points)
        {
            var x = (point.X - meanX) / scale;
            var y = (point.Y - meanY) / scale;
            sumX += x;
            sumY += y;
            sumX2 += x * x;
            sumY2 += y * y;
            sumXY += x * y;
            sumX3 += x * x * x;
            sumY3 += y * y * y;
            sumX2Y += x * x * y;
            sumXY2 += x * y * y;
        }

        var a = (n * sumX2) - (sumX * sumX);
        var b = (n * sumXY) - (sumX * sumY);
        var c = (n * sumY2) - (sumY * sumY);
        var d = 0.5 * ((n * sumX3) + (n * sumXY2) - (sumX * sumX2) - (sumX * sumY2));
        var e = 0.5 * ((n * sumX2Y) + (n * sumY3) - (sumY * sumX2) - (sumY * sumY2));

        var det = (a * c) - (b * b);
        if (Math.Abs(det) < 1e-10)
        {
            return (double.NaN, double.NaN, double.NaN);
        }

        var normalizedCx = ((d * c) - (b * e)) / det;
        var normalizedCy = ((a * e) - (b * d)) / det;
        var normalizedR = Math.Sqrt((sumX2 / n) - ((2 * normalizedCx * sumX) / n) + (normalizedCx * normalizedCx)
                                    + (sumY2 / n) - ((2 * normalizedCy * sumY) / n) + (normalizedCy * normalizedCy));

        var cx = (normalizedCx * scale) + meanX;
        var cy = (normalizedCy * scale) + meanY;
        var radius = normalizedR * scale;
        return (cx, cy, radius);
    }

    internal static double ComputeCircleRmse(IEnumerable<Point2f> points, double cx, double cy, double radius)
    {
        var errors = points
            .Select(point => Math.Sqrt(Math.Pow(point.X - cx, 2) + Math.Pow(point.Y - cy, 2)) - radius)
            .ToArray();
        if (errors.Length == 0)
        {
            return double.NaN;
        }

        return Math.Sqrt(errors.Select(error => error * error).Average());
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return CircleMeasurementCore.ValidateParameters(@operator);
    }

    internal static double[] ExtractRefinementCovariance(IReadOnlyList<CircleCaliperFitV2Diagnostic> diagnostics)
    {
        return diagnostics
            .Where(diagnostic => diagnostic.Code.StartsWith("refinement.covariance.", StringComparison.Ordinal) && diagnostic.Value.HasValue)
            .OrderBy(diagnostic => int.TryParse(
                diagnostic.Code["refinement.covariance.".Length..],
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var index) ? index : int.MaxValue)
            .Select(diagnostic => diagnostic.Value!.Value)
            .ToArray();
    }
}
