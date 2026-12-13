// SubpixelEdgeDetectionOperator.cs
// 亚像素边缘检测算子
// 提供亚像素级边缘定位与结果输出
// 作者：蘅芜君
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "亚像素边缘",
    Description = "Non-industrial reference / 非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级验证。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    Lifecycle = OperatorLifecycle.Reference,
    LifecycleNote = "非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级精度验证。",
    IconName = "edge-subpixel",
    Tags = new[] { "experimental", "non-industrial-reference", "subpixel-edge" }
)]
[AlgorithmInfo(
    Name = "多引擎亚像素边缘定位（Devernay连续高斯导数 / Steger海森特征 / 法向梯度插值）",
    CoreApi = "Cv2.SepFilter2D -> DevernaySubpixelEdgeEngine.DetectFromGradients | StegerSubpixelEdgeDetector.DetectEdges | Cv2.Canny -> Cv2.Sobel -> Cv2.Remap(抛物线/对数高斯三点拟合)",
    ImplementationStrategy = "提供三类亚像素边缘参考引擎：Devernay 模式利用可分离连续高斯一阶导数核计算 64 位浮点梯度，执行轴对齐一维抛物线亚像素非极大值抑制与双阈值滞后边缘链连接；Steger 模式基于海森矩阵二阶方向导数零交叉提取亚像素边缘；GradientInterp 与 GaussianFit 模式在 Canny 边缘候选点上沿 Sobel 梯度法向双线性重采样 M(-1)/M(0)/M(+1) 执行三点二次或对数高斯峰值偏移修正（钳位至 ±0.5 px）。",
    TimeComplexity = "O(W*H*K_sigma + E)（K_sigma 为与 Sigma 成正比的一维高斯核长，E 为候选边缘点数）",
    TypicalLatency = "1080p 图像 GradientInterp/GaussianFit/Devernay 模式通常 8~30 ms；Steger 海森二阶导特征分解开销较高，约 20~80 ms",
    SpaceComplexity = "O(W*H + E)",
    SuitableUseCases = new[] { "需要获取亚像素浮点坐标（X, Y）与局部梯度法向量（NormalX, NormalY）的边缘轮廓预提取、几何拟合前端研究与算法原型对比。", "阶跃边缘场景下采用 Devernay 连续高斯导数模式获取无栅格阶梯伪影的平滑亚像素边缘链。" },
    UnsuitableUseCases = new[] { "未经现场光学标定、重复性验证与 GR&R 量具分析签核的严苛工业尺寸计量终检（当前生命周期为 Reference 非工业定型参考实现）。" },
    KnownLimitations = new[] { "所有模式均每次在输出图上逐点绘制圆点与法向短线，全图高密度纹理产生数万边缘点时可视化渲染开销显著。", "GradientInterp/GaussianFit 分支中非单通道输入直接按 BGR2GRAY 转换（4 通道 BGRA 输入建议使用 Devernay 模式或先行转灰度）。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(DevernaySubpixelEdgeEngine))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取亚像素边缘点的单通道灰度图或多通道彩色图像。")]
[OutputPort("Image", "可视化结果图", PortDataType.Image, Description = "在原图副本上绘制绿色亚像素边缘圆点、5 px 蓝色单位法向矢量短线与边缘计数标题的可视化图像。")]
[OutputPort("Edges", "亚像素边缘点集", PortDataType.Any, Description = "亚像素边缘点字典列表（List<Dictionary<string, object>>，每项包含浮点坐标 X、Y，单位梯度法向量 NormalX、NormalY 及梯度强度 Strength）。")]
[OperatorParam("LowThreshold", "Low Threshold", "double", DefaultValue = 50.0, Min = 0.0, Max = 255.0, Description = "双阈值滞后边缘追踪的低梯度阈值（0~255，用于连接与强边缘相邻的连续弱边缘点，须小于高阈值）。")]
[OperatorParam("HighThreshold", "High Threshold", "double", DefaultValue = 150.0, Min = 0.0, Max = 255.0, Description = "双阈值滞后边缘追踪的高梯度阈值（0~255，梯度强度达到该值的像素作为可靠边缘链起始种子）。")]
[OperatorParam("Sigma", "Gaussian Sigma", "double", DefaultValue = 1.0, Min = 0.1, Max = 10.0, Description = "高斯一阶/二阶导数或前置高斯平滑的空间尺度标准差 σ（0.1~10.0 px，σ 越大抗噪越强但紧密平行双边缘易融合）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "GradientInterp", Options = new[] { "Steger|Steger海森特征脊线亚像素", "GradientInterp|GradientInterp法向梯度抛物线插值", "GaussianFit|GaussianFit法向对数高斯三点拟合", "Devernay|Devernay连续高斯导数亚像素" }, Description = "亚像素定位算法：Devernay 采用连续高斯一阶导数与一维亚像素 NMS 链码追踪，Steger 采用海森二阶导特征，GradientInterp/GaussianFit 基于 Canny 候选点沿法向插值。")]
[OperatorParam("EdgeThreshold", "Steger Edge Threshold", "double", DefaultValue = 10.0, Min = 0.0, Max = 1000.0, Description = "仅在 Steger 海森特征模式下生效的最小边缘响应强度过滤阈值（0~1000，其余三种模式下不参与计算）。")]
public class SubpixelEdgeDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.SubpixelEdgeDetection;

    public SubpixelEdgeDetectionOperator(ILogger<SubpixelEdgeDetectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var lowThreshold = GetDoubleParam(@operator, "LowThreshold", 50.0, min: 0.0, max: 255.0);
        var highThreshold = GetDoubleParam(@operator, "HighThreshold", 150.0, min: 0.0, max: 255.0);
        var sigma = GetDoubleParam(@operator, "Sigma", 1.0, min: 0.1, max: 10.0);
        var method = GetStringParam(@operator, "Method", "GradientInterp");
        var edgeThreshold = GetDoubleParam(@operator, "EdgeThreshold", 10.0, min: 0.0, max: 1000.0);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        return RunCpuBoundWork(() =>
        {
            var resultImage = src.Clone();
            var isSteger = method.Equals("Steger", StringComparison.OrdinalIgnoreCase);
            var isDevernay = method.Equals("Devernay", StringComparison.OrdinalIgnoreCase);

            List<SubpixelEdgePoint> edgePoints;
            int contourCount;
            if (isSteger)
            {
                using var detector = new StegerSubpixelEdgeDetector
                {
                    Sigma = sigma,
                    EdgeThreshold = edgeThreshold,
                    MaxOffset = 0.5
                };

                edgePoints = detector.DetectEdges(src, lowThreshold, highThreshold);
                contourCount = edgePoints.Count > 0 ? 1 : 0;
            }
            else if (isDevernay)
            {
                (edgePoints, contourCount) = DetectEdgesDevernay(src, lowThreshold, highThreshold, sigma, cancellationToken);
            }
            else
            {
                (edgePoints, contourCount) = DetectEdgesTraditional(src, lowThreshold, highThreshold, sigma, method);
            }

            foreach (var point in edgePoints)
            {
                var px = (int)Math.Round(point.X);
                var py = (int)Math.Round(point.Y);
                Cv2.Circle(resultImage, new Point(px, py), 1, new Scalar(0, 255, 0), -1);
                var endX = (int)Math.Round(point.X + (point.NormalX * 5));
                var endY = (int)Math.Round(point.Y + (point.NormalY * 5));
                Cv2.Line(resultImage, new Point(px, py), new Point(endX, endY), new Scalar(255, 0, 0), 1);
            }

            Cv2.PutText(
                resultImage,
                $"{method}: {edgePoints.Count} edges",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.7,
                new Scalar(255, 255, 0),
                2);

            var subpixelEdges = edgePoints.Select(p => new Dictionary<string, object>
            {
                { "X", p.X },
                { "Y", p.Y },
                { "NormalX", p.NormalX },
                { "NormalY", p.NormalY },
                { "Strength", p.Strength }
            }).ToList();

            var algorithmClass = isSteger
                ? "HessianRidgeSubpixel"
                : isDevernay
                    ? "DevernayGaussianSubpixel"
                    : "GradientInterpolationRefinement";

            var methodDisclosure = isSteger
                ? "Steger Hessian-ridge detector"
                : isDevernay
                    ? "Devernay continuous Gaussian-derivative subpixel NMS with hysteresis chaining"
                    : "Gradient/interpolation refinement";

            var diagnostics = isSteger
                ? new[]
                {
                    "Steger mode follows a Hessian-ridge subpixel detector but is shipped as a non-industrial reference implementation.",
                    "It must not be presented as a replacement for a validated industrial subpixel metrology model without golden data, calibration, repeatability, and GR&R evidence."
                }
                : isDevernay
                    ? new[]
                    {
                        "Devernay mode computes separable continuous Gaussian first derivatives with axis-aligned 1D subpixel non-maxima suppression and hysteresis contour chaining.",
                        "Application-level calibration, repeatability, and GR&R verification are still required before metrology sign-off."
                    }
                    : new[]
                    {
                        "GradientInterp/GaussianFit are lightweight gradient/interpolation refinements on top of binary edge candidates.",
                        "They are not Zernike moments and must not be presented as a replacement for a validated industrial subpixel metrology model."
                    };

            // Keep the diagnostics conservative so lightweight refinements are not presented as a metrology guarantee.
            var additionalData = new Dictionary<string, object>
            {
                { "Edges", subpixelEdges },
                { "EdgeCount", edgePoints.Count },
                { "ContourCount", contourCount },
                { "Method", method },
                { "SigmaUsed", sigma },
                { "AlgorithmClass", algorithmClass },
                { "MethodDisclosure", methodDisclosure },
                { "CapabilityLevel", "NonIndustrialReference" },
                { "IndustrialGradeModel", false },
                { "NotIndustrialMetrologyModel", true },
                { "RequiresApplicationValidation", true },
                { "Diagnostics", diagnostics }
            };

            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData));
        }, cancellationToken);
    }

    private static (List<SubpixelEdgePoint> points, int contourCount) DetectEdgesDevernay(
        Mat src,
        double lowThreshold,
        double highThreshold,
        double sigma,
        CancellationToken cancellationToken)
    {
        if (src.Cols < 3 || src.Rows < 3)
        {
            return (new List<SubpixelEdgePoint>(), 0);
        }

        using var gray = new Mat();
        if (src.Channels() == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
        }
        else if (src.Channels() > 1)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            src.CopyTo(gray);
        }

        using var gray64F = new Mat();
        gray.ConvertTo(gray64F, MatType.CV_64F);

        var (smoothKernel, derivKernel, _) = DevernaySubpixelEdgeEngine.CreateGaussianKernels(sigma);
        using var smoothKernelMat = Mat.FromArray(smoothKernel);
        using var derivKernelMat = Mat.FromArray(derivKernel);
        using var gradXMat = new Mat();
        using var gradYMat = new Mat();

        Cv2.SepFilter2D(gray64F, gradXMat, MatType.CV_64F, derivKernelMat, smoothKernelMat, borderType: BorderTypes.Replicate);
        Cv2.SepFilter2D(gray64F, gradYMat, MatType.CV_64F, smoothKernelMat, derivKernelMat, borderType: BorderTypes.Replicate);

        var gradX = CopyMatToFlatDoubleArray(gradXMat);
        var gradY = CopyMatToFlatDoubleArray(gradYMat);

        var result = DevernaySubpixelEdgeEngine.DetectFromGradients(
            gradX,
            gradY,
            src.Cols,
            src.Rows,
            lowThreshold,
            highThreshold,
            cancellationToken: cancellationToken);

        var edgePoints = new List<SubpixelEdgePoint>(result.Points.Count);
        for (var i = 0; i < result.Points.Count; i++)
        {
            var pt = result.Points[i];
            edgePoints.Add(new SubpixelEdgePoint
            {
                X = pt.X,
                Y = pt.Y,
                NormalX = pt.NormalX,
                NormalY = pt.NormalY,
                Strength = pt.Strength
            });
        }

        return (edgePoints, result.ContourCount);
    }

    private static double[] CopyMatToFlatDoubleArray(Mat mat)
    {
        var width = mat.Cols;
        var height = mat.Rows;
        var buffer = new double[width * height];
        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var stepBytes = mat.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = IntPtr.Add(mat.Data, (int)(y * stepBytes));
            Marshal.Copy(rowPtr, buffer, y * width, width);
        }

        return buffer;
    }

    private (List<SubpixelEdgePoint> points, int contourCount) DetectEdgesTraditional(
        Mat src,
        double lowThreshold,
        double highThreshold,
        double sigma,
        string method)
    {
        var edgePoints = new List<SubpixelEdgePoint>();

        using var gray = new Mat();
        if (src.Channels() > 1)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            src.CopyTo(gray);
        }

        using var blurred = new Mat();
        var kernelSize = Math.Max(3, ((int)(sigma * 6)) | 1);
        Cv2.GaussianBlur(gray, blurred, new Size(kernelSize, kernelSize), sigma);

        using var edges = new Mat();
        Cv2.Canny(blurred, edges, lowThreshold, highThreshold);
        Cv2.FindContours(edges, out var contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);

        using var sobelX = new Mat();
        using var sobelY = new Mat();
        using var gradMag = new Mat();
        Cv2.Sobel(blurred, sobelX, MatType.CV_64F, 1, 0, 3);
        Cv2.Sobel(blurred, sobelY, MatType.CV_64F, 0, 1, 3);
        Cv2.Magnitude(sobelX, sobelY, gradMag);

        var candidates = BuildCandidates(contours, gray, sobelX, sobelY);
        if (candidates.Count == 0)
        {
            return (edgePoints, contours.Length);
        }

        // 沿法向采样浮点梯度幅值 M(-1), M(0), M(+1)（而非单调变化的原始灰度值）；仅转换一次 CV_32FC1 供双向复用
        using var gradMag32F = new Mat();
        gradMag.ConvertTo(gradMag32F, MatType.CV_32FC1);
        var m1Values = SampleAlongGradient(gradMag32F, candidates, -1.0);
        var m3Values = SampleAlongGradient(gradMag32F, candidates, 1.0);
        var isGaussianFit = method.Equals("GaussianFit", StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var m1 = m1Values[i];
            var m2 = candidate.Strength;
            var m3 = m3Values[i];

            if (m2 <= 1e-6)
            {
                continue;
            }

            double offset = 0.0;
            if (m2 >= m1 && m2 >= m3)
            {
                if (isGaussianFit)
                {
                    var ln1 = Math.Log(Math.Max(m1, 1e-9));
                    var ln2 = Math.Log(Math.Max(m2, 1e-9));
                    var ln3 = Math.Log(Math.Max(m3, 1e-9));
                    var lnDenom = ln1 - (2.0 * ln2) + ln3;
                    if (Math.Abs(lnDenom) > 1e-10)
                    {
                        offset = 0.5 * (ln1 - ln3) / lnDenom;
                    }
                }
                else
                {
                    var denom = m1 - (2.0 * m2) + m3;
                    if (Math.Abs(denom) > 1e-10)
                    {
                        offset = 0.5 * (m1 - m3) / denom;
                    }
                }
            }

            if (!double.IsFinite(offset) || Math.Abs(offset) > 1.0)
            {
                continue;
            }

            offset = Math.Clamp(offset, -0.5, 0.5);

            edgePoints.Add(new SubpixelEdgePoint
            {
                X = candidate.X + (offset * candidate.DxNorm),
                Y = candidate.Y + (offset * candidate.DyNorm),
                NormalX = candidate.DxNorm,
                NormalY = candidate.DyNorm,
                Strength = candidate.Strength
            });
        }

        return (edgePoints, contours.Length);
    }

    private static List<TraditionalCandidate> BuildCandidates(
        IEnumerable<Point[]> contours,
        Mat gray,
        Mat sobelX,
        Mat sobelY)
    {
        var candidates = new List<TraditionalCandidate>();
        var visited = new HashSet<(int X, int Y)>();
        foreach (var contour in contours)
        {
            foreach (var point in contour)
            {
                var x = point.X;
                var y = point.Y;

                if (x <= 0 || x >= gray.Width - 1 || y <= 0 || y >= gray.Height - 1 || !visited.Add((x, y)))
                {
                    continue;
                }

                var dx = sobelX.At<double>(y, x);
                var dy = sobelY.At<double>(y, x);
                var gradMag = Math.Sqrt((dx * dx) + (dy * dy));
                if (gradMag < 1e-6)
                {
                    continue;
                }

                candidates.Add(new TraditionalCandidate
                {
                    X = x,
                    Y = y,
                    DxNorm = dx / gradMag,
                    DyNorm = dy / gradMag,
                    Strength = gradMag
                });
            }
        }

        return candidates;
    }

    private static double[] SampleAlongGradient(Mat gradMag32F, IReadOnlyList<TraditionalCandidate> candidates, double direction)
    {
        using var mapX = new Mat(candidates.Count, 1, MatType.CV_32FC1);
        using var mapY = new Mat(candidates.Count, 1, MatType.CV_32FC1);
        for (var i = 0; i < candidates.Count; i++)
        {
            mapX.Set(i, 0, (float)(candidates[i].X + (direction * candidates[i].DxNorm)));
            mapY.Set(i, 0, (float)(candidates[i].Y + (direction * candidates[i].DyNorm)));
        }

        using var sampled = new Mat();
        Cv2.Remap(gradMag32F, sampled, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Replicate);

        var values = new double[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            values[i] = sampled.At<float>(i, 0);
        }

        return values;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var lowThreshold = GetDoubleParam(@operator, "LowThreshold", 50.0);
        if (lowThreshold < 0 || lowThreshold > 255)
        {
            return ValidationResult.Invalid("LowThreshold must be between 0 and 255.");
        }

        var highThreshold = GetDoubleParam(@operator, "HighThreshold", 150.0);
        if (highThreshold < 0 || highThreshold > 255)
        {
            return ValidationResult.Invalid("HighThreshold must be between 0 and 255.");
        }

        if (lowThreshold >= highThreshold)
        {
            return ValidationResult.Invalid("LowThreshold must be smaller than HighThreshold.");
        }

        var sigma = GetDoubleParam(@operator, "Sigma", 1.0);
        if (sigma < 0.1 || sigma > 10.0)
        {
            return ValidationResult.Invalid("Sigma must be between 0.1 and 10.0.");
        }

        var method = GetStringParam(@operator, "Method", "GradientInterp");
        var validMethods = new[] { "Steger", "GradientInterp", "GaussianFit", "Devernay" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"Method must be one of: {string.Join(", ", validMethods)}");
        }

        var edgeThreshold = GetDoubleParam(@operator, "EdgeThreshold", 10.0);
        if (edgeThreshold < 0 || edgeThreshold > 1000)
        {
            return ValidationResult.Invalid("EdgeThreshold must be between 0 and 1000.");
        }

        return ValidationResult.Valid();
    }

    private sealed class TraditionalCandidate
    {
        public int X { get; init; }
        public int Y { get; init; }
        public double DxNorm { get; init; }
        public double DyNorm { get; init; }
        public double Strength { get; init; }
    }
}
