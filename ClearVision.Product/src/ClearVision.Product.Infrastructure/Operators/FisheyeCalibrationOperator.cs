using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "鱼眼标定",
    Description = "使用棋盘格或圆点阵图案标定鱼眼相机内参和畸变参数，支持 SB 扇区检测、非对称圆点阵、迭代 MAD 离群剔除与覆盖率健康度诊断。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "fisheye-calibration",
    Keywords = new[] { "Fisheye", "Calibration", "Distortion", "Kannala-Brandt", "Chessboard", "CircleGrid", "SB", "MAD" },
    Version = "1.3.0"
)]
[AlgorithmInfo(
    Name = "Kannala-Brandt 鱼眼相机标定（融合 SB 检测、病态视图剥离与迭代 MAD 剔除）",
    CoreApi = "Cv2.FindChessboardCornersSB / Cv2.FindCirclesGrid -> Cv2.FishEye.Calibrate -> Cv2.FishEye.ProjectPoints",
    ImplementationStrategy = "针对大畸变鱼眼图像禁用基于直线假设的 FastCheck 棋盘格误筛，预过滤共线/退化平面角点视图；优先采用单应性内参初值调用 Cv2.FishEye.Calibrate 求解 Kannala-Brandt 四参数模型（k1~k4），支持自动剥离触发 CALIB_CHECK_COND 的病态样本与迭代 MAD 离群重求解，最终通过重投影误差与可选覆盖率健康度门禁输出 CalibrationBundleV2。",
    TimeComplexity = "单图预览 O(W*H)；文件夹标定 O(N*W*H + R*K*M^2)，N 为样本图像数，R 为病态剥离与离群重标定轮数",
    TypicalLatency = "单图预览约 20~90 ms；20 张鱼眼样本文件夹完整标定约 0.8~3.5 s",
    SpaceComplexity = "O(W*H + N*P)，P 为单板角点数量",
    SuitableUseCases = new[] { "140°~195° 大视场广角及鱼眼镜头的内参矩阵与 Kannala-Brandt 等距投影畸变参数（k1~k4）高精度标定。", "单图模式下验证鱼眼边缘强桶形弯曲区域的棋盘格或圆点阵角点检出效果。" },
    UnsuitableUseCases = new[] { "窄视场常规工业镜头（鱼眼等距模型在弱畸变窄视场下雅可比条件数较差，请改用 CameraCalibration）。", "有效样本少于 12 张或标定板姿态过于单一导致海森矩阵病态的数据集。" },
    KnownLimitations = new[] { "SingleImage 模式仅输出预览诊断包（Accepted=false），正式去畸变必须使用 FolderCalibration 模式生成的通过门禁标定包。", "要求目录内全部图像分辨率严格一致且有效非退化图像不少于 12 张。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(FisheyeCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(FisheyeCalibrationOperatorCore))]
[OperatorGenerationDependency(typeof(FisheyeCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(CameraCalibrationHealthEvaluator))]
[OperatorGenerationDependency(typeof(FisheyeCalibrationCore))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "SingleImage 单图预览模式下的待检测鱼眼标定板图像（FolderCalibration 模式下从 ImageFolder 读取图像集）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加了检出角点连线、重投影误差与质量门禁判定结果的可视化图像。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "序列化后的 FisheyeIntrinsics 类型（Kannala-Brandt 模型）CalibrationBundleV2 JSON 字符串。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的标定资产标识符，用于工程级鱼眼标定资产归档与追踪。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否具备非空资产 ID 与有效标定负载，可注册为候选标定资产。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 文本的 SHA-256 内容哈希值，供下游 LUT 缓存键与资产版本校验使用。")]
[OperatorParam("PatternType", "Pattern Type", "enum", DefaultValue = "Chessboard", Options = new[] { "Chessboard|棋盘格", "CircleGrid|对称圆点阵", "AsymmetricCircleGrid|非对称圆点阵" }, Description = "标定板图案类型：支持黑白棋盘格、对称圆点阵与非对称交错圆点阵。")]
[OperatorParam("BoardWidth", "Board Width", "int", DefaultValue = 9, Min = 2, Max = 30, Description = "标定板水平方向的内角点数（棋盘格）或每行圆心列数（圆点阵），取值范围 2~30。")]
[OperatorParam("BoardHeight", "Board Height", "int", DefaultValue = 6, Min = 2, Max = 30, Description = "标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。")]
[OperatorParam("SquareSize", "Square Size(mm)", "double", DefaultValue = 25.0, Min = 0.1, Max = 1000.0, Description = "相邻内角点或基准圆心之间的物理尺寸间距（单位：mm），取值范围 0.1~1000.0。")]
[OperatorParam("Mode", "Mode", "enum", DefaultValue = "SingleImage", Options = new[] { "SingleImage|单图预览", "FolderCalibration|文件夹标定" }, Description = "运行模式：SingleImage 仅预览单帧鱼眼角点检测结果；FolderCalibration 批量读取目录图像求解鱼眼内参。")]
[OperatorParam("DetectorMode", "Detector Mode", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动优选", "SectorBasedSB|SB扇区检测", "Classic|传统亚像素" }, Description = "棋盘格角点检测器：Auto 优先使用 SB 扇区算法并在回退时禁用直线 FastCheck 以保护鱼眼边缘弯曲板。")]
[OperatorParam("OutlierRejectionMode", "Outlier Rejection", "enum", DefaultValue = "IterativeMad", Options = new[] { "IterativeMad|迭代MAD稳健剔除", "SinglePassLegacy|单轮均值倍率剔除" }, Description = "离群样本视图剔除模式：IterativeMad 基于每视图重投影误差的中位数绝对偏差多轮稳健剔除异常图。")]
[OperatorParam("EnableHealthGate", "Enable Health Gate", "bool", DefaultValue = false, Description = "是否启用视场覆盖率与板倾角健康度硬门禁；启用后覆盖不足时即使重投影误差达标也会将 Accepted 置为 false。")]
[OperatorParam("ImageFolder", "Image Folder", "string", DefaultValue = "", IsRequired = false, Description = "FolderCalibration 模式下存放鱼眼标定图像的文件夹路径（需至少包含 12 张同尺寸有效样本）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", IsRequired = false, Description = "可选的鱼眼标定资产唯一标识字符串，用于生成资产候选标记与哈希追踪。")]
[OperatorParam("RecomputeExtrinsic", "Recompute Extrinsic", "bool", DefaultValue = true, Description = "是否在每次鱼眼内参优化迭代后重新计算各视图外参（CALIB_RECOMPUTE_EXTRINSIC），建议保持开启以提升收敛精度。")]
[OperatorParam("CheckConditions", "Check Conditions", "bool", DefaultValue = true, Description = "是否启用雅可比条件数检查（CALIB_CHECK_COND），用于自动识别并剥离导致数值发散的病态姿态视图。")]
[OperatorParameterRule("DetectorMode", DisabledWhenAll = new[] { "PatternType!=Chessboard" }, HiddenWhenAll = new[] { "PatternType!=Chessboard" }, IgnoredWhenAll = new[] { "PatternType!=Chessboard" }, ReasonCode = "FISHEYE_CALIB_DETECTOR_ONLY_FOR_CHESSBOARD")]
[OperatorParameterRule("OutlierRejectionMode", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("EnableHealthGate", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("ImageFolder", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, RequiredWhenAll = new[] { "Mode==FolderCalibration" }, DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "FISHEYE_CALIB_IMAGE_FOLDER_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("RecomputeExtrinsic", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("CheckConditions", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "FISHEYE_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
public class FisheyeCalibrationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.FisheyeCalibration;

    public FisheyeCalibrationOperator(ILogger<FisheyeCalibrationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!FisheyeCalibrationOperatorCore.TryParseParameters(@operator, out var p, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!FisheyeCalibrationOperatorCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var patternSize = new Size(p.BoardWidth, p.BoardHeight);

        if (p.Mode.Equals("FolderCalibration", StringComparison.OrdinalIgnoreCase))
        {
            return ExecuteFolderCalibration(
                p.PatternType,
                patternSize,
                p.SquareSize,
                p.DetectorMode,
                p.OutlierRejectionMode,
                p.EnableHealthGate,
                p.ImageFolder,
                p.CalibrationAssetId,
                p.RecomputeExtrinsic,
                p.CheckConditions,
                cancellationToken);
        }

        return ExecuteSingleImagePreview(inputs, p.PatternType, patternSize, p.DetectorMode, p.CalibrationAssetId);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return FisheyeCalibrationOperatorCore.ValidateParameters(@operator);
    }

    private Task<OperatorExecutionOutput> ExecuteSingleImagePreview(
        Dictionary<string, object>? inputs,
        string patternType,
        Size patternSize,
        string detectorMode,
        string calibrationAssetId)
    {
        if (!TryGetInputImage(inputs, FisheyeCalibrationOperatorCore.ImagePortName, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        Mat? gray = null;
        Mat? resultImage = null;
        try
        {
            gray = PrepareGray8Image(src);
            resultImage = EnsureDepthSafeBgr8Canvas(src, gray);

            var diagnostics = new List<string>
            {
                "SingleImage mode is preview only. Use FolderCalibration to produce an accepted fisheye calibration bundle."
            };
            var found = TryFindCalibrationCorners(gray, patternType, patternSize, detectorMode, out var corners, out var detectorUsed) &&
                        corners.Length > 0;
            if (found)
            {
                DrawSafeChessboardCorners(resultImage, patternSize, corners);
                diagnostics.Add($"Pattern detected with {corners.Length} corners via {detectorUsed}.");
                DrawSafeText(resultImage, $"Preview corners: {corners.Length} ({detectorUsed})", new Point(10, 30), HersheyFonts.HersheySimplex, 0.65, new Scalar(0, 255, 0), 2);
            }
            else
            {
                diagnostics.Add("Calibration pattern was not detected.");
                DrawSafeText(resultImage, "Preview only: pattern not found", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 165, 255), 2);
            }

            var bundle = new CalibrationBundleV2
            {
                CalibrationKind = CalibrationKindV2.FisheyeIntrinsics,
                TransformModel = TransformModelV2.Preview,
                SourceFrame = "image_pixel",
                TargetFrame = "camera_normalized",
                Unit = "px",
                ImageSize = new CalibrationImageSizeV2
                {
                    Width = src.Width,
                    Height = src.Height
                },
                Distortion = new CalibrationDistortionV2
                {
                    Model = DistortionModelV2.KannalaBrandt,
                    Coefficients = Array.Empty<double>()
                },
                Quality = CalibrationBundleV2Helpers.CreatePreviewQuality(
                    diagnostics: diagnostics,
                    sampleCount: found ? corners.Length : 0),
                ProducerOperator = nameof(FisheyeCalibrationOperator)
            };

            var calibrationJson = CalibrationBundleV2Json.Serialize(bundle);
            var output = new Dictionary<string, object>
            {
                ["CalibrationData"] = calibrationJson,
                ["Found"] = found,
                ["Accepted"] = false,
                ["CornerCount"] = found ? corners.Length : 0,
                ["DetectorUsed"] = detectorUsed,
                ["Message"] = "SingleImage mode generates preview diagnostics only."
            };
            CalibrationAssetCandidateOutput.AddTo(output, calibrationAssetId, calibrationJson);

            var finalPreview = resultImage;
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(finalPreview, output)));
        }
        catch
        {
            resultImage?.Dispose();
            throw;
        }
        finally
        {
            gray?.Dispose();
        }
    }

    private Task<OperatorExecutionOutput> ExecuteFolderCalibration(
        string patternType,
        Size patternSize,
        double squareSize,
        string detectorMode,
        string outlierRejectionMode,
        bool enableHealthGate,
        string imageFolder,
        string calibrationAssetId,
        bool recomputeExtrinsic,
        bool checkConditions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imageFolder) || !Directory.Exists(imageFolder))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ImageFolder does not exist."));
        }

        var imageFiles = EnumerateImageFiles(imageFolder);
        if (imageFiles.Length == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No calibration image was found in folder."));
        }

        var failedFiles = new List<string>();
        var samples = new List<CalibrationSample>();
        var detectorHits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Size? imageSize = null;
        var objectPointsTemplate = CreateObjectPoints(patternType, patternSize, squareSize);

        foreach (var file in imageFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var rawImg = Cv2.ImRead(file, ImreadModes.Unchanged);
                if (rawImg.Empty())
                {
                    failedFiles.Add($"{Path.GetFileName(file)}: unreadable");
                    continue;
                }

                if (!TryValidateImageMatForCalibration(rawImg, Path.GetFileName(file), out var matError))
                {
                    failedFiles.Add($"{Path.GetFileName(file)}: {matError}");
                    continue;
                }

                using var img = PrepareGray8Image(rawImg);

                if (imageSize == null)
                {
                    imageSize = img.Size();
                }
                else if (img.Size() != imageSize.Value)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(
                        $"Mixed image resolution detected. Expected {imageSize.Value.Width}x{imageSize.Value.Height}, but {Path.GetFileName(file)} is {img.Width}x{img.Height}."));
                }

                if (!TryFindCalibrationCorners(img, patternType, patternSize, detectorMode, out var corners, out var usedDetector) ||
                    corners.Length == 0)
                {
                    failedFiles.Add($"{Path.GetFileName(file)}: pattern not found");
                    continue;
                }

                var cornerTuples = ToCoordinateTuples(corners);
                if (!FisheyeCalibrationCore.IsWellConditionedPlanarView(cornerTuples, patternSize.Width, patternSize.Height))
                {
                    failedFiles.Add($"{Path.GetFileName(file)}: degenerate corner geometry");
                    continue;
                }

                detectorHits[usedDetector] = detectorHits.GetValueOrDefault(usedDetector) + 1;
                samples.Add(new CalibrationSample(
                    Path.GetFileName(file),
                    objectPointsTemplate,
                    corners));
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to process fisheye calibration image {File}.", file);
                failedFiles.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        if (imageSize == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No readable image was found in folder."));
        }

        if (samples.Count < FisheyeCalibrationCore.MinValidFolderSamples)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Need at least {FisheyeCalibrationCore.MinValidFolderSamples} valid images. Found {samples.Count}."));
        }

        var preRejectedOutliers = new List<string>();
        var deferredCheckConditionsToFinal = false;
        CalibrationSolveResult initialResult;
        string solveError;

        while (!TrySolveFisheyeCalibration(samples, imageSize.Value, recomputeExtrinsic, checkConditions, out initialResult, out solveError))
        {
            if (checkConditions &&
                samples.Count > FisheyeCalibrationCore.MinValidFolderSamples &&
                FisheyeCalibrationCore.TryExtractIllConditionedViewIndex(solveError, samples.Count, out var illViewIndex))
            {
                preRejectedOutliers.Add(samples[illViewIndex].Source);
                samples.RemoveAt(illViewIndex);
                continue;
            }

            if (checkConditions &&
                samples.Count > FisheyeCalibrationCore.MinValidFolderSamples &&
                TrySolveFisheyeCalibration(samples, imageSize.Value, recomputeExtrinsic, checkConditions: false, out initialResult, out _))
            {
                deferredCheckConditionsToFinal = true;
                break;
            }

            return Task.FromResult(OperatorExecutionOutput.Failure(solveError));
        }

        var enforceCheckDuringOutlierRounds = checkConditions && !deferredCheckConditionsToFinal;
        var rejectionOutcome = FisheyeCalibrationCore.RunOutlierRejection(
            samples,
            initialResult,
            initialResult.ViewErrors,
            initialResult.MeanError,
            outlierRejectionMode,
            sample => sample.Source,
            candidateSamples =>
            {
                var ok = TrySolveFisheyeCalibration(
                    candidateSamples,
                    imageSize.Value,
                    recomputeExtrinsic,
                    enforceCheckDuringOutlierRounds,
                    out var refined,
                    out var refinedError);
                return new FisheyeSolveAttempt<CalibrationSolveResult>(
                    ok,
                    refined,
                    refined.ViewErrors,
                    refined.MeanError,
                    refinedError);
            },
            (round, err) => Logger.LogWarning(
                "Refined fisheye calibration failed during {Mode} outlier rejection round {Round}: {Error}",
                outlierRejectionMode,
                round,
                err));

        samples = rejectionOutcome.Samples;
        var finalResult = rejectionOutcome.Result;
        var outlierFiles = new List<string>(preRejectedOutliers.Count + rejectionOutcome.RejectedSources.Count);
        outlierFiles.AddRange(preRejectedOutliers);
        outlierFiles.AddRange(rejectionOutcome.RejectedSources);

        if (deferredCheckConditionsToFinal)
        {
            // 若初筛阶段延迟了 CALIB_CHECK_COND 以先行剔除离群样本，则必须在最终内点集上严格复验条件数契约
            if (!TrySolveFisheyeCalibration(samples, imageSize.Value, recomputeExtrinsic, checkConditions: true, out finalResult, out var finalCheckError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(finalCheckError));
            }
        }

        var health = EvaluateSamplesHealth(samples, finalResult.RodriguesVectors, imageSize.Value);
        var (reprojectionPassed, accepted) = FisheyeCalibrationCore.EvaluateAcceptance(
            samples.Count,
            finalResult.MeanError,
            finalResult.MaxError,
            enableHealthGate,
            health);

        var primaryDetector = detectorHits.Count == 0
            ? detectorMode
            : detectorHits.OrderByDescending(kv => kv.Value).First().Key;

        var diagnostics = new List<string>
        {
            $"Total images: {imageFiles.Length}",
            $"Detected valid samples: {samples.Count}",
            $"Rejected during detection: {failedFiles.Count}",
            $"Rejected as outliers ({outlierRejectionMode}): {outlierFiles.Count}",
            $"Detector: {primaryDetector} (mode={detectorMode})",
            $"Mean reprojection error: {finalResult.MeanError:F4} px",
            $"Max reprojection error: {finalResult.MaxError:F4} px",
            $"FOV coverage: {health.CoverageRatio * 100.0:F0}% (corners={health.CornersCovered}/4), Max tilt: {health.MaxTiltDeg:F1} deg, HealthPassed: {health.HealthPassed}"
        };

        if (failedFiles.Count > 0)
        {
            diagnostics.Add($"Bad samples: {string.Join(", ", failedFiles.Take(10))}");
        }

        if (outlierFiles.Count > 0)
        {
            diagnostics.Add($"Outlier samples: {string.Join(", ", outlierFiles.Take(10))}");
        }

        foreach (var warning in health.Warnings)
        {
            diagnostics.Add($"Health warning: {warning}");
        }

        if (!reprojectionPassed)
        {
            diagnostics.Add($"Quality gate failed. Thresholds: mean<={FisheyeCalibrationCore.MeanErrorAcceptanceThreshold:F2}, max<={FisheyeCalibrationCore.MaxErrorAcceptanceThreshold:F2}, minSamples>={FisheyeCalibrationCore.MinValidFolderSamples}.");
        }
        else if (enableHealthGate && !health.HealthPassed)
        {
            diagnostics.Add("Health gate failed: insufficient FOV coverage, corner coverage, or board tilt diversity.");
        }
        else
        {
            diagnostics.Add("Quality gate passed.");
        }

        var bundle = new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.FisheyeIntrinsics,
            TransformModel = TransformModelV2.Projection,
            SourceFrame = "image_pixel",
            TargetFrame = "camera_normalized",
            Unit = "px",
            ImageSize = new CalibrationImageSizeV2
            {
                Width = imageSize.Value.Width,
                Height = imageSize.Value.Height
            },
            Intrinsics = new CalibrationIntrinsicsV2
            {
                CameraMatrix = finalResult.CameraMatrix
            },
            Distortion = new CalibrationDistortionV2
            {
                Model = DistortionModelV2.KannalaBrandt,
                Coefficients = finalResult.DistCoeffs
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = finalResult.MeanError,
                MaxError = finalResult.MaxError,
                InlierCount = samples.Count,
                TotalSampleCount = imageFiles.Length,
                Diagnostics = diagnostics
            },
            ProducerOperator = nameof(FisheyeCalibrationOperator)
        };

        var calibrationJson = CalibrationBundleV2Json.Serialize(bundle);

        Mat? resultImage = null;
        try
        {
            using var previewBase = Cv2.ImRead(imageFiles[0], ImreadModes.Unchanged);
            if (!TryValidateImageMatForCalibration(previewBase, Path.GetFileName(imageFiles[0]), out _))
            {
                resultImage = new Mat(imageSize.Value.Height, imageSize.Value.Width, MatType.CV_8UC3, Scalar.Black);
            }
            else
            {
                using var previewGray8 = PrepareGray8Image(previewBase);
                resultImage = EnsureDepthSafeBgr8Canvas(previewBase, previewGray8);
            }

            DrawSafeText(
                resultImage,
                $"Accepted: {accepted}  Mean: {finalResult.MeanError:F3}px  Max: {finalResult.MaxError:F3}px  Cov: {health.CoverageRatio * 100:F0}%",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                accepted ? new Scalar(0, 255, 0) : new Scalar(0, 165, 255),
                2);

            var output = new Dictionary<string, object>
            {
                ["CalibrationData"] = calibrationJson,
                ["Accepted"] = accepted,
                ["CalibrationError"] = finalResult.MeanError,
                ["ReprojectionError"] = finalResult.MeanError,
                ["MaxReprojectionError"] = finalResult.MaxError,
                ["PerViewErrors"] = finalResult.ViewErrors,
                ["ImageCount"] = samples.Count,
                ["TotalImages"] = imageFiles.Length,
                ["RejectedDetectionCount"] = failedFiles.Count,
                ["RejectedOutlierCount"] = outlierFiles.Count,
                ["DetectorUsed"] = primaryDetector,
                ["CoverageRatio"] = health.CoverageRatio,
                ["CornersCovered"] = health.CornersCovered,
                ["MaxTiltDeg"] = health.MaxTiltDeg,
                ["MeanTiltDeg"] = health.MeanTiltDeg,
                ["HealthPassed"] = health.HealthPassed,
                ["HealthWarnings"] = health.Warnings,
                ["Diagnostics"] = diagnostics,
                ["Message"] = accepted
                    ? $"Fisheye calibration accepted with {samples.Count}/{imageFiles.Length} samples."
                    : "Fisheye calibration completed but did not pass quality acceptance."
            };
            CalibrationAssetCandidateOutput.AddTo(output, calibrationAssetId, calibrationJson);

            var finalImage = resultImage;
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(finalImage, output)));
        }
        catch
        {
            resultImage?.Dispose();
            throw;
        }
    }

    private static bool TrySolveFisheyeCalibration(
        IReadOnlyList<CalibrationSample> samples,
        Size imageSize,
        bool recomputeExtrinsic,
        bool checkConditions,
        out CalibrationSolveResult result,
        out string error)
    {
        result = new CalibrationSolveResult(
            Array.Empty<double[]>(),
            Array.Empty<double>(),
            Array.Empty<double>(),
            Array.Empty<(double, double, double)>(),
            0,
            0);
        error = string.Empty;

        var objectPointMats = new List<Mat>(samples.Count);
        var imagePointMats = new List<Mat>(samples.Count);
        Mat? cameraMatrix = null;
        Mat? distCoeffs = null;
        Mat[]? rvecs = null;
        Mat[]? tvecs = null;

        try
        {
            foreach (var sample in samples)
            {
                objectPointMats.Add(Mat.FromArray(sample.ObjectPoints));
                imagePointMats.Add(Mat.FromArray(sample.ImagePoints));
            }

            // 优先采用 OpenCV 内部平面单应性内参解析初值（不硬塞 0.8*W 猜想值，兼容 160°~195° 广角鱼眼与常规焦段）
            if (!TryInvokeOpenCvFisheyeCalibrate(
                    objectPointMats,
                    imagePointMats,
                    imageSize,
                    useIntrinsicGuess: false,
                    recomputeExtrinsic,
                    checkConditions,
                    out cameraMatrix,
                    out distCoeffs,
                    out rvecs,
                    out tvecs,
                    out var homographyError))
            {
                // 若非条件数拒绝而仅因单应性闭式内参分解退化失败，则回退一次平方像素焦距初值
                var isCheckCondFailure = homographyError.Contains("CALIB_CHECK_COND", StringComparison.OrdinalIgnoreCase);
                if (isCheckCondFailure ||
                    !TryInvokeOpenCvFisheyeCalibrate(
                        objectPointMats,
                        imagePointMats,
                        imageSize,
                        useIntrinsicGuess: true,
                        recomputeExtrinsic,
                        checkConditions,
                        out cameraMatrix,
                        out distCoeffs,
                        out rvecs,
                        out tvecs,
                        out var fallbackError))
                {
                    error = $"Fisheye calibration failed without fallback: {homographyError}";
                    return false;
                }
            }

            var viewErrors = ComputePerViewErrors(samples, objectPointMats, rvecs!, tvecs!, cameraMatrix!, distCoeffs!);
            var rodrigues = ExtractRodriguesVectors(rvecs);
            var mean = viewErrors.Length == 0 ? 0 : viewErrors.Average();
            var max = viewErrors.Length == 0 ? 0 : viewErrors.Max();
            var cameraMatrixJagged = CalibrationBundleV2Helpers.ToJaggedMatrix(cameraMatrix!);
            var distCoeffsFlat = CalibrationBundleV2Helpers.ToFlatVector(distCoeffs!);

            if (!FisheyeCalibrationCore.ValidateSolvedIntrinsics(cameraMatrixJagged, distCoeffsFlat, mean, max, out var sanityError))
            {
                error = sanityError;
                return false;
            }

            result = new CalibrationSolveResult(
                cameraMatrixJagged,
                distCoeffsFlat,
                viewErrors,
                rodrigues,
                mean,
                max);
            return true;
        }
        catch (Exception ex)
        {
            error = $"Fisheye calibration failed without fallback: {ex.Message}";
            return false;
        }
        finally
        {
            cameraMatrix?.Dispose();
            distCoeffs?.Dispose();
            DisposeMatList(objectPointMats);
            DisposeMatList(imagePointMats);
            DisposeMatList(rvecs);
            DisposeMatList(tvecs);
        }
    }

    private static bool TryInvokeOpenCvFisheyeCalibrate(
        IReadOnlyList<Mat> objectPointMats,
        IReadOnlyList<Mat> imagePointMats,
        Size imageSize,
        bool useIntrinsicGuess,
        bool recomputeExtrinsic,
        bool checkConditions,
        out Mat? cameraMatrix,
        out Mat? distCoeffs,
        out Mat[]? rvecs,
        out Mat[]? tvecs,
        out string errorMessage)
    {
        cameraMatrix = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        distCoeffs = new Mat(4, 1, MatType.CV_64FC1, Scalar.All(0));
        IEnumerable<Mat>? rvecEnumerable = null;
        IEnumerable<Mat>? tvecEnumerable = null;
        rvecs = null;
        tvecs = null;
        errorMessage = string.Empty;

        try
        {
            var flagMask = FisheyeCalibrationOperatorCore.ComputeCalibrationFlags(
                useIntrinsicGuess,
                recomputeExtrinsic,
                checkConditions,
                fixSkew: true);
            var flags = FishEyeCalibrationFlags.None;
            if (flagMask.HasFlag(FisheyeCalibrationFlagMask.FixSkew))
            {
                flags |= FishEyeCalibrationFlags.FixSkew;
            }

            if (useIntrinsicGuess)
            {
                var initialFocal = Math.Max(imageSize.Width, imageSize.Height) * 0.65;
                cameraMatrix.Set(0, 0, initialFocal);
                cameraMatrix.Set(1, 1, initialFocal);
                cameraMatrix.Set(0, 2, imageSize.Width / 2.0);
                cameraMatrix.Set(1, 2, imageSize.Height / 2.0);
                cameraMatrix.Set(2, 2, 1.0);
            }

            if (flagMask.HasFlag(FisheyeCalibrationFlagMask.UseIntrinsicGuess))
            {
                flags |= FishEyeCalibrationFlags.UseIntrinsicGuess;
            }

            if (flagMask.HasFlag(FisheyeCalibrationFlagMask.RecomputeExtrinsic))
            {
                flags |= FishEyeCalibrationFlags.RecomputeExtrinsic;
            }

            if (flagMask.HasFlag(FisheyeCalibrationFlagMask.CheckCond))
            {
                flags |= FishEyeCalibrationFlags.CheckCond;
            }

            Cv2.FishEye.Calibrate(
                objectPointMats,
                imagePointMats,
                imageSize,
                cameraMatrix,
                distCoeffs,
                out rvecEnumerable,
                out tvecEnumerable,
                flags,
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 100, 1e-7));

            rvecs = rvecEnumerable as Mat[] ?? rvecEnumerable?.ToArray() ?? Array.Empty<Mat>();
            tvecs = tvecEnumerable as Mat[] ?? tvecEnumerable?.ToArray() ?? Array.Empty<Mat>();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            cameraMatrix?.Dispose();
            cameraMatrix = null;
            distCoeffs?.Dispose();
            distCoeffs = null;
            DisposeMatList(rvecs ?? rvecEnumerable);
            DisposeMatList(tvecs ?? tvecEnumerable);
            rvecs = null;
            tvecs = null;
            return false;
        }
    }

    private static (double Rx, double Ry, double Rz)[] ExtractRodriguesVectors(IReadOnlyList<Mat>? rvecs)
    {
        if (rvecs == null || rvecs.Count == 0)
        {
            return Array.Empty<(double, double, double)>();
        }

        var result = new (double, double, double)[rvecs.Count];
        for (var i = 0; i < rvecs.Count; i++)
        {
            var rv = rvecs[i];
            if (rv.Empty() || rv.Total() < 3)
            {
                result[i] = (0.0, 0.0, 0.0);
                continue;
            }

            if (rv.Type() == MatType.CV_64FC1)
            {
                var r0 = rv.At<double>(0, 0);
                var r1 = rv.Rows >= rv.Cols ? rv.At<double>(1, 0) : rv.At<double>(0, 1);
                var r2 = rv.Rows >= rv.Cols ? rv.At<double>(2, 0) : rv.At<double>(0, 2);
                result[i] = (r0, r1, r2);
            }
            else
            {
                using var rv64 = new Mat();
                rv.ConvertTo(rv64, MatType.CV_64FC1);
                var r0 = rv64.At<double>(0, 0);
                var r1 = rv64.Rows >= rv64.Cols ? rv64.At<double>(1, 0) : rv64.At<double>(0, 1);
                var r2 = rv64.Rows >= rv64.Cols ? rv64.At<double>(2, 0) : rv64.At<double>(0, 2);
                result[i] = (r0, r1, r2);
            }
        }

        return result;
    }

    private static double[] ComputePerViewErrors(
        IReadOnlyList<CalibrationSample> samples,
        IReadOnlyList<Mat> objectPointMats,
        IReadOnlyList<Mat> rvecs,
        IReadOnlyList<Mat> tvecs,
        Mat cameraMatrix,
        Mat distCoeffs)
    {
        if (objectPointMats.Count != samples.Count ||
            rvecs.Count != samples.Count ||
            tvecs.Count != samples.Count)
        {
            return Enumerable.Repeat(double.PositiveInfinity, samples.Count).ToArray();
        }

        var errors = new double[samples.Count];
        for (var i = 0; i < samples.Count; i++)
        {
            using var projected = new Mat();
            using var jacobian = new Mat();
            Cv2.FishEye.ProjectPoints(
                objectPointMats[i],
                projected,
                rvecs[i],
                tvecs[i],
                cameraMatrix,
                distCoeffs,
                0,
                jacobian);

            var projectedPoints = ReadPoint2fVector(projected);
            if (projectedPoints.Length != samples[i].ImagePoints.Length)
            {
                errors[i] = double.PositiveInfinity;
                continue;
            }

            double sumSq = 0;
            for (var p = 0; p < projectedPoints.Length; p++)
            {
                var dx = projectedPoints[p].X - samples[i].ImagePoints[p].X;
                var dy = projectedPoints[p].Y - samples[i].ImagePoints[p].Y;
                sumSq += dx * dx + dy * dy;
            }

            errors[i] = Math.Sqrt(sumSq / projectedPoints.Length);
        }

        return errors;
    }

    private static CameraCalibrationHealthReport EvaluateSamplesHealth(
        IReadOnlyList<CalibrationSample> samples,
        IReadOnlyList<(double Rx, double Ry, double Rz)> rodriguesVectors,
        Size imageSize)
    {
        var cornerViews = new List<IReadOnlyList<(float X, float Y)>>(samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            cornerViews.Add(ToCoordinateTuples(samples[i].ImagePoints));
        }

        return CameraCalibrationHealthEvaluator.EvaluateHealth(
            cornerViews,
            rodriguesVectors,
            imageSize.Width,
            imageSize.Height);
    }

    private static (float X, float Y)[] ToCoordinateTuples(Point2f[] points)
    {
        var tuples = new (float X, float Y)[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            tuples[i] = (points[i].X, points[i].Y);
        }

        return tuples;
    }

    private static Point2f[] ReadPoint2fVector(Mat mat)
    {
        if (mat.Empty())
        {
            return Array.Empty<Point2f>();
        }

        var count = Math.Max(mat.Rows, mat.Cols);
        var points = new Point2f[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = mat.Rows >= mat.Cols ? mat.At<Point2f>(i, 0) : mat.At<Point2f>(0, i);
        }

        return points;
    }

    private static string[] EnumerateImageFiles(string folder)
    {
        return Directory.GetFiles(folder, "*.*")
            .Where(path =>
            {
                var ext = Path.GetExtension(path);
                return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".tif", StringComparison.OrdinalIgnoreCase) ||
                       ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool TryFindCalibrationCorners(
        Mat gray,
        string patternType,
        Size patternSize,
        string detectorMode,
        out Point2f[] corners,
        out string detectorUsed)
    {
        corners = Array.Empty<Point2f>();
        detectorUsed = "None";

        if (patternType.Equals("Chessboard", StringComparison.OrdinalIgnoreCase))
        {
            var useSb = !detectorMode.Equals("Classic", StringComparison.OrdinalIgnoreCase);
            if (useSb)
            {
                if (Cv2.FindChessboardCornersSB(
                    gray,
                    patternSize,
                    out corners,
                    ChessboardFlags.NormalizeImage | ChessboardFlags.Accuracy))
                {
                    detectorUsed = "SectorBasedSB";
                    return true;
                }

                if (Cv2.FindChessboardCornersSB(
                    gray,
                    patternSize,
                    out corners,
                    ChessboardFlags.NormalizeImage | ChessboardFlags.Accuracy | ChessboardFlags.Exhaustive))
                {
                    detectorUsed = "SectorBasedSB_Exhaustive";
                    return true;
                }

                if (detectorMode.Equals("SectorBasedSB", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            // 鱼眼边缘视场存在显著桶形弯曲，禁用基于针孔直线假设的 FastCheck，避免误杀高价值大畸变边缘板
            if (Cv2.FindChessboardCorners(
                gray,
                patternSize,
                out corners,
                ChessboardFlags.AdaptiveThresh | ChessboardFlags.NormalizeImage))
            {
                RefineChessboardCornersAdaptive(gray, corners, patternSize);
                detectorUsed = useSb ? "ClassicFallback" : "Classic";
                return true;
            }

            return false;
        }

        if (patternType.Equals("CircleGrid", StringComparison.OrdinalIgnoreCase))
        {
            if (Cv2.FindCirclesGrid(gray, patternSize, out corners, FindCirclesGridFlags.SymmetricGrid))
            {
                detectorUsed = "SymmetricCircleGrid";
                return true;
            }

            return false;
        }

        if (patternType.Equals("AsymmetricCircleGrid", StringComparison.OrdinalIgnoreCase))
        {
            if (Cv2.FindCirclesGrid(
                gray,
                patternSize,
                out corners,
                FindCirclesGridFlags.AsymmetricGrid | FindCirclesGridFlags.Clustering))
            {
                detectorUsed = "AsymmetricCircleGrid";
                return true;
            }

            return false;
        }

        return false;
    }

    private static void RefineChessboardCornersAdaptive(Mat gray, Point2f[] corners, Size patternSize)
    {
        if (corners.Length == 0)
        {
            return;
        }

        var tuples = ToCoordinateTuples(corners);
        var radius = CameraCalibrationHealthEvaluator.ComputeAdaptiveSubPixWindowRadius(
            tuples,
            patternSize.Width,
            patternSize.Height);
        Cv2.CornerSubPix(
            gray,
            corners,
            new Size(radius, radius),
            new Size(-1, -1),
            new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.001));
    }

    private static Point3f[] CreateObjectPoints(string patternType, Size patternSize, double squareSize)
    {
        var coords = FisheyeCalibrationOperatorCore.CreateObjectPointCoordinates(
            patternType,
            patternSize.Width,
            patternSize.Height,
            squareSize);
        var points = new Point3f[coords.Length];
        for (var i = 0; i < coords.Length; i++)
        {
            points[i] = new Point3f(coords[i].X, coords[i].Y, coords[i].Z);
        }

        return points;
    }

    private static bool TryValidateImageMatForCalibration(Mat mat, string label, out string error)
    {
        if (mat.Empty())
        {
            error = $"[IMAGE_EMPTY] {label} is empty.";
            return false;
        }

        var channels = mat.Channels();
        if (channels != 1 && channels != 3 && channels != 4)
        {
            error = $"[IMAGE_CHANNELS_UNSUPPORTED] {label} does not support {channels} channels (only 1, 3, or 4 channels are supported).";
            return false;
        }

        var depth = mat.Depth();
        var supportedDepth = depth == MatType.CV_8U ||
                             depth == MatType.CV_16U ||
                             depth == MatType.CV_16S ||
                             depth == MatType.CV_32F ||
                             depth == MatType.CV_64F;
        if (!supportedDepth)
        {
            error = $"[IMAGE_DEPTH_UNSUPPORTED] {label} does not support depth {depth}.";
            return false;
        }

        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(mat, quiet: true))
        {
            error = $"[IMAGE_NONFINITE_INPUT] {label} contains NaN or Infinity values.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static Mat PrepareGray8Image(Mat src)
    {
        using var luma = EnsureDepthSafeSingleChannelGray(src);
        return ConvertLumaTo8U(luma);
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        // OpenCV cvtColor 不支持 16S/64F 多通道转灰度，改用 Cv2.Split + BT.601 权重叠加
        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        Mat? luma = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        catch
        {
            luma?.Dispose();
            throw;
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

    private static Mat ConvertLumaTo8U(Mat luma)
    {
        if (luma.Type() == MatType.CV_8UC1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        return QuantizeLumaTo8U(luma, minVal, maxVal);
    }

    private static Mat QuantizeLumaTo8U(Mat luma, double minVal, double maxVal)
    {
        var gray8 = new Mat();
        try
        {
            if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
            {
                throw new InvalidOperationException("Image contains non-finite values and cannot be normalized to 8-bit.");
            }

            if (maxVal <= minVal)
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
                return gray8;
            }

            var range = maxVal - minVal;
            var scale = 255.0 / range;
            if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
            {
                luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
                return gray8;
            }

            // 针对极端 CV_64F 动态范围（如 ±1e308）采用半幅防上溢缩放
            using var half = new Mat();
            luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (double.IsFinite(halfRange) && double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
            {
                half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
                return gray8;
            }

            Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
            return gray8;
        }
        catch
        {
            gray8.Dispose();
            throw;
        }
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }

    private static void DrawSafeChessboardCorners(Mat canvas, Size patternSize, Point2f[] corners)
    {
        if (corners.Length == 0)
        {
            return;
        }

        var withinNativeDrawLimit =
            canvas.Width <= FisheyeCalibrationOperatorCore.MaxSafeDrawDimension &&
            canvas.Height <= FisheyeCalibrationOperatorCore.MaxSafeDrawDimension &&
            corners.All(static pt =>
                float.IsFinite(pt.X) &&
                float.IsFinite(pt.Y) &&
                pt.X >= 0f && pt.X <= FisheyeCalibrationOperatorCore.MaxSafeDrawDimension &&
                pt.Y >= 0f && pt.Y <= FisheyeCalibrationOperatorCore.MaxSafeDrawDimension);

        if (withinNativeDrawLimit)
        {
            Cv2.DrawChessboardCorners(canvas, patternSize, corners, true);
            return;
        }

        var lineColor = new Scalar(0, 255, 0);
        var cornerColor = new Scalar(0, 0, 255);
        for (var i = 1; i < corners.Length; i++)
        {
            var prev = corners[i - 1];
            var curr = corners[i];
            if (!float.IsFinite(prev.X) || !float.IsFinite(prev.Y) || !float.IsFinite(curr.X) || !float.IsFinite(curr.Y))
            {
                continue;
            }

            DrawSafeLineSegment(
                canvas,
                (int)Math.Round(prev.X),
                (int)Math.Round(prev.Y),
                (int)Math.Round(curr.X),
                (int)Math.Round(curr.Y),
                lineColor,
                2);
        }

        for (var i = 0; i < corners.Length; i++)
        {
            var pt = corners[i];
            if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y))
            {
                continue;
            }

            DrawSafeCircle(canvas, new Point((int)Math.Round(pt.X), (int)Math.Round(pt.Y)), 4, cornerColor, 2);
        }
    }

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        foreach (var seg in FisheyeCalibrationOperatorCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var pad = Math.Max(2, thickness);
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

    private static void DrawSafeCircle(Mat canvas, Point center, int radius, Scalar color, int thickness)
    {
        var pad = Math.Max(2, radius + thickness + 1);
        var minX = Math.Max(0, center.X - pad);
        var minY = Math.Max(0, center.Y - pad);
        var maxX = Math.Min(canvas.Width, center.X + pad + 1);
        var maxY = Math.Min(canvas.Height, center.Y + pad + 1);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.Circle(local, new Point(center.X - minX, center.Y - minY), radius, color, thickness);
    }

    private static void DrawSafeText(
        Mat canvas,
        string text,
        Point org,
        HersheyFonts fontFace,
        double fontScale,
        Scalar color,
        int thickness)
    {
        var size = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness + 2);
        var minX = Math.Max(0, org.X - pad);
        var minY = Math.Max(0, org.Y - size.Height - pad);
        var maxX = Math.Min(canvas.Width, org.X + size.Width + pad);
        var maxY = Math.Min(canvas.Height, org.Y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
        {
            return;
        }

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(org.X - minX, org.Y - minY), fontFace, fontScale, color, thickness);
    }

    private static void DisposeMatList(IEnumerable<Mat>? mats)
    {
        if (mats == null)
        {
            return;
        }

        foreach (var mat in mats)
        {
            mat.Dispose();
        }
    }

    private sealed record CalibrationSample(string Source, Point3f[] ObjectPoints, Point2f[] ImagePoints);

    private sealed record CalibrationSolveResult(
        double[][] CameraMatrix,
        double[] DistCoeffs,
        double[] ViewErrors,
        (double Rx, double Ry, double Rz)[] RodriguesVectors,
        double MeanError,
        double MaxError);
}
