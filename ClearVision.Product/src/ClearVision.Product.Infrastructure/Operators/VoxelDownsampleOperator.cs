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
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "三维体素网格质心下采样",
    CoreApi = "VoxelGridFilter.Downsample -> VoxelDownsampleCore.Downsample（包围盒偏移 double 质心聚合 + 溢出与退化法线防护）",
    ImplementationStrategy = "按体素边长 LeafSize 将有效三维点（自动跳过 NaN/Infinity 坏点）相对包围盒最小点量化分桶至空间体素键（VoxelKey），校验各轴体素跨度防止整数索引溢出回绕；在每个非空体素内以 double 相对偏移累加坐标及可选的 RGB 颜色与有限法线分量，最终输出质心代表点、四舍五入平均颜色与重归一化法线（相反法线抵消时安全置零）。",
    TimeComplexity = "O(N)（N 为输入点云点数，包围盒扫描 + 哈希分桶 + O(V) 体素聚合）",
    TypicalLatency = "暂无独立黄金基准；由点云单元测试与流程回归测试覆盖（10万点量级通常约数毫秒）",
    SpaceComplexity = "O(V)（V 为非空占据体素数量，V <= N）",
    SuitableUseCases = new[] { "在三维配准（PPFMatch/ICP）、统计滤波、欧氏聚类或表面检测前均匀压缩高密度点云规模。", "在显著降低点数并均衡空间点密度的同时，保留每个体素的近似几何质心、平均颜色与平滑法线。" },
    UnsuitableUseCases = new[] { "必须精确保留原始采集点索引身份或保留有序点云（Organized Point Cloud）二维行列拓扑的场景。", "LeafSize 设置远小于原始点间距导致几乎每个点独占一个体素、无实际降采样收益的场景。" },
    KnownLimitations = new[] { "无论输入是否为有序点云，下采样后的输出点云始终为无序点云（IsOrganized=false）。", "体素代表点为体素内所有点的算术质心而非最近的原始采样点，因此不保留原始单点的精确坐标身份。" },
    Dependencies = new[] { "OpenCvSharp", "ClearVision.Product.Infrastructure.PointCloud", "VoxelDownsampleCore" }
)]
[OperatorGenerationDependency(typeof(VoxelDownsampleCore))]
[OperatorGenerationDependency(typeof(VoxelGridFilter))]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待降采样的三维点云对象（PointCloud，包含 Nx3 float32 坐标及可选的颜色与法线矩阵）。")]
[OutputPort("PointCloud", "下采样点云", PortDataType.Any, Description = "每个非空体素取质心聚合后的新建无序 PointCloud 实例（若输入含颜色/法线则同步输出均值颜色与归一化法线）。")]
[OutputPort("PointCount", "点数量", PortDataType.Integer, Description = "体素下采样后输出点云中包含的代表点总数（即非空体素数）。")]
[OperatorParam("LeafSize", "Leaf Size", "double", DefaultValue = 0.01, Min = 1e-6, Max = 10_000, Description = "三维立方体体素网格的边长尺寸（单位与点云坐标一致，如 m，默认 0.01，范围 1e-6~10000）；值越大降采样率越高、输出点数越少。")]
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
        if (!VoxelDownsampleCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        if (inputs == null || !inputs.TryGetValue(VoxelDownsampleCore.PointCloudPortName, out var cloudObj) || cloudObj is null)
        {
            return OperatorExecutionOutput.Failure("缺少必需的输入端口 'PointCloud'。");
        }

        if (cloudObj is not PointCloudModel cloud)
        {
            return OperatorExecutionOutput.Failure($"输入端口 'PointCloud' 类型必须为 {nameof(PointCloudModel)}。");
        }

        if (cloud.IsDisposed)
        {
            return OperatorExecutionOutput.Failure("输入点云对象已被释放（IsDisposed=true），无法执行体素下采样。");
        }

        if (!VoxelDownsampleCore.TryParseParameters(@operator, out var leafSize, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var filter = new VoxelGridFilter();
        PointCloudModel downsampled;

        try
        {
            downsampled = await RunCpuBoundWork(
                () => filter.Downsample(cloud, leafSize),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Voxel downsample failed.");
            return OperatorExecutionOutput.Failure($"体素下采样执行失败：{ex.Message}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            [VoxelDownsampleCore.PointCloudPortName] = downsampled,
            ["PointCount"] = downsampled.Count,
            [VoxelDownsampleCore.LeafSizeParamName] = leafSize
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return VoxelDownsampleCore.ValidateParameters(@operator);
    }
}
