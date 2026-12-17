// PointAlignmentOperator.cs
// 点位偏差与二维点集刚性/相似配准算子
// 计算单点相对参考点的有向偏差与距离，或求解二维多点集 Kabsch-Umeyama SO(2) 刚性/相似配准变换
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点位偏差计算",
    Description = "计算当前点相对参考点的 X/Y 偏差与距离，或基于二维多点集求解刚性/相似配准变换；属于像素空间偏差与配准工具，按 PixelSize 换算 mm 前需确认标定尺度。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "align-point",
    Keywords = new[] { "alignment", "offset", "reference point", "distance", "registration", "kabsch", "umeyama", "点位对齐", "点集配准" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "二维单点有向差值与 Kabsch-Umeyama SO(2) 多点集刚性/相似配准",
    CoreApi = "PointAlignmentCore（双遍补偿质心局部中心化 + 2x2 交叉协方差 SO(2) 极分解/SVD + 尺度不变退化门禁 + 单像素当量换算）",
    ImplementationStrategy = "严格以 InvariantCulture 解析参数与二维点/点集输入（拒绝非有限数、布尔值与千分位格式）。单点模式下保持 Offset = CurrentPoint - ReferencePoint 符号契约；多点集模式下先对双精度补偿质心局部中心化以消除大坐标灾难性相消，再通过 Kabsch-Umeyama SO(2) 约束求解 det(R)=+1 的最优真旋转（Rigid 模式尺度恒为 1，Similarity 模式同步估计各向同性尺度 Scale），输出像素空间 2x3 正向配准矩阵 TransformMatrix（Reference ≈ s*R*Current + t）、对齐点集 AlignedPoints、残差统计与共线/镜像诊断。",
    TimeComplexity = "单点模式 O(1)；多点配准模式 O(N)，N 为对应点对数量",
    TypicalLatency = "< 0.05 ms（单点或百点级纯双精度托管计算）",
    SpaceComplexity = "单点模式 O(1)；多点配准模式 O(N)",
    SuitableUseCases = new[]
    {
        "相机平行正视场景下，单特征点相对于示教基准点的 X/Y 有向位置偏移与距离监控。",
        "基于 2 个及以上二维对应特征点对（角点、圆心、Mark 点群）的平面刚性（Rigid）或相似（Similarity）位姿配准与重投影残差检验。"
    },
    UnsuitableUseCases = new[]
    {
        "存在相机倾斜透视、镜头畸变或 X/Y 轴各向异性剪切形变的物理坐标转换（应先执行相机去畸变或九点仿射/透视标定）。",
        "点对之间未建立一一对应关系的无序点云配准（需采用 ICP 或特征匹配算子先行建立对应关系）。"
    },
    KnownLimitations = new[]
    {
        "OffsetX 与 OffsetY 符号固定为当前点（或当前点集质心）减去参考点（或参考点集质心）；正向配准变换 Reference ≈ s*R*Current + t 的平移分量请读取 TransformMatrix 或 TranslationX/TranslationY。",
        "多点配准强制约束 R ∈ SO(2)（det(R)=+1），当目标点集包含镜像翻转时不会输出反射矩阵，而会给出最优真旋转并在 IsReflectionDetected 与残差中忠实反映。"
    }
)]
[OperatorGenerationDependency(typeof(PointAlignmentCore))]
[InputPort("CurrentPoint", "当前点", PortDataType.Point, IsRequired = false, Description = "当前实测单点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典；未连接 CurrentPoints 时亦兼容传入点集序列）。")]
[InputPort("ReferencePoint", "参考点", PortDataType.Point, IsRequired = false, Description = "基准参考单点像素坐标（支持 Position、OpenCvSharp 点类型或含有限数值 X/Y 的字典；未连接 ReferencePoints 时亦兼容传入点集序列）。")]
[InputPort("CurrentPoints", "当前点集", PortDataType.PointList, IsRequired = false, Description = "二维多点配准模式下的当前实测点列表（至少 2 个有效点，须与 ReferencePoints 等长且一一对应）。")]
[InputPort("ReferencePoints", "参考点集", PortDataType.PointList, IsRequired = false, Description = "二维多点配准模式下的基准参考点列表（至少 2 个有效点，须与 CurrentPoints 等长且一一对应）。")]
[OutputPort("OffsetX", "X方向偏差", PortDataType.Float, Description = "当前点（或当前点集质心）相对参考点（或参考点集质心）的 X 轴有向偏差（Current - Reference，单位由 OutputUnit 决定）。")]
[OutputPort("OffsetY", "Y方向偏差", PortDataType.Float, Description = "当前点（或当前点集质心）相对参考点（或参考点集质心）的 Y 轴有向偏差（Current - Reference，单位由 OutputUnit 决定）。")]
[OutputPort("Distance", "直线距离", PortDataType.Float, Description = "当前点（或当前点集质心）与参考点（或参考点集质心）之间的二维欧氏直线距离（单位由 OutputUnit 决定）。")]
[OutputPort("TranslationX", "配准平移X", PortDataType.Float, Description = "正向配准映射 Reference ≈ s*R*Current + t 的 X 轴平移分量 Tx（单位由 OutputUnit 决定）。")]
[OutputPort("TranslationY", "配准平移Y", PortDataType.Float, Description = "正向配准映射 Reference ≈ s*R*Current + t 的 Y 轴平移分量 Ty（单位由 OutputUnit 决定）。")]
[OutputPort("RotationDeg", "配准旋转角", PortDataType.Float, Description = "将当前点集配准至参考点集的二维真旋转角度（归一化至 [-180°, 180°)，单点模式固定为 0）。")]
[OutputPort("Scale", "尺度因子", PortDataType.Float, Description = "各向同性配准尺度因子 s（Rigid 模式与单点模式固定为 1.0，Similarity 模式为 Kabsch-Umeyama 估计尺度）。")]
[OutputPort("RmsResidual", "均方根残差", PortDataType.Float, Description = "配准后点集 AlignedPoints 相对参考点集的均方根对齐残差（单位由 OutputUnit 决定，单点模式为 0）。")]
[OutputPort("MaxResidual", "最大残差", PortDataType.Float, Description = "配准后点集 AlignedPoints 相对参考点集的最大单点对齐残差（单位由 OutputUnit 决定，单点模式为 0）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "满足 Reference ≈ s*R*Current + t 的像素空间 2x3 正向配准矩阵（double[2][3]）。")]
[OutputPort("AlignedPoints", "对齐点集", PortDataType.PointList, Description = "当前输入点或点集经像素空间正向配准变换 s*R*Current + t 映射后的二维点列表（List<Position>）。")]
[OutputPort("PointCount", "点对数量", PortDataType.Integer, Description = "参与本次偏差计算或点集配准的有效二维对应点对数量（单点模式为 1，多点模式 >= 2）。")]
[OutputPort("IsCollinear", "是否共线", PortDataType.Boolean, Description = "多点配准模式下源点集是否处于共线几何分布（含 2 点天然共线或 3 点以上共线退化；单点模式固定为 false）。")]
[OutputPort("IsReflectionDetected", "检测到镜像反射", PortDataType.Boolean, Description = "多点配准模式下交叉协方差行列式是否为负（存在镜像翻转对应关系，已强制投影修正至 det(R)=+1 的真旋转）。")]
[OperatorParam("OutputUnit", "输出单位", "enum", DefaultValue = PointAlignmentCore.DefaultOutputUnit, Options = new[] { "Pixel|像素", "mm|毫米" }, Description = "输出偏差、平移分量、距离与残差的计量单位：Pixel 直接输出像素值，mm 按 PixelSize 线性换算为毫米。")]
[OperatorParam("PixelSize", "像素当量", "double", DefaultValue = PointAlignmentCore.DefaultPixelSize, Min = 1E-09, Max = 1000000.0, Description = "单像素对应的物理毫米尺寸（单位：mm/px，正有限数），在 OutputUnit 为 mm 时参与换算。")]
[OperatorParam("TransformModel", "配准模型", "enum", DefaultValue = PointAlignmentCore.DefaultTransformModel, Options = new[] { "Rigid|刚性变换", "Similarity|相似变换" }, Description = "多点配准模式下的二维几何变换模型：Rigid 求解刚性变换（尺度固定为 1），Similarity 基于 Kabsch-Umeyama 同时估计各向同性尺度因子。")]
[OperatorParam("RejectCollinear", "拒绝共线点集", "bool", DefaultValue = PointAlignmentCore.DefaultRejectCollinear, Description = "多点配准模式下是否拦截共线源点集；默认关闭以保留二维 SO(2) 空间中 2 点不重合配准与共线特征刚性对齐能力。")]
public class PointAlignmentOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointAlignment;

    public PointAlignmentOperator(ILogger<PointAlignmentOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!PointAlignmentCore.TryExecute(@operator, inputs, out var alignment, out var error))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(error));
            }

            var output = new Dictionary<string, object>
            {
                { "OffsetX", alignment.OffsetX },
                { "OffsetY", alignment.OffsetY },
                { "Distance", alignment.Distance },
                { "TranslationX", alignment.TranslationX },
                { "TranslationY", alignment.TranslationY },
                { "RotationDeg", alignment.RotationDeg },
                { "Scale", alignment.Scale },
                { "RmsResidual", alignment.RmsResidual },
                { "MaxResidual", alignment.MaxResidual },
                { "TransformMatrix", alignment.TransformMatrix },
                { "AlignedPoints", alignment.AlignedPoints },
                { "PointCount", alignment.PointCount },
                { "IsCollinear", alignment.IsCollinear },
                { "IsReflectionDetected", alignment.IsReflectionDetected }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"PointAlignment execution failed: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        try
        {
            return PointAlignmentCore.ValidateParameters(@operator);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ValidationResult.Invalid($"PointAlignment parameter validation failed: {ex.Message}");
        }
    }
}
