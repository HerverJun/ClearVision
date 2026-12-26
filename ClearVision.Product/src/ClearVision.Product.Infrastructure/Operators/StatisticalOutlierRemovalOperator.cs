using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Filters;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点云统计离群点去除（SOR）",
    Description = "对点云执行统计离群点去除（SOR），输出过滤点云、保留点数和移除点数。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "filter",
    Keywords = new[] { "PointCloud", "Filter", "Outlier", "SOR", "3D", "统计滤波" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于三维 KD-Tree K 近邻距离统计的点云离群噪点滤除（SOR）",
    CoreApi = "StatisticalOutlierRemoval.Filter -> StatisticalOutlierRemovalCore.Filter（有限点 KD-Tree + MaxHeap KNN -> Welford 全局均值/标准差滤波）",
    ImplementationStrategy = "先过滤出全部有限坐标点（自动隔离含 NaN/Inf 的非法点），再构建三维 KD-Tree 并利用容量为 actualK=min(MeanK, 有效点数-1) 的大根堆检索每个点的 K 近邻平均欧氏距离；采用 Welford 数值稳定算法统计全局邻域均距的均值 μ 与标准差 σ（含零标准差退化浮点容差防护），滤除均距超过 μ + StddevMul * σ 的稀疏飞点并保留对应颜色与法线。",
    TimeComplexity = "建树 O(N log N)，全点 K 近邻检索平均 O(N * MeanK * log N)",
    TypicalLatency = "约 5~60 ms（1万~10万点点云，MeanK=50 时）",
    SpaceComplexity = "O(N + MeanK)（KD-Tree 节点数组、均距数组及过滤后输出点云）",
    SuitableUseCases = new[] { "滤除结构光、激光三角或 ToF 深度相机在物体边缘产生的飞点（Flying Pixels）及空气尘埃离散噪点。", "在法线估计、PPF 特征提取或曲面拟合前清理孤立离群点以防污染局部协方差。" },
    UnsuitableUseCases = new[] { "百万级以上超大规模原始点云未经体素下采样直接运行高 MeanK 搜索（建议先执行 VoxelDownsample）。", "高密度成团聚集的伪影噪点簇（成团噪点内部 K 近邻距离很小，请改用 EuclideanClusterExtraction 按最小簇点数剔除）。" },
    KnownLimitations = new[] { "过滤后会破坏有序点云（IsOrganized）的二维网格拓扑，输出点云始终为无序点云（IsOrganized=false）。", "StddevMul 设为过小值（接近 0）时会将约半数正常边缘或稍稀疏表面点误判为离群点剔除。" },
    Dependencies = new[] { "OpenCvSharp", "ClearVision.Product.Infrastructure.PointCloud", "StatisticalOutlierRemovalCore" }
)]
[OperatorGenerationDependency(typeof(StatisticalOutlierRemovalCore))]
[OperatorGenerationDependency(typeof(StatisticalOutlierRemoval))]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待滤除离散噪点的输入三维点云对象（PointCloud，支持带可选 RGB 颜色和法线通道）。")]
[OutputPort("PointCloud", "滤波后点云", PortDataType.Any, Description = "剔除统计离群飞点与非有限坐标点后的新建无序 PointCloud 实例（保留对应颜色与法线）。")]
[OutputPort("PointCount", "保留点数", PortDataType.Integer, Description = "统计滤波后保留下来的有效三维点总数量。")]
[OutputPort("RemovedCount", "移除点数", PortDataType.Integer, Description = "本次统计滤波判定为离群噪点并剔除的点数量。")]
[OperatorParam("MeanK", "MeanK", "int", DefaultValue = 50, Min = 1, Max = 500, Description = "计算每个点局部平均邻域距离时统计的最近邻点个数 K（范围 1~500，默认 50）。")]
[OperatorParam("StddevMul", "StddevMul", "double", DefaultValue = 1.0, Min = 0.0, Max = 10.0, Description = "全局邻域距离标准差倍数系数（0.0~10.0，默认 1.0）；点均距超过 全局均值 + StddevMul*标准差 时被剔除，值越小滤波越激进。")]
public sealed class StatisticalOutlierRemovalOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.StatisticalOutlierRemoval;

    public StatisticalOutlierRemovalOperator(ILogger<StatisticalOutlierRemovalOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!StatisticalOutlierRemovalCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (inputs == null || !inputs.TryGetValue(StatisticalOutlierRemovalCore.PointCloudPortName, out var cloudObj) || cloudObj is null)
        {
            return OperatorExecutionOutput.Failure("缺少必需的输入端口 'PointCloud'。");
        }

        if (cloudObj is not PointCloudModel cloud)
        {
            return OperatorExecutionOutput.Failure($"输入端口 'PointCloud' 类型必须为 {nameof(PointCloudModel)}。");
        }

        if (cloud.IsDisposed)
        {
            return OperatorExecutionOutput.Failure("输入点云对象已被释放（IsDisposed=true），无法执行统计离群点去除。");
        }

        if (!StatisticalOutlierRemovalCore.TryParseParameters(@operator, out var meanK, out var stddevMul, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var filter = new StatisticalOutlierRemoval();
        PointCloudModel filtered;

        try
        {
            filtered = await RunCpuBoundWork(
                () => filter.Filter(cloud, meanK: meanK, stddevMul: stddevMul, cancellationToken: cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Statistical outlier removal failed.");
            return OperatorExecutionOutput.Failure($"统计离群点去除执行失败：{ex.Message}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            [StatisticalOutlierRemovalCore.PointCloudPortName] = filtered,
            ["PointCount"] = filtered.Count,
            ["RemovedCount"] = Math.Max(0, cloud.Count - filtered.Count),
            [StatisticalOutlierRemovalCore.MeanKParamName] = meanK,
            [StatisticalOutlierRemovalCore.StddevMulParamName] = stddevMul
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return StatisticalOutlierRemovalCore.ValidateParameters(@operator);
    }
}
