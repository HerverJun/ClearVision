using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Filters;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "体素下采样",
    Description = "对点云执行体素网格下采样（每个体素取质心）。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "voxel",
    Keywords = new[] { "PointCloud", "Voxel", "Downsample", "3D" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "三维体素网格质心下采样",
    CoreApi = "VoxelGridFilter.Downsample -> VoxelKey 哈希字典分桶 -> 坐标质心/平均颜色/归一化法线累加",
    ImplementationStrategy = "按体素边长 LeafSize 将每个三维点量化分桶至空间体素键（VoxelKey），在每个非空体素内累加三维坐标及可选的 RGB 颜色与法线分量，最终为每个被占据体素输出一个质心代表点（同步输出平均颜色与重新单位化的平均法线）。",
    TimeComplexity = "O(N)（N 为输入点云点数，单遍哈希分桶与 O(V) 体素聚合）",
    TypicalLatency = "暂无独立黄金基准；由点云单元测试与流程回归测试覆盖（10万点量级通常约数毫秒）",
    SpaceComplexity = "O(V)（V 为非空占据体素数量，V <= N）",
    SuitableUseCases = new[] { "在三维配准（PPFMatch/ICP）、统计滤波、欧氏聚类或表面检测前均匀压缩高密度点云规模。", "在显著降低点数并均衡空间点密度的同时，保留每个体素的近似几何质心、平均颜色与平滑法线。" },
    UnsuitableUseCases = new[] { "必须精确保留原始采集点索引身份或保留有序点云（Organized Point Cloud）二维行列拓扑的场景。", "LeafSize 设置远小于原始点间距导致几乎每个点独占一个体素、无实际降采样收益的场景。" },
    KnownLimitations = new[] { "无论输入是否为有序点云，下采样后的输出点云始终为无序点云（IsOrganized=false）。", "体素代表点为体素内所有点的算术质心而非最近的原始采样点，因此不保留原始单点的精确坐标身份。" },
    Dependencies = new[] { "OpenCvSharp", "ClearVision.Product.Infrastructure.PointCloud" }
)]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待降采样的三维点云对象（PointCloud，包含 Nx3 float32 坐标及可选的颜色与法线矩阵）。")]
[OutputPort("PointCloud", "下采样点云", PortDataType.Any, Description = "每个非空体素取质心聚合后的新建无序 PointCloud 实例（若输入含颜色/法线则同步输出均值颜色与归一化法线）。")]
[OutputPort("PointCount", "点数量", PortDataType.Integer, Description = "体素下采样后输出点云中包含的代表点总数（即非空体素数）。")]
[OperatorParam("LeafSize", "Leaf Size", "double", DefaultValue = 0.01, Min = 1e-6, Description = "三维立方体体素网格的边长尺寸（单位与点云坐标一致，如 m，默认 0.01，须 >= 1e-6）；值越大降采样率越高、输出点数越少。")]
public sealed class VoxelDownsampleOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.VoxelDownsample;

    public VoxelDownsampleOperator(ILogger<VoxelDownsampleOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null || !inputs.TryGetValue("PointCloud", out var cloudObj) || cloudObj is null)
        {
            return OperatorExecutionOutput.Failure("PointCloud input is required.");
        }

        if (cloudObj is not PointCloudModel cloud)
        {
            return OperatorExecutionOutput.Failure($"PointCloud input must be {nameof(PointCloudModel)}.");
        }

        var leafSize = (float)GetDoubleParam(@operator, "LeafSize", 0.01, min: 1e-6, max: 10_000);

        var filter = new VoxelGridFilter();
        PointCloudModel downsampled;

        try
        {
            downsampled = await RunCpuBoundWork(
                () => filter.Downsample(cloud, leafSize),
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Voxel downsample failed.");
            return OperatorExecutionOutput.Failure($"Voxel downsample failed: {ex.Message}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["PointCloud"] = downsampled,
            ["PointCount"] = downsampled.Count,
            ["LeafSize"] = leafSize
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        _ = GetDoubleParam(@operator, "LeafSize", 0.01, min: 1e-6, max: 10_000);
        return ValidationResult.Valid();
    }
}
