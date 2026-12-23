using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Segmentation;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "欧氏聚类分割",
    Description = "对点云执行欧式聚类提取（按距离划分三维连通分量）。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "cluster",
    Keywords = new[] { "PointCloud", "Cluster", "Segmentation", "3D" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "基于三维空间哈希网格与 BFS 连通分量的点云欧氏聚类分割",
    CoreApi = "EuclideanClusterExtraction.Extract (3D Spatial Grid 27-cell BFS) -> MaterializePointClouds",
    ImplementationStrategy = "以最小有限坐标为原点偏移并采用 64 位整数三维空间哈希桶（自动排除 NaN/Infinity 点且防跨度溢出回绕；极小容差超大跨度自动回退精确成对 BFS），对未访问点在 27 个相邻网格单元内执行精确欧氏距离平方比较与广度优先搜索（BFS）提取连通簇；按 [MinClusterSize, MaxClusterSize] 过滤簇规模并按簇大小降序确定性排列，支持通过 MaterializePointClouds 按需分配独立子点云对象。",
    TimeComplexity = "平均 O(N * K_cell)（N 为点云总点数，K_cell 为单个容差网格邻域平均点数；极端高密度聚集或超大跨度回退上限 O(N^2)）",
    TypicalLatency = "约 3~25 ms（1万~10万点常规密度点云分割）",
    SpaceComplexity = "O(N)（仅输出索引时）或 O(N + M_kept)（实例化子点云输出时）",
    SuitableUseCases = new[] { "经过 RANSAC 平面分割剔除桌面/托盘背景后，将场景中彼此分离的多个三维工件点云拆分为独立个体。", "点云局部杂散小团块噪声的按簇点数规模过滤。" },
    UnsuitableUseCases = new[] { "两个物体表面紧密贴合或间距小于 ClusterTolerance 的粘连场景（会被合并为同一连通簇）。", "点云远近密度差异悬殊导致单一固定距离容差无法兼顾近处分割与远处连通的场景。" },
    KnownLimitations = new[] { "输入点云必须为平台 PointCloud 实例（Points 为 Nx3 CV_32FC1）且点数大于 0，空点云直接报错。", "当 ClusterTolerance 设置过大接近点云包围盒尺度时，邻域内候选点剧增会导致耗时显著上升。" },
    Dependencies = new[] { "OpenCvSharp", "ClearVision.Product.Infrastructure.PointCloud" }
)]
[OperatorGenerationDependency(typeof(EuclideanClusterExtractionCore))]
[OperatorGenerationDependency(typeof(EuclideanClusterExtraction))]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待聚类的三维点云对象（PointCloud，包含 Nx3 float32 坐标及可选 RGB 颜色与法线通道）。")]
[OutputPort("Clusters", "聚类索引列表", PortDataType.Any, Description = "提取出的各连通聚类在输入点云中的点索引数组列表（List<int[]>）。")]
[OutputPort("ClusterCount", "聚类数量", PortDataType.Integer, Description = "满足最小与最大点数约束的有效三维连通聚类总个数。")]
[OutputPort("ClusterPointClouds", "聚类点云列表", PortDataType.Any, Description = "各聚类提取出的独立 PointCloud 实例列表（List<PointCloud>；当 MaterializePointClouds 为 false 时为空列表）。")]
[OperatorParam("ClusterTolerance", "Cluster Tolerance", "double", DefaultValue = 0.02, Min = 1e-6, Max = 1000, Description = "判定两点属于同一连通聚类的最大三维欧氏距离阈值（单位与点云坐标一致，如 m，默认 0.02）。")]
[OperatorParam("MinClusterSize", "Min Cluster Size", "int", DefaultValue = 100, Min = 1, Max = 10000000, Description = "有效聚类必须包含的最少点数量（默认 100，小于该点数的零散噪点簇将被丢弃）。")]
[OperatorParam("MaxClusterSize", "Max Cluster Size", "int", DefaultValue = 1000000, Min = 1, Max = 10000000, Description = "单个有效聚类允许包含的最大点数量（默认 1000000，大于该点数的大型背景簇将被过滤，须 >= MinClusterSize）。")]
[OperatorParam("MaterializePointClouds", "Materialize Point Clouds", "bool", Description = "为 false 时仅返回聚类索引，不分配 PointCloud 输出。", DefaultValue = true)]
public sealed class EuclideanClusterExtractionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.EuclideanClusterExtraction;

    public EuclideanClusterExtractionOperator(ILogger<EuclideanClusterExtractionOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!EuclideanClusterExtractionCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return OperatorExecutionOutput.Failure(normalizeError);
        }

        if (inputs == null || !inputs.TryGetValue(EuclideanClusterExtractionCore.PointCloudPortName, out var cloudObj) || cloudObj is null)
        {
            return OperatorExecutionOutput.Failure("缺少必填输入端口 PointCloud。");
        }

        if (cloudObj is not PointCloudModel cloud)
        {
            return OperatorExecutionOutput.Failure($"输入端口 PointCloud 类型无效，期望 {nameof(PointCloudModel)}。");
        }

        if (cloud.IsDisposed)
        {
            return OperatorExecutionOutput.Failure("输入点云 PointCloud 已被释放（Disposed）。");
        }

        if (cloud.Count == 0)
        {
            return OperatorExecutionOutput.Failure("EmptyPointCloud: 输入点云为空。");
        }

        if (!EuclideanClusterExtractionCore.TryParseParameters(
                @operator,
                out var tol,
                out var minSize,
                out var maxSize,
                out var materializePointClouds,
                out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var extractor = new EuclideanClusterExtraction();
        List<int[]> clusters;
        List<PointCloudModel> clusterClouds;

        try
        {
            var extraction = await RunCpuBoundWork(() =>
            {
                var indices = extractor.Extract(cloud, (float)tol, minSize, maxSize, cancellationToken);
                var pointClouds = materializePointClouds
                    ? extractor.MaterializePointClouds(cloud, indices, cancellationToken)
                    : new List<PointCloudModel>();
                return (Indices: indices, PointClouds: pointClouds);
            }, cancellationToken);
            clusters = extraction.Indices;
            clusterClouds = extraction.PointClouds;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Euclidean cluster extraction failed.");
            return OperatorExecutionOutput.Failure($"欧氏聚类分割执行失败：{ex.Message}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Clusters"] = clusters,
            ["ClusterCount"] = clusters.Count,
            ["ClusterPointClouds"] = clusterClouds,
            ["PointCloudsMaterialized"] = materializePointClouds,
            ["CoreInvocationCount"] = extractor.CoreInvocationCount
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        EuclideanClusterExtractionCore.ValidateParameters(@operator);
}
