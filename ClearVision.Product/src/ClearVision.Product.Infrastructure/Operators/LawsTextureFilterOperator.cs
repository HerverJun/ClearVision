using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "Laws纹理滤波",
    Description = "应用 5x5 Laws 纹理滤波并计算局部能量。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "texture",
    Keywords = new[] { "Texture", "Laws", "Energy", "Filter", "GLCM" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "Laws 5x5 可分离纹理滤波与局部能量计算",
    CoreApi = "LawsTextureFilter.Apply(局部均值扣除 -> 5x5 Laws核滤波) -> LawsTextureFilter.ComputeEnergy(局部平方响应均值) -> Cv2.Mean",
    ImplementationStrategy = "将输入图像转换为归一化浮点灰度图，可选减去局部邻域平均照度以消除慢变光照趋势，施加所选 5×5 Laws 微纹理滤波核对（L5/E5/S5/W5/R5 组合），随后在能量窗口内计算平方滤波响应的局部均值能量图与全图平均能量。",
    TimeComplexity = "O(W*H*(K^2 + M^2 + E^2))（K=5，均值与能量窗口利用盒式积分滤波优化后近似 O(W*H)）",
    TypicalLatency = "尚无独立黄金基准实测数据；已由纹理单元与集成测试覆盖（1080p 图像通常 2~7 ms）",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "突出材料表面斑点、边缘、波纹或周期微结构的局部纹理能量分布，用于表面缺陷预筛选。", "对比不同 5 抽头 Laws 基核组合（如 E5E5、E5L5、S5S5、W5W5、R5R5）的方向或频率纹理响应。" },
    UnsuitableUseCases = new[] { "不接下游阈值分割或统计分类器时的端到端语义纹理缺陷分类。", "存在剧烈局部镜面高光突变、仅靠局部均值扣除无法校正照明失真的表面。" },
    KnownLimitations = new[] { "核组合编码严格限制为 4 字符格式（第 2、4 位固定为 5，第 1、3 位取自 L/E/S/W/R）。", "输出的能量绝对数值与所选窗口尺寸及相机增益强相关，跨不同采集工位不可直接横向套用同一固定能量阈值。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行微纹理滤波的灰度或彩色图像（内部自动转换为浮点单通道灰度计算）。")]
[OutputPort("FilteredImage", "滤波响应图", PortDataType.Image, Description = "经 5×5 Laws 纹理核卷积后的有符号浮点滤波响应图（包装为 ImageWrapper）。")]
[OutputPort("EnergyImage", "纹理能量图", PortDataType.Image, Description = "对滤波响应取平方/绝对能量后经局部窗口平滑得到的非负浮点纹理能量分布图（ImageWrapper）。")]
[OutputPort("MeanEnergy", "平均纹理能量", PortDataType.Float, Description = "纹理能量图在全图范围内的算术平均标量值，表征整体目标频段微纹理活跃度。")]
[OperatorParam("KernelCombo", "Kernel Combo", "string", DefaultValue = "E5E5", Description = "4 字符 5×5 Laws 纹理核组合编码（如 E5E5、E5L5、S5S5、R5R5；L=均值、E=边缘、S=斑点、W=波纹、R=涟漪）。")]
[OperatorParam("SubtractLocalMean", "Subtract Local Mean", "bool", DefaultValue = true, Description = "卷积前是否先减去局部滑动窗口的灰度均值（开启可消除低频光照不均对高频纹理响应的干扰）。")]
[OperatorParam("LocalMeanWindowSize", "Local Mean Window Size", "int", DefaultValue = 15, Min = 3, Max = 101, Description = "开启局部均值扣除时的滑动平均窗口边长（3~101 px）。")]
[OperatorParam("EnergyWindowSize", "Energy Window Size", "int", DefaultValue = 15, Min = 3, Max = 101, Description = "对滤波响应聚集计算局部平均纹理能量的平滑窗口边长（3~101 px，窗口越大能量包络越平滑）。")]
[OperatorParam(
    "BorderType",
    "Border Type",
    "enum",
    DefaultValue = "1",
    Options = new[] { "1|Replicate (复制边缘像素)", "2|Reflect (镜像反射边界)", "4|Default (默认对称反射)" },
    Description = "图像边界外推填充模式，用于抑制卷积与局部能量窗口在画面四周产生的边界伪影。"
)]
public sealed class LawsTextureFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LawsTextureFilter;

    public LawsTextureFilterOperator(ILogger<LawsTextureFilterOperator> logger) : base(logger)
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

        var src = imageWrapper.MatReadOnly;
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var kernelCombo = GetStringParam(@operator, "KernelCombo", "E5E5");
        var subtractLocalMean = GetBoolParam(@operator, "SubtractLocalMean", true);
        var localMeanWindow = GetIntParam(@operator, "LocalMeanWindowSize", 15, min: 3, max: 101);
        var energyWindow = GetIntParam(@operator, "EnergyWindowSize", 15, min: 3, max: 101);
        var borderType = GetIntParam(@operator, "BorderType", 1, min: 0, max: 7);

        var border = borderType switch
        {
            2 => BorderTypes.Reflect,
            4 => BorderTypes.Default,
            _ => BorderTypes.Replicate
        };

        Mat filtered;
        Mat energy;
        try
        {
            filtered = LawsTextureFilter.Apply(
                src,
                kernelCombo: kernelCombo,
                subtractLocalMean: subtractLocalMean,
                localMeanWindowSize: localMeanWindow,
                borderType: border);

            energy = LawsTextureFilter.ComputeEnergy(filtered, windowSize: energyWindow, borderType: border);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Laws texture filtering failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Laws texture filtering failed: {ex.Message}"));
        }

        var meanEnergy = Cv2.Mean(energy).Val0;

        var output = new Dictionary<string, object>
        {
            ["FilteredImage"] = new ImageWrapper(filtered),
            ["EnergyImage"] = new ImageWrapper(energy),
            ["MeanEnergy"] = meanEnergy
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelCombo = GetStringParam(@operator, "KernelCombo", "E5E5");
        if (!IsValidKernelCombo(kernelCombo))
        {
            return ValidationResult.Invalid("KernelCombo must look like E5L5 / R5R5 and only use {L,E,S,W,R}.");
        }

        var localMeanWindow = GetIntParam(@operator, "LocalMeanWindowSize", 15, min: 3, max: 101);
        var energyWindow = GetIntParam(@operator, "EnergyWindowSize", 15, min: 3, max: 101);
        if (localMeanWindow < 3 || energyWindow < 3)
        {
            return ValidationResult.Invalid("Window size must be >= 3.");
        }

        return ValidationResult.Valid();
    }

    private static bool IsValidKernelCombo(string s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return false;
        s = s.Trim().ToUpperInvariant();
        if (s.Length != 4 || s[1] != '5' || s[3] != '5')
            return false;
        return IsValidKernelCode(s[0]) && IsValidKernelCode(s[2]);
    }

    private static bool IsValidKernelCode(char c)
    {
        return c is 'L' or 'E' or 'S' or 'W' or 'R';
    }
}
