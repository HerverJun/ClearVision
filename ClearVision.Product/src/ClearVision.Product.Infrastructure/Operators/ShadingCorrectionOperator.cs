// ShadingCorrectionOperator.cs
// 光照校正算子
// 对不均匀光照造成的阴影进行补偿校正（支持白板平场、高斯模型、顶帽、鲁棒多项式曲面与降采样形态学背景包络）
using System.Globalization;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "光照校正",
    Description = "通过白板平场、鲁棒 2D 多项式照度曲面、降采样形态学背景包络或高斯/顶帽模型校正光照不均与镜头暗角。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "shading",
    Keywords = new[] { "shading", "flat field", "illumination", "background", "polynomial", "vignetting" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多模型平场照度补偿与阴影暗角校正",
    CoreApi = "ShadingCorrectionEngine.FitRobustPolynomialBackground / ShadingCorrectionEngine.ApplySafeFlatFieldDivision / Cv2.GaussianBlur / Cv2.MorphologyEx",
    ImplementationStrategy = "单通道直接处理，三通道按 ColorMode 在 YUV 亮度通道（LumaOnly）或逐通道（PerChannel）估计背景照度场（支持外部白板背景、大核高斯、最高 64 维网格 6 轮迭代鲁棒 2/3 阶多项式曲面、降采样形态学开/闭包络及形态学顶帽），除顶帽外统一在 32F/64F 浮点域执行扣除暗偏置与最大增益限幅的安全平场除法并还原位深。",
    TimeComplexity = "平场/多项式曲面展开约 O(W×H×C)，降采样形态学约 O((W/D)×(H/D)×(K/D)² + W×H)，大核高斯约 O(W×H×K)",
    TypicalLatency = "PolynomialSurface（64 维网格拟合）与带 DownsampleFactor 的 MorphologicalBackground 在百万像素图像上通常仅需数毫秒至十余毫秒；大核原分辨率高斯/顶帽随 KernelSize 增大而升高",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "广角镜头四周暗角（Vignetting）、单侧斜射光源渐变阴影或线阵相机横向照度衰减的平场均匀化补偿", "无参考白板图时在含局部缺陷或字符的工作图上直接通过鲁棒多项式曲面或降采样形态学包络拟合并消除低频背景起伏" },
    UnsuitableUseCases = new[] { "前景目标占据画面绝大部分面积且无足够真实背景区域可供采样时的无参考单图背景估计（应改用预先采集的标准白板走 DivideByBackground 模式）", "镜面金属局部强烈过曝饱和区域（像素已截断到满量程，平场除法无法恢复丢失的高光纹理细节）" },
    KnownLimitations = new[] { "仅支持 1 通道或 3 通道图像（CV_8U/CV_16U/CV_32F/CV_64F 且拒绝 NaN/Infinity），其中双精度三通道 CV_64FC3 不支持 LumaOnly 模式（需改用 PerChannel）", "Background 输入端口仅在 Method=DivideByBackground 时必填且要求分辨率与位深严格一致；在其他 4 种自估计模式下若连接传入了 Background 图像会直接报错拒绝" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(ShadingCorrectionEngine))]
