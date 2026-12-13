using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "相机标定",
    Description = "根据棋盘格或圆点阵图像标定相机内参与畸变，支持 SB 扇区检测、迭代 MAD 离群剔除与覆盖率健康度诊断。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "calibration",
    Keywords = new[] { "Calibration", "Chessboard", "CircleGrid", "Intrinsic", "Distortion", "SB", "MAD" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "张正友平面标定法（融合 SB 扇区检测、自适应畸变阶数与迭代 MAD 离群剔除）",
    CoreApi = "Cv2.FindChessboardCornersSB / Cv2.FindCirclesGrid -> Cv2.CornerSubPix -> Cv2.CalibrateCamera",
    ImplementationStrategy = "支持棋盘格（优先 SB 扇区亚像素检测并支持自适应窗口传统回退）、对称与非对称圆点阵；文件夹标定模式要求至少 12 张同分辨率有效样本，结合视场覆盖度与板倾角健康度动态优选畸变模型（防止边缘覆盖不足时 k3 过拟合翘尾），经最多 4 轮迭代 MAD 离群视图剔除与重标定后，按均值<=0.35px、最大<=0.60px 及可选健康度门禁输出 CalibrationBundleV2。",
    TimeComplexity = "单图预览 O(W*H)；文件夹标定 O(N*W*H + R*K*M^2)，N 为图像数，R<=5 为重求解轮数，M 为总角点数",
    TypicalLatency = "单图预览约 15~80 ms；20 张 200 万像素文件夹完整标定约 0.5~2.5 s",
    SpaceComplexity = "O(W*H + N*P)，P 为单板角点数量",
    SuitableUseCases = new[] { "工业面阵针孔相机内参矩阵与 Brown-Conrady 径向/切向畸变系数的高精度离线或产线自动标定。", "单图模式下实时预览标定板角点检出数量与所用检测器类型，辅助调焦与布光。" },
    UnsuitableUseCases = new[] { "视场角超过 140° 的大广角或鱼眼镜头标定（针孔多项式模型在边缘发散，请改用 FisheyeCalibration）。", "有效标定图像少于 12 张或标定板仅平行于像面平移（缺乏倾斜姿态会导致焦距求解退化）。" },
    KnownLimitations = new[] { "SingleImage 模式仅生成 TransformModel=Preview 且 Accepted=false 的诊断预览包，不可直接用于下游去畸变。", "FolderCalibration 严格要求目录内所有可读图像分辨率完全一致且有效检出样本不少于 12 张。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(CameraCalibrationHealthEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "SingleImage 单图预览模式下的待检测标定板图像（FolderCalibration 模式下由 ImageFolder 读取样本集）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了检出角点网格、重投影误差或质量验收状态文字的可视化预览图像。")]
[OutputPort("CalibrationData", "标定数据", PortDataType.String, Description = "序列化后的 CameraIntrinsics 类型 CalibrationBundleV2 JSON 字符串（含相机内参矩阵、畸变系数与质量诊断明细）。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的标定资产标识符，用于工程级标定资产注册、归档与版本追踪。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否同时配置了非空 CalibrationAssetId 与有效标定内容，可作为候选标定资产归档。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "CalibrationData JSON 内容的 SHA-256 摘要哈希值，用于去畸变缓存校验与资产幂等比对。")]
[OperatorParam("PatternType", "Pattern Type", "enum", DefaultValue = "Chessboard", Options = new[] { "Chessboard|棋盘格", "CircleGrid|对称圆点阵", "AsymmetricCircleGrid|非对称圆点阵" }, Description = "标定板图案类型：支持标准黑白棋盘格、对称圆点网格与非对称交错圆点网格。")]
[OperatorParam("BoardWidth", "Board Width", "int", DefaultValue = 9, Min = 2, Max = 30, Description = "标定板水平方向的内角点数（棋盘格）或每行圆心列数（圆点阵），取值范围 2~30。")]
[OperatorParam("BoardHeight", "Board Height", "int", DefaultValue = 6, Min = 2, Max = 30, Description = "标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。")]
[OperatorParam("SquareSize", "Square Size(mm)", "double", DefaultValue = 25.0, Min = 0.1, Max = 1000.0, Description = "相邻内角点或同行/同列基准圆心之间的物理间距（单位：mm，非对称圆点阵为半行距步长），范围 0.1~1000.0。")]
[OperatorParam("Mode", "Mode", "enum", DefaultValue = "SingleImage", Options = new[] { "SingleImage|单图预览", "FolderCalibration|文件夹标定" }, Description = "运行模式：SingleImage 仅对输入图像做角点检出预览；FolderCalibration 扫描图像目录求解正式标定包。")]
[OperatorParam("DetectorMode", "Detector Mode", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动优选", "SectorBasedSB|SB扇区检测", "Classic|传统亚像素" }, Description = "棋盘格角点检测策略：Auto 优先使用抗噪更强的 SB 扇区检测并支持快速传统回退；仅在棋盘格图案下生效。")]
[OperatorParam("DistortionProfile", "Distortion Profile", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动防过拟合", "Standard4_FixK3|四参数固定K3", "Standard5|五参数标准模型", "Rational8|八参数有理分式" }, Description = "畸变系数阶数配置：Auto 会根据角点视场边缘覆盖度自动锁定 K3 防止翘尾过拟合；仅文件夹标定生效。")]
[OperatorParam("OutlierRejectionMode", "Outlier Rejection", "enum", DefaultValue = "IterativeMad", Options = new[] { "IterativeMad|迭代MAD稳健剔除", "SinglePassLegacy|单轮均值倍率剔除" }, Description = "高重投影误差离群图像剔除算法：IterativeMad 采用最多 4 轮中位数绝对偏差稳健剔除；仅文件夹标定生效。")]
[OperatorParam("EnableHealthGate", "Enable Health Gate", "bool", DefaultValue = false, Description = "是否启用几何健康度硬门禁；开启后若视场覆盖率、四角覆盖数或标定板倾斜角多样性不足则将 Accepted 置为 false。")]
[OperatorParam("ImageFolder", "Image Folder", "string", DefaultValue = "", Description = "FolderCalibration 模式下存放多姿态标定图像的本地文件夹路径（需至少包含 12 张同分辨率有效图像）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", Description = "可选的标定资产唯一标识字符串；填写后输出候选资产标记与内容哈希以支持标定资产管理。")]
[OperatorParameterRule("DetectorMode", DisabledWhenAll = new[] { "PatternType!=Chessboard" }, HiddenWhenAll = new[] { "PatternType!=Chessboard" }, IgnoredWhenAll = new[] { "PatternType!=Chessboard" }, ReasonCode = "CAMERA_CALIB_DETECTOR_ONLY_FOR_CHESSBOARD")]
[OperatorParameterRule("DistortionProfile", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("OutlierRejectionMode", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("EnableHealthGate", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "CAMERA_CALIB_FOLDER_PARAMS_ONLY_IN_FOLDER_MODE")]
[OperatorParameterRule("ImageFolder", DisabledWhenAll = new[] { "Mode!=FolderCalibration" }, HiddenWhenAll = new[] { "Mode!=FolderCalibration" }, IgnoredWhenAll = new[] { "Mode!=FolderCalibration" }, ReasonCode = "CAMERA_CALIB_IMAGE_FOLDER_ONLY_IN_FOLDER_MODE")]
public class CameraCalibrationOperator : OperatorBase
{
    private const int MinValidFolderSamples = 12;
    private const int MaxMadOutlierRounds = 4;
    private const double MeanErrorAcceptanceThreshold = 0.35;
    private const double MaxErrorAcceptanceThreshold = 0.60;
    private const double LegacyOutlierThresholdScale = 1.8;

    private static readonly HashSet<string> ValidPatternTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chessboard",
        "CircleGrid",
        "AsymmetricCircleGrid"
    };

    private static readonly HashSet<string> ValidDetectorModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auto",
        "SectorBasedSB",
        "Classic"
    };

    private static readonly HashSet<string> ValidDistortionProfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auto",
        "Standard4_FixK3",
        "Standard5",
        "Rational8"
    };

    private static readonly HashSet<string> ValidOutlierRejectionModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "IterativeMad",
        "SinglePassLegacy"
    };

    public override OperatorType OperatorType => OperatorType.CameraCalibration;

    public CameraCalibrationOperator(ILogger<CameraCalibrationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var validation = ValidateParameters(@operator);
        if (!validation.IsValid)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid calibration parameters."));
        }

        var patternType = GetStringParam(@operator, "PatternType", "Chessboard");
        var boardWidth = GetIntParam(@operator, "BoardWidth", 9, 2, 30);
        var boardHeight = GetIntParam(@operator, "BoardHeight", 6, 2, 30);
        var squareSize = GetDoubleParam(@operator, "SquareSize", 25.0, 0.1, 1000.0);
        var mode = GetStringParam(@operator, "Mode", "SingleImage");
        var detectorMode = GetStringParam(@operator, "DetectorMode", "Auto");
        var distortionProfile = GetStringParam(@operator, "DistortionProfile", "Auto");
        var outlierRejectionMode = GetStringParam(@operator, "OutlierRejectionMode", "IterativeMad");
        var enableHealthGate = GetBoolParam(@operator, "EnableHealthGate", false);
        var imageFolder = GetStringParam(@operator, "ImageFolder", "");
        var calibrationAssetId = GetStringParam(@operator, "CalibrationAssetId", string.Empty);
        var patternSize = new Size(boardWidth, boardHeight);

        if (mode.Equals("FolderCalibration", StringComparison.OrdinalIgnoreCase))
        {
            return ExecuteFolderCalibration(
                patternType,
                patternSize,
                squareSize,
                detectorMode,
                distortionProfile,
                outlierRejectionMode,
                enableHealthGate,
                imageFolder,
                calibrationAssetId,
                cancellationToken);
        }

        return ExecuteSingleImagePreview(inputs, patternType, patternSize, detectorMode, calibrationAssetId);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var patternType = GetStringParam(@operator, "PatternType", "Chessboard");
        var mode = GetStringParam(@operator, "Mode", "SingleImage");
        var detectorMode = GetStringParam(@operator, "DetectorMode", "Auto");
        var distortionProfile = GetStringParam(@operator, "DistortionProfile", "Auto");
        var outlierRejectionMode = GetStringParam(@operator, "OutlierRejectionMode", "IterativeMad");

        if (!ValidPatternTypes.Contains(patternType))
        {
            return ValidationResult.Invalid("PatternType must be Chessboard, CircleGrid, or AsymmetricCircleGrid.");
        }

        if (!TryReadIntParam(@operator, "BoardWidth", 9, out var boardWidth) || boardWidth < 2 || boardWidth > 30)
        {
            return ValidationResult.Invalid("BoardWidth must be between 2 and 30.");
        }

        if (!TryReadIntParam(@operator, "BoardHeight", 6, out var boardHeight) || boardHeight < 2 || boardHeight > 30)
        {
            return ValidationResult.Invalid("BoardHeight must be between 2 and 30.");
        }

        if (!TryReadFiniteDoubleParam(@operator, "SquareSize", 25.0, out var squareSize) || squareSize <= 0 || squareSize > 1000)
        {
            return ValidationResult.Invalid("SquareSize must be between 0 and 1000 mm.");
        }

        if (!mode.Equals("SingleImage", StringComparison.OrdinalIgnoreCase) &&
            !mode.Equals("FolderCalibration", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Mode must be SingleImage or FolderCalibration.");
        }

        if (!ValidDetectorModes.Contains(detectorMode))
        {
            return ValidationResult.Invalid("DetectorMode must be Auto, SectorBasedSB, or Classic.");
        }

        if (!ValidDistortionProfiles.Contains(distortionProfile))
        {
            return ValidationResult.Invalid("DistortionProfile must be Auto, Standard4_FixK3, Standard5, or Rational8.");
        }

        if (!ValidOutlierRejectionModes.Contains(outlierRejectionMode))
        {
            return ValidationResult.Invalid("OutlierRejectionMode must be IterativeMad or SinglePassLegacy.");
        }

        return ValidationResult.Valid();
    }

    private Task<OperatorExecutionOutput> ExecuteSingleImagePreview(
        Dictionary<string, object>? inputs,
        string patternType,
        Size patternSize,
        string detectorMode,
        string calibrationAssetId)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        Mat? resultImage = null;
        try
        {
            using var gray = new Mat();
            if (src.Channels() == 1)
            {
                src.CopyTo(gray);
                resultImage = new Mat();
                Cv2.CvtColor(src, resultImage, ColorConversionCodes.GRAY2BGR);
            }
            else if (src.Channels() == 4)
            {
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
                resultImage = new Mat();
                Cv2.CvtColor(src, resultImage, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
                resultImage = src.Clone();
            }

            var diagnostics = new List<string>
            {
                "SingleImage mode is preview only. Use FolderCalibration to produce an accepted calibration bundle."
            };
            var found = TryFindCalibrationCorners(gray, patternType, patternSize, detectorMode, out var corners, out var detectorUsed) &&
                        corners.Length > 0;
            if (found)
            {
                Cv2.DrawChessboardCorners(resultImage, patternSize, corners, true);
                diagnostics.Add($"Pattern detected with {corners.Length} corners via {detectorUsed}.");
                Cv2.PutText(resultImage, $"Preview corners: {corners.Length} ({detectorUsed})", new Point(10, 30), HersheyFonts.HersheySimplex, 0.65, new Scalar(0, 255, 0), 2);
            }
            else
            {
                diagnostics.Add("Calibration pattern was not detected.");
                Cv2.PutText(resultImage, "Preview only: pattern not found", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 165, 255), 2);
            }

            var bundle = new CalibrationBundleV2
            {
                CalibrationKind = CalibrationKindV2.CameraIntrinsics,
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
                    Model = DistortionModelV2.BrownConrady,
                    Coefficients = Array.Empty<double>()
                },
                Quality = CalibrationBundleV2Helpers.CreatePreviewQuality(
                    diagnostics: diagnostics,
                    sampleCount: found ? corners.Length : 0),
                ProducerOperator = nameof(CameraCalibrationOperator)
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
    }

    private Task<OperatorExecutionOutput> ExecuteFolderCalibration(
        string patternType,
        Size patternSize,
        double squareSize,
        string detectorMode,
        string distortionProfile,
        string outlierRejectionMode,
        bool enableHealthGate,
        string imageFolder,
        string calibrationAssetId,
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
                using var img = Cv2.ImRead(file, ImreadModes.Grayscale);
                if (img.Empty())
                {
                    failedFiles.Add($"{Path.GetFileName(file)}: unreadable");
                    continue;
                }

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

                detectorHits[usedDetector] = detectorHits.GetValueOrDefault(usedDetector) + 1;
                samples.Add(new CalibrationSample(
                    Path.GetFileName(file),
                    objectPointsTemplate,
                    corners));
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to process calibration image {File}.", file);
                failedFiles.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        if (imageSize == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No readable image was found in folder."));
        }

        if (samples.Count < MinValidFolderSamples)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Need at least {MinValidFolderSamples} valid images. Found {samples.Count}."));
        }

        // 先根据初始角点视场覆盖度解析有效畸变模型，防止边缘覆盖不足时高阶项 k3 过拟合翘尾
        var preCoverageHealth = EvaluateSamplesHealth(samples, Array.Empty<(double, double, double)>(), imageSize.Value);
        var effectiveProfile = CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile(distortionProfile, preCoverageHealth);
        var calibFlags = MapDistortionProfileToFlags(effectiveProfile);

        if (!TrySolveCalibration(samples, imageSize.Value, calibFlags, effectiveProfile, out var finalResult, out var solveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Calibration failed: {solveError}"));
        }

        var outlierFiles = new List<string>();
        if (outlierRejectionMode.Equals("SinglePassLegacy", StringComparison.OrdinalIgnoreCase))
        {
            RunLegacySinglePassOutlierRejection(ref samples, ref finalResult, imageSize.Value, calibFlags, effectiveProfile, outlierFiles);
        }
        else
        {
            RunIterativeMadOutlierRejection(ref samples, ref finalResult, imageSize.Value, calibFlags, effectiveProfile, outlierFiles);
        }

        // 离群视图剔除后重新评估最终有效样本的几何覆盖与倾角健康度
        var health = EvaluateSamplesHealth(samples, finalResult.RodriguesVectors, imageSize.Value);
        var postProfile = CameraCalibrationHealthEvaluator.ResolveEffectiveDistortionProfile(distortionProfile, health);
        if (!postProfile.Equals(effectiveProfile, StringComparison.OrdinalIgnoreCase))
        {
            var updatedFlags = MapDistortionProfileToFlags(postProfile);
            if (TrySolveCalibration(samples, imageSize.Value, updatedFlags, postProfile, out var reSolved, out var reSolveError))
            {
                effectiveProfile = postProfile;
                finalResult = reSolved;
                health = EvaluateSamplesHealth(samples, finalResult.RodriguesVectors, imageSize.Value);
            }
            else
            {
                Logger.LogWarning("Re-calibration with updated distortion profile {Profile} failed: {Error}", postProfile, reSolveError);
            }
        }

        var reprojectionPassed =
            samples.Count >= MinValidFolderSamples &&
            finalResult.MeanError <= MeanErrorAcceptanceThreshold &&
            finalResult.MaxError <= MaxErrorAcceptanceThreshold;
        var accepted = reprojectionPassed && (!enableHealthGate || health.HealthPassed);

        var primaryDetector = detectorHits.Count == 0
            ? detectorMode
            : detectorHits.OrderByDescending(kv => kv.Value).First().Key;

        var diagnostics = new List<string>
        {
            $"Total images: {imageFiles.Length}",
            $"Detected valid samples: {samples.Count}",
            $"Rejected during detection: {failedFiles.Count}",
            $"Rejected as outliers ({outlierRejectionMode}): {outlierFiles.Count}",
            $"Detector: {primaryDetector} (mode={detectorMode}), DistortionProfile: {effectiveProfile} (requested={distortionProfile})",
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
            diagnostics.Add($"Quality gate failed. Thresholds: mean<={MeanErrorAcceptanceThreshold:F2}, max<={MaxErrorAcceptanceThreshold:F2}, minSamples>={MinValidFolderSamples}.");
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
            CalibrationKind = CalibrationKindV2.CameraIntrinsics,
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
                Model = DistortionModelV2.BrownConrady,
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
            ProducerOperator = nameof(CameraCalibrationOperator)
        };

        var calibrationJson = CalibrationBundleV2Json.Serialize(bundle);

        Mat? resultImage = null;
        try
        {
            using var previewBase = Cv2.ImRead(imageFiles[0], ImreadModes.Color);
            resultImage = previewBase.Empty()
                ? new Mat(imageSize.Value.Height, imageSize.Value.Width, MatType.CV_8UC3, Scalar.Black)
                : previewBase.Clone();
            Cv2.PutText(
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
                ["ReprojectionError"] = finalResult.MeanError,
                ["MaxReprojectionError"] = finalResult.MaxError,
                ["PerViewErrors"] = finalResult.ViewErrors,
                ["ImageCount"] = samples.Count,
                ["TotalImages"] = imageFiles.Length,
                ["RejectedDetectionCount"] = failedFiles.Count,
                ["RejectedOutlierCount"] = outlierFiles.Count,
                ["DetectorUsed"] = primaryDetector,
                ["EffectiveDistortionProfile"] = effectiveProfile,
                ["CoverageRatio"] = health.CoverageRatio,
                ["CornersCovered"] = health.CornersCovered,
                ["MaxTiltDeg"] = health.MaxTiltDeg,
                ["MeanTiltDeg"] = health.MeanTiltDeg,
                ["HealthPassed"] = health.HealthPassed,
                ["HealthWarnings"] = health.Warnings,
                ["Diagnostics"] = diagnostics,
                ["Message"] = accepted
                    ? $"Calibration accepted with {samples.Count}/{imageFiles.Length} samples."
                    : "Calibration completed but did not pass quality acceptance."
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

    private void RunLegacySinglePassOutlierRejection(
        ref List<CalibrationSample> samples,
        ref CalibrationSolveResult currentResult,
        Size imageSize,
        CalibrationFlags calibFlags,
        string effectiveProfile,
        List<string> outlierFiles)
    {
        var outlierThreshold = Math.Max(MaxErrorAcceptanceThreshold, currentResult.MeanError * LegacyOutlierThresholdScale);
        var inlierSamples = new List<CalibrationSample>(samples.Count);
        var roundOutliers = new List<string>();
        for (var i = 0; i < samples.Count; i++)
        {
            if (currentResult.ViewErrors[i] <= outlierThreshold)
            {
                inlierSamples.Add(samples[i]);
            }
            else
            {
                roundOutliers.Add(samples[i].Source);
            }
        }

        if (roundOutliers.Count > 0 && inlierSamples.Count >= MinValidFolderSamples)
        {
            if (TrySolveCalibration(inlierSamples, imageSize, calibFlags, effectiveProfile, out var refinedResult, out var refinedError))
            {
                currentResult = refinedResult;
                samples = inlierSamples;
                outlierFiles.AddRange(roundOutliers);
            }
            else
            {
                Logger.LogWarning("Refined calibration failed after legacy outlier rejection: {Error}", refinedError);
            }
        }
    }

    private void RunIterativeMadOutlierRejection(
        ref List<CalibrationSample> samples,
        ref CalibrationSolveResult currentResult,
        Size imageSize,
        CalibrationFlags calibFlags,
        string effectiveProfile,
        List<string> outlierFiles)
    {
        for (var round = 0; round < MaxMadOutlierRounds; round++)
        {
            var dropIndices = CameraCalibrationHealthEvaluator.SelectOutlierIndicesByMad(
                currentResult.ViewErrors,
                MinValidFolderSamples);
            if (dropIndices.Count == 0)
            {
                break;
            }

            var dropSet = new HashSet<int>(dropIndices);
            var nextSamples = new List<CalibrationSample>(samples.Count - dropSet.Count);
            var roundOutliers = new List<string>(dropSet.Count);
            for (var i = 0; i < samples.Count; i++)
            {
                if (dropSet.Contains(i))
                {
                    roundOutliers.Add(samples[i].Source);
                }
                else
                {
                    nextSamples.Add(samples[i]);
                }
            }

            if (nextSamples.Count < MinValidFolderSamples)
            {
                break;
            }

            if (!TrySolveCalibration(nextSamples, imageSize, calibFlags, effectiveProfile, out var refinedResult, out var refinedError))
            {
                Logger.LogWarning("Iterative MAD re-calibration failed on round {Round}: {Error}", round + 1, refinedError);
                break;
            }

            samples = nextSamples;
            currentResult = refinedResult;
            outlierFiles.AddRange(roundOutliers);
        }
    }

    private static CalibrationFlags MapDistortionProfileToFlags(string effectiveProfile)
    {
        if (effectiveProfile.Equals("Standard4_FixK3", StringComparison.OrdinalIgnoreCase))
        {
            return CalibrationFlags.FixK3;
        }

        if (effectiveProfile.Equals("Rational8", StringComparison.OrdinalIgnoreCase))
        {
            return CalibrationFlags.RationalModel;
        }

        return CalibrationFlags.None;
    }

    private static CameraCalibrationHealthReport EvaluateSamplesHealth(
        IReadOnlyList<CalibrationSample> samples,
        IReadOnlyList<(double Rx, double Ry, double Rz)> rodriguesVectors,
        Size imageSize)
    {
        var cornerViews = new List<IReadOnlyList<(float X, float Y)>>(samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            var pts = samples[i].ImagePoints;
            var tuples = new (float X, float Y)[pts.Length];
            for (var p = 0; p < pts.Length; p++)
            {
                tuples[p] = (pts[p].X, pts[p].Y);
            }

            cornerViews.Add(tuples);
        }

        return CameraCalibrationHealthEvaluator.EvaluateHealth(
            cornerViews,
            rodriguesVectors,
            imageSize.Width,
            imageSize.Height);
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

            // Classic 模式支持完整回退；Auto 模式回退 Classic 时保持 FastCheck 以规避强反光失败图组合爆炸
            if (Cv2.FindChessboardCorners(
                gray,
                patternSize,
                out corners,
                ChessboardFlags.AdaptiveThresh | ChessboardFlags.NormalizeImage | ChessboardFlags.FastCheck))
            {
                RefineChessboardCornersAdaptive(gray, corners, patternSize);
                detectorUsed = useSb ? "ClassicFallback" : "Classic";
                return true;
            }

            if (!useSb && Cv2.FindChessboardCorners(
                gray,
                patternSize,
                out corners,
                ChessboardFlags.AdaptiveThresh | ChessboardFlags.NormalizeImage))
            {
                RefineChessboardCornersAdaptive(gray, corners, patternSize);
                detectorUsed = "Classic";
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

        var tuples = new (float X, float Y)[corners.Length];
        for (var i = 0; i < corners.Length; i++)
        {
            tuples[i] = (corners[i].X, corners[i].Y);
        }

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
        var points = new Point3f[patternSize.Width * patternSize.Height];
        var isAsymmetricCircle = patternType.Equals("AsymmetricCircleGrid", StringComparison.OrdinalIgnoreCase);
        var index = 0;
        for (var y = 0; y < patternSize.Height; y++)
        {
            for (var x = 0; x < patternSize.Width; x++)
            {
                var px = isAsymmetricCircle
                    ? (2 * x + (y & 1)) * squareSize
                    : x * squareSize;
                points[index++] = new Point3f((float)px, (float)(y * squareSize), 0f);
            }
        }

        return points;
    }

    private static bool TrySolveCalibration(
        IReadOnlyList<CalibrationSample> samples,
        Size imageSize,
        CalibrationFlags calibFlags,
        string effectiveProfile,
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
        Mat[]? rvecs = null;
        Mat[]? tvecs = null;

        try
        {
            foreach (var sample in samples)
            {
                objectPointMats.Add(Mat.FromArray(sample.ObjectPoints));
                imagePointMats.Add(Mat.FromArray(sample.ImagePoints));
            }

            using var cameraMatrix = new Mat();
            using var distCoeffs = new Mat();
            _ = Cv2.CalibrateCamera(
                objectPointMats,
                imagePointMats,
                imageSize,
                cameraMatrix,
                distCoeffs,
                out rvecs,
                out tvecs,
                calibFlags,
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 80, 1e-7));

            var viewErrors = ComputePerViewErrors(samples, objectPointMats, rvecs, tvecs, cameraMatrix, distCoeffs);
            var rodrigues = ExtractRodriguesVectors(rvecs);
            var mean = viewErrors.Length == 0 ? 0 : viewErrors.Average();
            var max = viewErrors.Length == 0 ? 0 : viewErrors.Max();
            var cameraMatrixJagged = CalibrationBundleV2Helpers.ToJaggedMatrix(cameraMatrix);
            var normalizedDistCoeffs = CameraCalibrationHealthEvaluator.NormalizeDistortionCoefficients(
                CalibrationBundleV2Helpers.ToFlatVector(distCoeffs),
                effectiveProfile);

            if (!CalibrationBundleV2Helpers.IsFiniteMatrix(cameraMatrixJagged) ||
                !CalibrationBundleV2Helpers.IsFiniteVector(normalizedDistCoeffs) ||
                !double.IsFinite(mean) ||
                !double.IsFinite(max))
            {
                error = "Calibration solve produced non-finite parameters or reprojection error.";
                return false;
            }

            result = new CalibrationSolveResult(
                cameraMatrixJagged,
                normalizedDistCoeffs,
                viewErrors,
                rodrigues,
                mean,
                max);

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            DisposeMatList(objectPointMats);
            DisposeMatList(imagePointMats);
            DisposeMatArray(rvecs);
            DisposeMatArray(tvecs);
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
        IReadOnlyList<Mat>? rvecs,
        IReadOnlyList<Mat>? tvecs,
        Mat cameraMatrix,
        Mat distCoeffs)
    {
        if (rvecs == null ||
            tvecs == null ||
            objectPointMats.Count != samples.Count ||
            rvecs.Count != samples.Count ||
            tvecs.Count != samples.Count)
        {
            return Enumerable.Repeat(double.PositiveInfinity, samples.Count).ToArray();
        }

        var errors = new double[samples.Count];
        for (var i = 0; i < samples.Count; i++)
        {
            using var projectedMat = new Mat();
            Cv2.ProjectPoints(
                objectPointMats[i],
                rvecs[i],
                tvecs[i],
                cameraMatrix,
                distCoeffs,
                projectedMat);

            var projectedPoints = ReadPoint2fVector(projectedMat);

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

    private static bool TryReadIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryReadFiniteDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return float.IsFinite(f);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal dec:
                value = (double)dec;
                return true;
            case string s:
                if (double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return double.IsFinite(parsed);
                }

                value = default;
                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     double.TryParse(je.GetString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                try
                {
                    value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    return double.IsFinite(value);
                }
                catch
                {
                    value = default;
                    return false;
                }
        }
    }

    private static void DisposeMatList(IEnumerable<Mat> mats)
    {
        foreach (var mat in mats)
        {
            mat.Dispose();
        }
    }

    private static void DisposeMatArray(IEnumerable<Mat>? mats)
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
