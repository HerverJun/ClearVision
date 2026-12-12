using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "ORB特征匹配",
    Description = "使用 ORB 特征和单应性校验进行快速模板定位。",
    CategoryId = OperatorCategoryId.MatchingAndLocalization,
    IconName = "orb-match"
)]
[InputPort("Image", "搜索图像", PortDataType.Image, IsRequired = true, Description = "待检索的场景图像，支持单通道灰度图或多通道彩色图（内部自动转灰度提取 ORB 特征）。")]
[InputPort("Template", "模板图像", PortDataType.Image, IsRequired = false, Description = "可选在线模板图像；连接后优先于 TemplatePath 参数提取模板 ORB 描述子。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了透视投影四边形、代表匹配点及 OK/NG 内点统计叠加文本的可视化图像。")]
[OutputPort("Position", "匹配位置", PortDataType.Point, Description = "按 OriginMode 计算并经单应矩阵投影到场景图像中的目标参考点像素坐标 (X, Y)。")]
[OutputPort("MatchPoint", "代表匹配点", PortDataType.Point, Description = "最优特征匹配对在场景图像中的关键点像素坐标；无匹配时回退为图像中心。")]
[OutputPort("IsMatch", "是否匹配", PortDataType.Boolean, Description = "单应性矩阵几何与内点校验是否通过，true 表示定位成功，false 表示业务级 NG。")]
[OutputPort("Score", "匹配分数", PortDataType.Float, Description = "基于内点比例与重投影误差计算的单应性几何验证分数（0~1）。")]
[OperatorParam("TemplatePath", "模板路径", "file", DefaultValue = "", Description = "离线模板图像文件路径；仅在未连接 Template 输入端口时生效，内部按文件指纹缓存特征。")]
[OperatorParam("MaxFeatures", "最大特征点", "int", DefaultValue = 500, Min = 100, Max = 2000, Description = "ORB 检测器在单幅图像中提取并保留的最大特征点数量上限（100~2000）。")]
[OperatorParam("ScaleFactor", "尺度因子", "double", DefaultValue = 1.2, Min = 1.0, Max = 2.0, Description = "ORB 图像金字塔相邻层之间的降采样尺度倍率（1.0~2.0，默认 1.2）。")]
[OperatorParam("NLevels", "金字塔层数", "int", DefaultValue = 8, Min = 1, Max = 12, Description = "ORB 多尺度特征提取构建的图像金字塔总层数（1~12 层）。")]
[OperatorParam("EdgeThreshold", "边缘阈值", "int", DefaultValue = 31, Min = 3, Max = 100, Description = "图像边界周围不提取 ORB 特征点的安全留边像素宽度（3~100 px，需匹配描述子块大小）。")]
[OperatorParam("EnableSymmetryTest", "对称测试", "bool", DefaultValue = true, Description = "是否启用模板与场景双向互为最优匹配的对称性过滤，开启后可有效降低误匹配率。")]
[OperatorParam("MinMatchCount", "最小匹配数", "int", DefaultValue = 10, Min = 3, Max = 100, Description = "通过单应性校验所需的最小有效匹配对与最小内点数量阈值（3~100）。")]
[OperatorParam("EnableCandidateProfile", "Enable Candidate Profile", "bool", DefaultValue = false, Description = "是否启用预设候选参数配置覆盖当前手动设置的 ORB 提取与校验阈值。")]
[OperatorParam("CandidateProfile", "Candidate Profile", "enum", DefaultValue = "default", Options = new[] { "default|默认配置", "replay_safe_dense_strict|ORB高密严格回放配置" }, Description = "预设候选参数配置方案；选为 replay_safe_dense_strict 且启用时套用高密特征与严格比值阈值。")]
[OutputPort("InlierRatio", "内点比例", PortDataType.Float, Description = "RANSAC 单应性拟合内点数占有效候选匹配总数的比例（0~1）。")]
[OutputPort("MeanReprojectionError", "平均重投影误差", PortDataType.Float, Description = "单应性内点投影坐标与场景匹配点之间的平均欧氏距离误差（单位：px）。")]
[OutputPort("MaxReprojectionError", "最大重投影误差", PortDataType.Float, Description = "单应性内点集合中的最大单点重投影距离误差（单位：px）。")]
[OutputPort("AreaRatio", "投影面积比", PortDataType.Float, Description = "模板四角投影四边形面积与原始模板图像面积的比值，用于检测退化或尺度异常。")]
[OutputPort("CornersInsideCount", "视场内角点数", PortDataType.Integer, Description = "模板四个角点经单应矩阵投影后落在场景图像边界内的角点个数（0~4）。")]
[OutputPort("ProjectedCenterInside", "投影中心在视场内", PortDataType.Boolean, Description = "模板中心经单应矩阵投影后是否位于场景图像有效范围内。")]
[OutputPort("Corners", "投影角点", PortDataType.PointList, Description = "模板图像四个角点按序投影到场景图像后的像素坐标列表（4 个 Position 点）。")]
[OutputPort("HomographyFailureReason", "单应性失败原因", PortDataType.String, Description = "单应性估计或几何校验未通过时的诊断原因说明，匹配成功时为空字符串。")]
[OperatorParam("MatchRatio", "Match Ratio (Lowe's)", "double", DefaultValue = 0.75, Min = 0.5, Max = 0.95, Description = "Lowe 次近邻距离比值阈值（0.5~0.95），仅保留最近邻汉明距离小于该比值乘以次近邻距离的匹配。")]
[OperatorParam("RansacThreshold", "RANSAC Threshold (px)", "double", DefaultValue = 5.0, Min = 0.5, Max = 10.0, Description = "RANSAC 单应性估计判定内点的最大允许重投影误差阈值（0.5~10.0 px）。")]
[OperatorParam("MinInlierRatio", "Min Inlier Ratio", "double", DefaultValue = 0.25, Min = 0.1, Max = 1.0, Description = "单应性几何校验通过所需的最小内点比例阈值（0.1~1.0）。")]
[OperatorParam("AllowCenterOnlyProjection", "Allow Center-Only Projection", "bool", DefaultValue = false, Description = "当目标部分出界导致角点落在图像外时，是否允许仅凭投影中心在视场内判定校验通过。")]
[OperatorParam("FastThreshold", "ORB FAST Threshold", "int", DefaultValue = 20, Min = 1, Max = 100, Description = "ORB 内部 FAST 角点检测像素亮度差阈值（1~100），越小对弱对比角点越敏感。")]
[OperatorParam("OriginMode", "Origin Mode", "enum", DefaultValue = "Center", Options = new[] { "Center|中心", "TopLeft|左上角", "Custom|自定义" }, Description = "输出 Position 参考点在模板坐标系中的基准位置模式（中心、左上角或自定义坐标）。")]
[OperatorParam("OriginX", "Origin X", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 X 像素坐标（单位：px）。")]
[OperatorParam("OriginY", "Origin Y", "double", DefaultValue = 0.0, Description = "当 OriginMode 为 Custom 时，自定义参考原点在模板图像中的 Y 像素坐标（单位：px）。")]
[AlgorithmInfo(
    Name = "ORB 单应性局部特征匹配",
    CoreApi = "OpenCvSharp.ORB 特征提取 + BFMatcher(Hamming) 汉明匹配 + FindHomography(RANSAC) 单应性拟合",
    ImplementationStrategy = "从场景图与模板图提取带方向多尺度 ORB 二进制描述子，经 Lowe 距离比值与可选双向对称测试筛选候选匹配对，再通过 RANSAC 估计单应性矩阵并执行几何合法性验证，输出 Position、MatchPoint、Score 及 NG 诊断指标。",
    TimeComplexity = "O(P + T*S)，其中 P 为图像像素数，T 与 S 分别为保留的模板与场景描述子数量",
    TypicalLatency = "FeatureMatchContractRunner 基准：合成契约图像 22 个用例全部通过，平均耗时约 7.6 ms。",
    SpaceComplexity = "O(P + T + S)，另加 TemplatePath 模式下容量受限的进程内静态模板特征缓存。",
    SuitableUseCases = new[]
    {
        "模板包含充足可重复 FAST/Harris 角点时的快速实时特征定位。",
        "目标存在任意平面旋转与一定尺度/轻微透视变化的平面位姿估计。",
        "依赖 IsMatch 与 FailureReason 进行业务判定的契约式视觉流水线。"
    },
    UnsuitableUseCases = new[]
    {
        "弱纹理、光滑曲面或强重复网格图案模板（二进制描述子易产生歧义匹配）。",
        "要求标定物理中心或亚像素边缘拟合精度的精密几何计量任务。",
        "背景纹理极度密集且未配置 ROI 或未调优阈值的大图全帧搜索。"
    },
    KnownLimitations = new[]
    {
        "Score 为基于单应性内点证据计算的几何验证得分，而非描述子汉明距离。",
        "MatchRatio、RansacThreshold、MinMatchCount、MinInlierRatio 与 FastThreshold 建议通过回放数据验证调优。",
        "TemplatePath 模式采用按文件指纹与 ORB 参数配置索引的容量受限进程内缓存。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class OrbFeatureMatchOperator : FeatureMatchOperatorBase
{
    public override OperatorType OperatorType => OperatorType.OrbFeatureMatch;

    public OrbFeatureMatchOperator(ILogger<OrbFeatureMatchOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像。"));
        }

        var templatePath = GetStringParam(@operator, "TemplatePath", "");
        var maxFeatures = GetIntParam(@operator, "MaxFeatures", 500, min: 100, max: 2000);
        var scaleFactor = GetDoubleParam(@operator, "ScaleFactor", 1.2, min: 1.0, max: 2.0);
        var nLevels = GetIntParam(@operator, "NLevels", 8, min: 1, max: 12);
        var edgeThreshold = GetIntParam(@operator, "EdgeThreshold", 31, min: 3, max: 100);
        var enableSymmetryTest = GetBoolParam(@operator, "EnableSymmetryTest", true);
        var minMatchCount = GetIntParam(@operator, "MinMatchCount", 10, min: 3, max: 100);
        var matchRatio = GetDoubleParam(@operator, "MatchRatio", 0.75, min: 0.5, max: 0.95);
        var ransacThreshold = GetDoubleParam(@operator, "RansacThreshold", 5.0, min: 0.5, max: 10.0);
        var minInlierRatio = GetDoubleParam(@operator, "MinInlierRatio", 0.25, min: 0.1, max: 1.0);
        var allowCenterOnlyProjection = GetBoolParam(@operator, "AllowCenterOnlyProjection", false);
        var fastThreshold = GetIntParam(@operator, "FastThreshold", 20, min: 1, max: 100);
        var candidateProfile = ResolveFeatureMatchCandidateProfile(@operator);
        if (candidateProfile.Enabled && candidateProfile.Name == "replay_safe_dense_strict")
        {
            maxFeatures = 2000;
            edgeThreshold = 10;
            minMatchCount = 6;
            matchRatio = 0.70;
            ransacThreshold = 7.0;
            minInlierRatio = 0.25;
            allowCenterOnlyProjection = false;
            fastThreshold = 16;
            candidateProfile = candidateProfile with { Applied = true };
        }

        var srcImage = imageWrapper.GetMat();
        using var srcGray = ToGray(srcImage);
        using var orb = ORB.Create(maxFeatures, (float)scaleFactor, nLevels, edgeThreshold, 0, 2, ORBScoreType.Harris, 31, fastThreshold);

        var srcDescriptors = new Mat();
        orb.DetectAndCompute(srcGray, null, out KeyPoint[] srcKeyPoints, srcDescriptors);
        if (srcKeyPoints.Length < 4 || srcDescriptors.Empty())
        {
            srcDescriptors.Dispose();
            return Task.FromResult(CreateFailedOutput(srcImage, "场景特征点不足。", 0, 0, candidateProfile));
        }

        Mat? templateImage = null;
        Mat? templateDescriptors = null;
        KeyPoint[]? templateKeyPoints = null;
        var disposeTemplateImage = false;

        try
        {
            if (TryGetInputImage(inputs, "Template", out var templateWrapper) && templateWrapper != null)
            {
                templateImage = templateWrapper.GetMat();
                using var templateGray = ToGray(templateImage);
                templateDescriptors = new Mat();
                orb.DetectAndCompute(templateGray, null, out templateKeyPoints, templateDescriptors);
            }
            else if (!string.IsNullOrWhiteSpace(templatePath))
            {
                var cached = GetOrLoadTemplate(
                    templatePath,
                    $"ORB:{maxFeatures}:{scaleFactor:F3}:{nLevels}:{edgeThreshold}:{fastThreshold}",
                    templateGray =>
                    {
                        var descriptors = new Mat();
                        orb.DetectAndCompute(templateGray, null, out KeyPoint[] keyPoints, descriptors);
                        return (keyPoints, descriptors);
                    });

                if (cached.HasValue)
                {
                    (templateImage, templateKeyPoints, templateDescriptors) = cached.Value;
                    disposeTemplateImage = true;
                }
            }

            if (templateImage == null || templateKeyPoints == null || templateKeyPoints.Length < 4 || templateDescriptors == null || templateDescriptors.Empty())
            {
                return Task.FromResult(CreateFailedOutput(srcImage, "模板特征点不足。", 0, 0, candidateProfile));
            }

            var (filteredTemplateKeyPoints, filteredTemplateDescriptors) = FilterFeatures(templateKeyPoints, templateDescriptors, maxFeatures);
            templateDescriptors.Dispose();
            templateDescriptors = filteredTemplateDescriptors;
            templateKeyPoints = filteredTemplateKeyPoints;

            List<DMatch> goodMatches;
            if (enableSymmetryTest)
            {
                goodMatches = MatchWithSymmetryTest(templateDescriptors, srcDescriptors, matchRatio);
            }
            else
            {
                using var matcher = new BFMatcher(NormTypes.Hamming, crossCheck: false);
                var matches = matcher.KnnMatch(templateDescriptors, srcDescriptors, k: 2);
                goodMatches = new List<DMatch>();
                foreach (var match in matches)
                {
                    if (match.Length >= 2 && match[0].Distance < matchRatio * match[1].Distance)
                    {
                        goodMatches.Add(match[0]);
                    }
                }
            }

            var (homography, corners, metrics) = EstimateAndVerifyHomography(
                templateKeyPoints,
                srcKeyPoints,
                goodMatches,
                new Size(templateImage.Width, templateImage.Height),
                srcImage.Size(),
                ransacThreshold,
                minMatchCount,
                minInliers: minMatchCount,
                minInlierRatio,
                allowCenterOnlyProjection);
            var origin = ResolveReferenceOrigin(@operator, templateImage.Size());

            var verificationScore = HomographyVerificationHelper.ComputeVerificationScore(metrics, ransacThreshold);
            var isMatch = metrics.VerificationPassed;
            var resultImage = srcImage.Clone();
            var boxColor = isMatch ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);

            if (homography != null && !homography.Empty() && isMatch)
            {
                DrawPerspectiveBox(resultImage, homography, templateImage.Width, templateImage.Height, boxColor);
            }

            var representativePoint = new Point(resultImage.Width / 2, resultImage.Height / 2);
            if (goodMatches.Count > 0)
            {
                var bestMatch = goodMatches[0];
                representativePoint = new Point(
                    (int)srcKeyPoints[bestMatch.TrainIdx].Pt.X,
                    (int)srcKeyPoints[bestMatch.TrainIdx].Pt.Y);
                Cv2.DrawMarker(resultImage, representativePoint, boxColor, MarkerTypes.Cross, 20, 2);
            }

            var position = TryProjectReferencePoint(homography, origin, corners, out var projectedCenter)
                ? projectedCenter
                : new Position(representativePoint.X, representativePoint.Y);

            Cv2.PutText(
                resultImage,
                $"{(isMatch ? "OK" : "NG")}: Inliers={metrics.InlierCount}/{metrics.MatchCount}",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                boxColor,
                2);

            if (!isMatch && !string.IsNullOrWhiteSpace(metrics.FailureReason))
            {
                Cv2.PutText(
                    resultImage,
                    ToOpenCvOverlayText(metrics.FailureReason),
                    new Point(10, 60),
                    HersheyFonts.HersheySimplex,
                    0.5,
                    boxColor,
                    2);
            }

            homography?.Dispose();

            var outputData = new Dictionary<string, object>
            {
                { "IsMatch", isMatch },
                { "Score", verificationScore },
                { "Inliers", metrics.InlierCount },
                { "TotalMatches", metrics.MatchCount },
                { "InlierRatio", metrics.InlierRatio },
                { "Position", position },
                { "MatchPoint", new Position(representativePoint.X, representativePoint.Y) },
                { "X", position.X },
                { "Y", position.Y },
                { "ScoreDefinition", "HomographyVerificationScore" },
                { "FailureReason", metrics.FailureReason },
                { "HomographyFailureReason", metrics.FailureReason },
                { "MeanReprojectionError", metrics.MeanReprojectionError },
                { "MaxReprojectionError", metrics.MaxReprojectionError },
                { "AreaRatio", metrics.AreaRatio },
                { "CornersInsideCount", metrics.CornersInsideCount },
                { "ProjectedCenterInside", metrics.ProjectedCenterInside },
                { "Corners", corners.Select(c => new Position(c.X, c.Y)).ToList() },
                { "OriginMode", GetStringParam(@operator, "OriginMode", "Center") }
            };
            AddFeatureMatchCandidateProfileOutputs(outputData, candidateProfile);

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, outputData)));
        }
        finally
        {
            srcDescriptors.Dispose();
            templateDescriptors?.Dispose();
            if (disposeTemplateImage)
            {
                templateImage?.Dispose();
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var candidateValidation = ValidateFeatureMatchCandidateProfile(@operator, "replay_safe_dense_strict");
        if (!candidateValidation.IsValid)
        {
            return candidateValidation;
        }

        var maxFeatures = GetIntParam(@operator, "MaxFeatures", 500);
        if (maxFeatures < 100 || maxFeatures > 2000)
        {
            return ValidationResult.Invalid("最大特征点必须在 100-2000 之间。");
        }

        var scaleFactor = GetDoubleParam(@operator, "ScaleFactor", 1.2);
        if (scaleFactor < 1.0 || scaleFactor > 2.0)
        {
            return ValidationResult.Invalid("尺度因子必须在 1.0-2.0 之间。");
        }

        var minMatchCount = GetIntParam(@operator, "MinMatchCount", 10);
        if (minMatchCount < 3 || minMatchCount > 100)
        {
            return ValidationResult.Invalid("最小匹配数必须在 3-100 之间。");
        }

        var matchRatio = GetDoubleParam(@operator, "MatchRatio", 0.75);
        if (matchRatio < 0.5 || matchRatio > 0.95)
        {
            return ValidationResult.Invalid("MatchRatio must be between 0.5 and 0.95.");
        }

        var ransacThreshold = GetDoubleParam(@operator, "RansacThreshold", 5.0);
        if (ransacThreshold < 0.5 || ransacThreshold > 10.0)
        {
            return ValidationResult.Invalid("RansacThreshold must be between 0.5 and 10.0.");
        }

        var minInlierRatio = GetDoubleParam(@operator, "MinInlierRatio", 0.25);
        if (minInlierRatio < 0.1 || minInlierRatio > 1.0)
        {
            return ValidationResult.Invalid("MinInlierRatio must be between 0.1 and 1.0.");
        }

        var fastThreshold = GetIntParam(@operator, "FastThreshold", 20);
        if (fastThreshold < 1 || fastThreshold > 100)
        {
            return ValidationResult.Invalid("FastThreshold must be between 1 and 100.");
        }

        return ValidationResult.Valid();
    }

    private static Mat ToGray(Mat src)
    {
        if (src.Channels() == 1)
        {
            return src.Clone();
        }

        var gray = new Mat();
        Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    private OperatorExecutionOutput CreateFailedOutput(
        Mat input,
        string reason,
        int inliers,
        int totalMatches,
        FeatureMatchCandidateProfile candidateProfile)
    {
        var output = input.Clone();
        Cv2.PutText(output, $"NG: {ToOpenCvOverlayText(reason)}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 0, 255), 2);
        Cv2.PutText(output, $"Score: {inliers}/{totalMatches}", new Point(10, 60), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 0, 255), 2);

        var outputData = new Dictionary<string, object>
        {
            { "IsMatch", false },
            { "Score", 0.0 },
            { "Inliers", inliers },
            { "TotalMatches", totalMatches },
            { "InlierRatio", 0.0 },
            { "Message", reason },
            { "FailureReason", reason },
            { "HomographyFailureReason", reason },
            { "Position", new Position(0, 0) },
            { "MatchPoint", new Position(0, 0) },
            { "X", 0 },
            { "Y", 0 },
            { "ScoreDefinition", "HomographyVerificationScore" },
            { "MeanReprojectionError", double.PositiveInfinity },
            { "MaxReprojectionError", double.PositiveInfinity },
            { "AreaRatio", 0.0 },
            { "CornersInsideCount", 0 },
            { "ProjectedCenterInside", false }
        };
        AddFeatureMatchCandidateProfileOutputs(outputData, candidateProfile);

        return OperatorExecutionOutput.Success(CreateImageOutput(output, outputData));
    }

    private Position ResolveReferenceOrigin(Operator @operator, Size templateSize)
    {
        var originMode = GetStringParam(@operator, "OriginMode", "Center");
        return originMode.Trim().ToLowerInvariant() switch
        {
            "topleft" => new Position(0, 0),
            "custom" => new Position(
                GetDoubleParam(@operator, "OriginX", 0.0),
                GetDoubleParam(@operator, "OriginY", 0.0)),
            _ => new Position(templateSize.Width / 2.0, templateSize.Height / 2.0)
        };
    }

    private static bool TryProjectReferencePoint(Mat? homography, Position origin, Point2f[] projectedCorners, out Position center)
    {
        center = new Position(0, 0);
        if (homography != null && !homography.Empty())
        {
            var projected = Cv2.PerspectiveTransform(new[] { new Point2f((float)origin.X, (float)origin.Y) }, homography);
            if (projected.Length == 1)
            {
                center = new Position(projected[0].X, projected[0].Y);
                return true;
            }
        }

        if (projectedCorners.Length != 4)
        {
            return false;
        }

        center = new Position(projectedCorners.Average(point => point.X), projectedCorners.Average(point => point.Y));
        return true;
    }
}
