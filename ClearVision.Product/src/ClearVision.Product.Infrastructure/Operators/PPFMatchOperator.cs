using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.PointCloud.Matching;
using Microsoft.Extensions.Logging;
using PointCloudModel = ClearVision.Product.Infrastructure.PointCloud.PointCloud;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "PPF点云粗匹配",
    Description = "基于 PPF 对模型点云与场景点云执行三维粗匹配，输出候选位姿、内点与稳定性诊断。",
    CategoryId = OperatorCategoryId.PointCloud3D,
    IconName = "match3d",
    Keywords = new[] { "PointCloud", "PPF", "Match", "Pose", "3D", "PPF表面匹配" },
    Version = "1.0.5"
)]
[AlgorithmInfo(
    Name = "基于量化四维 PPF 哈希检索与 RANSAC 刚体校验的三维点云粗匹配",
    CoreApi = "PPFMatcher.Match (Quantized 4D PPF ModelHashCache -> Scene Sampling Hash Lookup -> 3D RANSAC Rigid SVD -> Symmetry/Stability/Normal Verification)",
    ImplementationStrategy = "自动补齐模型与场景点云法线，按 DistanceStep 与 AngleStepDeg 构建并缓存模型的量化四维 PPF 哈希表（最多缓存 32 个模型）；在场景中采样 NumSamples 个参考点通过哈希表检索候选对应关系，经 RANSAC 迭代估计模型到场景的 4x4 刚体变换矩阵，并叠加对称歧义度检测、位姿稳定性（>=0.12）与法线一致性（>=0.70）闭环校验。",
    TimeComplexity = "模型哈希构建 O(N_m * K_m)（命中缓存时 O(1)）；场景匹配与 RANSAC 校验 O(S * K_s * H + I * C)",
    TypicalLatency = "约 15~120 ms（经体素下采样至数千点的模型与场景点云粗配准）",
    SpaceComplexity = "O(N_m * K_m + N_s + C)（C <= 5000 为候选对应点对上限）",
    SuitableUseCases = new[] { "无初始位姿先验的三维散乱工件抓取引导粗定位（为下游 ICP 精配准提供初始 4x4 刚体变换矩阵）。", "需要自动拦截球面/平面旋转对称导致的单值位姿歧义及低稳定性误匹配的稳健三维定位流程。" },
    UnsuitableUseCases = new[] { "纯平面、纯球面等缺乏独特局部曲率变化的几何退化目标（易触发对称歧义拦截）。", "未经体素下采样的几十万点原始点云直接匹配，或要求亚毫米最终精配准但未串联精配准步骤的场景。" },
    KnownLimitations = new[] { "当前采用无 alpha_m 的简化四维 PPF 哈希加 RANSAC 架构，属于粗配准算子，高精度抓取建议在下游串联 ICP 精化。", "当检出对称多解歧义（AmbiguityDetected=true）或稳定性/法线一致性未达门禁时，即使内点数达标也会将 IsMatch 与 VerificationPassed 置为 false。" },
    Dependencies = new[] { "OpenCvSharp", "System.Numerics", "ClearVision.Product.Infrastructure.PointCloud" }
)]
[InputPort("ModelPointCloud", "模型点云", PortDataType.Any, IsRequired = true, Description = "已知标准姿态的三维目标模板点云（PointCloud，建议预先体素下采样以提升匹配速度与稳定性）。")]
[InputPort("ScenePointCloud", "场景点云", PortDataType.Any, IsRequired = true, Description = "待搜索目标位姿的三维实测场景点云（PointCloud，坐标单位须与模型点云一致）。")]
[OutputPort("IsMatch", "匹配通过", PortDataType.Boolean, Description = "最终综合匹配判定结果（须同时满足粗匹配成功、无位姿歧义且稳定性与法线一致性校验通过）。")]
[OutputPort("IsMatched", "粗配准命中", PortDataType.Boolean, Description = "RANSAC 刚体变换估计的原始内点数是否达到 MinInliers 基础门槛（未扣除歧义与稳定性拦截）。")]
[OutputPort("Score", "Score", PortDataType.Float, Description = "匹配综合得分：校验通过时输出模型内点覆盖率（InlierCount / 模型总点数），未通过时输出 0.0。")]
[OutputPort("MatchCount", "匹配数量", PortDataType.Integer, Description = "通过完整验证的有效目标实例匹配数（当前单目标粗匹配通过为 1，否则为 0）。")]
[OutputPort("Method", "Method", PortDataType.String, Description = "所使用的三维匹配算法标识字符串（固定输出 PPF-CoarsePose）。")]
[OutputPort("FailureReason", "失败原因", PortDataType.String, Description = "当匹配或一致性校验未通过时给出的具体诊断原因（如位姿歧义、稳定性不足或法线一致性不达标；通过时为空）。")]
[OutputPort("VerificationPassed", "校验通过", PortDataType.Boolean, Description = "粗位姿是否通过无歧义、位姿稳定性（>=0.12）与法线方向一致性（>=0.70）的全部后验门禁。")]
[OutputPort("AmbiguityDetected", "检出位姿歧义", PortDataType.Boolean, Description = "指示目标几何对称性或场景多解是否导致粗位姿存在不可唯一确定的旋转/平移歧义。")]
[OutputPort("AmbiguityScore", "歧义度分数", PortDataType.Float, Description = "候选位姿多解冲突与几何对称歧义程度评分，数值越高代表多解歧义风险越大。")]
[OutputPort("StabilityScore", "稳定性分数", PortDataType.Float, Description = "最优刚体位姿在几何扰动与内点分布下的空间约束稳定性评分（推荐门禁阈值 >= 0.12）。")]
[OutputPort("NormalConsistency", "法线一致性", PortDataType.Float, Description = "模型点云经估计位姿变换到场景后，对应内点对的表面法线余弦方向平均一致度（门禁要求 >= 0.70）。")]
[OutputPort("TransformMatrix", "变换矩阵", PortDataType.Any, Description = "从模型点云坐标系变换到场景点云坐标系的 4x4 三维刚体齐次变换矩阵（System.Numerics.Matrix4x4）。")]
[OutputPort("InlierCount", "内点数量", PortDataType.Integer, Description = "模型点云经估计变换矩阵投影后，与场景最近点距离小于等于 InlierThreshold 的内点数量。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "匹配内点数量占输入模型点云总点数的比例（0.0~1.0）。")]
[OutputPort("CorrespondenceCount", "候选对应数", PortDataType.Integer, Description = "通过量化四维 PPF 哈希查表生成的模型-场景候选对应点对数量。")]
[OutputPort("RmsError", "均方根误差", PortDataType.Float, Description = "所有匹配内点对之间的三维欧氏距离均方根配准残差（单位与点云坐标一致）。")]
[OperatorParam("NormalRadius", "Normal Radius", "double", DefaultValue = 0.03, Min = 1e-6, Description = "当模型或场景点云缺失法线时，执行局部表面法线估计的邻域搜索半径（单位同点云坐标，默认 0.03）。")]
[OperatorParam("FeatureRadius", "Feature Radius", "double", DefaultValue = 0.08, Min = 1e-6, Description = "计算模型与场景四维点对特征（PPF）的邻域配对半径（单位同点云坐标，默认 0.08，通常取目标尺寸的 15%~30%）。")]
[OperatorParam("NumSamples", "Num Samples", "int", DefaultValue = 120, Min = 10, Max = 5000, Description = "在场景点云中随机抽取用于 PPF 哈希查表投票的参考点采样数量（10~5000，默认 120）。")]
[OperatorParam("ModelRefStride", "Model Ref Stride", "int", DefaultValue = 3, Min = 1, Max = 50, Description = "构建模型 PPF 哈希表时的参考点跳跃采样步长（1~50，默认 3；为 1 时使用全部模型点，增大步长可加速建表）。")]
[OperatorParam("Seed", "Seed", "int", DefaultValue = 123, Min = -1, Max = 2147483647, Description = "场景采样与 RANSAC 的随机数种子（-1 表示非确定性随机采样，>=0 表示固定种子以保证结果可复现）。")]
[OperatorParam("RansacIterations", "RANSAC Iterations", "int", DefaultValue = 800, Min = 50, Max = 100000, Description = "从候选点对中鲁棒估计三维刚体变换矩阵的 RANSAC 最大迭代次数（50~100000，默认 800）。")]
[OperatorParam("InlierThreshold", "Inlier Threshold", "double", DefaultValue = 0.005, Min = 1e-6, Description = "RANSAC 位姿验证判定模型变换点与场景点重合的最大三维距离阈值（单位同点云坐标，默认 0.005）。")]
[OperatorParam("MinInliers", "Min Inliers", "int", DefaultValue = 80, Min = 3, Max = 1000000, Description = "判定粗配准命中所需达到的最少匹配内点数量（3~1000000，默认 80）。")]
[OperatorParam("DistanceStep", "Distance Step", "double", DefaultValue = 0.01, Min = 1e-6, Description = "四维点对特征哈希表的两点间距量化步长（单位同点云坐标，默认 0.01）。")]
[OperatorParam("AngleStepDeg", "Angle Step (deg)", "double", DefaultValue = 5.0, Min = 0.1, Max = 90.0, Description = "四维点对特征哈希表的法线与连线夹角量化步长（单位：度 deg，范围 0.1~90.0，默认 5.0°）。")]
public sealed class PPFMatchOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PPFMatch;

    public PPFMatchOperator(ILogger<PPFMatchOperator> logger) : base(logger)
    {
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null ||
            !inputs.TryGetValue("ModelPointCloud", out var modelObj) ||
            !inputs.TryGetValue("ScenePointCloud", out var sceneObj) ||
            modelObj is null || sceneObj is null)
        {
            return OperatorExecutionOutput.Failure("ModelPointCloud and ScenePointCloud inputs are required.");
        }

        if (modelObj is not PointCloudModel model)
        {
            return OperatorExecutionOutput.Failure($"ModelPointCloud must be {nameof(PointCloudModel)}.");
        }

        if (sceneObj is not PointCloudModel scene)
        {
            return OperatorExecutionOutput.Failure($"ScenePointCloud must be {nameof(PointCloudModel)}.");
        }

        if (model.Count == 0 || scene.Count == 0)
        {
            return OperatorExecutionOutput.Failure("EmptyPointCloud: model or scene point cloud is empty.");
        }

        var normalRadius = (float)GetDoubleParam(@operator, "NormalRadius", 0.03, min: 1e-6, max: 1000);
        var featureRadius = (float)GetDoubleParam(@operator, "FeatureRadius", 0.08, min: 1e-6, max: 1000);
        var numSamples = GetIntParam(@operator, "NumSamples", 120, min: 10, max: 5000);
        var modelRefStride = GetIntParam(@operator, "ModelRefStride", 3, min: 1, max: 50);
        var seed = GetIntParam(@operator, "Seed", 123, min: -1, max: int.MaxValue);
        var ransacIterations = GetIntParam(@operator, "RansacIterations", 800, min: 50, max: 100000);
        var inlierThreshold = (float)GetDoubleParam(@operator, "InlierThreshold", 0.005, min: 1e-6, max: 1000);
        var minInliers = GetIntParam(@operator, "MinInliers", 80, min: 3, max: 1_000_000);
        var distanceStep = (float)GetDoubleParam(@operator, "DistanceStep", 0.01, min: 1e-6, max: 1000);
        var angleStepDeg = (float)GetDoubleParam(@operator, "AngleStepDeg", 5.0, min: 0.1, max: 90.0);
        var angleStepRad = angleStepDeg * (MathF.PI / 180f);

        var matcher = seed >= 0 ? new PPFMatcher(seed) : new PPFMatcher();
        PPFMatchResult result;

        try
        {
            result = await RunCpuBoundWork(
                () => matcher.Match(
                    model,
                    scene,
                    normalRadius: normalRadius,
                    featureRadius: featureRadius,
                    distanceStep: distanceStep,
                    angleStepRad: angleStepRad,
                    numSamples: numSamples,
                    modelRefStride: modelRefStride,
                    ransacIterations: ransacIterations,
                    inlierThreshold: inlierThreshold,
                    minInliers: minInliers),
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "PPF match failed.");
            return OperatorExecutionOutput.Failure($"PPF match failed: {ex.Message}");
        }

        var ratio = (double)result.InlierCount / Math.Max(1, model.Count);
        var failureReason = result.IsAmbiguous
            ? "Ambiguous coarse pose solution."
            : result.InlierCount >= minInliers && result.StabilityScore < PPFMatcher.MinimumRecommendedStabilityScore
                ? "PPF coarse pose stability verification failed."
            : result.InlierCount >= minInliers && result.NormalConsistency < PPFMatcher.MinimumRecommendedNormalConsistency
                ? "PPF coarse pose normal-consistency verification failed."
            : result.IsMatched
                ? string.Empty
                : "PPF coarse pose verification failed.";
        var verificationPassed = result.IsMatched &&
                                 !result.IsAmbiguous &&
                                 string.IsNullOrEmpty(failureReason);

        return OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["IsMatch"] = verificationPassed,
            ["IsMatched"] = result.IsMatched,
            ["Score"] = verificationPassed ? ratio : 0.0,
            ["MatchCount"] = verificationPassed ? 1 : 0,
            ["Method"] = "PPF-CoarsePose",
            ["FailureReason"] = failureReason,
            ["VerificationPassed"] = verificationPassed,
            ["AmbiguityDetected"] = result.IsAmbiguous,
            ["AmbiguityScore"] = result.AmbiguityScore,
            ["StabilityScore"] = result.StabilityScore,
            ["NormalConsistency"] = result.NormalConsistency,
            ["TransformMatrix"] = result.TransformModelToScene,
            ["InlierCount"] = result.InlierCount,
            ["InlierRatio"] = ratio,
            ["CorrespondenceCount"] = result.CorrespondenceCount,
            ["RmsError"] = result.RmsError,
            ["NormalRadius"] = normalRadius,
            ["FeatureRadius"] = featureRadius
        });
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        _ = GetDoubleParam(@operator, "NormalRadius", 0.03, min: 1e-6, max: 1000);
        _ = GetDoubleParam(@operator, "FeatureRadius", 0.08, min: 1e-6, max: 1000);
        _ = GetIntParam(@operator, "NumSamples", 120, min: 10, max: 5000);
        _ = GetIntParam(@operator, "ModelRefStride", 3, min: 1, max: 50);
        _ = GetIntParam(@operator, "Seed", 123, min: -1, max: int.MaxValue);
        _ = GetIntParam(@operator, "RansacIterations", 800, min: 50, max: 100000);
        _ = GetDoubleParam(@operator, "InlierThreshold", 0.005, min: 1e-6, max: 1000);
        _ = GetIntParam(@operator, "MinInliers", 80, min: 3, max: 1_000_000);
        _ = GetDoubleParam(@operator, "DistanceStep", 0.01, min: 1e-6, max: 1000);
        _ = GetDoubleParam(@operator, "AngleStepDeg", 5.0, min: 0.1, max: 90.0);
        return ValidationResult.Valid();
    }
}
