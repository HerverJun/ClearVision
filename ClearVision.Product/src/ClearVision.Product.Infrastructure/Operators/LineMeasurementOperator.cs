using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "直线测量",
    Description = "检测直线特征，输出方向、跨度和拟合质量诊断，支持可选物理空间 Steger 高斯导数卡尺精修。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "line-measure",
    Keywords = new[] { "直线", "线段", "角度", "霍夫", "Line", "Hough", "FitLine", "GaussianDerivative", "Steger" },
    Version = "1.4.0"
)]
[OperatorImageContractProvider(typeof(LineMeasurementImageContractProvider))]
[AlgorithmInfo(
    Name = "霍夫初值引导的多截面 Steger 高斯导数卡尺重采样与正交 IRLS 直线计量",
    CoreApi = "LineMeasurementCore（多截面高斯导数重采样）, GeometryRefinementKernel.RefineLine（正交 IRLS 精化）, IndustrialCaliperKernel.SampleBandProfile, MeasurementEvidenceFactory, Cv2.Canny / HoughLines / HoughLinesP / FitLine",
    ImplementationStrategy = "先经 Canny 与霍夫/概率霍夫提取候选种子线段，再沿种子线均布 16~128 个法向正交截面条带重采样一维灰度剖面，采用物理空间 1D Steger 高斯导数（或传统条纹中心）精定位亚像素边缘点；最后通过 Cv2.FitLine(L2) 或 GeometryRefinementKernel 正交距离 Huber/Welsch IRLS 拟合直线，输出方向角、跨度、残差诊断及角度不确定度测量证据。",
    TimeComplexity = "O(W*H + L_cand * K * S)（Canny/Hough 为 O(W*H)，L_cand 为候选线数，K 为法向截面数 16~128，S 为单截面采样数）",
    TypicalLatency = "2MP 图像常规单主线或少量候选直线精修约 2~8 ms",
    SpaceComplexity = "O(W*H + K*S)（单通道灰度/边缘/彩色结果图像及多截面一维采样缓冲）",
    SuitableUseCases = new[]
    {
        "PCB 板边、机加工零件基准边、导轨边缘或激光条纹的亚像素方向角与跨度精密计量。",
        "边缘局部存在毛刺、缺口或焊点干扰，需依赖 GaussianDerivative 多截面重采样与 Huber/Welsch 正交抗差拟合抑制离群点的场景。"
    },
    UnsuitableUseCases = new[]
    {
        "长度短于 12 px 的极短微线段精修（不足以布置法向卡尺重采样截面）。",
        "对比度极弱导致固定 Canny(50, 150) 边缘图无法形成有效霍夫投票种子的场景（建议改用卡尺工具提取点集后接几何拟合）。"
    },
    KnownLimitations = new[]
    {
        "经法向卡尺重采样精修后的直线会按图像边界裁剪为贯穿线段（ImageSpan），因此精修后输出的 Length 表示该直线贯穿画幅的有效跨度而非局部断续边缘长度。",
        "当 FitLoss 设为 Huber 或 Welsch 时严格执行无旧版 L2 静默回退策略，若所有候选线正交精化均退化则直接返回 NoFeature 失败。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(LineMeasurementCore))]
[OperatorGenerationDependency(typeof(LineMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(CaliperMeasurementEngine))]
[OperatorGenerationDependency(typeof(IndustrialCaliperKernel))]
[OperatorGenerationDependency(typeof(GeometryRefinementKernel))]
[OperatorGenerationDependency(typeof(MeasurementGeometryHelper))]
[OperatorGenerationDependency(typeof(MeasurementEvidenceFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待检测与精修直线特征的输入图像（支持单通道或多通道图像，内部自动规范化为单通道灰度处理）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了全部检出并精修后的绿色直线段的可视化彩色图像。")]
[OutputPort("Angle", "角度", PortDataType.Float, Description = "最优候选直线的归一化方向角（deg，多线检出时按残差均值升序与长度降序取首位）。")]
[OutputPort("Length", "长度", PortDataType.Float, Description = "最优候选直线段在图像内的欧氏像素跨度长度（px）。")]
[OutputPort("Line", "直线数据", PortDataType.LineData, Description = "最优候选直线的结构化几何对象（LineData，含首尾端点像素坐标 StartX/StartY/EndX/EndY）。")]
[OutputPort("LineCount", "直线数量", PortDataType.Integer, Description = "检出并通过拟合质量门禁的有效直线总数量。")]
[OutputPort("MeasurementEvidence", "测量证据", PortDataType.Any, Description = "标准化角度测量证据对象（MeasurementEvidence，主值为直线方向角 deg，含角度标准差 SigmaAngleDegrees、协方差及质量标记）。")]
[OperatorParam("Method", "检测方法", "enum", DefaultValue = "ProbabilisticHough", Options = new[] { "HoughLines|霍夫直线", "ProbabilisticHough|概率霍夫直线", "FitLine|拟合直线" }, Description = "直线种子检测算法：HoughLines 全域标准霍夫直线，ProbabilisticHough 概率霍夫线段，FitLine 最优单主线拟合。")]
[OperatorParam("Threshold", "累加阈值", "int", DefaultValue = 100, Min = 1, Description = "霍夫变换累加器投票阈值（≥1，整数），值越大要求共线边缘点越多、抗杂散误检越强。")]
[OperatorParam("MinLength", "最小长度", "double", DefaultValue = 50.0, Min = 0.0, Description = "允许保留的最小线段像素长度下限（px，≥0，仅在 ProbabilisticHough 与 FitLine 模式下生效）。")]
[OperatorParam("MaxGap", "最大间隙", "double", DefaultValue = 10.0, Min = 0.0, Description = "共线边缘段之间允许桥接合并的最大断裂像素间隙（px，≥0，HoughLines 模式下不生效）。")]
[OperatorParam("FitLoss", "拟合损失", "enum", DefaultValue = "L2", Options = new[] { "L2|L2 最小二乘兼容", "Huber|Huber 正交抗差损失", "Welsch|Welsch 强抗差正交损失" }, Description = "直线重拟合损失函数；选用 Huber 或 Welsch 时启用无静默回退的正交几何距离 IRLS 抗差精化。")]
[OperatorParam("EdgeModel", "边缘精修模型", "enum", DefaultValue = "Legacy", Options = new[] { "Legacy|传统条纹(兼容)", "GaussianDerivative|物理空间高斯导数(Steger 1D)" }, Description = "沿种子线法向多截面卡尺重采样的边缘模型：Legacy 传统条纹中心兼容模式，或物理空间 1D Steger 高斯导数模型。")]
[OperatorParam("SigmaPx", "高斯导数 Sigma(px)", "double", DefaultValue = 1.2, Min = 0.5, Max = 10.0, Description = "GaussianDerivative 边缘精修模式下法向剖面一维高斯导数平滑核标准差 σ（px，范围 0.5~10.0）。")]
[OperatorParam("EdgeThreshold", "高斯导数边缘阈值", "double", DefaultValue = 18.0, Min = 1.0, Max = 255.0, Description = "GaussianDerivative 边缘精修模式下法向剖面边缘响应梯度对比度阈值（范围 1.0~255.0）。")]
[OperatorParameterRule("MinLength", DisabledWhenAll = new[] { "Method==HoughLines" }, HiddenWhenAll = new[] { "Method==HoughLines" }, IgnoredWhenAll = new[] { "Method==HoughLines" }, ReasonCode = "LINE_MIN_LENGTH_UNUSED_IN_HOUGH_LINES")]
[OperatorParameterRule("MaxGap", DisabledWhenAll = new[] { "Method==HoughLines" }, HiddenWhenAll = new[] { "Method==HoughLines" }, IgnoredWhenAll = new[] { "Method==HoughLines" }, ReasonCode = "LINE_MAX_GAP_UNUSED_IN_HOUGH_LINES")]
[OperatorParameterRule("SigmaPx", DisabledWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, HiddenWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, IgnoredWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, ReasonCode = "LINE_SIGMA_ONLY_IN_GAUSSIAN_DERIVATIVE")]
[OperatorParameterRule("EdgeThreshold", DisabledWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, HiddenWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, IgnoredWhenAll = new[] { "EdgeModel!=GaussianDerivative" }, ReasonCode = "LINE_EDGE_THRESHOLD_ONLY_IN_GAUSSIAN_DERIVATIVE")]
public class LineMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LineMeasurement;

    public LineMeasurementOperator(ILogger<LineMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var validation = ValidateParameters(@operator);
        if (!validation.IsValid)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid line measurement parameters"));
        }

        if (!LineMeasurementCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!TryGetInputImage(inputs, LineMeasurementCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        _ = LineMeasurementCore.TryReadStrictStringParam(@operator, "Method", "ProbabilisticHough", out var rawMethod);
        var method = LineMeasurementCore.ResolveMethod(rawMethod)!;
        _ = LineMeasurementCore.TryReadStrictIntParam(@operator, "Threshold", 100, out var threshold);
        var minLength = 50.0;
        var maxGap = 10.0;
        if (!method.Equals("HoughLines", StringComparison.OrdinalIgnoreCase))
        {
            _ = LineMeasurementCore.TryReadStrictDoubleParam(@operator, "MinLength", 50.0, out minLength);
            _ = LineMeasurementCore.TryReadStrictDoubleParam(@operator, "MaxGap", 10.0, out maxGap);
        }

        _ = LineMeasurementCore.TryReadStrictStringParam(@operator, "FitLoss", "L2", out var rawFitLoss);
        var fitLoss = LineMeasurementCore.ResolveFitLoss(rawFitLoss)!.Value;
        _ = LineMeasurementCore.TryReadStrictStringParam(@operator, "EdgeModel", "Legacy", out var rawEdgeModel);
        var edgeModel = LineMeasurementCore.ResolveEdgeModel(rawEdgeModel)!.Value;
        var sigmaPx = 1.2;
        var edgeThreshold = 18.0;
        if (edgeModel == LineEdgeRefinementModel.GaussianDerivative)
        {
            _ = LineMeasurementCore.TryReadStrictDoubleParam(@operator, "SigmaPx", 1.2, out sigmaPx);
            _ = LineMeasurementCore.TryReadStrictDoubleParam(@operator, "EdgeThreshold", 18.0, out edgeThreshold);
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (src.Width > LineMeasurementCore.MaxSupportedCanvasDimension ||
            src.Height > LineMeasurementCore.MaxSupportedCanvasDimension)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input image dimensions ({src.Width}x{src.Height}) exceed maximum supported size ({LineMeasurementCore.MaxSupportedCanvasDimension}px)"));
        }

        var caliperOptions = new CaliperRefinementOptions(edgeModel, sigmaPx, edgeThreshold);

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        using var gray = EnsureWorkingGray8(luma);
        using var edges = new Mat();
        Cv2.Canny(gray, edges, 50, 150);

        cancellationToken.ThrowIfCancellationRequested();

        var lineResults = (method switch
        {
            "HoughLines" => DetectHoughLines(gray, edges, src.Width, src.Height, threshold, fitLoss, caliperOptions, cancellationToken),
            "ProbabilisticHough" => DetectProbabilisticHough(gray, edges, threshold, minLength, maxGap, fitLoss, caliperOptions, cancellationToken),
            "FitLine" => DetectFitLine(gray, edges, src.Width, src.Height, threshold, minLength, maxGap, fitLoss, caliperOptions, cancellationToken),
            _ => new List<LineMeasurementResult>()
        })
        .OrderBy(result => double.IsFinite(result.ResidualMean) ? result.ResidualMean : double.PositiveInfinity)
        .ThenByDescending(result => result.Length)
        .ToList();

        if (lineResults.Count == 0)
        {
            var failure = OperatorExecutionOutput.Failure(fitLoss == GeometryRefinementLoss.L2
                ? "No valid line found"
                : $"FitLoss {fitLoss} failed to produce a non-degenerate refined line; no legacy fallback was used.");
            failure.OutputData = new Dictionary<string, object>
            {
                ["Method"] = method,
                ["FitLoss"] = fitLoss.ToString(),
                ["EdgeModel"] = edgeModel.ToString(),
                ["SeedAlgorithm"] = method,
                ["RefineAlgorithm"] = fitLoss == GeometryRefinementLoss.L2 ? "Cv2.FitLine/L2" : $"OrthogonalIRLS/{fitLoss}",
                ["ResidualMean"] = double.NaN,
                ["ResidualMax"] = double.NaN,
                ["OutlierCount"] = 0,
                ["DiagnosticsAvailable"] = true,
                ["StatusCode"] = "NoFeature"
            };
            return Task.FromResult(failure);
        }

        Mat? resultImage = EnsureDepthSafeBgr8Canvas(src, gray);
        try
        {
            foreach (var lineResult in lineResults)
            {
                var x1 = RoundCoordClamped(lineResult.Line.StartX, resultImage.Width);
                var y1 = RoundCoordClamped(lineResult.Line.StartY, resultImage.Height);
                var x2 = RoundCoordClamped(lineResult.Line.EndX, resultImage.Width);
                var y2 = RoundCoordClamped(lineResult.Line.EndY, resultImage.Height);
                DrawSafeLineSegment(resultImage, x1, y1, x2, y2, new Scalar(0, 255, 0), 2);
            }

            var firstLine = lineResults[0];
            var additionalData = new Dictionary<string, object>
            {
                { "LineCount", lineResults.Count },
                { "Line", firstLine.Line },
                { "Angle", firstLine.Angle },
                { "Length", firstLine.Length },
                { "ResidualMean", firstLine.ResidualMean },
                { "ResidualMax", firstLine.ResidualMax },
                { "Method", method },
                { "FitLoss", fitLoss.ToString() },
                { "EdgeModel", edgeModel.ToString() },
                { "Lines", lineResults.Select(BuildLinePayload).ToList() },
                { "StatusCode", "OK" },
                { "StatusMessage", "Success" },
                { "Confidence", 1.0 },
                { "UncertaintyPx", double.IsFinite(firstLine.ResidualMean) ? firstLine.ResidualMean : 0.2 }
            };

            foreach (var kvp in firstLine.Diagnostics)
            {
                additionalData[kvp.Key] = kvp.Value;
            }

            var sigmaAngle = firstLine.Diagnostics.TryGetValue("SigmaAngleDegrees", out var sigmaValue)
                ? Convert.ToDouble(sigmaValue, System.Globalization.CultureInfo.InvariantCulture)
                : double.NaN;
            var covariance = firstLine.Diagnostics.TryGetValue("Covariance", out var covarianceValue) && covarianceValue is IReadOnlyList<double> covarianceValues
                ? covarianceValues
                : Array.Empty<double>();
            var evidenceFlags = new List<string> { "HeuristicUncertainty" };
            if (!double.IsFinite(sigmaAngle))
            {
                evidenceFlags.Add("AngleSigmaUnavailable");
                evidenceFlags.Add("ResidualUncertaintyOnly");
            }
            if (covariance.Count > 0)
            {
                evidenceFlags.Add("UncalibratedCovariance");
            }
            if (firstLine.Diagnostics.TryGetValue("OutlierCount", out var outlierValue) && Convert.ToInt32(outlierValue, System.Globalization.CultureInfo.InvariantCulture) > 0)
            {
                evidenceFlags.Add("OutliersPresent");
            }
            if (firstLine.Diagnostics.TryGetValue("EdgeAmbiguityCount", out var ambiguityValue) && Convert.ToInt32(ambiguityValue, System.Globalization.CultureInfo.InvariantCulture) > 0)
            {
                evidenceFlags.Add("Ambiguous");
            }
            if (fitLoss == GeometryRefinementLoss.L2 && edgeModel == LineEdgeRefinementModel.Legacy)
            {
                evidenceFlags.Add("LegacyCompatibility");
            }

            var sourceAlgorithm = edgeModel == LineEdgeRefinementModel.GaussianDerivative
                ? $"{method}/{fitLoss}/GaussianDerivative"
                : $"{method}/{fitLoss}";

            additionalData["MeasurementEvidence"] = MeasurementEvidenceFactory.Create(
                @operator,
                firstLine.Angle,
                "deg",
                "ImagePixel",
                double.IsFinite(sigmaAngle) ? sigmaAngle : double.NaN,
                covariance,
                MeasurementEvidenceProvenance.Heuristic,
                sourceAlgorithm,
                evidenceFlags);

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImage?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!LineMeasurementCore.TryReadStrictStringParam(@operator, "Method", "ProbabilisticHough", out var rawMethod))
        {
            return ValidationResult.Invalid("Method must be HoughLines, ProbabilisticHough or FitLine");
        }

        var method = LineMeasurementCore.ResolveMethod(rawMethod);
        if (method == null)
        {
            return ValidationResult.Invalid("Method must be HoughLines, ProbabilisticHough or FitLine");
        }

        if (!LineMeasurementCore.TryReadStrictIntParam(@operator, "Threshold", 100, out var threshold) || threshold < 1)
        {
            return ValidationResult.Invalid("累加阈值必须是大于等于 1 的有效整数");
        }

        if (!method.Equals("HoughLines", StringComparison.OrdinalIgnoreCase))
        {
            if (!LineMeasurementCore.TryReadStrictDoubleParam(@operator, "MinLength", 50.0, out var minLength) || !double.IsFinite(minLength) || minLength < 0)
            {
                return ValidationResult.Invalid("最小长度必须是非负有限数");
            }

            if (!LineMeasurementCore.TryReadStrictDoubleParam(@operator, "MaxGap", 10.0, out var maxGap) || !double.IsFinite(maxGap) || maxGap < 0)
            {
                return ValidationResult.Invalid("最大间隙必须是非负有限数");
            }
        }

        if (!LineMeasurementCore.TryReadStrictStringParam(@operator, "FitLoss", "L2", out var rawFitLoss))
        {
            return ValidationResult.Invalid("FitLoss must be L2, Huber or Welsch");
        }

        var fitLoss = LineMeasurementCore.ResolveFitLoss(rawFitLoss);
        if (fitLoss == null)
        {
            return ValidationResult.Invalid("FitLoss must be L2, Huber or Welsch");
        }

        if (!LineMeasurementCore.TryReadStrictStringParam(@operator, "EdgeModel", "Legacy", out var rawEdgeModel))
        {
            return ValidationResult.Invalid("EdgeModel must be Legacy or GaussianDerivative");
        }

        var edgeModel = LineMeasurementCore.ResolveEdgeModel(rawEdgeModel);
        if (edgeModel == null)
        {
            return ValidationResult.Invalid("EdgeModel must be Legacy or GaussianDerivative");
        }

        if (edgeModel == LineEdgeRefinementModel.GaussianDerivative)
        {
            if (!LineMeasurementCore.TryReadStrictDoubleParam(@operator, "SigmaPx", 1.2, out var sigmaPx) ||
                !double.IsFinite(sigmaPx) || sigmaPx < 0.5 || sigmaPx > 10.0)
            {
                return ValidationResult.Invalid("SigmaPx must be between 0.5 and 10.0");
            }

            if (!LineMeasurementCore.TryReadStrictDoubleParam(@operator, "EdgeThreshold", 18.0, out var edgeThreshold) ||
                !double.IsFinite(edgeThreshold) || edgeThreshold < 1.0 || edgeThreshold > 255.0)
            {
                return ValidationResult.Invalid("EdgeThreshold must be between 1.0 and 255.0");
            }
        }

        return ValidationResult.Valid();
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureWorkingGray8(Mat luma)
    {
        if (luma.Depth() == MatType.CV_8U && luma.Channels() == 1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
            return gray8;
        }

        var range = maxVal - minVal;
        var scale = 255.0 / range;
        if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
        }
        else
        {
            using var half = new Mat();
            luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
            {
                half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
            }
            else
            {
                Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
            }
        }

        return gray8;
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }

    private static int RoundCoordClamped(double value, int maxExtent)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        var upper = Math.Max(0, maxExtent - 1);
        return (int)Math.Clamp(Math.Round(value), 0.0, upper);
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        var pad = Math.Max(2, thickness);
        foreach (var seg in LineMeasurementCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Width, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Height, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY)
            {
                continue;
            }

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static List<LineMeasurementResult> DetectHoughLines(
        Mat gray,
        Mat edges,
        int width,
        int height,
        int threshold,
        GeometryRefinementLoss fitLoss,
        CaliperRefinementOptions caliperOptions,
        CancellationToken cancellationToken)
    {
        var results = new List<LineMeasurementResult>();
        var lines = Cv2.HoughLines(edges, 1, Math.PI / 180, threshold);
        if (lines == null)
        {
            return results;
        }

        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryCreateImageSpan(line.Rho, line.Theta, width, height, out var imageSpan))
            {
                continue;
            }

            var refinedLine = imageSpan;
            double residualMean = double.NaN;
            double residualMax = double.NaN;
            var diagnostics = new Dictionary<string, object>
            {
                { "Rho", line.Rho },
                { "Theta", line.Theta }
            };

            if (TryRefineLineUsingCaliper(gray, imageSpan, fitLoss, caliperOptions, cancellationToken, out var caliperLine, out residualMean, out residualMax, out var refinementDiagnostics))
            {
                refinedLine = caliperLine;
                foreach (var item in refinementDiagnostics) diagnostics[item.Key] = item.Value;
            }
            else if (fitLoss != GeometryRefinementLoss.L2)
            {
                continue;
            }

            var angleDegrees = MeasurementGeometryHelper.NormalizeLineDirectionDegrees(refinedLine.Angle);
            results.Add(new LineMeasurementResult(
                refinedLine,
                angleDegrees,
                refinedLine.Length,
                residualMean,
                residualMax,
                diagnostics));
        }

        return results;
    }

    private static List<LineMeasurementResult> DetectProbabilisticHough(
        Mat gray,
        Mat edges,
        int threshold,
        double minLength,
        double maxGap,
        GeometryRefinementLoss fitLoss,
        CaliperRefinementOptions caliperOptions,
        CancellationToken cancellationToken)
    {
        var results = new List<LineMeasurementResult>();
        var lines = Cv2.HoughLinesP(edges, 1, Math.PI / 180, threshold, minLength, maxGap);
        if (lines == null)
        {
            return results;
        }

        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lineData = new LineData(line.P1.X, line.P1.Y, line.P2.X, line.P2.Y);

            var refinedLine = lineData;
            double residualMean = double.NaN;
            double residualMax = double.NaN;
            var diagnostics = new Dictionary<string, object>();
            if (TryRefineLineUsingCaliper(gray, lineData, fitLoss, caliperOptions, cancellationToken, out var caliperLine, out residualMean, out residualMax, out var refinementDiagnostics))
            {
                refinedLine = caliperLine;
                foreach (var item in refinementDiagnostics) diagnostics[item.Key] = item.Value;
            }
            else if (fitLoss != GeometryRefinementLoss.L2)
            {
                continue;
            }

            results.Add(new LineMeasurementResult(
                refinedLine,
                MeasurementGeometryHelper.NormalizeLineDirectionDegrees(refinedLine.Angle),
                refinedLine.Length,
                residualMean,
                residualMax,
                diagnostics));
        }

        return results;
    }

    private static List<LineMeasurementResult> DetectFitLine(
        Mat gray,
        Mat edges,
        int width,
        int height,
        int threshold,
        double minLength,
        double maxGap,
        GeometryRefinementLoss fitLoss,
        CaliperRefinementOptions caliperOptions,
        CancellationToken cancellationToken)
    {
        var seedThreshold = LineMeasurementCore.ResolveFitLineSeedThreshold(threshold);
        var seedSegments = Cv2.HoughLinesP(edges, 1, Math.PI / 180, seedThreshold, minLength, Math.Max(maxGap, 8.0));
        if (seedSegments != null && seedSegments.Length > 0)
        {
            var candidates = seedSegments
                .Select(segment => new LineData(segment.P1.X, segment.P1.Y, segment.P2.X, segment.P2.Y))
                .OrderByDescending(segment => segment.Length)
                .ToList();

            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryRefineLineUsingCaliper(gray, candidate, fitLoss, caliperOptions, cancellationToken, out var refinedLine, out var residualMean, out var residualMax, out var refinementDiagnostics))
                {
                    continue;
                }

                if (refinedLine.Length < minLength)
                {
                    continue;
                }

                return new List<LineMeasurementResult>
                {
                    new(
                        refinedLine,
                        MeasurementGeometryHelper.NormalizeLineDirectionDegrees(refinedLine.Angle),
                        refinedLine.Length,
                        residualMean,
                        residualMax,
                        refinementDiagnostics)
                };
            }
        }

        var points = CollectEdgePoints(edges, cancellationToken);
        if (points.Count < 2)
        {
            return new List<LineMeasurementResult>();
        }

        double vx;
        double vy;
        double x0;
        double y0;
        Dictionary<string, object> fitDiagnostics;
        if (fitLoss == GeometryRefinementLoss.L2)
        {
            var lineParams = Cv2.FitLine(points.ToArray(), DistanceTypes.L2, 0, 0.01, 0.01);
            vx = lineParams.Vx;
            vy = lineParams.Vy;
            x0 = lineParams.X1;
            y0 = lineParams.Y1;
            fitDiagnostics = new Dictionary<string, object>
            {
                ["FitPointCount"] = points.Count,
                ["SeedAlgorithm"] = "AllCannyEdges",
                ["RefineAlgorithm"] = "Cv2.FitLine/L2",
                ["FitLoss"] = "L2"
            };
        }
        else
        {
            var refinement = GeometryRefinementKernel.RefineLine(
                points.Select(point => new Point2d(point.X, point.Y)).ToArray(),
                fitLoss,
                cancellationToken: cancellationToken);
            if (!refinement.Success || refinement.Degenerate)
            {
                return new List<LineMeasurementResult>();
            }

            vx = refinement.DirectionX;
            vy = refinement.DirectionY;
            x0 = refinement.CenterX;
            y0 = refinement.CenterY;
            fitDiagnostics = BuildRefinementDiagnostics(points.Count, fitLoss, refinement, "AllCannyEdges");
        }

        if (!TryCreateImageSpanFromDirection(vx, vy, x0, y0, width, height, out var lineData))
        {
            return new List<LineMeasurementResult>();
        }

        if (lineData.Length < minLength)
        {
            return new List<LineMeasurementResult>();
        }

        var residuals = points
            .Select(point => MeasurementGeometryHelper.DistancePointToInfiniteLine(point.X, point.Y, lineData))
            .ToList();

        var meanResidual = residuals.Average();
        var maxResidual = residuals.Max();
        return new List<LineMeasurementResult>
        {
            new(
                lineData,
                MeasurementGeometryHelper.NormalizeLineDirectionDegrees(Math.Atan2(vy, vx) * 180.0 / Math.PI),
                lineData.Length,
                meanResidual,
                maxResidual,
                fitDiagnostics)
        };
    }

    private static bool TryRefineLineUsingCaliper(
        Mat gray,
        LineData seedLine,
        GeometryRefinementLoss fitLoss,
        CaliperRefinementOptions caliperOptions,
        CancellationToken cancellationToken,
        out LineData refinedLine,
        out double residualMean,
        out double residualMax,
        out Dictionary<string, object> diagnostics)
    {
        refinedLine = seedLine;
        residualMean = double.NaN;
        residualMax = double.NaN;
        diagnostics = new Dictionary<string, object>
        {
            ["SeedAlgorithm"] = "HoughSegment",
            ["FitLoss"] = fitLoss.ToString(),
            ["EdgeModel"] = caliperOptions.EdgeModel.ToString()
        };

        var length = seedLine.Length;
        if (length < 12)
        {
            return false;
        }

        var dx = (seedLine.EndX - seedLine.StartX) / length;
        var dy = (seedLine.EndY - seedLine.StartY) / length;
        var normalX = -dy;
        var normalY = dx;
        var searchHalfWidth = Math.Clamp(length / 30.0, 6.0, 18.0);
        var averagingThickness = Math.Clamp(length / 80.0, 3.0, 7.0);
        var isGaussianDerivative = caliperOptions.EdgeModel == LineEdgeRefinementModel.GaussianDerivative;
        var scanLength = searchHalfWidth * 2.0;
        var sampleCount = isGaussianDerivative
            ? LineMeasurementCore.ResolveGaussianCaliperSampleCount(scanLength)
            : 41;
        var samplePitchPx = scanLength / Math.Max(sampleCount - 1, 1);
        var sections = Math.Clamp((int)Math.Ceiling(length / 10.0), 16, 128);
        var refinedCenters = new List<Point2d>(sections);

        var edgeSigmas = isGaussianDerivative ? new List<double>(sections) : null;
        var edgeRmses = isGaussianDerivative ? new List<double>(sections) : null;
        var ambiguityCount = 0;
        var stripeSectionCount = 0;
        var singleEdgeSectionCount = 0;

        if (isGaussianDerivative)
        {
            var scanBounds = new (Point2d Start, Point2d End)[sections];
            var profiles = new double[sections][];
            for (var i = 0; i < sections; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var t = sections <= 1 ? 0.5 : 0.05 + (0.90 * i / (sections - 1));
                var anchorX = seedLine.StartX + ((seedLine.EndX - seedLine.StartX) * t);
                var anchorY = seedLine.StartY + ((seedLine.EndY - seedLine.StartY) * t);
                var scanStart = new Point2d(anchorX - (normalX * searchHalfWidth), anchorY - (normalY * searchHalfWidth));
                var scanEnd = new Point2d(anchorX + (normalX * searchHalfWidth), anchorY + (normalY * searchHalfWidth));
                scanBounds[i] = (scanStart, scanEnd);
                profiles[i] = IndustrialCaliperKernel.SampleBandProfile(gray, scanStart, scanEnd, averagingThickness, sampleCount, cancellationToken);
            }

            var samples = LineMeasurementCore.LocateCaliperPointsAcrossSectionsGaussianDerivative(
                profiles,
                samplePitchPx,
                caliperOptions.EdgeThreshold,
                caliperOptions.SigmaPx,
                cancellationToken);

            for (var i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                if (!sample.Success)
                {
                    continue;
                }

                var center = IndustrialCaliperKernel.InterpolatePosition(scanBounds[i].Start, scanBounds[i].End, sample.SamplePosition, sampleCount);
                refinedCenters.Add(new Point2d(center.X, center.Y));
                edgeSigmas!.Add(sample.LocalizationSigmaPx);
                edgeRmses!.Add(sample.ResidualRmse);
                if (sample.Ambiguous)
                {
                    ambiguityCount++;
                }

                if (sample.IsStripeCenter)
                {
                    stripeSectionCount++;
                }
                else
                {
                    singleEdgeSectionCount++;
                }
            }
        }
        else
        {
            for (var i = 0; i < sections; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var t = sections <= 1 ? 0.5 : 0.05 + (0.90 * i / (sections - 1));
                var anchorX = seedLine.StartX + ((seedLine.EndX - seedLine.StartX) * t);
                var anchorY = seedLine.StartY + ((seedLine.EndY - seedLine.StartY) * t);
                var scanStart = new Point2d(anchorX - (normalX * searchHalfWidth), anchorY - (normalY * searchHalfWidth));
                var scanEnd = new Point2d(anchorX + (normalX * searchHalfWidth), anchorY + (normalY * searchHalfWidth));

                var profile = IndustrialCaliperKernel.SampleBandProfile(gray, scanStart, scanEnd, averagingThickness, sampleCount, cancellationToken);
                var threshold = IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 4.0);
                var centers = IndustrialCaliperKernel.DetectStripeCenters(profile, threshold, "Auto", sigma: 1.2, maxCenters: 1);
                if (centers.Count == 0)
                {
                    continue;
                }

                var center = IndustrialCaliperKernel.InterpolatePosition(scanStart, scanEnd, centers[0], sampleCount);
                refinedCenters.Add(new Point2d((float)center.X, (float)center.Y));
            }
        }

        if (refinedCenters.Count < 4)
        {
            return false;
        }

        double vx;
        double vy;
        double x0;
        double y0;
        if (fitLoss == GeometryRefinementLoss.L2)
        {
            var points2f = refinedCenters.Select(static point => new Point2f((float)point.X, (float)point.Y)).ToArray();
            var lineParams = Cv2.FitLine(points2f, DistanceTypes.L2, 0, 0.01, 0.01);
            vx = lineParams.Vx;
            vy = lineParams.Vy;
            x0 = lineParams.X1;
            y0 = lineParams.Y1;
            diagnostics["RefineAlgorithm"] = "Cv2.FitLine/L2";
            diagnostics["RefinedPointCount"] = refinedCenters.Count;
            diagnostics["OutlierCount"] = 0;
        }
        else
        {
            var refinement = GeometryRefinementKernel.RefineLine(
                refinedCenters,
                fitLoss,
                cancellationToken: cancellationToken);
            if (!refinement.Success || refinement.Degenerate)
            {
                diagnostics["RefineFailure"] = refinement.FailureReason;
                return false;
            }

            vx = refinement.DirectionX;
            vy = refinement.DirectionY;
            x0 = refinement.CenterX;
            y0 = refinement.CenterY;
            diagnostics = BuildRefinementDiagnostics(refinedCenters.Count, fitLoss, refinement, "HoughSegment");
            diagnostics["EdgeModel"] = caliperOptions.EdgeModel.ToString();
        }

        if (!TryCreateImageSpanFromDirection(vx, vy, x0, y0, gray.Width, gray.Height, out refinedLine))
        {
            return false;
        }

        var lineForResidual = refinedLine;
        var residuals = refinedCenters
            .Select(point => MeasurementGeometryHelper.DistancePointToInfiniteLine(point.X, point.Y, lineForResidual))
            .ToList();
        residualMean = residuals.Average();
        residualMax = residuals.Max();
        diagnostics["ResidualMean"] = residualMean;
        diagnostics["ResidualMax"] = residualMax;

        if (isGaussianDerivative)
        {
            diagnostics["EdgeSigmaPx"] = caliperOptions.SigmaPx;
            diagnostics["EdgeThreshold"] = caliperOptions.EdgeThreshold;
            diagnostics["SamplePitchPx"] = samplePitchPx;
            diagnostics["MeanEdgeLocalizationSigmaPx"] = edgeSigmas!.Count > 0 ? edgeSigmas.Average() : double.NaN;
            diagnostics["EdgeFitResidualRmse"] = edgeRmses!.Count > 0
                ? Math.Sqrt(edgeRmses.Average(static r => r * r))
                : double.NaN;
            diagnostics["EdgeAmbiguityCount"] = ambiguityCount;
            diagnostics["StripeSectionCount"] = stripeSectionCount;
            diagnostics["SingleEdgeSectionCount"] = singleEdgeSectionCount;
        }

        return true;
    }

    private static Dictionary<string, object> BuildRefinementDiagnostics(
        int pointCount,
        GeometryRefinementLoss fitLoss,
        LineGeometryRefinementResult refinement,
        string seedAlgorithm)
    {
        return new Dictionary<string, object>
        {
            ["FitPointCount"] = pointCount,
            ["SeedAlgorithm"] = seedAlgorithm,
            ["RefineAlgorithm"] = $"OrthogonalIRLS/{fitLoss}",
            ["FitLoss"] = fitLoss.ToString(),
            ["RefineConverged"] = refinement.Converged,
            ["RefineIterations"] = refinement.Iterations,
            ["ResidualRmse"] = refinement.ResidualRmse,
            ["ResidualMax"] = refinement.ResidualMax,
            ["RobustScale"] = refinement.RobustScale,
            ["OutlierCount"] = refinement.Weights.Count(weight => weight < 0.25),
            ["SigmaAngleDegrees"] = refinement.SigmaAngleDegrees,
            ["SigmaOffsetPx"] = refinement.SigmaOffset,
            ["Covariance"] = refinement.Covariance,
            ["CovarianceCalibrated"] = false
        };
    }

    private static List<Point2f> CollectEdgePoints(Mat edges, CancellationToken cancellationToken)
    {
        var points = new List<Point2f>();
        for (var y = 0; y < edges.Rows; y++)
        {
            if ((y & 31) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            for (var x = 0; x < edges.Cols; x++)
            {
                if (edges.At<byte>(y, x) > 0)
                {
                    points.Add(new Point2f(x, y));
                }
            }
        }

        return points;
    }

    private static Dictionary<string, object> BuildLinePayload(LineMeasurementResult result)
    {
        var payload = new Dictionary<string, object>
        {
            { "Line", result.Line },
            { "StartX", result.Line.StartX },
            { "StartY", result.Line.StartY },
            { "EndX", result.Line.EndX },
            { "EndY", result.Line.EndY },
            { "Angle", result.Angle },
            { "Length", result.Length },
            { "ResidualMean", result.ResidualMean },
            { "ResidualMax", result.ResidualMax }
        };

        foreach (var kvp in result.Diagnostics)
        {
            payload[kvp.Key] = kvp.Value;
        }

        return payload;
    }

    private static bool TryCreateImageSpan(double rho, double theta, int width, int height, out LineData span)
    {
        if (!LineMeasurementCore.TryCreateImageSpan(rho, theta, width, height, out var coreSpan))
        {
            span = new LineData();
            return false;
        }

        span = new LineData((float)coreSpan.StartX, (float)coreSpan.StartY, (float)coreSpan.EndX, (float)coreSpan.EndY);
        return true;
    }

    private static bool TryCreateImageSpanFromDirection(double vx, double vy, double x0, double y0, int width, int height, out LineData span)
    {
        if (!LineMeasurementCore.TryCreateImageSpanFromDirection(vx, vy, x0, y0, width, height, out var coreSpan))
        {
            span = new LineData();
            return false;
        }

        span = new LineData((float)coreSpan.StartX, (float)coreSpan.StartY, (float)coreSpan.EndX, (float)coreSpan.EndY);
        return true;
    }

    private readonly record struct CaliperRefinementOptions(
        LineEdgeRefinementModel EdgeModel,
        double SigmaPx,
        double EdgeThreshold);

    private readonly record struct LineMeasurementResult(
        LineData Line,
        double Angle,
        double Length,
        double ResidualMean,
        double ResidualMax,
        Dictionary<string, object> Diagnostics);
}
