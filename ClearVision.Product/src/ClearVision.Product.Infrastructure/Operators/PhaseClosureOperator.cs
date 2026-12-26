// PhaseClosureOperator.cs
// 相位解缠绕算子

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "相位解缠绕",
    Description = "对二维包裹相位图执行 Itoh、质量引导、洪泛或 2D DCT 最小二乘解缠绕，并输出解缠相位、残差点诊断与不连续区域。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "phase-closure",
    Keywords = new[] { "Phase", "Unwrap", "Interferometry", "Closure", "Wavelength", "Phase Closure", "相位闭合", "DCT" },
    Version = "1.0.1"
)]
[OperatorImageContractProvider(typeof(PhaseClosureImageContractProvider))]
[OperatorGenerationDependency(typeof(PhaseClosureCore))]
[OperatorGenerationDependency(typeof(PhaseClosureImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[AlgorithmInfo(
    Name = "Itoh 行列积分、质量图引导与 2D DCT 全局最小二乘二维相位解缠绕",
    CoreApi = "PhaseClosureCore(TryPrepareWrappedPhaseFromGrayscaleDoubles / CountResidues / ItohUnwrapRadians / QualityGuidedUnwrapRadians / FloodFillUnwrapRadians / DctLeastSquaresUnwrapRadians / DetectDiscontinuities / TryQuantizeToDisplayBytes) + Cv2.CheckRange / Cv2.ApplyColorMap",
    ImplementationStrategy = "前置拦截浮点 NaN/±Infinity 并校验 PhaseImage 与可选 QualityMap 契约位深（8U/16U/32F/64F × C1/C3）及分辨率严格一致，将输入归一化并折叠至 (-π, π] 包裹相位图，统计 2x2 闭合环路缠绕相位梯度和非零残差点总数（ResidueCount）；按配置在纯托管双精度累积域执行 Itoh 先行后列一维包裹差分积分、基于确定性复合优先级破平局优先队列的质量引导扩展、四邻域 FIFO 广度洪泛解缠（含未访问孤岛补填）或基于 2D Type-II DCT 的全局最小二乘泊松方程求解（dct_ls，支持无权一步求解及外部 QualityMap PCG 加权求解）；当给定波长大于 0 时换算为物理位移场并执行 CV_32F 后置有限值门禁，同步输出 0.9π 跳变不连续掩膜、零梯度安全的平滑质量评分与防次正规极差溢出的三联伪彩可视化图像。",
    TimeComplexity = "质量引导模式（quality）与 DCT 最小二乘模式（dct_ls）为 O(W*H log(W*H))；Itoh 与洪泛（floodfill）模式为 O(W*H)",
    TypicalLatency = "22 个合成 Golden 基准用例实测平均 1.429 ms，最大 4.590 ms",
    SpaceComplexity = "O(W*H)（包裹/解缠相位缓冲、访问标记、确定性优先队列或 DCT 工作区与三联可视化画布）",
    SuitableUseCases = new[]
    {
        "相邻像素真实相位步长满足平滑采样条件（|Δφ| < π）的连续二维包裹相位图解缠绕。",
        "含局部噪声或孤立残差点（ResidueCount > 0）时可使用 dct_ls 全局最小二乘泊松求解抑制路径积分误差扩散。",
        "光学干涉或条纹投影形貌检测中需同步输出解缠相位（或纳米光程位移）、残差点计数、不连续跳变掩膜与质量评分的场景。"
    },
    UnsuitableUseCases = new[]
    {
        "存在超过 π 的大面积真实陡峭台阶断层或高密度非保守奇点、必须依赖外部先验掩膜或枝切法（Branch-Cut）隔离的相位场。"
    },
    KnownLimitations = new[]
    {
        "quality 模式在未提供外部 QualityMap 时使用包裹相位局部 Sobel 梯度幅值倒数作为内置质量图。",
        "dct_ls 为全局 L2 最小二乘解，含残差点时会在残差附近平滑分摊相位不一致性，相较路径积分显著抑制全局 2π 条纹扩散但局部梯度可能略微平滑。",
        "输出的 Quality 为基于解缠后梯度标准差的平滑稳定性启发式评分，并非经计量标定的相位物理不确定度。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("PhaseImage", "包裹相位图", PortDataType.Image, IsRequired = true, Description = "输入的二维包裹相位图像（8U/16U 自动按 [0, 2π] 线性缩放后折叠至 (-π, π]，32F/64F 直接按弧度折叠至 (-π, π]）。")]
[InputPort("Wavelength", "波长", PortDataType.Float, IsRequired = false, Description = "干涉测量波长（nm，默认 0）；未连接时优先读取节点参数 Wavelength。大于 0 时将解缠相位按 Wavelength/(2π) 换算为物理位移量，小于等于 0 时保持弧度（rad）。")]
[InputPort("UnwrapMethod", "解缠绕方法", PortDataType.String, IsRequired = false, Description = "解缠绕算法选择字符串（未连接时优先读取节点参数 UnwrapMethod）：itoh（行列顺序积分，默认）、quality（质量图优先队列引导）、floodfill（四邻域洪泛解缠）或 dct_ls（基于 2D Type-II DCT 的全局最小二乘泊松方程解缠）。")]
[InputPort("QualityMap", "质量图", PortDataType.Image, IsRequired = false, Description = "可选外部像素质量权重图（分辨率须与 PhaseImage 完全一致，值越大优先级越高）；未提供时按局部梯度倒数自动生成。")]
[OutputPort("UnwrappedPhase", "解缠绕相位图", PortDataType.Image, Description = "连续解缠后的单通道 32 位浮点相位图像（CV_32FC1，Wavelength>0 时量纲为 nm，否则为 rad）。")]
[OutputPort("Discontinuities", "相位不连续图", PortDataType.Image, Description = "包裹相位相邻像素跳变幅度超过 0.9π 的相位撕裂/跳变不连续边界二值掩膜图（CV_8UC1）。")]
[OutputPort("Quality", "质量评分", PortDataType.Float, Description = "基于解缠相位场 Sobel 梯度幅值标准差计算的平滑稳定性评分（范围 0~1，越接近 1 表示场越平滑）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "横向三联拼接伪彩色可视化图像（依次显示包裹相位 Wrapped、解缠相位 Unwrapped 及不连续掩膜叠加图）。")]
[OperatorParam("UnwrapMethod", "解缠绕方法", "enum", DefaultValue = "itoh", Options = new[] { "itoh|Itoh 行列积分", "quality|质量图引导", "floodfill|四邻域洪泛", "dct_ls|2D DCT 最小二乘" }, Description = "未连接 UnwrapMethod 输入端口时使用的二维相位解缠绕算法。")]
[OperatorParam("Wavelength", "波长(nm)", "double", DefaultValue = 0.0, Min = 0.0, Description = "未连接 Wavelength 输入端口时的干涉测量波长（nm，默认 0 表示输出弧度 rad；大于 0 时按 Wavelength/(2π) 换算物理位移）。")]
[OperatorParameterRule("UnwrapMethod", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "UnwrapMethod" }, ReasonCode = "PHASE_CLOSURE_PORT_OR_PARAM")]
[OperatorParameterRule("Wavelength", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, SatisfiedByInputPorts = new[] { "Wavelength" }, ReasonCode = "PHASE_CLOSURE_PORT_OR_PARAM")]
public class PhaseClosureOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PhaseClosure;

    public PhaseClosureOperator(ILogger<PhaseClosureOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PhaseClosureCore.TryNormalizeInputPortKeys(inputs, out var keyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(keyError));
        }

        if (inputs is null ||
            !inputs.TryGetValue("PhaseImage", out var rawPhase) ||
            IsNullOrJsonNull(rawPhase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PhaseImage required."));
        }

        if (!TryGetInputImage(inputs, "PhaseImage", out var phaseWrapper) || phaseWrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PhaseImage must be a valid image."));
        }

        ImageWrapper? qualityWrapper = null;
        if (inputs.TryGetValue("QualityMap", out var rawQuality) && !IsNullOrJsonNull(rawQuality))
        {
            if (!TryGetInputImage(inputs, "QualityMap", out qualityWrapper) || qualityWrapper is null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("QualityMap must be a valid image."));
            }
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var sourcePhase = phaseWrapper.GetMat();
        if (sourcePhase.Empty() || sourcePhase.Rows <= 0 || sourcePhase.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PhaseImage is empty."));
        }

        if (!PhaseClosureCore.TryValidateImageLayout(
                sourcePhase.Cols,
                sourcePhase.Rows,
                sourcePhase.Depth(),
                sourcePhase.Channels(),
                "PhaseImage",
                out var phaseLayoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(phaseLayoutError));
        }

        Mat? sourceQuality = null;
        if (qualityWrapper is not null)
        {
            sourceQuality = qualityWrapper.GetMat();
            if (sourceQuality.Empty() || sourceQuality.Rows <= 0 || sourceQuality.Cols <= 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("QualityMap must match PhaseImage dimensions."));
            }

            if (!PhaseClosureCore.TryValidateImageLayout(
                    sourceQuality.Cols,
                    sourceQuality.Rows,
                    sourceQuality.Depth(),
                    sourceQuality.Channels(),
                    "QualityMap",
                    out var qualityLayoutError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(qualityLayoutError));
            }

            if (!PhaseClosureCore.TryValidateQualityMapDimensions(
                    sourcePhase.Cols,
                    sourcePhase.Rows,
                    sourceQuality.Cols,
                    sourceQuality.Rows,
                    out var dimError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(dimError));
            }
        }

        if (!PhaseClosureCore.TryResolveSettings(@operator, inputs, out var settings, out var settingsError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(settingsError));
        }

        var stopwatch = Stopwatch.StartNew();
        var width = sourcePhase.Cols;
        var height = sourcePhase.Rows;

        Mat? unwrappedMat = null;
        Mat? discontinuitiesMat = null;
        Mat? visualizationMat = null;
        ImageWrapper? unwrappedOutputWrapper = null;
        ImageWrapper? discontinuitiesOutputWrapper = null;

        try
        {
            if (!TryExtractFiniteGrayscaleDoubles(sourcePhase, "PhaseImage", cancellationToken, out var phaseGray, out var phaseExtractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(phaseExtractError));
            }

            if (!PhaseClosureCore.TryPrepareWrappedPhaseFromGrayscaleDoubles(
                    phaseGray,
                    width,
                    height,
                    sourcePhase.Depth(),
                    out var wrappedPhase,
                    out var wrapError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(wrapError));
            }

            var qualityWeights = Array.Empty<double>();
            if (sourceQuality is not null)
            {
                if (!TryExtractFiniteGrayscaleDoubles(sourceQuality, "QualityMap", cancellationToken, out var qualityGray, out var qualityExtractError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(qualityExtractError));
                }

                if (!PhaseClosureCore.TryPrepareQualityWeightsFromGrayscaleDoubles(
                        qualityGray,
                        width,
                        height,
                        sourceQuality.Cols,
                        sourceQuality.Rows,
                        out qualityWeights,
                        out var qualityPrepError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(qualityPrepError));
                }
            }

            if (!PhaseClosureCore.TryExecute(
                    wrappedPhase,
                    width,
                    height,
                    settings,
                    qualityWeights,
                    out var coreResult,
                    out var execError,
                    cancellationToken))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(execError));
            }

            unwrappedMat = CreateSingleChannelFloatMat(coreResult.UnwrappedPhase, width, height);
            if (!Cv2.CheckRange(unwrappedMat, quiet: true) || !double.IsFinite(coreResult.Quality))
            {
                unwrappedMat.Dispose();
                unwrappedMat = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    "PhaseClosure produced non-finite UnwrappedPhase or Quality output."));
            }

            discontinuitiesMat = CreateSingleChannelByteMat(coreResult.Discontinuities, width, height);
            if (!TryCreateVisualization(
                    coreResult.WrappedPhase,
                    coreResult.UnwrappedPhase,
                    discontinuitiesMat,
                    width,
                    height,
                    out visualizationMat,
                    out var visError) ||
                visualizationMat is null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(visError));
            }

            cancellationToken.ThrowIfCancellationRequested();
            stopwatch.Stop();

            unwrappedOutputWrapper = new ImageWrapper(unwrappedMat);
            unwrappedMat = null;

            discontinuitiesOutputWrapper = new ImageWrapper(discontinuitiesMat);
            discontinuitiesMat = null;

            var output = CreateImageOutput(visualizationMat, new Dictionary<string, object>
            {
                { "UnwrappedPhase", unwrappedOutputWrapper },
                { "Discontinuities", discontinuitiesOutputWrapper },
                { "Quality", coreResult.Quality },
                { "ResidueCount", coreResult.ResidueCount },
                { "Wavelength", coreResult.Wavelength },
                { "Method", coreResult.CanonicalMethod },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });

            visualizationMat = null;
            unwrappedOutputWrapper = null;
            discontinuitiesOutputWrapper = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "[PhaseClosure] 执行异常");
            return Task.FromResult(OperatorExecutionOutput.Failure($"PhaseClosure execution failed: {ex.Message}"));
        }
        finally
        {
            unwrappedOutputWrapper?.Dispose();
            discontinuitiesOutputWrapper?.Dispose();
            unwrappedMat?.Dispose();
            discontinuitiesMat?.Dispose();
            visualizationMat?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        PhaseClosureCore.ValidateParameters(@operator);

    private static bool TryExtractFiniteGrayscaleDoubles(
        Mat source,
        string portName,
        CancellationToken cancellationToken,
        out double[] grayValues,
        out string error)
    {
        grayValues = Array.Empty<double>();
        error = string.Empty;

        var depth = source.Depth();
        var channels = source.Channels();

        // 浮点输入在任何转灰度或缩放前前置拦截 NaN / ±Infinity
        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(source, quiet: true))
        {
            error = $"{portName} contains non-finite floating-point values (NaN or Infinity).";
            return false;
        }

        if (channels == 1)
        {
            return TryCopySingleChannelMatToDoubles(source, portName, cancellationToken, out grayValues, out error);
        }

        // CV_64FC3 不受 OpenCV CvtColor(BGR2GRAY) 支持，按精确 BT.601 连续双精度亮度转单通道后复核 CheckRange
        if (depth == MatType.CV_64F)
        {
            using var gray64 = ConvertBgr64FToGrayMat(source, cancellationToken);
            if (!Cv2.CheckRange(gray64, quiet: true))
            {
                error = $"{portName} grayscale conversion produced non-finite floating-point values.";
                return false;
            }

            return TryCopySingleChannelMatToDoubles(gray64, portName, cancellationToken, out grayValues, out error);
        }

        using var gray = new Mat();
        Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
        if (gray.Depth() == MatType.CV_32F && !Cv2.CheckRange(gray, quiet: true))
        {
            error = $"{portName} grayscale conversion produced non-finite floating-point values.";
            return false;
        }

        return TryCopySingleChannelMatToDoubles(gray, portName, cancellationToken, out grayValues, out error);
    }

    private static unsafe Mat ConvertBgr64FToGrayMat(Mat source64Fc3, CancellationToken cancellationToken)
    {
        var rows = source64Fc3.Rows;
        var cols = source64Fc3.Cols;
        var gray64 = new Mat(rows, cols, MatType.CV_64FC1);
        try
        {
            var srcStep = (long)source64Fc3.Step();
            var dstStep = (long)gray64.Step();
            var srcBase = (byte*)source64Fc3.DataPointer;
            var dstBase = (byte*)gray64.DataPointer;

            for (var y = 0; y < rows; y++)
            {
                if ((y & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var srcRow = (double*)(srcBase + (y * srcStep));
                var dstRow = (double*)(dstBase + (y * dstStep));
                for (var x = 0; x < cols; x++)
                {
                    var offset = x * 3;
                    dstRow[x] = PhaseClosureCore.ComputeBt601Grayscale(
                        srcRow[offset],
                        srcRow[offset + 1],
                        srcRow[offset + 2]);
                }
            }

            return gray64;
        }
        catch
        {
            gray64.Dispose();
            throw;
        }
    }

    private static unsafe bool TryCopySingleChannelMatToDoubles(
        Mat singleChannel,
        string portName,
        CancellationToken cancellationToken,
        out double[] values,
        out string error)
    {
        var rows = singleChannel.Rows;
        var cols = singleChannel.Cols;
        var output = new double[rows * cols];
        var step = (long)singleChannel.Step();
        var basePtr = (byte*)singleChannel.DataPointer;
        var depth = singleChannel.Depth();

        for (var y = 0; y < rows; y++)
        {
            if ((y & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var rowOffset = y * cols;
            var rowPtr = basePtr + (y * step);

            switch (depth)
            {
                case MatType.CV_8U:
                {
                    for (var x = 0; x < cols; x++)
                    {
                        output[rowOffset + x] = rowPtr[x];
                    }

                    break;
                }
                case MatType.CV_16U:
                {
                    var u16Row = (ushort*)rowPtr;
                    for (var x = 0; x < cols; x++)
                    {
                        output[rowOffset + x] = u16Row[x];
                    }

                    break;
                }
                case MatType.CV_32F:
                {
                    var f32Row = (float*)rowPtr;
                    for (var x = 0; x < cols; x++)
                    {
                        var v = f32Row[x];
                        if (!float.IsFinite(v))
                        {
                            values = Array.Empty<double>();
                            error = $"{portName} contains non-finite floating-point values (NaN or Infinity).";
                            return false;
                        }

                        output[rowOffset + x] = v;
                    }

                    break;
                }
                case MatType.CV_64F:
                {
                    var f64Row = (double*)rowPtr;
                    for (var x = 0; x < cols; x++)
                    {
                        var v = f64Row[x];
                        if (!double.IsFinite(v))
                        {
                            values = Array.Empty<double>();
                            error = $"{portName} contains non-finite floating-point values (NaN or Infinity).";
                            return false;
                        }

                        output[rowOffset + x] = v;
                    }

                    break;
                }
                default:
                    values = Array.Empty<double>();
                    error = $"IMAGE_DEPTH_UNSUPPORTED: InputPort={portName}; Depth={depth}.";
                    return false;
            }
        }

        values = output;
        error = string.Empty;
        return true;
    }

    private static Mat CreateSingleChannelFloatMat(float[] values, int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_32FC1);
        if (mat.IsContinuous())
        {
            Marshal.Copy(values, 0, mat.Data, values.Length);
            return mat;
        }

        var step = (long)mat.Step();
        var baseAddr = mat.Data.ToInt64();
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(values, y * width, new IntPtr(baseAddr + (y * step)), width);
        }

        return mat;
    }

    private static Mat CreateSingleChannelByteMat(byte[] values, int width, int height)
    {
        var mat = new Mat(height, width, MatType.CV_8UC1);
        if (mat.IsContinuous())
        {
            Marshal.Copy(values, 0, mat.Data, values.Length);
            return mat;
        }

        var step = (long)mat.Step();
        var baseAddr = mat.Data.ToInt64();
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(values, y * width, new IntPtr(baseAddr + (y * step)), width);
        }

        return mat;
    }

    private static bool TryCreateVisualization(
        ReadOnlySpan<float> wrappedPhase,
        ReadOnlySpan<float> unwrappedPhase,
        Mat discontinuities,
        int width,
        int height,
        out Mat? combined,
        out string error)
    {
        combined = null;
        if (!TryRenderJetColorMap(wrappedPhase, width, height, out var wrappedVis, out error) ||
            wrappedVis is null)
        {
            return false;
        }

        using (wrappedVis)
        {
            if (!TryRenderJetColorMap(unwrappedPhase, width, height, out var unwrappedVis, out error) ||
                unwrappedVis is null)
            {
                return false;
            }

            using (unwrappedVis)
            using (var discontinuityColor = new Mat())
            {
                Cv2.CvtColor(discontinuities, discontinuityColor, ColorConversionCodes.GRAY2BGR);

                var canvas = new Mat(height, width * 3, MatType.CV_8UC3, Scalar.Black);
                try
                {
                    // 在各子面板局部坐标系绘制文本（x=10 <= 16384），杜绝宽幅图像触发 OpenCV XY_SHIFT=16 定点溢出及窄图跨栏串字
                    using (var roi0 = new Mat(canvas, new Rect(0, 0, width, height)))
                    {
                        wrappedVis.CopyTo(roi0);
                        Cv2.PutText(roi0, "Wrapped", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                    }

                    using (var roi1 = new Mat(canvas, new Rect(width, 0, width, height)))
                    {
                        unwrappedVis.CopyTo(roi1);
                        Cv2.PutText(roi1, "Unwrapped", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                    }

                    using (var roi2 = new Mat(canvas, new Rect(width * 2, 0, width, height)))
                    {
                        Cv2.AddWeighted(unwrappedVis, 0.7, discontinuityColor, 0.5, 0, roi2);
                        Cv2.PutText(roi2, "Discontinuities", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, Scalar.White, 2);
                    }

                    combined = canvas;
                    error = string.Empty;
                    return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    canvas.Dispose();
                    error = $"Visualization rendering failed: {ex.Message}";
                    return false;
                }
            }
        }
    }

    private static bool TryRenderJetColorMap(
        ReadOnlySpan<float> values,
        int width,
        int height,
        out Mat? colored,
        out string error)
    {
        colored = null;
        var quantized = new byte[width * height];
        if (!PhaseClosureCore.TryQuantizeToDisplayBytes(values, quantized, out error))
        {
            return false;
        }

        using var gray8U = CreateSingleChannelByteMat(quantized, width, height);
        var colorMap = new Mat();
        try
        {
            Cv2.ApplyColorMap(gray8U, colorMap, ColormapTypes.Jet);
            colored = colorMap;
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            colorMap.Dispose();
            error = $"Jet colormap rendering failed: {ex.Message}";
            return false;
        }
    }

    private static bool IsNullOrJsonNull(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}
