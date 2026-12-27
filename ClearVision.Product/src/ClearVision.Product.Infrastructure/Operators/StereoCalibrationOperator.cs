// StereoCalibrationOperator.cs
// 双目标定与立体校正算子
// 对标 Halcon: binocular_calibration / gen_binocular_rectification_map
// 作者：AI Assistant

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Calibration;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 双目标定与立体校正算子
/// 对标 Halcon binocular_calibration / gen_binocular_rectification_map
/// </summary>
[OperatorMeta(
    DisplayName = "双目标定",
    Description = "标定双目相机并生成极线校正映射。",
    CategoryId = OperatorCategoryId.CalibrationAndCoordinates,
    IconName = "stereo-calibration",
    Keywords = new[] { "Stereo", "Binocular", "Calibration", "Rectification", "Epipolar" },
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "双目立体相机内外参联合标定与 Bouguet 极线校正",
    CoreApi = "Cv2.FindChessboardCorners / Cv2.FindCirclesGrid -> Cv2.CalibrateCamera -> Cv2.StereoCalibrate -> Cv2.StereoRectify -> Cv2.InitUndistortRectifyMap",
    ImplementationStrategy = "支持单对图像角点预览与双文件夹批量配对标定；文件夹模式下先分别标定左右单目内参，再联合优化求解双目旋转矩阵 R、平移向量 T、本质矩阵 E 与基础矩阵 F，随后调用 StereoRectify 计算极线行对齐旋转与投影矩阵并生成左右 CV_32F 重映射表，经双目 RMS<=0.35px、单目均值<=0.35px、单视图<=0.60px 与极线误差<=0.75px 门禁评估后输出 StereoRig 类型 CalibrationBundleV2。",
    TimeComplexity = "单对预览 O(W*H)；文件夹标定 O(N*W*H + K*M^2)，N 为左右图像对数，M 为总对应角点数",
    TypicalLatency = "单对预览约 30~120 ms；15 对 200 万像素双目文件夹完整标定与极线映射生成约 1.0~4.0 s",
    SpaceComplexity = "O(W*H + N*P)（包含 4 张立体校正 float32 映射表内存开销）",
    SuitableUseCases = new[] { "双目立体视觉三维重建、视差深度计算（SGBM/BM）前的左右相机内外参联合标定与极线行对齐映射表生成。", "SinglePair 单对模式下在线验证左右相机公共视场内的标定板同步检出效果。" },
    UnsuitableUseCases = new[] { "左右相机分辨率不一致或公共重叠视场过小导致无法同时完整观测标定板的双相机系统。", "超广角鱼眼双目系统（本算子基于标准针孔畸变模型，不支持 Kannala-Brandt 鱼眼立体校正）。" },
    KnownLimitations = new[] { "SinglePair 模式仅输出预览包（Accepted=false）且不生成立体校正映射表，正式标定须使用 FolderCalibration 模式。", "左右文件夹图像必须满足稳定文件名配对且所有图像对宽高分辨率完全一致。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(StereoCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(StereoCalibrationCore))]
[OperatorGenerationDependency(typeof(StereoCalibrationImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Json))]
[OperatorGenerationDependency(typeof(CalibrationBundleV2Helpers))]
[InputPort("LeftImage", "左目图像", PortDataType.Image, IsRequired = true, Description = "SinglePair 单对预览模式下的左相机输入图像（分辨率须与右目图像完全一致）。")]
[InputPort("RightImage", "右目图像", PortDataType.Image, IsRequired = true, Description = "SinglePair 单对预览模式下的右相机输入图像（分辨率须与左目图像完全一致）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "左右相机并排拼接的角点检出预览或叠加了水平极线对齐参考线的立体校正可视化图像。")]
[OutputPort("CalibrationData", "双目标定数据", PortDataType.String, Description = "StereoRig 类型的 CalibrationBundleV2 JSON 字符串，包含左右内参、外参 R/T、本质/基础矩阵、重投影矩阵 Q 及质量诊断。")]
[OutputPort("LeftMap1", "左目校正映射表1", PortDataType.Any, Description = "左相机立体极线校正 X 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。")]
[OutputPort("LeftMap2", "左目校正映射表2", PortDataType.Any, Description = "左相机立体极线校正 Y 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。")]
[OutputPort("RightMap1", "右目校正映射表1", PortDataType.Any, Description = "右相机立体极线校正 X 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。")]
[OutputPort("RightMap2", "右目校正映射表2", PortDataType.Any, Description = "右相机立体极线校正 Y 坐标重映射表（包装为 ImageWrapper，仅在 FolderCalibration 模式下输出）。")]
[OutputPort("CalibrationAssetId", "标定资产ID", PortDataType.String, Description = "关联的双目标定资产标识符，用于工程级双目标定资产管理。")]
[OutputPort("CalibrationAssetCandidate", "可作候选资产", PortDataType.Boolean, Description = "指示本次输出是否具备非空资产 ID 与有效双目标定数据，可归档为候选标定资产。")]
[OutputPort("CalibrationContentHash", "标定内容哈希", PortDataType.String, Description = "双目 CalibrationData JSON 内容的 SHA-256 哈希摘要。")]
[OperatorParam("PatternType", "Pattern Type", "enum", DefaultValue = "Chessboard", Options = new[] { "Chessboard|棋盘格", "CircleGrid|对称圆点阵" }, Description = "双目标定板图案类型：支持标准黑白棋盘格与对称圆点网格。")]
[OperatorParam("BoardWidth", "Board Width", "int", DefaultValue = 9, Min = 2, Max = 30, Description = "标定板水平方向的内角点数（棋盘格）或每行圆点列数（圆点阵），取值范围 2~30。")]
[OperatorParam("BoardHeight", "Board Height", "int", DefaultValue = 6, Min = 2, Max = 30, Description = "标定板垂直方向的内角点数（棋盘格）或圆点行数（圆点阵），取值范围 2~30。")]
[OperatorParam("SquareSize", "Square Size(mm)", "double", DefaultValue = 25.0, Min = 0.1, Max = 1000.0, Description = "相邻内角点或圆心之间的实际物理间距（单位：mm，范围 0.1~1000.0），直接决定双目基线平移向量 T 的物理尺度。")]
[OperatorParam("Mode", "Mode", "enum", DefaultValue = "SinglePair", Options = new[] { "SinglePair|单对预览", "FolderCalibration|文件夹标定" }, Description = "运行模式：SinglePair 仅验证单对左右图像角点同步检出；FolderCalibration 读取左右目录配对图像求解完整双目标定。")]
[OperatorParam("LeftImageFolder", "Left Image Folder", "string", DefaultValue = "", IsRequired = false, Description = "FolderCalibration 模式下存放左相机同步采集标定图像的本地文件夹路径。")]
[OperatorParam("RightImageFolder", "Right Image Folder", "string", DefaultValue = "", IsRequired = false, Description = "FolderCalibration 模式下存放右相机同步采集标定图像的本地文件夹路径（需与左目录图像一一配对）。")]
[OperatorParam("CalibrationAssetId", "Calibration Asset Id", "string", DefaultValue = "", IsRequired = false, Description = "可选的双目标定资产唯一标识字符串，用于生成候选资产标记与内容哈希。")]
[OperatorParam("MinValidPairs", "Minimum Valid Pairs", "int", DefaultValue = 12, Min = 3, Max = 100, Description = "文件夹双目标定要求左右同时成功检出角点的最少有效图像对数（3~100，默认 12 对）。")]
[OperatorParam("ZeroDisparity", "Zero Disparity", "bool", DefaultValue = false, Description = "极线校正时是否启用 CALIB_ZERO_DISPARITY 使左右校正后图像的主点（cx, cy）处于相同像素坐标。")]
[OperatorParam("Alpha", "Alpha (0=Crop, 1=Preserve)", "double", DefaultValue = 0.0, Min = -1.0, Max = 1.0, Description = "立体校正自由缩放系数（-1.0~1.0）：0.0 裁剪至仅保留有效像素无黑边，1.0 保留全部原始像素，-1.0 使用默认缩放。")]
[OperatorParameterRule(
    "LeftImageFolder",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "Mode==FolderCalibration" },
    DisabledWhenAll = new[] { "Mode!=FolderCalibration" },
    HiddenWhenAll = new[] { "Mode!=FolderCalibration" },
    IgnoredWhenAll = new[] { "Mode!=FolderCalibration" },
    ReasonCode = StereoCalibrationCore.FolderParamsRuleReasonCode)]
[OperatorParameterRule(
    "RightImageFolder",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "Mode==FolderCalibration" },
    DisabledWhenAll = new[] { "Mode!=FolderCalibration" },
    HiddenWhenAll = new[] { "Mode!=FolderCalibration" },
    IgnoredWhenAll = new[] { "Mode!=FolderCalibration" },
    ReasonCode = StereoCalibrationCore.FolderParamsRuleReasonCode)]
[OperatorParameterRule(
    "MinValidPairs",
    DisabledWhenAll = new[] { "Mode!=FolderCalibration" },
    HiddenWhenAll = new[] { "Mode!=FolderCalibration" },
    IgnoredWhenAll = new[] { "Mode!=FolderCalibration" },
    ReasonCode = StereoCalibrationCore.FolderParamsRuleReasonCode)]
public class StereoCalibrationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.StereoCalibration;

    public StereoCalibrationOperator(ILogger<StereoCalibrationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!StereoCalibrationCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!StereoCalibrationCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        var patternSize = new Size(parameters.BoardWidth, parameters.BoardHeight);

        if (parameters.Mode.Equals("FolderCalibration", StringComparison.OrdinalIgnoreCase))
        {
            if (HasAnyStereoImageInput(inputs) &&
                !ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var folderContractError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(folderContractError));
            }

            return ExecuteFolderCalibration(
                parameters.PatternType,
                patternSize,
                parameters.SquareSize,
                parameters.LeftImageFolder,
                parameters.RightImageFolder,
                parameters.CalibrationAssetId,
                parameters.MinValidPairs,
                parameters.ZeroDisparity,
                parameters.Alpha,
                cancellationToken);
        }

        return ExecuteSinglePairCalibration(
            @operator,
            inputs,
            parameters.PatternType,
            patternSize,
            parameters.SquareSize,
            parameters.ZeroDisparity,
            parameters.Alpha,
            parameters.CalibrationAssetId);
    }

    private Task<OperatorExecutionOutput> ExecuteSinglePairCalibration(
        Operator @operator,
        Dictionary<string, object>? inputs,
        string patternType,
        Size patternSize,
        double squareSize,
        bool zeroDisparity,
        double alpha,
        string calibrationAssetId)
    {
        if (!TryGetInputImage(inputs, StereoCalibrationCore.LeftImagePortName, out var leftWrapper) || leftWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Left image is required."));
        }

        if (!TryGetInputImage(inputs, StereoCalibrationCore.RightImagePortName, out var rightWrapper) || rightWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Right image is required."));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var leftMat = leftWrapper.GetMat();
        var rightMat = rightWrapper.GetMat();

        if (leftMat.Empty() || rightMat.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input images are invalid."));
        }

        if (leftMat.Size() != rightMat.Size())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Left and right images must have the same size."));
        }

        using var leftGray = ConvertToGray8U(leftMat);
        using var rightGray = ConvertToGray8U(rightMat);

        // 检测标定板角点
        if (!TryFindCalibrationCorners(leftGray, patternType, patternSize, out var leftCorners) || leftCorners.Length == 0)
        {
            return Task.FromResult(CreateFailureOutput(leftGray, "Calibration pattern not found in left image."));
        }

        if (!TryFindCalibrationCorners(rightGray, patternType, patternSize, out var rightCorners) || rightCorners.Length == 0)
        {
            return Task.FromResult(CreateFailureOutput(leftGray, "Calibration pattern not found in right image."));
        }

        // 亚像素优化
        if (patternType.Equals("Chessboard", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.CornerSubPix(leftGray, leftCorners, new Size(11, 11), new Size(-1, -1),
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.1));
            Cv2.CornerSubPix(rightGray, rightCorners, new Size(11, 11), new Size(-1, -1),
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.1));
        }

        var imageSize = leftGray.Size();

        // 单个图像对无法进行完整双目标定，只能验证角点检测
        var resultImage = CreateStereoVisualization(leftMat, rightMat, leftCorners, rightCorners, patternSize);
        try
        {
            var bundle = new CalibrationBundleV2
            {
                CalibrationKind = CalibrationKindV2.StereoRig,
                TransformModel = TransformModelV2.Preview,
                SourceFrame = "left_camera",
                TargetFrame = "right_camera",
                Unit = "mm",
                ImageSize = new CalibrationImageSizeV2
                {
                    Width = imageSize.Width,
                    Height = imageSize.Height
                },
                Quality = CalibrationBundleV2Helpers.CreatePreviewQuality(
                    new[]
                    {
                        "SinglePair mode is preview-only.",
                        $"PatternType={patternType}",
                        $"CornersLeft={leftCorners.Length}",
                        $"CornersRight={rightCorners.Length}",
                        $"AlphaPolicy={StereoCalibrationCore.DescribeAlphaPolicy(alpha)}",
                        $"ZeroDisparity={zeroDisparity}"
                    },
                    sampleCount: 1),
                ProducerOperator = nameof(StereoCalibrationOperator)
            };

            var json = CalibrationBundleV2Json.Serialize(bundle);

            var output = new Dictionary<string, object>
            {
                { "CalibrationData", json },
                { "Found", true },
                { "LeftCornerCount", leftCorners.Length },
                { "RightCornerCount", rightCorners.Length },
                { "Accepted", false },
                { "Message", "Single pair mode: preview only. Use FolderCalibration for accepted stereo bundle." }
            };
            CalibrationAssetCandidateOutput.AddTo(output, calibrationAssetId, json);

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output)));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private Task<OperatorExecutionOutput> ExecuteFolderCalibration(
        string patternType,
        Size patternSize,
        double squareSize,
        string leftFolder,
        string rightFolder,
        string calibrationAssetId,
        int minValidPairs,
        bool zeroDisparity,
        double alpha,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(leftFolder) || !Directory.Exists(leftFolder))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("LeftImageFolder does not exist."));
        }

        if (string.IsNullOrWhiteSpace(rightFolder) || !Directory.Exists(rightFolder))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("RightImageFolder does not exist."));
        }

        var leftFiles = GetImageFiles(leftFolder)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var rightFiles = GetImageFiles(rightFolder)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (leftFiles.Length == 0 || rightFiles.Length == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No calibration images found in folders."));
        }

        if (!TryCreateStereoFilePairs(leftFiles, rightFiles, out var filePairs, out var pairingError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(pairingError));
        }

        var objectPointsList = new List<Point3f[]>();
        var leftImagePointsList = new List<Point2f[]>();
        var rightImagePointsList = new List<Point2f[]>();
        var validPairKeys = new List<string>();
        var failedPairKeys = new List<string>();
        var successfulPairs = new List<StereoImagePair>();
        Size imageSize = default;

        for (int i = 0; i < filePairs.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pair = filePairs[i];

            try
            {
                using var leftRaw = Cv2.ImRead(pair.LeftFile, ImreadModes.Unchanged);
                using var rightRaw = Cv2.ImRead(pair.RightFile, ImreadModes.Unchanged);

                if (leftRaw.Empty() || rightRaw.Empty())
                {
                    failedPairKeys.Add(pair.StableKey);
                    Logger.LogWarning("Failed to load image pair {Index}: {Left}, {Right}", i, pair.LeftFile, pair.RightFile);
                    continue;
                }

                if (leftRaw.Size() != rightRaw.Size())
                {
                    failedPairKeys.Add(pair.StableKey);
                    Logger.LogWarning("Image sizes do not match for stereo pair {Key}: {LeftSize} vs {RightSize}", pair.StableKey, leftRaw.Size(), rightRaw.Size());
                    continue;
                }

                if (!TryValidateImageMatForCalibration(leftRaw, Path.GetFileName(pair.LeftFile), out var leftMatError))
                {
                    failedPairKeys.Add($"{pair.StableKey} ({leftMatError})");
                    Logger.LogWarning("Rejected left calibration image for stereo pair {Key}: {Error}", pair.StableKey, leftMatError);
                    continue;
                }

                if (!TryValidateImageMatForCalibration(rightRaw, Path.GetFileName(pair.RightFile), out var rightMatError))
                {
                    failedPairKeys.Add($"{pair.StableKey} ({rightMatError})");
                    Logger.LogWarning("Rejected right calibration image for stereo pair {Key}: {Error}", pair.StableKey, rightMatError);
                    continue;
                }

                using var leftImg = ConvertToGray8U(leftRaw);
                using var rightImg = ConvertToGray8U(rightRaw);

                if (imageSize == default)
                {
                    imageSize = leftImg.Size();
                }
                else if (leftImg.Size() != imageSize)
                {
                    failedPairKeys.Add(pair.StableKey);
                    Logger.LogWarning("Image size for stereo pair {Key} differs from calibration set size {Expected}: {Actual}", pair.StableKey, imageSize, leftImg.Size());
                    continue;
                }

                if (!TryFindCalibrationCorners(leftImg, patternType, patternSize, out var leftCorners) || leftCorners.Length == 0)
                {
                    failedPairKeys.Add(pair.StableKey);
                    Logger.LogWarning("Pattern not found in left image: {File}", pair.LeftFile);
                    continue;
                }

                if (!TryFindCalibrationCorners(rightImg, patternType, patternSize, out var rightCorners) || rightCorners.Length == 0)
                {
                    failedPairKeys.Add(pair.StableKey);
                    Logger.LogWarning("Pattern not found in right image: {File}", pair.RightFile);
                    continue;
                }

                // 亚像素优化
                if (patternType.Equals("Chessboard", StringComparison.OrdinalIgnoreCase))
                {
                    Cv2.CornerSubPix(leftImg, leftCorners, new Size(11, 11), new Size(-1, -1),
                        new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.001));
                    Cv2.CornerSubPix(rightImg, rightCorners, new Size(11, 11), new Size(-1, -1),
                        new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 30, 0.001));
                }

                objectPointsList.Add(CreateObjectPoints(patternSize, squareSize));
                leftImagePointsList.Add(leftCorners);
                rightImagePointsList.Add(rightCorners);
                validPairKeys.Add(pair.StableKey);
                successfulPairs.Add(pair);

                Logger.LogDebug("Successfully processed pair {Index}/{Total} ({Key})", i + 1, filePairs.Length, pair.StableKey);
            }
            catch (Exception ex)
            {
                failedPairKeys.Add(pair.StableKey);
                Logger.LogWarning(ex, "Failed to process image pair {Index} ({Key})", i, pair.StableKey);
            }
        }

        if (objectPointsList.Count < minValidPairs)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Need at least {minValidPairs} valid image pairs, got {objectPointsList.Count}. Failed pairs: {failedPairKeys.Count}. Keys: {JoinKeys(failedPairKeys)}"));
        }

        // 执行双目标定（全程 using 确保早退或异常均释放非托管 Mat）
        using var calibrationResult = PerformStereoCalibration(
            objectPointsList, leftImagePointsList, rightImagePointsList, imageSize);

        if (!calibrationResult.Success)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Stereo calibration failed: {calibrationResult.ErrorMessage}"));
        }

        // 执行立体校正
        using var rectificationResult = PerformStereoRectification(
            calibrationResult, imageSize, zeroDisparity, alpha);
        if (!rectificationResult.Success)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Stereo rectification failed."));
        }

        // 保存结果
        var quality = EvaluateStereoCalibrationQuality(
            patternType,
            patternSize,
            squareSize,
            objectPointsList.Count,
            filePairs.Length,
            minValidPairs,
            calibrationResult.ReprojectionErrorStereo,
            calibrationResult.ReprojectionErrorLeft,
            calibrationResult.ReprojectionErrorRight,
            calibrationResult.EpipolarError,
            calibrationResult.LeftPerViewErrors,
            calibrationResult.RightPerViewErrors,
            validPairKeys,
            failedPairKeys);

        var bundle = CreateCalibrationBundleV2(
            imageSize,
            calibrationResult,
            rectificationResult,
            quality);

        var json = CalibrationBundleV2Json.Serialize(bundle);

        // 创建可视化结果
        var resultImage = CreateCalibrationResultVisualization(
            successfulPairs[0].LeftFile, successfulPairs[0].RightFile, calibrationResult, rectificationResult);

        ImageWrapper? leftMap1Wrapper = null;
        ImageWrapper? leftMap2Wrapper = null;
        ImageWrapper? rightMap1Wrapper = null;
        ImageWrapper? rightMap2Wrapper = null;
        try
        {
            // 将标定矩阵转换为纯托管数组，重映射表包装为引用计数托管的 ImageWrapper，彻底清零裸 Mat 泄漏
            leftMap1Wrapper = new ImageWrapper(rectificationResult.DetachLeftMap1());
            leftMap2Wrapper = new ImageWrapper(rectificationResult.DetachLeftMap2());
            rightMap1Wrapper = new ImageWrapper(rectificationResult.DetachRightMap1());
            rightMap2Wrapper = new ImageWrapper(rectificationResult.DetachRightMap2());

            var outputData = new Dictionary<string, object>
            {
                { "CalibrationData", json },
                { "Accepted", quality.Accepted },
                { "CameraMatrixLeft", CalibrationBundleV2Helpers.ToJaggedMatrix(calibrationResult.CameraMatrixLeft) },
                { "DistCoeffsLeft", CalibrationBundleV2Helpers.ToFlatVector(calibrationResult.DistCoeffsLeft) },
                { "CameraMatrixRight", CalibrationBundleV2Helpers.ToJaggedMatrix(calibrationResult.CameraMatrixRight) },
                { "DistCoeffsRight", CalibrationBundleV2Helpers.ToFlatVector(calibrationResult.DistCoeffsRight) },
                { "RotationMatrix", CalibrationBundleV2Helpers.ToJaggedMatrix(calibrationResult.RotationMatrix) },
                { "TranslationVector", CalibrationBundleV2Helpers.ToFlatVector(calibrationResult.TranslationVector) },
                { "EssentialMatrix", CalibrationBundleV2Helpers.ToJaggedMatrix(calibrationResult.EssentialMatrix) },
                { "FundamentalMatrix", CalibrationBundleV2Helpers.ToJaggedMatrix(calibrationResult.FundamentalMatrix) },
                { "LeftMap1", leftMap1Wrapper },
                { "LeftMap2", leftMap2Wrapper },
                { "RightMap1", rightMap1Wrapper },
                { "RightMap2", rightMap2Wrapper },
                { "LeftRectifiedRoi", rectificationResult.LeftValidRoi },
                { "RightRectifiedRoi", rectificationResult.RightValidRoi },
                { "ReprojectionErrorLeft", calibrationResult.ReprojectionErrorLeft },
                { "ReprojectionErrorRight", calibrationResult.ReprojectionErrorRight },
                { "ReprojectionErrorStereo", calibrationResult.ReprojectionErrorStereo },
                { "MaxPerViewErrorLeft", calibrationResult.MaxPerViewErrorLeft },
                { "MaxPerViewErrorRight", calibrationResult.MaxPerViewErrorRight },
                { "MaxPerViewError", quality.MaxError },
                { "EpipolarError", calibrationResult.EpipolarError },
                { "ValidPairs", objectPointsList.Count },
                { "TotalPairs", filePairs.Length },
                { "FailedPairs", failedPairKeys.Count },
                { "Message", quality.Accepted
                    ? $"Stereo calibration accepted. Valid pairs: {objectPointsList.Count}/{filePairs.Length}, Stereo RMS: {calibrationResult.ReprojectionErrorStereo:F4}"
                    : $"Stereo calibration completed but did not pass quality acceptance. Valid pairs: {objectPointsList.Count}/{filePairs.Length}, Stereo RMS: {calibrationResult.ReprojectionErrorStereo:F4}, Max per-view: {quality.MaxError:F4}" }
            };
            CalibrationAssetCandidateOutput.AddTo(outputData, calibrationAssetId, json);

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, outputData)));
        }
        catch
        {
            leftMap1Wrapper?.Dispose();
            leftMap2Wrapper?.Dispose();
            rightMap1Wrapper?.Dispose();
            rightMap2Wrapper?.Dispose();
            resultImage.Dispose();
            throw;
        }
    }

    private StereoCalibrationResult PerformStereoCalibration(
        List<Point3f[]> objectPoints,
        List<Point2f[]> leftImagePoints,
        List<Point2f[]> rightImagePoints,
        Size imageSize)
    {
        var result = new StereoCalibrationResult();

        try
        {
            using var leftCalibration = CalibrateSingleCamera(objectPoints, leftImagePoints, imageSize);
            if (!leftCalibration.Success)
            {
                throw new InvalidOperationException($"Left camera calibration failed: {leftCalibration.ErrorMessage}");
            }

            using var rightCalibration = CalibrateSingleCamera(objectPoints, rightImagePoints, imageSize);
            if (!rightCalibration.Success)
            {
                throw new InvalidOperationException($"Right camera calibration failed: {rightCalibration.ErrorMessage}");
            }

            result.RotationMatrix.Dispose();
            result.TranslationVector.Dispose();
            result.EssentialMatrix.Dispose();
            result.FundamentalMatrix.Dispose();
            result.RotationMatrix = new Mat(3, 3, MatType.CV_64FC1);
            result.TranslationVector = new Mat(3, 1, MatType.CV_64FC1);
            result.EssentialMatrix = new Mat(3, 3, MatType.CV_64FC1);
            result.FundamentalMatrix = new Mat(3, 3, MatType.CV_64FC1);
            result.ReprojectionErrorLeft = leftCalibration.MeanError;
            result.ReprojectionErrorRight = rightCalibration.MeanError;
            result.MaxPerViewErrorLeft = leftCalibration.MaxError;
            result.MaxPerViewErrorRight = rightCalibration.MaxError;
            result.LeftPerViewErrors = leftCalibration.PerViewErrors;
            result.RightPerViewErrors = rightCalibration.PerViewErrors;

            var cameraMatrixLeft = ToDoubleMatrix(leftCalibration.CameraMatrix);
            var distCoeffsLeft = ToDoubleVector(leftCalibration.DistCoeffs);
            var cameraMatrixRight = ToDoubleMatrix(rightCalibration.CameraMatrix);
            var distCoeffsRight = ToDoubleVector(rightCalibration.DistCoeffs);

            // 执行双目标定
            var stereoRms = Cv2.StereoCalibrate(
                objectPoints.Select(points => points.AsEnumerable()),
                leftImagePoints.Select(points => points.AsEnumerable()),
                rightImagePoints.Select(points => points.AsEnumerable()),
                cameraMatrixLeft,
                distCoeffsLeft,
                cameraMatrixRight,
                distCoeffsRight,
                imageSize,
                result.RotationMatrix,
                result.TranslationVector,
                result.EssentialMatrix,
                result.FundamentalMatrix,
                CalibrationFlags.FixIntrinsic,
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 100, 1e-5));

            result.ReprojectionErrorStereo = stereoRms;
            result.CameraMatrixLeft.Dispose();
            result.DistCoeffsLeft.Dispose();
            result.CameraMatrixRight.Dispose();
            result.DistCoeffsRight.Dispose();
            result.CameraMatrixLeft = CreateDoubleMatrix(cameraMatrixLeft);
            result.DistCoeffsLeft = CreateDoubleVector(distCoeffsLeft);
            result.CameraMatrixRight = CreateDoubleMatrix(cameraMatrixRight);
            result.DistCoeffsRight = CreateDoubleVector(distCoeffsRight);

            if (!double.IsFinite(stereoRms) || stereoRms < 0.0 ||
                !IsFiniteDoubleMat(result.CameraMatrixLeft) ||
                !IsFiniteDoubleMat(result.DistCoeffsLeft) ||
                !IsFiniteDoubleMat(result.CameraMatrixRight) ||
                !IsFiniteDoubleMat(result.DistCoeffsRight) ||
                !IsFiniteDoubleMat(result.RotationMatrix) ||
                !IsFiniteDoubleMat(result.TranslationVector) ||
                !IsFiniteDoubleMat(result.EssentialMatrix) ||
                !IsFiniteDoubleMat(result.FundamentalMatrix))
            {
                throw new InvalidOperationException("Stereo calibration produced non-finite matrices or RMS error.");
            }

            // FixIntrinsic 模式下左右单目内参保持不变，直接沿用单目标定精确重投影统计；
            // 仅在单目统计缺失或非有限时回退 SolvePnP 重算。
            if (!double.IsFinite(result.ReprojectionErrorLeft) || result.ReprojectionErrorLeft < 0.0 ||
                !double.IsFinite(result.MaxPerViewErrorLeft) || result.MaxPerViewErrorLeft < 0.0 ||
                result.LeftPerViewErrors.Count != objectPoints.Count)
            {
                var leftStats = CalculateReprojectionStats(
                    objectPoints, leftImagePoints, result.CameraMatrixLeft, result.DistCoeffsLeft);
                result.ReprojectionErrorLeft = leftStats.MeanError;
                result.MaxPerViewErrorLeft = leftStats.MaxError;
                result.LeftPerViewErrors = leftStats.PerViewErrors;
            }

            if (!double.IsFinite(result.ReprojectionErrorRight) || result.ReprojectionErrorRight < 0.0 ||
                !double.IsFinite(result.MaxPerViewErrorRight) || result.MaxPerViewErrorRight < 0.0 ||
                result.RightPerViewErrors.Count != objectPoints.Count)
            {
                var rightStats = CalculateReprojectionStats(
                    objectPoints, rightImagePoints, result.CameraMatrixRight, result.DistCoeffsRight);
                result.ReprojectionErrorRight = rightStats.MeanError;
                result.MaxPerViewErrorRight = rightStats.MaxError;
                result.RightPerViewErrors = rightStats.PerViewErrors;
            }

            // 计算极线误差（先按左右相机内参与畸变系数去畸变至像素坐标系，再计算双向对称极线距）
            result.EpipolarError = CalculateEpipolarError(
                leftImagePoints,
                rightImagePoints,
                result.CameraMatrixLeft,
                result.DistCoeffsLeft,
                result.CameraMatrixRight,
                result.DistCoeffsRight,
                result.FundamentalMatrix);

            if (!double.IsFinite(result.ReprojectionErrorLeft) || result.ReprojectionErrorLeft < 0.0 ||
                !double.IsFinite(result.ReprojectionErrorRight) || result.ReprojectionErrorRight < 0.0 ||
                !double.IsFinite(result.MaxPerViewErrorLeft) || result.MaxPerViewErrorLeft < 0.0 ||
                !double.IsFinite(result.MaxPerViewErrorRight) || result.MaxPerViewErrorRight < 0.0 ||
                !double.IsFinite(result.EpipolarError) || result.EpipolarError < 0.0)
            {
                throw new InvalidOperationException("Stereo calibration produced non-finite reprojection or epipolar error metrics.");
            }

            result.Success = true;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.ErrorMessage = ex.Message;
            Logger.LogError(ex, "Stereo calibration failed");
        }

        return result;
    }

    private SingleCameraCalibrationResult CalibrateSingleCamera(
        IReadOnlyList<Point3f[]> objectPoints,
        IReadOnlyList<Point2f[]> imagePoints,
        Size imageSize)
    {
        var result = new SingleCameraCalibrationResult
        {
            CameraMatrix = new Mat(),
            DistCoeffs = new Mat()
        };

        var objectPointMats = new List<Mat>(objectPoints.Count);
        var imagePointMats = new List<Mat>(imagePoints.Count);
        Mat[]? rvecs = null;
        Mat[]? tvecs = null;
        try
        {
            foreach (var points in objectPoints)
            {
                objectPointMats.Add(Mat.FromArray(points));
            }

            foreach (var points in imagePoints)
            {
                imagePointMats.Add(Mat.FromArray(points));
            }

            Cv2.CalibrateCamera(
                objectPointMats,
                imagePointMats,
                imageSize,
                result.CameraMatrix,
                result.DistCoeffs,
                out rvecs,
                out tvecs,
                CalibrationFlags.None,
                new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 80, 1e-7));

            var viewErrors = ComputePerViewErrors(
                objectPointMats,
                imagePointMats,
                rvecs,
                tvecs,
                result.CameraMatrix,
                result.DistCoeffs);
            result.PerViewErrors = viewErrors;
            result.MeanError = viewErrors.Length == 0 ? 0.0 : viewErrors.Average();
            result.MaxError = viewErrors.Length == 0 ? 0.0 : viewErrors.Max();
            result.Success = true;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.ErrorMessage = ex.Message;
        }
        finally
        {
            DisposeMatList(objectPointMats);
            DisposeMatList(imagePointMats);
            DisposeMatArray(rvecs);
            DisposeMatArray(tvecs);
        }

        return result;
    }

    private static double[,] ToDoubleMatrix(Mat mat)
    {
        var values = new double[mat.Rows, mat.Cols];
        for (var row = 0; row < mat.Rows; row++)
        {
            for (var col = 0; col < mat.Cols; col++)
            {
                values[row, col] = mat.At<double>(row, col);
            }
        }

        return values;
    }

    private static double[] ToDoubleVector(Mat mat)
    {
        var values = new double[mat.Rows * mat.Cols];
        var index = 0;
        for (var row = 0; row < mat.Rows; row++)
        {
            for (var col = 0; col < mat.Cols; col++)
            {
                values[index++] = mat.At<double>(row, col);
            }
        }

        return values;
    }

    private static Mat CreateDoubleMatrix(double[,] values)
    {
        var rows = values.GetLength(0);
        var cols = values.GetLength(1);
        var mat = new Mat(rows, cols, MatType.CV_64FC1);
        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < cols; col++)
            {
                mat.Set(row, col, values[row, col]);
            }
        }

        return mat;
    }

    private static Mat CreateDoubleVector(double[] values)
    {
        var mat = new Mat(1, values.Length, MatType.CV_64FC1);
        for (var index = 0; index < values.Length; index++)
        {
            mat.Set(0, index, values[index]);
        }

        return mat;
    }

    private StereoRectificationResult PerformStereoRectification(
        StereoCalibrationResult calibration,
        Size imageSize,
        bool zeroDisparity,
        double alpha)
    {
        var result = new StereoRectificationResult();

        try
        {
            result.LeftRotation.Dispose();
            result.RightRotation.Dispose();
            result.LeftProjection.Dispose();
            result.RightProjection.Dispose();
            result.DisparityToDepth.Dispose();
            result.LeftRotation = new Mat(3, 3, MatType.CV_64FC1);
            result.RightRotation = new Mat(3, 3, MatType.CV_64FC1);
            result.LeftProjection = new Mat(3, 4, MatType.CV_64FC1);
            result.RightProjection = new Mat(3, 4, MatType.CV_64FC1);
            result.DisparityToDepth = new Mat(4, 4, MatType.CV_64FC1);

            // 执行立体校正
            var rectificationFlags = zeroDisparity ? StereoRectificationFlags.ZeroDisparity : (StereoRectificationFlags)0;
            Cv2.StereoRectify(
                calibration.CameraMatrixLeft,
                calibration.DistCoeffsLeft,
                calibration.CameraMatrixRight,
                calibration.DistCoeffsRight,
                imageSize,
                calibration.RotationMatrix,
                calibration.TranslationVector,
                result.LeftRotation,
                result.RightRotation,
                result.LeftProjection,
                result.RightProjection,
                result.DisparityToDepth,
                rectificationFlags,
                alpha,
                imageSize,
                out var leftValidRoi,
                out var rightValidRoi);

            result.LeftValidRoi = leftValidRoi;
            result.RightValidRoi = rightValidRoi;

            // 生成校正映射
            result.LeftMap1?.Dispose();
            result.LeftMap2?.Dispose();
            result.RightMap1?.Dispose();
            result.RightMap2?.Dispose();
            result.LeftMap1 = new Mat();
            result.LeftMap2 = new Mat();
            result.RightMap1 = new Mat();
            result.RightMap2 = new Mat();

            Cv2.InitUndistortRectifyMap(
                calibration.CameraMatrixLeft,
                calibration.DistCoeffsLeft,
                result.LeftRotation,
                result.LeftProjection,
                imageSize,
                MatType.CV_32FC1,
                result.LeftMap1,
                result.LeftMap2);

            Cv2.InitUndistortRectifyMap(
                calibration.CameraMatrixRight,
                calibration.DistCoeffsRight,
                result.RightRotation,
                result.RightProjection,
                imageSize,
                MatType.CV_32FC1,
                result.RightMap1,
                result.RightMap2);

            if (!IsFiniteDoubleMat(result.LeftRotation) ||
                !IsFiniteDoubleMat(result.RightRotation) ||
                !IsFiniteDoubleMat(result.LeftProjection) ||
                !IsFiniteDoubleMat(result.RightProjection) ||
                !IsFiniteDoubleMat(result.DisparityToDepth))
            {
                throw new InvalidOperationException("Stereo rectification produced non-finite projection or disparity-to-depth matrices.");
            }

            result.Success = true;
        }
        catch (Exception ex)
        {
            result.Success = false;
            Logger.LogError(ex, "Stereo rectification failed");
        }

        return result;
    }

    private ReprojectionErrorStats CalculateReprojectionStats(
        List<Point3f[]> objectPoints,
        List<Point2f[]> imagePoints,
        Mat cameraMatrix,
        Mat distCoeffs)
    {
        try
        {
            var totalError = 0.0;
            var totalPoints = 0;
            var perViewErrors = new List<double>(objectPoints.Count);

            for (var i = 0; i < objectPoints.Count; i++)
            {
                using var rvec = new Mat();
                using var tvec = new Mat();
                using var objInput = InputArray.Create(objectPoints[i]);
                using var imgInput = InputArray.Create(imagePoints[i]);
                try
                {
                    Cv2.SolvePnP(
                        objInput,
                        imgInput,
                        cameraMatrix,
                        distCoeffs,
                        rvec,
                        tvec,
                        flags: SolvePnPFlags.Iterative);
                }
                catch
                {
                    perViewErrors.Add(double.PositiveInfinity);
                    continue;
                }

                using var projectedPoints = new Mat();
                Cv2.ProjectPoints(
                    objInput,
                    rvec,
                    tvec,
                    cameraMatrix,
                    distCoeffs,
                    projectedPoints);

                var projected = ReadPoint2fVector(projectedPoints);
                var original = imagePoints[i];
                if (projected.Length != original.Length || projected.Length == 0)
                {
                    perViewErrors.Add(double.PositiveInfinity);
                    continue;
                }

                var viewError = 0.0;
                var viewNonFinite = false;
                for (var j = 0; j < projected.Length; j++)
                {
                    var error = Math.Sqrt(
                        Math.Pow(projected[j].X - original[j].X, 2) +
                        Math.Pow(projected[j].Y - original[j].Y, 2));
                    if (!double.IsFinite(error) || error < 0.0)
                    {
                        viewNonFinite = true;
                        break;
                    }

                    totalError += error;
                    viewError += error;
                    totalPoints++;
                }

                perViewErrors.Add(viewNonFinite ? double.PositiveInfinity : viewError / projected.Length);
            }

            var hasNonFiniteView = perViewErrors.Count == 0 ||
                                   perViewErrors.Any(e => !double.IsFinite(e) || e < 0.0);
            var meanError = !hasNonFiniteView && totalPoints > 0 && double.IsFinite(totalError)
                ? totalError / totalPoints
                : double.PositiveInfinity;
            var maxError = hasNonFiniteView
                ? double.PositiveInfinity
                : perViewErrors.Max();
            return new ReprojectionErrorStats(meanError, maxError, perViewErrors);
        }
        catch
        {
            return new ReprojectionErrorStats(double.PositiveInfinity, double.PositiveInfinity, Array.Empty<double>());
        }
    }

    private static double[] ComputePerViewErrors(
        IReadOnlyList<Mat> objectPoints,
        IReadOnlyList<Mat> imagePoints,
        IReadOnlyList<Mat>? rvecs,
        IReadOnlyList<Mat>? tvecs,
        Mat cameraMatrix,
        Mat distCoeffs)
    {
        if (rvecs == null || tvecs == null || rvecs.Count != objectPoints.Count || tvecs.Count != objectPoints.Count)
        {
            return Enumerable.Repeat(double.PositiveInfinity, objectPoints.Count).ToArray();
        }

        var errors = new double[objectPoints.Count];
        for (var i = 0; i < objectPoints.Count; i++)
        {
            using var projectedPoints = new Mat();
            Cv2.ProjectPoints(
                objectPoints[i],
                rvecs[i],
                tvecs[i],
                cameraMatrix,
                distCoeffs,
                projectedPoints);

            var projected = ReadPoint2fVector(projectedPoints);
            var original = ReadPoint2fVector(imagePoints[i]);
            if (projected.Length != original.Length || projected.Length == 0)
            {
                errors[i] = double.PositiveInfinity;
                continue;
            }

            double sumSq = 0;
            for (var p = 0; p < projected.Length; p++)
            {
                var dx = projected[p].X - original[p].X;
                var dy = projected[p].Y - original[p].Y;
                sumSq += dx * dx + dy * dy;
            }

            errors[i] = Math.Sqrt(sumSq / projected.Length);
        }

        return errors;
    }

    internal static double CalculateEpipolarError(
        IReadOnlyList<Point2f[]> leftPoints,
        IReadOnlyList<Point2f[]> rightPoints,
        Mat cameraMatrixLeft,
        Mat distCoeffsLeft,
        Mat cameraMatrixRight,
        Mat distCoeffsRight,
        Mat fundamentalMatrix)
    {
        try
        {
            if (leftPoints == null || rightPoints == null ||
                cameraMatrixLeft == null || cameraMatrixLeft.Empty() ||
                cameraMatrixRight == null || cameraMatrixRight.Empty() ||
                fundamentalMatrix == null || fundamentalMatrix.Empty() ||
                fundamentalMatrix.Rows != 3 || fundamentalMatrix.Cols != 3)
            {
                return double.PositiveInfinity;
            }

            using var convertedF = fundamentalMatrix.Type() == MatType.CV_64FC1 ? null : new Mat();
            Mat fMat;
            if (convertedF != null)
            {
                fundamentalMatrix.ConvertTo(convertedF, MatType.CV_64FC1);
                fMat = convertedF;
            }
            else
            {
                fMat = fundamentalMatrix;
            }

            var f00 = fMat.At<double>(0, 0);
            var f01 = fMat.At<double>(0, 1);
            var f02 = fMat.At<double>(0, 2);
            var f10 = fMat.At<double>(1, 0);
            var f11 = fMat.At<double>(1, 1);
            var f12 = fMat.At<double>(1, 2);
            var f20 = fMat.At<double>(2, 0);
            var f21 = fMat.At<double>(2, 1);
            var f22 = fMat.At<double>(2, 2);
            if (!double.IsFinite(f00) || !double.IsFinite(f01) || !double.IsFinite(f02) ||
                !double.IsFinite(f10) || !double.IsFinite(f11) || !double.IsFinite(f12) ||
                !double.IsFinite(f20) || !double.IsFinite(f21) || !double.IsFinite(f22))
            {
                return double.PositiveInfinity;
            }

            var viewCount = Math.Min(leftPoints.Count, rightPoints.Count);
            var totalError = 0.0;
            var totalPoints = 0;

            for (var i = 0; i < viewCount; i++)
            {
                var left = leftPoints[i];
                var right = rightPoints[i];
                if (left == null || right == null)
                {
                    continue;
                }

                var pointCount = Math.Min(left.Length, right.Length);
                if (pointCount == 0)
                {
                    continue;
                }

                using var leftSrc = new Mat(pointCount, 1, MatType.CV_64FC2);
                using var rightSrc = new Mat(pointCount, 1, MatType.CV_64FC2);
                for (var j = 0; j < pointCount; j++)
                {
                    if (!float.IsFinite(left[j].X) || !float.IsFinite(left[j].Y) ||
                        !float.IsFinite(right[j].X) || !float.IsFinite(right[j].Y))
                    {
                        return double.PositiveInfinity;
                    }

                    leftSrc.Set(j, 0, new Vec2d(left[j].X, left[j].Y));
                    rightSrc.Set(j, 0, new Vec2d(right[j].X, right[j].Y));
                }

                // 将原始畸变角点去畸变并映射回无畸变像素坐标系 (R = I, P = K)，满足 p_r^T * F * p_l = 0
                using var leftUndistorted = new Mat();
                using var rightUndistorted = new Mat();
                Cv2.UndistortPoints(leftSrc, leftUndistorted, cameraMatrixLeft, distCoeffsLeft, null, cameraMatrixLeft);
                Cv2.UndistortPoints(rightSrc, rightUndistorted, cameraMatrixRight, distCoeffsRight, null, cameraMatrixRight);

                if (leftUndistorted.Empty() || rightUndistorted.Empty() ||
                    Math.Max(leftUndistorted.Rows, leftUndistorted.Cols) != pointCount ||
                    Math.Max(rightUndistorted.Rows, rightUndistorted.Cols) != pointCount)
                {
                    return double.PositiveInfinity;
                }

                var leftVertical = leftUndistorted.Rows >= leftUndistorted.Cols;
                var rightVertical = rightUndistorted.Rows >= rightUndistorted.Cols;

                for (var j = 0; j < pointCount; j++)
                {
                    var pl = leftVertical ? leftUndistorted.At<Vec2d>(j, 0) : leftUndistorted.At<Vec2d>(0, j);
                    var pr = rightVertical ? rightUndistorted.At<Vec2d>(j, 0) : rightUndistorted.At<Vec2d>(0, j);
                    if (!double.IsFinite(pl.Item0) || !double.IsFinite(pl.Item1) ||
                        !double.IsFinite(pr.Item0) || !double.IsFinite(pr.Item1))
                    {
                        return double.PositiveInfinity;
                    }

                    // 右图极线: l_r = F * p_l
                    var lr0 = f00 * pl.Item0 + f01 * pl.Item1 + f02;
                    var lr1 = f10 * pl.Item0 + f11 * pl.Item1 + f12;
                    var lr2 = f20 * pl.Item0 + f21 * pl.Item1 + f22;
                    var denomRight = Math.Sqrt(lr0 * lr0 + lr1 * lr1);
                    if (!double.IsFinite(denomRight) || denomRight <= 1e-12)
                    {
                        return double.PositiveInfinity;
                    }

                    var distRight = Math.Abs(lr0 * pr.Item0 + lr1 * pr.Item1 + lr2) / denomRight;

                    // 左图极线: l_l = F^T * p_r
                    var ll0 = f00 * pr.Item0 + f10 * pr.Item1 + f20;
                    var ll1 = f01 * pr.Item0 + f11 * pr.Item1 + f21;
                    var ll2 = f02 * pr.Item0 + f12 * pr.Item1 + f22;
                    var denomLeft = Math.Sqrt(ll0 * ll0 + ll1 * ll1);
                    if (!double.IsFinite(denomLeft) || denomLeft <= 1e-12)
                    {
                        return double.PositiveInfinity;
                    }

                    var distLeft = Math.Abs(ll0 * pl.Item0 + ll1 * pl.Item1 + ll2) / denomLeft;

                    // 双向对称极线距: (d(p_r, F * p_l) + d(p_l, F^T * p_r)) / 2.0
                    var distance = (distRight + distLeft) / 2.0;
                    if (!double.IsFinite(distance) || distance < 0.0)
                    {
                        return double.PositiveInfinity;
                    }

                    totalError += distance;
                    totalPoints++;
                }
            }

            return totalPoints > 0 && double.IsFinite(totalError)
                ? totalError / totalPoints
                : double.PositiveInfinity;
        }
        catch
        {
            return double.PositiveInfinity;
        }
    }

    private Mat CreateStereoVisualization(
        Mat leftMat, Mat rightMat,
        Point2f[] leftCorners, Point2f[] rightCorners,
        Size patternSize)
    {
        // 创建并排显示（确保非 8U / 4 通道输入安全转换为 CV_8UC3）
        var result = new Mat(Math.Max(leftMat.Height, rightMat.Height),
            leftMat.Width + rightMat.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            using var leftColor = ConvertToBgr8U(leftMat);
            using var rightColor = ConvertToBgr8U(rightMat);

            using (var leftRoi = result.SubMat(new Rect(0, 0, leftMat.Width, leftMat.Height)))
            {
                leftColor.CopyTo(leftRoi);
            }

            using (var rightRoi = result.SubMat(new Rect(leftMat.Width, 0, rightMat.Width, rightMat.Height)))
            {
                rightColor.CopyTo(rightRoi);
            }

            // 绘制角点（过滤非有限坐标，并使用局部 SubMat 防止超宽拼接画布触发 XY_SHIFT=16 截断）
            foreach (var corner in leftCorners)
            {
                if (!float.IsFinite(corner.X) || !float.IsFinite(corner.Y))
                {
                    continue;
                }

                DrawSafeCircle(result, (int)Math.Round(corner.X), (int)Math.Round(corner.Y), 3, new Scalar(0, 0, 255), -1);
            }

            foreach (var corner in rightCorners)
            {
                if (!float.IsFinite(corner.X) || !float.IsFinite(corner.Y))
                {
                    continue;
                }

                DrawSafeCircle(result, (int)Math.Round(corner.X) + leftMat.Width, (int)Math.Round(corner.Y), 3, new Scalar(0, 0, 255), -1);
            }

            // 绘制连接线（验证极线对齐前的匹配，递归二分防 XY_SHIFT=16 溢出回绕）
            for (int i = 0; i < Math.Min(leftCorners.Length, rightCorners.Length); i += 5)
            {
                if (!float.IsFinite(leftCorners[i].X) || !float.IsFinite(leftCorners[i].Y) ||
                    !float.IsFinite(rightCorners[i].X) || !float.IsFinite(rightCorners[i].Y))
                {
                    continue;
                }

                var x1 = (int)Math.Round(leftCorners[i].X);
                var y1 = (int)Math.Round(leftCorners[i].Y);
                var x2 = (int)Math.Round(rightCorners[i].X) + leftMat.Width;
                var y2 = (int)Math.Round(rightCorners[i].Y);
                DrawSafeLineSegment(result, x1, y1, x2, y2, new Scalar(0, 255, 0), 1);
            }

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private Mat CreateCalibrationResultVisualization(
        string leftFirstFile, string rightFirstFile,
        StereoCalibrationResult calib, StereoRectificationResult rect)
    {
        try
        {
            using var leftRaw = Cv2.ImRead(leftFirstFile, ImreadModes.Unchanged);
            using var rightRaw = Cv2.ImRead(rightFirstFile, ImreadModes.Unchanged);

            if (leftRaw.Empty() || rightRaw.Empty() ||
                !TryValidateImageMatForCalibration(leftRaw, Path.GetFileName(leftFirstFile), out _) ||
                !TryValidateImageMatForCalibration(rightRaw, Path.GetFileName(rightFirstFile), out _))
            {
                return new Mat(480, 640, MatType.CV_8UC3, Scalar.Black);
            }

            using var leftImg = ConvertToBgr8U(leftRaw);
            using var rightImg = ConvertToBgr8U(rightRaw);

            // 应用校正映射
            using var leftRectified = new Mat();
            using var rightRectified = new Mat();

            Cv2.Remap(leftImg, leftRectified, rect.LeftMap1!, rect.LeftMap2!, InterpolationFlags.Linear);
            Cv2.Remap(rightImg, rightRectified, rect.RightMap1!, rect.RightMap2!, InterpolationFlags.Linear);

            // 创建并排显示
            var result = new Mat(leftRectified.Height, leftRectified.Width * 2, MatType.CV_8UC3, Scalar.Black);
            try
            {
                using (var leftRoi = result.SubMat(new Rect(0, 0, leftRectified.Width, leftRectified.Height)))
                {
                    leftRectified.CopyTo(leftRoi);
                }

                using (var rightRoi = result.SubMat(new Rect(leftRectified.Width, 0, rightRectified.Width, rightRectified.Height)))
                {
                    rightRectified.CopyTo(rightRoi);
                }

                // 绘制水平线验证极线对齐（线段二分 + 局部 SubMat 防超宽拼接图 XY_SHIFT=16 截断）
                var maxX = Math.Max(0, result.Width - 1);
                for (int y = 0; y < result.Height; y += 30)
                {
                    DrawSafeLineSegment(result, 0, y, maxX, y, new Scalar(0, 255, 255), 1);
                }

                // 添加信息文本
                DrawSafeText(result, $"Stereo RMS: {calib.ReprojectionErrorStereo:F3}",
                    new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
                DrawSafeText(result, $"Epi Error: {calib.EpipolarError:F3}px",
                    new Point(10, 60), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);

                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
        catch
        {
            return new Mat(480, 640, MatType.CV_8UC3, Scalar.Black);
        }
    }

    private CalibrationBundleV2 CreateCalibrationBundleV2(
        Size imageSize,
        StereoCalibrationResult calib, StereoRectificationResult rect,
        CalibrationQualityV2 quality)
    {
        var leftDistCoeffs = FlattenMat(calib.DistCoeffsLeft);
        var rightDistCoeffs = FlattenMat(calib.DistCoeffsRight);

        return new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.StereoRig,
            TransformModel = TransformModelV2.StereoRig,
            SourceFrame = "left_camera",
            TargetFrame = "right_camera",
            Unit = "mm",
            ImageSize = new CalibrationImageSizeV2
            {
                Width = imageSize.Width,
                Height = imageSize.Height
            },
            Stereo = new StereoCalibrationDataV2
            {
                LeftIntrinsics = new CalibrationIntrinsicsV2
                {
                    CameraMatrix = ToJaggedMatrix(calib.CameraMatrixLeft)
                },
                RightIntrinsics = new CalibrationIntrinsicsV2
                {
                    CameraMatrix = ToJaggedMatrix(calib.CameraMatrixRight)
                },
                LeftDistortion = new CalibrationDistortionV2
                {
                    Model = DistortionModelV2.BrownConrady,
                    Coefficients = leftDistCoeffs
                },
                RightDistortion = new CalibrationDistortionV2
                {
                    Model = DistortionModelV2.BrownConrady,
                    Coefficients = rightDistCoeffs
                },
                Rotation = ToJaggedMatrix(calib.RotationMatrix),
                Translation = FlattenMat(calib.TranslationVector),
                Essential = ToJaggedMatrix(calib.EssentialMatrix),
                Fundamental = ToJaggedMatrix(calib.FundamentalMatrix),
                Q = ToJaggedMatrix(rect.DisparityToDepth)
            },
            Quality = quality,
            ProducerOperator = nameof(StereoCalibrationOperator)
        };
    }

    private OperatorExecutionOutput CreateFailureOutput(Mat input, string message)
    {
        var output = ConvertToBgr8U(input);
        try
        {
            DrawSafeText(output, $"NG: {message}", new Point(10, 30),
                HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);

            return OperatorExecutionOutput.Success(CreateImageOutput(output, new Dictionary<string, object>
            {
                { "Found", false },
                { "Message", message }
            }));
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static bool HasAnyStereoImageInput(Dictionary<string, object>? inputs)
    {
        if (inputs is null || inputs.Count == 0)
        {
            return false;
        }

        return inputs.ContainsKey(StereoCalibrationCore.LeftImagePortName) ||
               inputs.ContainsKey(StereoCalibrationCore.RightImagePortName);
    }

    private static Mat ConvertToGray8U(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();

        if (depth == MatType.CV_8U && channels == 1)
        {
            return src.Clone();
        }

        using var luma = ExtractLumaMat(src);
        return QuantizeLumaTo8U(luma);
    }

    private static Mat ConvertToBgr8U(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();

        if (depth == MatType.CV_8U)
        {
            if (channels == 3)
                return src.Clone();

            var bgr = new Mat();
            try
            {
                if (channels == 1)
                    Cv2.CvtColor(src, bgr, ColorConversionCodes.GRAY2BGR);
                else if (channels == 4)
                    Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
                else
                    throw new NotSupportedException($"Unsupported channel count: {channels}.");
                return bgr;
            }
            catch
            {
                bgr.Dispose();
                throw;
            }
        }

        using var gray8 = ConvertToGray8U(src);
        var color = new Mat();
        try
        {
            Cv2.CvtColor(gray8, color, ColorConversionCodes.GRAY2BGR);
            return color;
        }
        catch
        {
            color.Dispose();
            throw;
        }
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

    private static bool IsFiniteDoubleMat(Mat? mat)
    {
        if (mat is null || mat.Empty())
        {
            return false;
        }

        return Cv2.CheckRange(mat, quiet: true);
    }

    private static Mat ExtractLumaMat(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();

        if (channels == 1)
        {
            return src.Clone();
        }

        if (channels != 3 && channels != 4)
        {
            throw new NotSupportedException($"Unsupported channel count for stereo calibration: {channels}.");
        }

        // CV_16S and CV_64F are NOT supported by Cv2.CvtColor; use Cv2.Split + BT.601 directly.
        if (depth == MatType.CV_16S || depth == MatType.CV_64F)
        {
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

        var gray = new Mat();
        try
        {
            Cv2.CvtColor(
                src,
                gray,
                channels == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            return gray;
        }
        catch
        {
            gray.Dispose();
            throw;
        }
    }

    private static Mat QuantizeLumaTo8U(Mat luma)
    {
        if (luma.Type() == MatType.CV_8UC1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        var gray8 = new Mat();
        try
        {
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
                return gray8;
            }

            // Overflow-safe half-scaling for extreme CV_64F dynamic ranges (e.g. ±1e308).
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

    private static void DrawSafeLineSegment(Mat canvas, int x1, int y1, int x2, int y2, Scalar color, int thickness)
    {
        foreach (var seg in StereoCalibrationCore.BisectLineSegment(x1, y1, x2, y2))
        {
            var pad = Math.Max(2, thickness);
            var minX = Math.Max(0, Math.Min(seg.X1, seg.X2) - pad);
            var minY = Math.Max(0, Math.Min(seg.Y1, seg.Y2) - pad);
            var maxX = Math.Min(canvas.Width, Math.Max(seg.X1, seg.X2) + pad + 1);
            var maxY = Math.Min(canvas.Height, Math.Max(seg.Y1, seg.Y2) + pad + 1);
            if (maxX <= minX || maxY <= minY)
                continue;

            using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
            Cv2.Line(
                local,
                new Point(seg.X1 - minX, seg.Y1 - minY),
                new Point(seg.X2 - minX, seg.Y2 - minY),
                color,
                thickness);
        }
    }

    private static void DrawSafeCircle(Mat canvas, int cx, int cy, int radius, Scalar color, int thickness)
    {
        var pad = Math.Max(2, radius + Math.Max(1, thickness));
        var minX = Math.Max(0, cx - pad);
        var minY = Math.Max(0, cy - pad);
        var maxX = Math.Min(canvas.Width, cx + pad + 1);
        var maxY = Math.Min(canvas.Height, cy + pad + 1);
        if (maxX <= minX || maxY <= minY)
            return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.Circle(local, new Point(cx - minX, cy - minY), radius, color, thickness);
    }

    private static void DrawSafeText(Mat canvas, string text, Point org, HersheyFonts fontFace, double fontScale, Scalar color, int thickness)
    {
        var size = Cv2.GetTextSize(text, fontFace, fontScale, thickness, out var baseline);
        var pad = Math.Max(4, thickness + 2);
        var minX = Math.Max(0, org.X - pad);
        var minY = Math.Max(0, org.Y - size.Height - pad);
        var maxX = Math.Min(canvas.Width, org.X + size.Width + pad);
        var maxY = Math.Min(canvas.Height, org.Y + baseline + pad);
        if (maxX <= minX || maxY <= minY)
            return;

        using var local = canvas.SubMat(new Rect(minX, minY, maxX - minX, maxY - minY));
        Cv2.PutText(local, text, new Point(org.X - minX, org.Y - minY), fontFace, fontScale, color, thickness);
    }

    private static string[] GetImageFiles(string folder)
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

    private static bool TryCreateStereoFilePairs(
        IReadOnlyList<string> leftFiles,
        IReadOnlyList<string> rightFiles,
        out StereoImagePair[] pairs,
        out string error)
    {
        return StereoCalibrationCore.TryCreateStereoFilePairs(leftFiles, rightFiles, out pairs, out error);
    }

    private static void DisposeMatList(IEnumerable<Mat> mats)
    {
        foreach (var mat in mats)
        {
            mat.Dispose();
        }
    }

    private static void DisposeMatArray(IReadOnlyList<Mat>? mats)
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

    private static string JoinKeys(IReadOnlyList<string> keys) =>
        StereoCalibrationCore.JoinKeys(keys);

    private static CalibrationQualityV2 EvaluateStereoCalibrationQuality(
        string patternType,
        Size patternSize,
        double squareSize,
        int validPairs,
        int totalPairs,
        int minValidPairs,
        double stereoMeanError,
        double leftMeanError,
        double rightMeanError,
        double epipolarError,
        IReadOnlyList<double> leftPerViewErrors,
        IReadOnlyList<double> rightPerViewErrors,
        IReadOnlyList<string> pairKeys,
        IReadOnlyList<string>? failedPairKeys)
    {
        return StereoCalibrationCore.EvaluateStereoCalibrationQuality(
            patternType,
            patternSize.Width,
            patternSize.Height,
            squareSize,
            validPairs,
            totalPairs,
            minValidPairs,
            stereoMeanError,
            leftMeanError,
            rightMeanError,
            epipolarError,
            leftPerViewErrors,
            rightPerViewErrors,
            pairKeys,
            failedPairKeys);
    }

    private static bool TryFindCalibrationCorners(Mat gray, string patternType, Size patternSize, out Point2f[] corners)
    {
        corners = Array.Empty<Point2f>();
        if (patternType.Equals("Chessboard", StringComparison.OrdinalIgnoreCase))
        {
            return Cv2.FindChessboardCorners(
                gray,
                patternSize,
                out corners,
                ChessboardFlags.AdaptiveThresh | ChessboardFlags.NormalizeImage | ChessboardFlags.FastCheck);
        }

        if (patternType.Equals("CircleGrid", StringComparison.OrdinalIgnoreCase))
        {
            return Cv2.FindCirclesGrid(gray, patternSize, out corners, FindCirclesGridFlags.SymmetricGrid);
        }

        return false;
    }

    private static Point3f[] CreateObjectPoints(Size patternSize, double squareSize)
    {
        return StereoCalibrationCore.CreateObjectPoints(patternSize.Width, patternSize.Height, squareSize)
            .Select(static p => new Point3f(p.X, p.Y, p.Z))
            .ToArray();
    }

    private static double[][] ToJaggedMatrix(Mat mat)
    {
        if (mat.Empty())
            return Array.Empty<double[]>();

        var rows = mat.Rows;
        var cols = mat.Cols;
        var result = new double[rows][];

        for (int i = 0; i < rows; i++)
        {
            result[i] = new double[cols];
            for (int j = 0; j < cols; j++)
            {
                result[i][j] = mat.At<double>(i, j);
            }
        }

        return result;
    }

    private static double[] FlattenMat(Mat mat)
    {
        if (mat.Empty())
            return Array.Empty<double>();

        var result = new double[mat.Rows * mat.Cols];
        var index = 0;
        for (var r = 0; r < mat.Rows; r++)
        {
            for (var c = 0; c < mat.Cols; c++)
            {
                result[index++] = mat.At<double>(r, c);
            }
        }

        return result;
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        StereoCalibrationCore.ValidateParameters(@operator);

    private sealed class StereoCalibrationResult : IDisposable
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public Mat CameraMatrixLeft { get; set; } = new();
        public Mat DistCoeffsLeft { get; set; } = new();
        public Mat CameraMatrixRight { get; set; } = new();
        public Mat DistCoeffsRight { get; set; } = new();
        public Mat RotationMatrix { get; set; } = new();
        public Mat TranslationVector { get; set; } = new();
        public Mat EssentialMatrix { get; set; } = new();
        public Mat FundamentalMatrix { get; set; } = new();
        public double ReprojectionErrorLeft { get; set; }
        public double ReprojectionErrorRight { get; set; }
        public double ReprojectionErrorStereo { get; set; }
        public double MaxPerViewErrorLeft { get; set; }
        public double MaxPerViewErrorRight { get; set; }
        public IReadOnlyList<double> LeftPerViewErrors { get; set; } = Array.Empty<double>();
        public IReadOnlyList<double> RightPerViewErrors { get; set; } = Array.Empty<double>();
        public double EpipolarError { get; set; }

        public void Dispose()
        {
            CameraMatrixLeft?.Dispose();
            DistCoeffsLeft?.Dispose();
            CameraMatrixRight?.Dispose();
            DistCoeffsRight?.Dispose();
            RotationMatrix?.Dispose();
            TranslationVector?.Dispose();
            EssentialMatrix?.Dispose();
            FundamentalMatrix?.Dispose();
        }
    }

    private sealed class StereoRectificationResult : IDisposable
    {
        public bool Success { get; set; }
        public Mat LeftRotation { get; set; } = new();
        public Mat RightRotation { get; set; } = new();
        public Mat LeftProjection { get; set; } = new();
        public Mat RightProjection { get; set; } = new();
        public Mat DisparityToDepth { get; set; } = new();
        public Mat? LeftMap1 { get; set; } = new();
        public Mat? LeftMap2 { get; set; } = new();
        public Mat? RightMap1 { get; set; } = new();
        public Mat? RightMap2 { get; set; } = new();
        public Rect LeftValidRoi { get; set; }
        public Rect RightValidRoi { get; set; }

        public Mat DetachLeftMap1() { var m = LeftMap1!; LeftMap1 = null; return m; }
        public Mat DetachLeftMap2() { var m = LeftMap2!; LeftMap2 = null; return m; }
        public Mat DetachRightMap1() { var m = RightMap1!; RightMap1 = null; return m; }
        public Mat DetachRightMap2() { var m = RightMap2!; RightMap2 = null; return m; }

        public void Dispose()
        {
            LeftRotation?.Dispose();
            RightRotation?.Dispose();
            LeftProjection?.Dispose();
            RightProjection?.Dispose();
            DisparityToDepth?.Dispose();
            LeftMap1?.Dispose();
            LeftMap2?.Dispose();
            RightMap1?.Dispose();
            RightMap2?.Dispose();
        }
    }

    private sealed class StereoCalibrationPayload
    {
        public string PatternType { get; set; } = string.Empty;
        public int BoardWidth { get; set; }
        public int BoardHeight { get; set; }
        public double SquareSize { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public int ImageCount { get; set; }
        public int TotalPairs { get; set; }
        public List<int> FailedPairIndices { get; set; } = new();
        public bool Found { get; set; }
        public DateTime Timestamp { get; set; }
        public List<Point2Payload>? LeftCorners { get; set; }
        public List<Point2Payload>? RightCorners { get; set; }
        public double[][] CameraMatrixLeft { get; set; } = Array.Empty<double[]>();
        public double[] DistCoeffsLeft { get; set; } = Array.Empty<double>();
        public double[][] CameraMatrixRight { get; set; } = Array.Empty<double[]>();
        public double[] DistCoeffsRight { get; set; } = Array.Empty<double>();
        public double[][] RotationMatrix { get; set; } = Array.Empty<double[]>();
        public double[] TranslationVector { get; set; } = Array.Empty<double>();
        public double[][] EssentialMatrix { get; set; } = Array.Empty<double[]>();
        public double[][] FundamentalMatrix { get; set; } = Array.Empty<double[]>();
        public double ReprojectionErrorLeft { get; set; }
        public double ReprojectionErrorRight { get; set; }
        public double ReprojectionErrorStereo { get; set; }
        public double EpipolarError { get; set; }
        public int[] LeftValidRoi { get; set; } = Array.Empty<int>();
        public int[] RightValidRoi { get; set; } = Array.Empty<int>();
        public string Message { get; set; } = string.Empty;
    }

    private sealed class SingleCameraCalibrationResult : IDisposable
    {
        public required Mat CameraMatrix { get; set; }
        public required Mat DistCoeffs { get; set; }
        public bool Success { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
        public double MeanError { get; set; }
        public double MaxError { get; set; }
        public IReadOnlyList<double> PerViewErrors { get; set; } = Array.Empty<double>();

        public void Dispose()
        {
            CameraMatrix?.Dispose();
            DistCoeffs?.Dispose();
        }
    }

    private readonly record struct Point2Payload(double X, double Y);
    private readonly record struct ReprojectionErrorStats(double MeanError, double MaxError, IReadOnlyList<double> PerViewErrors);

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
}
