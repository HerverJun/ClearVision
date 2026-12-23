using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Features;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "PPF点对特征",
    Description = "为点云计算点对特征（PPF）并构建逐点特征图。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "ppf",
    Keywords = new[] { "PointCloud", "PPF", "Feature", "3D" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "三维点云法线估计与规范化四维点对特征（PPF）提取",
    CoreApi = "PPFEstimation.ComputePointCloudWithNormals -> SpatialHashGrid -> PPFEstimation.ComputeModel",
    ImplementationStrategy = "首先复用已有法线或基于 NormalRadius 邻域估计点云表面法线并深拷贝生成带法线点云，随后构建步长为 FeatureRadius 的三维空间哈希网格（SpatialHashGrid），为每个参考点及其半径邻域配对点计算对联合法线翻转稳健的四维无 alpha 点对特征（距离及法线/连线夹角）列表。",
    TimeComplexity = "O(N * (K_norm + K_feat))（N 为点数，K_norm 与 K_feat 分别为法线半径与特征半径内的平均邻域点数）",
    TypicalLatency = "约 5~40 ms（数千点下采样后的目标模型点云特征提取）",
    SpaceComplexity = "O(N * K_feat)（逐参考点存储邻域 PPFFeature 列表）",
    SuitableUseCases = new[] { "在三维刚体表面匹配或局部几何描述前，预计算目标点云的表面法线与逐点四维点对特征字典。", "检验不同法线估计半径与特征邻域半径对点云局部几何描述覆盖度的影响。" },
    UnsuitableUseCases = new[] { "未经体素下采样（VoxelDownsample）的数十万点高密度原始点云直接提取（邻域点对呈平方级膨胀导致高内存占用）。" },
    KnownLimitations = new[] { "输出的 PPFMap 为不含局部旋转角 alpha_m 的规范化四维特征字典（Dictionary<int, List<PPFFeature>>），并非完整六自由度霍夫投票表。", "输入必须为非空 PointCloud 实例（Points 为 Nx3 CV_32FC1）。" },
    Dependencies = new[] { "OpenCvSharp", "System.Numerics", "ClearVision.Product.Infrastructure.PointCloud" }
)]
[InputPort("PointCloud", "输入点云", PortDataType.Any, IsRequired = true, Description = "待提取点对特征的非空三维点云对象（PointCloud，支持自带 Nx3 float32 法线或由算子自动估计）。")]
[OutputPort("PPFMap", "PPF特征字典", PortDataType.Any, Description = "以参考点索引为键、局部邻域四维点对特征列表为值的映射字典（Dictionary<int, List<PPFFeature>>）。")]
[OutputPort("PointCloudWithNormals", "带法线点云", PortDataType.Any, Description = "附带 Nx3 float32 单位法线矩阵的新建深拷贝 PointCloud 实例。")]
[OutputPort("PointCount", "点数量", PortDataType.Integer, Description = "输出带法线点云中包含的总点数。")]
[OperatorParam("NormalRadius", "Normal Radius", "double", DefaultValue = 0.03, Min = 1e-6, Max = 1000.0, Description = "表面法线局部邻域拟合的搜索半径（单位与点云坐标一致，如 m，默认 0.03，须大于 0）。")]
[OperatorParam("FeatureRadius", "Feature Radius", "double", DefaultValue = 0.05, Min = 1e-6, Max = 1000.0, Description = "构建参考点与邻域点对特征（PPF）的最大配对搜索半径（单位同点云坐标，默认 0.05，须大于 0）。")]
[OperatorParam("UseExistingNormals", "Use Existing Normals", "bool", DefaultValue = true, Description = "当输入点云已包含 Normals 法线矩阵时是否直接复用；设为 false 时强制按 NormalRadius 重新计算法线。")]
[OperatorGenerationDependency(typeof(PPFEstimationCore))]
[OperatorGenerationDependency(typeof(PPFEstimation))]
[OperatorGenerationDependency(typeof(SpatialHashGrid))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/PointCloud/Features/PPFFeature.cs")]
public sealed class PPFEstimationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PPFEstimation;

    public PPFEstimationOperator(ILogger<PPFEstimationOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!PPFEstimationCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return OperatorExecutionOutput.Failure(normalizeError);
        }

        if (inputs == null || !inputs.TryGetValue(PPFEstimationCore.PointCloudPortName, out var cloudObj) || cloudObj is null)
        {
            return OperatorExecutionOutput.Failure("缺少必需输入端口 'PointCloud'。");
        }

        if (cloudObj is not PointCloudModel cloud)
        {
            return OperatorExecutionOutput.Failure($"输入端口 'PointCloud' 必须为 {nameof(PointCloudModel)} 类型。");
        }

        if (cloud.IsDisposed)
        {
            return OperatorExecutionOutput.Failure("输入点云 'PointCloud' 已释放，无法提取 PPF 特征。");
        }

        if (cloud.Count == 0)
        {
            return OperatorExecutionOutput.Failure("EmptyPointCloud: 输入点云为空。");
        }

        if (!PPFEstimationCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        var estimator = new PPFEstimation();
        Dictionary<int, List<PPFFeature>> map;
        PointCloudModel? withNormals = null;

        try
        {
            withNormals = await RunCpuBoundWork(
                () => estimator.ComputePointCloudWithNormals(cloud, parameters.NormalRadius, parameters.UseExistingNormals),
                cancellationToken);

            map = await RunCpuBoundWork(
                () => estimator.ComputeModel(withNormals, parameters.NormalRadius, parameters.FeatureRadius, useExistingNormals: true),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            withNormals?.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            withNormals?.Dispose();
            Logger.LogWarning(ex, "PPF 特征提取失败。");
            return OperatorExecutionOutput.Failure($"PPF 特征提取失败：{ex.Message}");
        }

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["PPFMap"] = map,
            ["PointCloudWithNormals"] = withNormals,
            ["PointCount"] = withNormals.Count,
            ["NormalRadius"] = parameters.NormalRadius,
            ["FeatureRadius"] = parameters.FeatureRadius
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PPFEstimationCore.ValidateParameters(@operator);
}