[OperatorImageContractProvider(typeof(ShadingCorrectionExactImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待补偿光照不均与暗角的输入图像，支持 CV_8U、CV_16U、CV_32F 或 CV_64F 位深的 1 通道或 3 通道图像（拒绝 NaN/Infinity；CV_64FC3 仅支持 PerChannel）。")]
[InputPort("Background", "背景图像", PortDataType.Image, IsRequired = false, Description = "仅在 Method 为 DivideByBackground 时必填的参考白板/平场背景图（尺寸与位深须与输入图像一致，3 通道输入可配 1 或 3 通道背景）；其他模式下严禁传入。")]
[OutputPort("Image", "校正图像", PortDataType.Image, Description = "完成照度均匀化或顶帽背景扣除后的输出图像，保留输入图像的分辨率、通道数与数值位深。")]
[OperatorParam("Method", "Method", "enum", Description = "背景照度建模与校正方法：支持外部白板平场除法、大核高斯背景、形态学顶帽差值、鲁棒二维多项式曲面拟合及降采样形态学背景包络。", DefaultValue = "GaussianModel", Options = new[]
{
    "DivideByBackground|背景平场除法",
    "GaussianModel|高斯背景模型",
    "MorphologicalTopHat|形态学顶帽",
    "PolynomialSurface|鲁棒多项式曲面",
    "MorphologicalBackground|降采样形态学背景"
})]
[OperatorParam("KernelSize", "Kernel Size", "int", Description = "高斯模型、形态学顶帽或形态学背景在原图尺度下的背景窗口尺寸（单位 px，范围 3~501，偶数自动加 1 转为奇数），应大于待保留前景目标宽度。", DefaultValue = 51, Min = 3, Max = 501)]
[OperatorParam("ColorMode", "Color Mode", "enum", Description = "三通道彩色图像校正策略：LumaOnly 仅转换至 YUV 对亮度通道校正以保持色调，PerChannel 对 BGR 三通道分别独立校正（可同时校正光源色温梯度）。", DefaultValue = "LumaOnly", Options = new[] { "LumaOnly|仅亮度通道", "PerChannel|逐通道独立处理" })]
[OperatorParam("PolynomialOrder", "Polynomial Order", "enum", Description = "仅鲁棒多项式曲面模式生效的二维照度曲面阶数：2 阶适合对称镜头暗角与线性渐变，3 阶适合含拐点的非对称复杂照明分布。", DefaultValue = "2", Options = new[] { "2|2阶曲面", "3|3阶曲面" })]
[OperatorParam("ForegroundPolarity", "Foreground Polarity", "enum", Description = "仅鲁棒多项式曲面与形态学背景生效的前景目标极性先验，用于在拟合时抑制暗目标（闭运算/非对称权重）、亮目标（开运算）或自动判断。", DefaultValue = "DarkForeground", Options = new[]
{
    "DarkForeground|暗目标(亮背景)",
    "BrightForeground|亮目标(暗背景)",
    "Auto|自动双侧"
})]
[OperatorParam("MaxGain", "Max Gain", "double", Description = "非顶帽模式平场除法允许的最大像素放大增益上限（单位 倍，范围 1.0~20.0），防止极暗阴影区补偿过度导致噪声失控。", DefaultValue = 4.0, Min = 1.0, Max = 20.0)]
[OperatorParam("DarkOffset", "Dark Offset", "double", Description = "非顶帽模式平场除法中从源像素和背景像素同步扣除的暗场基底偏置值（范围 0~65535.0，对应无光暗电流电平）。", DefaultValue = 0.0, Min = 0.0, Max = 65535.0)]
[OperatorParam("TargetLevelMode", "Target Level Mode", "enum", Description = "非顶帽模式平场校正后的目标基准背景电平确定方式：可自动对齐估计背景的中位数、均值，或映射至用户指定的固定电平。", DefaultValue = "BackgroundMedian", Options = new[]
{
    "BackgroundMedian|背景中位数",
    "BackgroundMean|背景均值",
    "Fixed|固定电平"
})]
[OperatorParam("TargetLevel", "Target Level", "double", Description = "当 TargetLevelMode 为 Fixed 时平场校正映射的目标背景亮度值（范围 0.000001~65535.0，必须严格大于 DarkOffset）。", DefaultValue = 180.0, Min = 0.000001, Max = 65535.0)]
[OperatorParam("DownsampleFactor", "Downsample Factor", "int", Description = "仅降采样形态学背景模式生效的空间降采样倍率（范围 1~16，1 表示原尺寸），在缩小图上执行大核开闭包络提取以大幅降低耗时。", DefaultValue = 4, Min = 1, Max = 16)]
[OperatorParameterRule("KernelSize", DisabledWhenAny = new[] { "Method==DivideByBackground", "Method==PolynomialSurface" }, HiddenWhenAny = new[] { "Method==DivideByBackground", "Method==PolynomialSurface" }, IgnoredWhenAny = new[] { "Method==DivideByBackground", "Method==PolynomialSurface" }, ReasonCode = "SHADING_KERNEL_ONLY_FOR_LOCAL_METHODS")]
[OperatorParameterRule("PolynomialOrder", DisabledWhenAll = new[] { "Method!=PolynomialSurface" }, HiddenWhenAll = new[] { "Method!=PolynomialSurface" }, IgnoredWhenAll = new[] { "Method!=PolynomialSurface" }, ReasonCode = "SHADING_POLY_ORDER_ONLY_FOR_POLYNOMIAL")]
[OperatorParameterRule("ForegroundPolarity", DisabledWhenAll = new[] { "Method!=PolynomialSurface", "Method!=MorphologicalBackground" }, HiddenWhenAll = new[] { "Method!=PolynomialSurface", "Method!=MorphologicalBackground" }, IgnoredWhenAll = new[] { "Method!=PolynomialSurface", "Method!=MorphologicalBackground" }, ReasonCode = "SHADING_POLARITY_ONLY_FOR_ROBUST_BG")]
[OperatorParameterRule("DownsampleFactor", DisabledWhenAll = new[] { "Method!=MorphologicalBackground" }, HiddenWhenAll = new[] { "Method!=MorphologicalBackground" }, IgnoredWhenAll = new[] { "Method!=MorphologicalBackground" }, ReasonCode = "SHADING_DOWNSAMPLE_ONLY_FOR_MORPH_BG")]
[OperatorParameterRule("MaxGain", DisabledWhenAll = new[] { "Method==MorphologicalTopHat" }, HiddenWhenAll = new[] { "Method==MorphologicalTopHat" }, IgnoredWhenAll = new[] { "Method==MorphologicalTopHat" }, ReasonCode = "SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT")]
[OperatorParameterRule("DarkOffset", DisabledWhenAll = new[] { "Method==MorphologicalTopHat" }, HiddenWhenAll = new[] { "Method==MorphologicalTopHat" }, IgnoredWhenAll = new[] { "Method==MorphologicalTopHat" }, ReasonCode = "SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT")]
[OperatorParameterRule("TargetLevelMode", DisabledWhenAll = new[] { "Method==MorphologicalTopHat" }, HiddenWhenAll = new[] { "Method==MorphologicalTopHat" }, IgnoredWhenAll = new[] { "Method==MorphologicalTopHat" }, ReasonCode = "SHADING_FLATFIELD_PARAMS_IGNORED_IN_TOPHAT")]
[OperatorParameterRule("TargetLevel", DisabledWhenAny = new[] { "Method==MorphologicalTopHat", "TargetLevelMode!=Fixed" }, HiddenWhenAny = new[] { "Method==MorphologicalTopHat", "TargetLevelMode!=Fixed" }, IgnoredWhenAny = new[] { "Method==MorphologicalTopHat", "TargetLevelMode!=Fixed" }, ReasonCode = "SHADING_TARGET_LEVEL_ONLY_FOR_FIXED_MODE")]
public class ShadingCorrectionOperator : OperatorBase
{
    private const int PolynomialGridMaxDim = 64;
    private const int PolynomialMaxIterations = 6;

    private static readonly string[] ValidMethods =
    [
        "DivideByBackground",
        "GaussianModel",
        "MorphologicalTopHat",
        "PolynomialSurface",
        "MorphologicalBackground"
    ];

    private static readonly string[] ValidColorModes = ["LumaOnly", "PerChannel"];
    private static readonly string[] ValidPolarities = ["DarkForeground", "BrightForeground", "Auto"];
    private static readonly string[] ValidTargetLevelModes = ["BackgroundMedian", "BackgroundMean", "Fixed"];

    public override OperatorType OperatorType => OperatorType.ShadingCorrection;

    public ShadingCorrectionOperator(ILogger<ShadingCorrectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        if (!TryParseParameters(@operator, out var config, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        if (src.Channels() != 1 && src.Channels() != 3)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Only 1-channel and 3-channel images are supported"));
        }

        if (src.Channels() == 3 &&
            src.Depth() == MatType.CV_64F &&
            config.ColorMode.Equals("LumaOnly", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_MODE_DEPTH_UNSUPPORTED: CV_64FC3 is not supported in LumaOnly mode; use PerChannel or an admitted color depth."));
        }

        if (IsFloatingDepth(src.Depth()) && !HasOnlyFiniteValues(src))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_VALUE_NON_FINITE: Input image contains NaN or Infinity."));
        }

        var requiresBackground = config.Method.Equals("DivideByBackground", StringComparison.OrdinalIgnoreCase);
        Mat? background = null;
        var hasBackground = TryGetInputImage(inputs, "Background", out var backgroundWrapper) && backgroundWrapper != null;
        if (!requiresBackground && hasBackground)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_BACKGROUND_MODE_UNSUPPORTED: Background is not consumed when Method={config.Method}."));
        }

        if (requiresBackground)
        {
            if (!hasBackground)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "IMAGE_BACKGROUND_REQUIRED: Background input is required for DivideByBackground mode."));
            }

            background = backgroundWrapper!.GetMat();
            if (background.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("IMAGE_BACKGROUND_INVALID: Background image is empty."));
            }

            if (background.Size() != src.Size())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_BACKGROUND_SIZE_MISMATCH: Image={src.Width}x{src.Height}; Background={background.Width}x{background.Height}."));
            }

            if (background.Depth() != src.Depth())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_BACKGROUND_DEPTH_MISMATCH: Image={src.Depth()}; Background={background.Depth()}."));
            }

            if (src.Channels() == 1 && background.Channels() != 1)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_BACKGROUND_CHANNEL_MISMATCH: C1 Image requires C1 Background; received C{background.Channels()}."));
            }

            if (src.Channels() == 3 && background.Channels() is not 1 and not 3)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"IMAGE_BACKGROUND_CHANNEL_MISMATCH: C3 Image accepts C1 or C3 Background; received C{background.Channels()}."));
            }

            if (IsFloatingDepth(background.Depth()) && !HasOnlyFiniteValues(background))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "IMAGE_BACKGROUND_VALUE_NON_FINITE: Background image contains NaN or Infinity."));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        Mat? result = null;
        ShadingCorrectionStats stats;
        try
        {
            if (src.Channels() == 1)
            {
                (result, stats) = CorrectSingleChannel(src, config, background, cancellationToken);
            }
            else if (config.ColorMode.Equals("PerChannel", StringComparison.OrdinalIgnoreCase))
            {
                (result, stats) = ApplyPerChannel(src, background, (channel, backgroundChannel) =>
                    CorrectSingleChannel(channel, config, backgroundChannel, cancellationToken), cancellationToken);
            }
            else if (config.ColorMode.Equals("LumaOnly", StringComparison.OrdinalIgnoreCase))
            {
                (result, stats) = ApplyLumaChannel(src, background, (channel, backgroundChannel) =>
                    CorrectSingleChannel(channel, config, backgroundChannel, cancellationToken), cancellationToken);
            }
            else
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Unsupported color mode"));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var output = CreateImageOutput(result, new Dictionary<string, object>
            {
                { "Method", config.Method },
                { "ColorMode", src.Channels() == 1 ? "Gray" : config.ColorMode },
                { "Channels", result.Channels() },
                { "BackgroundMin", stats.BackgroundMin },
                { "BackgroundMax", stats.BackgroundMax },
                { "BackgroundMean", stats.BackgroundMean },
                { "AppliedTargetLevel", stats.AppliedTargetLevel },
                { "ClampedPixelRatio", stats.ClampedPixelRatio }
            });
            result = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            result?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private static bool TryParseParameters(Operator @operator, out ResolvedConfig config, out string error)
    {
        config = default;
        error = string.Empty;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryGetOptionToken(@operator, "Method", "GaussianModel", out var rawMethod))
        {
            error = "Method must be DivideByBackground, GaussianModel, MorphologicalTopHat, PolynomialSurface or MorphologicalBackground";
            return false;
        }

        var method = ValidMethods.FirstOrDefault(m => m.Equals(rawMethod, StringComparison.OrdinalIgnoreCase));
        if (method == null)
        {
            error = "Method must be DivideByBackground, GaussianModel, MorphologicalTopHat, PolynomialSurface or MorphologicalBackground";
            return false;
        }

        if (!TryGetOptionToken(@operator, "ColorMode", "LumaOnly", out var rawColorMode))
        {
            error = "ColorMode must be LumaOnly or PerChannel";
            return false;
        }

        var colorMode = ValidColorModes.FirstOrDefault(c => c.Equals(rawColorMode, StringComparison.OrdinalIgnoreCase));
        if (colorMode == null)
        {
            error = "ColorMode must be LumaOnly or PerChannel";
            return false;
        }

        var isTopHat = method.Equals("MorphologicalTopHat", StringComparison.OrdinalIgnoreCase);
        var isPolynomial = method.Equals("PolynomialSurface", StringComparison.OrdinalIgnoreCase);
        var isMorphBg = method.Equals("MorphologicalBackground", StringComparison.OrdinalIgnoreCase);
        var usesKernel = !method.Equals("DivideByBackground", StringComparison.OrdinalIgnoreCase) && !isPolynomial;

        var kernel = 51;
        if (usesKernel)
        {
            if (!TryParseStrictInt(@operator, "KernelSize", 51, out kernel) || kernel < 3 || kernel > 501)
            {
                error = "KernelSize must be between 3 and 501";
                return false;
            }
        }

        var polyOrder = 2;
        if (isPolynomial)
        {
            if (!TryParsePolynomialOrder(@operator, out polyOrder) || (polyOrder != 2 && polyOrder != 3))
            {
                error = "PolynomialOrder must be 2 or 3";
                return false;
            }
        }

        var polarity = ShadingForegroundPolarity.DarkForeground;
        if (isPolynomial || isMorphBg)
        {
            if (!TryGetOptionToken(@operator, "ForegroundPolarity", "DarkForeground", out var rawPolarity))
            {
                error = "ForegroundPolarity must be DarkForeground, BrightForeground or Auto";
                return false;
            }

            var polarityName = ValidPolarities.FirstOrDefault(p => p.Equals(rawPolarity, StringComparison.OrdinalIgnoreCase));
            if (polarityName == null)
            {
                error = "ForegroundPolarity must be DarkForeground, BrightForeground or Auto";
                return false;
            }

            polarity = polarityName switch
            {
                "BrightForeground" => ShadingForegroundPolarity.BrightForeground,
                "Auto" => ShadingForegroundPolarity.Auto,
                _ => ShadingForegroundPolarity.DarkForeground
            };
        }

        var downsampleFactor = 4;
        if (isMorphBg)
        {
            if (!TryParseStrictInt(@operator, "DownsampleFactor", 4, out downsampleFactor) || downsampleFactor < 1 || downsampleFactor > 16)
            {
                error = "DownsampleFactor must be between 1 and 16";
                return false;
            }
        }

        var maxGain = 4.0;
        var darkOffset = 0.0;
        var targetLevelMode = ShadingTargetLevelMode.BackgroundMedian;
        var targetLevel = 180.0;

        if (!isTopHat)
        {
            if (!TryParseStrictFiniteDouble(@operator, "MaxGain", 4.0, out maxGain) || maxGain < 1.0 || maxGain > 20.0)
            {
                error = "MaxGain must be a finite number between 1.0 and 20.0";
                return false;
            }

            if (!TryParseStrictFiniteDouble(@operator, "DarkOffset", 0.0, out darkOffset) || darkOffset < 0.0 || darkOffset > 65535.0)
            {
                error = "DarkOffset must be a finite number between 0.0 and 65535.0";
                return false;
            }

            if (!TryGetOptionToken(@operator, "TargetLevelMode", "BackgroundMedian", out var rawTargetMode))
            {
                error = "TargetLevelMode must be BackgroundMedian, BackgroundMean or Fixed";
                return false;
            }

            var targetModeName = ValidTargetLevelModes.FirstOrDefault(m => m.Equals(rawTargetMode, StringComparison.OrdinalIgnoreCase));
            if (targetModeName == null)
            {
                error = "TargetLevelMode must be BackgroundMedian, BackgroundMean or Fixed";
                return false;
            }

            targetLevelMode = targetModeName switch
            {
                "BackgroundMean" => ShadingTargetLevelMode.BackgroundMean,
                "Fixed" => ShadingTargetLevelMode.Fixed,
                _ => ShadingTargetLevelMode.BackgroundMedian
            };

            if (targetLevelMode == ShadingTargetLevelMode.Fixed)
            {
                if (!TryParseStrictFiniteDouble(@operator, "TargetLevel", 180.0, out targetLevel) ||
                    targetLevel < 0.000001 ||
                    targetLevel > 65535.0)
                {
                    error = "TargetLevel must be a finite number between 0.000001 and 65535.0";
                    return false;
                }

                if (targetLevel <= darkOffset)
                {
                    error = "TargetLevel must be greater than DarkOffset when TargetLevelMode is Fixed";
                    return false;
                }
            }
        }

        config = new ResolvedConfig(
            method,
            ToOdd(kernel),
            colorMode,
            polyOrder,
            polarity,
            new ShadingFlatFieldOptions(maxGain, darkOffset, targetLevelMode, targetLevel),
            downsampleFactor);
        return true;
    }

    private static bool IsFloatingDepth(int depth) => depth == MatType.CV_32F || depth == MatType.CV_64F;

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(param.Name))
            {
                continue;
            }

            if (!seen.Add(param.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{param.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetOptionToken(Operator @operator, string name, string defaultValue, out string token)
    {
        var rawText = GetRawString(@operator, name, defaultValue);
        return TryExtractOptionToken(rawText, out token);
    }

    private static bool TryExtractOptionToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var candidate = trimmed[..pipeIdx].Trim();
        var label = trimmed[(pipeIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(label))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    private static bool TryParsePolynomialOrder(Operator @operator, out int polyOrder)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals("PolynomialOrder", StringComparison.OrdinalIgnoreCase));
        var raw = param?.GetValue();
        if (raw == null)
        {
            polyOrder = 2;
            return true;
        }

        if (raw is int i)
        {
            polyOrder = i;
            return true;
        }

        if (raw is long l && l >= int.MinValue && l <= int.MaxValue)
        {
            polyOrder = (int)l;
            return true;
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            polyOrder = 2;
            return true;
        }

        if (!TryExtractOptionToken(text, out var token))
        {
            polyOrder = 0;
            return false;
        }

        return int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out polyOrder);
    }

    private static string GetRawString(Operator @operator, string name, string defaultValue)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var raw = param?.GetValue();
        if (raw == null)
        {
            return defaultValue;
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        return string.IsNullOrEmpty(text) ? defaultValue : text;
    }

    private static bool TryParseStrictInt(Operator @operator, string name, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var raw = param?.GetValue();
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        if (raw is int i)
        {
            value = i;
            return true;
        }

        if (raw is long l && l >= int.MinValue && l <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            value = defaultValue;
            return true;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseStrictFiniteDouble(Operator @operator, string name, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var raw = param?.GetValue();
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        if (raw is double d)
        {
            value = d;
            return double.IsFinite(d);
        }

        if (raw is float f)
        {
            value = f;
            return float.IsFinite(f);
        }

        if (raw is int i)
        {
            value = i;
            return true;
        }

        if (raw is long l)
        {
            value = l;
            return true;
        }

        if (raw is decimal dec)
        {
            value = (double)dec;
            return double.IsFinite(value);
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            value = defaultValue;
            return true;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectSingleChannel(
        Mat src,
        ResolvedConfig config,
        Mat? background,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return config.Method.ToLowerInvariant() switch
        {
            "dividebybackground" when background != null => CorrectByBackground(src, background, config.FlatFieldOptions, cancellationToken),
            "dividebybackground" => throw new InvalidOperationException("Background input is required for DivideByBackground mode"),
            "gaussianmodel" => CorrectByGaussianModel(src, config.KernelSize, config.FlatFieldOptions, cancellationToken),
            "morphologicaltophat" => CorrectByTopHat(src, config.KernelSize, cancellationToken),
            "polynomialsurface" => CorrectByPolynomialSurface(src, config, cancellationToken),
            "morphologicalbackground" => CorrectByMorphologicalBackground(src, config, cancellationToken),
            _ => throw new InvalidOperationException("Unsupported shading correction method")
        };
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectByBackground(
        Mat gray,
        Mat background,
        ShadingFlatFieldOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var extractedBackground = background.Channels() == 1 ? null : ExtractGray(background);
        var backgroundChannel = extractedBackground ?? background;
        return DivideByIlluminationModel(gray, backgroundChannel, options);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) ApplyPerChannel(
        Mat src,
        Mat? background,
        Func<Mat, Mat?, (Mat Result, ShadingCorrectionStats Stats)> processor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Cv2.Split(src, out var srcChannels);
        Mat[]? backgroundChannels = null;
        Mat? sharedBackground = null;
        Mat? result = null;
        var processed = new Mat[srcChannels.Length];
        var channelStats = new ShadingCorrectionStats[srcChannels.Length];

        try
        {
            if (background != null)
            {
                if (background.Channels() == src.Channels())
                {
                    Cv2.Split(background, out backgroundChannels);
                }
                else if (background.Channels() == 1)
                {
                    sharedBackground = CreateSharedImageHeader(background);
                }
                else
                {
                    throw new InvalidOperationException("Background must be grayscale or match the input channel count for PerChannel mode");
                }
            }

            for (var i = 0; i < srcChannels.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backgroundChannel = backgroundChannels != null ? backgroundChannels[i] : sharedBackground;
                (processed[i], channelStats[i]) = processor(srcChannels[i], backgroundChannel);
            }

            cancellationToken.ThrowIfCancellationRequested();
            result = new Mat();
            Cv2.Merge(processed, result);
            var output = result;
            result = null;
            return (output, AggregateStats(channelStats));
        }
        finally
        {
            result?.Dispose();

            foreach (var channel in srcChannels)
            {
                channel.Dispose();
            }

            if (backgroundChannels != null)
            {
                foreach (var channel in backgroundChannels)
                {
                    channel.Dispose();
                }
            }

            sharedBackground?.Dispose();

            foreach (var channel in processed)
            {
                channel?.Dispose();
            }
        }
    }

    private static ShadingCorrectionStats AggregateStats(ShadingCorrectionStats[] stats)
    {
        if (stats.Length == 0)
        {
            return new ShadingCorrectionStats(0, 0, 0, 0, 0, 0);
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var meanSum = 0.0;
        var medianSum = 0.0;
        var targetSum = 0.0;
        var clampSum = 0.0;

        foreach (var item in stats)
        {
            if (item.BackgroundMin < min) min = item.BackgroundMin;
            if (item.BackgroundMax > max) max = item.BackgroundMax;
            meanSum += item.BackgroundMean;
            medianSum += item.BackgroundMedian;
            targetSum += item.AppliedTargetLevel;
            clampSum += item.ClampedPixelRatio;
        }

        var n = stats.Length;
        return new ShadingCorrectionStats(min, max, meanSum / n, medianSum / n, targetSum / n, clampSum / n);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) ApplyLumaChannel(
        Mat src,
        Mat? background,
        Func<Mat, Mat?, (Mat Result, ShadingCorrectionStats Stats)> processor,
        CancellationToken cancellationToken)
    {
        return ApplyLumaChannel(src, background, processor, allowByteFallback: true, cancellationToken);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) ApplyLumaChannel(
        Mat src,
        Mat? background,
        Func<Mat, Mat?, (Mat Result, ShadingCorrectionStats Stats)> processor,
        bool allowByteFallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var yuv = new Mat();
        Cv2.CvtColor(src, yuv, ColorConversionCodes.BGR2YUV);
        Cv2.Split(yuv, out var channels);
        Mat? backgroundLuma = background == null ? null : ExtractGray(background);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (processedLuma, stats) = processor(channels[0], backgroundLuma);
            Mat? result = null;
            try
            {
                if (processedLuma.Type() != channels[0].Type())
                {
                    if (!allowByteFallback || processedLuma.Depth() != MatType.CV_8U)
                    {
                        throw new InvalidOperationException("Luma-only shading correction requires matching channel depths before merge.");
                    }

                    // When luma processing collapses to 8-bit, re-run on an 8-bit color view so Y/U/V stay in the same contract.
                    using var byteSrc = ConvertToByteCompatibleImage(src);
                    Mat? byteBackground = null;

                    try
                    {
                        if (background != null)
                        {
                            byteBackground = ConvertToByteCompatibleImage(background);
                        }

                        return ApplyLumaChannel(byteSrc, byteBackground, processor, allowByteFallback: false, cancellationToken);
                    }
                    finally
                    {
                        byteBackground?.Dispose();
                    }
                }

                channels[0].Dispose();
                channels[0] = processedLuma;
                processedLuma = null!;

                using var merged = new Mat();
                Cv2.Merge(channels, merged);

                cancellationToken.ThrowIfCancellationRequested();
                result = new Mat();
                Cv2.CvtColor(merged, result, ColorConversionCodes.YUV2BGR);
                var output = result;
                result = null;
                return (output, stats);
            }
            finally
            {
                result?.Dispose();
                processedLuma?.Dispose();
            }
        }
        finally
        {
            backgroundLuma?.Dispose();

            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Mat ExtractGray(Mat src)
    {
        if (src.Channels() == 1)
        {
            return CreateSharedImageHeader(src);
        }

        var gray = new Mat();
        try
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            return gray;
        }
        catch
        {
            gray.Dispose();
            throw;
        }
    }

    private static Mat ConvertToByteCompatibleImage(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return CreateSharedImageHeader(src);
        }

        var converted = new Mat();
        try
        {
            var targetType = MatType.MakeType(MatType.CV_8U, src.Channels());

            switch (src.Depth())
            {
                case MatType.CV_16U:
                    src.ConvertTo(converted, targetType, 1.0 / 256.0);
                    break;
                case MatType.CV_32F:
                case MatType.CV_64F:
                    var (floatMin, floatMax) = GetGlobalMinMax(src);
                    if (floatMin >= 0d && floatMax <= 1d)
                    {
                        src.ConvertTo(converted, targetType, 255.0);
                    }
                    else if (floatMin >= 0d && floatMax <= 255d)
                    {
                        src.ConvertTo(converted, targetType);
                    }
                    else
                    {
                        ConvertToByteCompatibleImageWithRangeNormalization(src, converted, targetType, floatMin, floatMax);
                    }

                    break;
                default:
                    var (minValue, maxValue) = GetGlobalMinMax(src);
                    ConvertToByteCompatibleImageWithRangeNormalization(src, converted, targetType, minValue, maxValue);
                    break;
            }

            return converted;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }

    private static void ConvertToByteCompatibleImageWithRangeNormalization(Mat src, Mat dst, MatType targetType, double minValue, double maxValue)
    {
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            throw new InvalidOperationException("Input image contains non-finite values and cannot be converted to 8-bit color.");
        }

        if (maxValue <= minValue)
        {
            src.ConvertTo(dst, targetType, 0.0, 0.0);
            return;
        }

        var scale = 255.0 / (maxValue - minValue);
        var shift = -minValue * scale;
        src.ConvertTo(dst, targetType, scale, shift);
    }

    private static (double Min, double Max) GetGlobalMinMax(Mat src)
    {
        if (src.Channels() == 1)
        {
            Cv2.MinMaxLoc(src, out double minValue, out double maxValue);
            return (minValue, maxValue);
        }

        Cv2.Split(src, out var channels);
        try
        {
            var minValue = double.PositiveInfinity;
            var maxValue = double.NegativeInfinity;

            foreach (var channel in channels)
            {
                Cv2.MinMaxLoc(channel, out double channelMin, out double channelMax);
                minValue = Math.Min(minValue, channelMin);
                maxValue = Math.Max(maxValue, channelMax);
            }

            return (minValue, maxValue);
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectByGaussianModel(
        Mat gray,
        int kernelSize,
        ShadingFlatFieldOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var background = new Mat();
        Cv2.GaussianBlur(gray, background, new Size(kernelSize, kernelSize), 0);
        cancellationToken.ThrowIfCancellationRequested();
        return DivideByIlluminationModel(gray, background, options);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectByPolynomialSurface(
        Mat gray,
        ResolvedConfig config,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (gridW, gridH) = ShadingCorrectionEngine.ComputePolynomialGridSize(gray.Width, gray.Height, PolynomialGridMaxDim);
        var polyOptions = new ShadingPolynomialOptions(config.PolynomialOrder, config.ForegroundPolarity, PolynomialMaxIterations);

        if (gray.Depth() == MatType.CV_64F)
        {
            using var small64 = new Mat();
            if (gridW == gray.Width && gridH == gray.Height)
            {
                gray.CopyTo(small64);
            }
            else
            {
                Cv2.Resize(gray, small64, new Size(gridW, gridH), 0, 0, InterpolationFlags.Area);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var fit64 = ShadingCorrectionEngine.FitRobustPolynomialBackground(
                CopyMatToDoubleArray(small64),
                gridW,
                gridH,
                polyOptions);

            cancellationToken.ThrowIfCancellationRequested();
            var srcBuf64 = CopyMatToDoubleArray(gray);
            var bgBuf64 = new double[srcBuf64.Length];
            var dstBuf64 = new double[srcBuf64.Length];
            ShadingCorrectionEngine.EvaluatePolynomialSurface(fit64, gray.Width, gray.Height, bgBuf64);
            var stats64 = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcBuf64, bgBuf64, dstBuf64, config.FlatFieldOptions);
            return (CopyDoubleArrayToMat(dstBuf64, gray.Rows, gray.Cols), stats64);
        }

        using var src32 = new Mat();
        gray.ConvertTo(src32, MatType.CV_32FC1);

        using var small32 = new Mat();
        if (gridW == src32.Width && gridH == src32.Height)
        {
            src32.CopyTo(small32);
        }
        else
        {
            Cv2.Resize(src32, small32, new Size(gridW, gridH), 0, 0, InterpolationFlags.Area);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fit32 = ShadingCorrectionEngine.FitRobustPolynomialBackground(
            CopyMatToFloatArray(small32),
            gridW,
            gridH,
            polyOptions);

        cancellationToken.ThrowIfCancellationRequested();
        var srcBuf32 = CopyMatToFloatArray(src32);
        var bgBuf32 = new float[srcBuf32.Length];
        var dstBuf32 = new float[srcBuf32.Length];
        ShadingCorrectionEngine.EvaluatePolynomialSurface(fit32, src32.Width, src32.Height, bgBuf32);
        var stats32 = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcBuf32, bgBuf32, dstBuf32, config.FlatFieldOptions);
        using var corrected32 = CopyFloatArrayToMat(dstBuf32, src32.Rows, src32.Cols);
        return (ConvertBackToSourceDepth(corrected32, gray), stats32);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectByMorphologicalBackground(
        Mat gray,
        ResolvedConfig config,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (scaledW, scaledH, scaledKernelW, scaledKernelH, smoothKernelW, smoothKernelH) = ShadingCorrectionEngine.ComputeMorphologyDownsample(
            gray.Width,
            gray.Height,
            config.KernelSize,
            config.DownsampleFactor);

        var workingType = gray.Depth() == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        using var working = new Mat();
        if (gray.Type() == workingType)
        {
            gray.CopyTo(working);
        }
        else
        {
            gray.ConvertTo(working, workingType);
        }

        using var small = new Mat();
        if (scaledW == working.Width && scaledH == working.Height)
        {
            working.CopyTo(small);
        }
        else
        {
            Cv2.Resize(working, small, new Size(scaledW, scaledH), 0, 0, InterpolationFlags.Area);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var morphType = ResolveMorphologyType(small, config.ForegroundPolarity);
        using var se = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(scaledKernelW, scaledKernelH));
        using var bgSmall = new Mat();
        Cv2.MorphologyEx(small, bgSmall, morphType, se);
        Cv2.GaussianBlur(bgSmall, bgSmall, new Size(smoothKernelW, smoothKernelH), 0);

        cancellationToken.ThrowIfCancellationRequested();
        using var bgFull = new Mat();
        if (scaledW == working.Width && scaledH == working.Height)
        {
            bgSmall.CopyTo(bgFull);
        }
        else
        {
            Cv2.Resize(bgSmall, bgFull, working.Size(), 0, 0, InterpolationFlags.Linear);
        }

        if (gray.Depth() == MatType.CV_64F)
        {
            return DivideDoubleMatrices(working, bgFull, config.FlatFieldOptions);
        }

        return DivideFloatMatrices(working, bgFull, gray, config.FlatFieldOptions);
    }

    private static MorphTypes ResolveMorphologyType(Mat smallWorking, ShadingForegroundPolarity polarity)
    {
        if (polarity == ShadingForegroundPolarity.DarkForeground)
        {
            return MorphTypes.Close;
        }

        if (polarity == ShadingForegroundPolarity.BrightForeground)
        {
            return MorphTypes.Open;
        }

        // Auto：通过中位数与均值的偏度判断背景主导侧（中位数 >= 均值说明亮背景+暗目标，选用 Close）
        var stats = smallWorking.Depth() == MatType.CV_64F
            ? ShadingCorrectionEngine.ComputeBasicStats(CopyMatToDoubleArray(smallWorking))
            : ShadingCorrectionEngine.ComputeBasicStats(CopyMatToFloatArray(smallWorking));
        return stats.BackgroundMedian >= stats.BackgroundMean ? MorphTypes.Close : MorphTypes.Open;
    }

    private static (Mat Result, ShadingCorrectionStats Stats) DivideByIlluminationModel(
        Mat gray,
        Mat background,
        ShadingFlatFieldOptions options)
    {
        if (gray.Depth() == MatType.CV_64F)
        {
            using var src64 = gray.Type() == MatType.CV_64FC1 ? CreateSharedImageHeader(gray) : ConvertSingleChannel(gray, MatType.CV_64FC1);
            using var bg64 = background.Type() == MatType.CV_64FC1 ? CreateSharedImageHeader(background) : ConvertSingleChannel(background, MatType.CV_64FC1);
            return DivideDoubleMatrices(src64, bg64, options);
        }

        using var src32 = new Mat();
        using var bg32 = new Mat();
        gray.ConvertTo(src32, MatType.CV_32FC1);
        background.ConvertTo(bg32, MatType.CV_32FC1);
        return DivideFloatMatrices(src32, bg32, gray, options);
    }

    private static Mat ConvertSingleChannel(Mat src, MatType targetType)
    {
        var converted = new Mat();
        try
        {
            src.ConvertTo(converted, targetType);
            return converted;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }

    private static (Mat Result, ShadingCorrectionStats Stats) DivideFloatMatrices(
        Mat src32,
        Mat bg32,
        Mat reference,
        ShadingFlatFieldOptions options)
    {
        var srcBuf = CopyMatToFloatArray(src32);
        var bgBuf = CopyMatToFloatArray(bg32);
        var dstBuf = new float[srcBuf.Length];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcBuf, bgBuf, dstBuf, options);
        using var corrected32 = CopyFloatArrayToMat(dstBuf, src32.Rows, src32.Cols);
        return (ConvertBackToSourceDepth(corrected32, reference), stats);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) DivideDoubleMatrices(
        Mat src64,
        Mat bg64,
        ShadingFlatFieldOptions options)
    {
        var srcBuf = CopyMatToDoubleArray(src64);
        var bgBuf = CopyMatToDoubleArray(bg64);
        var dstBuf = new double[srcBuf.Length];

        var stats = ShadingCorrectionEngine.ApplySafeFlatFieldDivision(srcBuf, bgBuf, dstBuf, options);
        return (CopyDoubleArrayToMat(dstBuf, src64.Rows, src64.Cols), stats);
    }

    private static (Mat Result, ShadingCorrectionStats Stats) CorrectByTopHat(
        Mat gray,
        int kernelSize,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(kernelSize, kernelSize));
        using var background = new Mat();
        Cv2.MorphologyEx(gray, background, MorphTypes.Open, kernel);

        cancellationToken.ThrowIfCancellationRequested();
        Mat? result = new Mat();
        try
        {
            Cv2.Subtract(gray, background, result);

            ShadingCorrectionStats stats;
            if (gray.Depth() == MatType.CV_64F)
            {
                stats = ShadingCorrectionEngine.ComputeBasicStats(CopyMatToDoubleArray(background));
            }
            else
            {
                using var bg32 = new Mat();
                background.ConvertTo(bg32, MatType.CV_32FC1);
                stats = ShadingCorrectionEngine.ComputeBasicStats(CopyMatToFloatArray(bg32));
            }

            var output = result;
            result = null;
            return (output, stats);
        }
        finally
        {
            result?.Dispose();
        }
    }

    private static bool HasOnlyFiniteValues(Mat mat)
    {
        if (mat.Depth() == MatType.CV_32F)
        {
            foreach (var value in CopyMatToFloatArray(mat))
            {
                if (!float.IsFinite(value))
                {
                    return false;
                }
            }

            return true;
        }

        if (mat.Depth() == MatType.CV_64F)
        {
            foreach (var value in CopyMatToDoubleArray(mat))
            {
                if (!double.IsFinite(value))
                {
                    return false;
                }
            }

            return true;
        }

        return true;
    }

    private static float[] CopyMatToFloatArray(Mat mat32)
    {
        if (mat32.Depth() != MatType.CV_32F)
        {
            throw new InvalidOperationException($"Expected CV_32F matrix, received depth {mat32.Depth()}.");
        }

        var count = checked(mat32.Rows * mat32.Cols * mat32.Channels());
        var buffer = new float[count];
        if (count == 0)
        {
            return buffer;
        }

        if (mat32.IsContinuous())
        {
            Marshal.Copy(mat32.Data, buffer, 0, count);
            return buffer;
        }

        using var contiguous = mat32.Clone();
        Marshal.Copy(contiguous.Data, buffer, 0, count);
        return buffer;
    }

    private static double[] CopyMatToDoubleArray(Mat mat64)
    {
        if (mat64.Depth() != MatType.CV_64F)
        {
            throw new InvalidOperationException($"Expected CV_64F matrix, received depth {mat64.Depth()}.");
        }

        var count = checked(mat64.Rows * mat64.Cols * mat64.Channels());
        var buffer = new double[count];
        if (count == 0)
        {
            return buffer;
        }

        if (mat64.IsContinuous())
        {
            Marshal.Copy(mat64.Data, buffer, 0, count);
            return buffer;
        }

        using var contiguous = mat64.Clone();
        Marshal.Copy(contiguous.Data, buffer, 0, count);
        return buffer;
    }

    private static Mat CopyFloatArrayToMat(float[] buffer, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_32FC1);
        try
        {
            if (buffer.Length > 0)
            {
                Marshal.Copy(buffer, 0, mat.Data, buffer.Length);
            }

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static Mat CopyDoubleArrayToMat(double[] buffer, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_64FC1);
        try
        {
            if (buffer.Length > 0)
            {
                Marshal.Copy(buffer, 0, mat.Data, buffer.Length);
            }

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    private static int ToOdd(int value)
    {
        return value % 2 == 0 ? value + 1 : value;
    }

    private static Mat CreateSharedImageHeader(Mat src)
    {
        return new Mat(src, new Rect(0, 0, src.Width, src.Height));
    }

    private static Mat ConvertBackToSourceDepth(Mat corrected32, Mat reference)
    {
        if (reference.Depth() == MatType.CV_32F)
        {
            return corrected32.Clone();
        }

        if (reference.Depth() == MatType.CV_64F)
        {
            var result64 = new Mat();
            try
            {
                corrected32.ConvertTo(result64, MatType.CV_64FC1);
                return result64;
            }
            catch
            {
                result64.Dispose();
                throw;
            }
        }

        var (minValue, maxValue) = reference.Depth() switch
        {
            MatType.CV_8U => (0.0, 255.0),
            MatType.CV_16U => (0.0, (double)ushort.MaxValue),
            _ => (0.0, 255.0)
        };

        using var clipped = new Mat();
        Cv2.Min(corrected32, new Scalar(maxValue), clipped);
        Cv2.Max(clipped, new Scalar(minValue), clipped);

        var result = new Mat();
        try
        {
            clipped.ConvertTo(result, MatType.MakeType(reference.Depth(), 1));
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private readonly record struct ResolvedConfig(
        string Method,
        int KernelSize,
        string ColorMode,
        int PolynomialOrder,
        ShadingForegroundPolarity ForegroundPolarity,
        ShadingFlatFieldOptions FlatFieldOptions,
        int DownsampleFactor);
}
