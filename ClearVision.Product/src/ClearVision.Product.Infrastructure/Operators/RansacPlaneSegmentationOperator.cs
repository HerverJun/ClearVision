using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Segmentation;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "RANSAC平面分割",
    Description = "对点云执行 RANSAC 平面分割，输出平面系数和内点。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "plane",
    Keywords = new[] { "PointCloud", "RANSAC", "Plane", "Segmentation", "3D" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于两阶段分层采样的三维点云 RANSAC 平面分割",
    CoreApi = "RansacPlaneSegmentation.Segment -> RansacPlaneSegmentation.ExtractInlierCloud",
    ImplementationStrategy = "每次迭代随机抽取 3 个不共线点在双精度下叉积求解规范化平面方程 ax+by+cz+d=0（自动过滤 NaN/Infinity 点并保持原始索引对齐）；对 >=20 万点的大规模点云自动启用最多 32,768 点的粗采样预筛并保留前 8 个最优候选平面进行全量精评，支持 95% 占优平面早停与基于输入点云 FNV 哈希的确定性种子（RandomSeed=0），最终使用双精度中心化协方差与 3x3 对称 Jacobi 特征分解精修主平面系数并提取内点子点云。",
    TimeComplexity = "常规点云 O(I * N)；>=20万点大点云 O(I * S_coarse + 8 * N)，I 为迭代次数，N 为点云总点数",
    TypicalLatency = "约 1~15 ms（1万~20万点三维点云主平面提取）",
    SpaceComplexity = "O(N)（内点索引缓冲与提取出的内点子点云开销）",
    SuitableUseCases = new[] { "3D 料框抓取、桌面工件检测前快速拟合工作台/底面基准平面方程并提取平面内点。", "三维平面度基准面初拟合及点云倾斜姿态标定。" },
    UnsuitableUseCases = new[] { "点数少于 3 个或真实平面点数低于 MinInliers 的稀疏点云。", "需要在单次执行中同时分割多个互不平行平面的场景（本算子单次仅提取内点数最多的单一主平面）。" },
    KnownLimitations = new[] { "当找到的最优平面内点数小于 MinInliers 时直接返回 NoPlaneFound 失败。", "输出仅包含平面内点索引（Inliers）和内点点云（InlierPointCloud），不包含剔除平面后的剩余背景外点点云。" },
    Dependencies = new[] { "OpenCvSharp", "System.Numerics", "ClearVision.Product.Infrastructure.PointCloud" }
)]
[OperatorGenerationDependency(typeof(RansacPlaneSegmentationCore))]
[OperatorGenerationDependency(typeof(RansacPlaneSegmentation))]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待提取主平面的非空三维点云对象（PointCloud，至少需包含 3 个不共线的三维点）。")]
[OutputPort("PlaneA", "平面系数A", PortDataType.Float, Description = "规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 X 分量 a。")]
[OutputPort("PlaneB", "平面系数B", PortDataType.Float, Description = "规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 Y 分量 b。")]
[OutputPort("PlaneC", "平面系数C", PortDataType.Float, Description = "规范化单位法向量平面方程 ax + by + cz + d = 0 的法向 Z 分量 c。")]
[OutputPort("PlaneD", "平面系数D", PortDataType.Float, Description = "规范化平面方程 ax + by + cz + d = 0 的有符号原点截距常数项 d。")]
[OutputPort("InlierCount", "内点数量", PortDataType.Integer, Description = "到拟合平面的垂直距离小于等于 DistanceThreshold 的平面内点总个数。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "平面内点数量占输入点云总点数的比例（0.0~1.0）。")]
[OutputPort("Inliers", "内点索引", PortDataType.Any, Description = "所有属于主平面的内点在输入点云中的零基行索引数组（int[]）。")]
[OutputPort("InlierPointCloud", "平面内点云", PortDataType.Any, Description = "由全部主平面内点（同步保留原有颜色与法线属性）组成的新建无序 PointCloud 实例。")]
[OperatorParam("DistanceThreshold", "Distance Threshold", "double", DefaultValue = 0.01, Min = 1e-6, Max = 1000.0, Description = "判定三维点属于候选平面的最大点到平面垂直距离阈值（单位与点云坐标一致，如 m，默认 0.01）。")]
[OperatorParam("MaxIterations", "Max Iterations", "int", DefaultValue = 1000, Min = 1, Max = 200000, Description = "RANSAC 随机三点采样拟合候选平面的最大迭代次数（1~200000，默认 1000）。")]
[OperatorParam("MinInliers", "Min Inliers", "int", DefaultValue = 100, Min = 1, Max = 10000000, Description = "判定成功检出有效平面所需的最少平面内点数量（1~10000000，默认 100）；未达到时返回失败。")]
[OperatorParam("RandomSeed", "Random Seed (0=DeterministicFromInput)", "int", DefaultValue = 0, Min = 0, Max = 2147483647, Description = "随机采样种子（0 表示根据输入点云特征哈希自动派生确定性种子，>0 表示使用指定固定随机种子）。")]
public sealed class RansacPlaneSegmentationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.RansacPlaneSegmentation;

    public RansacPlaneSegmentationOperator(ILogger<RansacPlaneSegmentationOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!RansacPlaneSegmentationCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return OperatorExecutionOutput.Failure(normalizeError);
        }

        if (inputs == null || !inputs.TryGetValue(RansacPlaneSegmentationCore.PointCloudPortName, out var cloudObj) || cloudObj is null)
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

        if (!RansacPlaneSegmentationCore.TryParseParameters(
                @operator,
                out var distanceThreshold,
                out var maxIterations,
                out var minInliers,
                out var randomSeed,
                out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        int? resolvedSeed = randomSeed == 0 ? null : randomSeed;
        var segmenter = new RansacPlaneSegmentation(seed: resolvedSeed);
        RansacPlaneResult result;
        PointCloudModel inlierCloud;

        try
        {
            result = await RunCpuBoundWork(
                () => segmenter.Segment(cloud, (float)distanceThreshold, maxIterations, minInliers, cancellationToken),
                cancellationToken);

            if (result.InlierCount < minInliers)
            {
                return OperatorExecutionOutput.Failure("NoPlaneFound: RANSAC 未能检出满足最小内点数约束的有效平面。");
            }

            inlierCloud = await RunCpuBoundWork(
                () => segmenter.ExtractInlierCloud(cloud, result.Inliers),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "RANSAC plane segmentation failed.");
            return OperatorExecutionOutput.Failure($"RANSAC 平面分割执行失败：{ex.Message}");
        }

        var ratio = (double)result.InlierCount / Math.Max(1, cloud.Count);

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["PlaneA"] = (double)result.Normal.X,
            ["PlaneB"] = (double)result.Normal.Y,
            ["PlaneC"] = (double)result.Normal.Z,
            ["PlaneD"] = (double)result.D,
            ["InlierCount"] = result.InlierCount,
            ["InlierRatio"] = ratio,
            ["Inliers"] = result.Inliers,
            ["InlierPointCloud"] = inlierCloud
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        RansacPlaneSegmentationCore.ValidateParameters(@operator);
}
