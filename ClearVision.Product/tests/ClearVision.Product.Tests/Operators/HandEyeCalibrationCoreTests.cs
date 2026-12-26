using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class HandEyeCalibrationCoreTests
{
    [Fact]
    public void Metadata_ShouldDeclareGenerationDependenciesAndUpdatedVersion()
    {
        var operatorType = typeof(HandEyeCalibrationOperator);
        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.2.0");
        meta.DisplayName.Should().Be("手眼标定");
        meta.CategoryId.Should().Be(OperatorCategoryId.CalibrationAndCoordinates);

        var dependencies = operatorType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .Where(type => type is not null)
            .ToArray();

        dependencies.Should().Contain(
        [
            typeof(HandEyeCalibrationCore),
            typeof(HandEyeCalibrationSolver),
            typeof(HandEyeCalibrationValidator),
            typeof(Pose3DSerialization),
            typeof(CalibrationAssetCandidateOutput),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationBundleV2PoseHelpers)
        ]);

        var runtimeMeta = new OperatorFactory().GetMetadata(OperatorType.HandEyeCalibration);
        runtimeMeta.Should().NotBeNull();
        runtimeMeta!.InputPorts.Select(p => p.Name).Should().Equal("RobotPoses", "CalibrationBoardPoses");
        runtimeMeta.OutputPorts.Select(p => p.Name).Should().Contain(
        [
            "CalibrationData",
            "ReprojectionError",
            "CalibrationQuality",
            "MatrixConvention",
            "HtmlReport",
            "Suggestions",
            "SuggestedValidationPoses",
            "CalibrationAssetId",
            "CalibrationAssetCandidate",
            "CalibrationContentHash"
        ]);
    }

    [Theory]
    [InlineData("TSAI", "TSAI")]
    [InlineData("park", "PARK")]
    [InlineData("  Horaud  ", "HORAUD")]
    [InlineData("andreff", "ANDREFF")]
    [InlineData("DANIILIDIS", "DANIILIDIS")]
    public void ValidateParameters_WithValidMethodNames_ShouldSucceedCaseInsensitively(
        string rawMethod,
        string expectedCanonicalMethod)
    {
        var op = CreateOperator(method: rawMethod);
        var sut = new HandEyeCalibrationOperator(NullLogger<HandEyeCalibrationOperator>.Instance);

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        HandEyeCalibrationCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.CanonicalMethodName.Should().Be(expectedCanonicalMethod);
        _ = HandEyeCalibrationOperator.ParseMethod(op);
    }

    [Theory]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SVD")]
    [InlineData("TSAI,PARK")]
    public void ValidateParameters_WithUndefinedNumericOrInvalidMethodStrings_ShouldFailClosed(string invalidMethod)
    {
        var op = CreateOperator(method: invalidMethod);
        var sut = new HandEyeCalibrationOperator(NullLogger<HandEyeCalibrationOperator>.Instance);

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(HandEyeCalibrationCore.InvalidParameterErrorCode);

        Action act = () => HandEyeCalibrationOperator.ParseMethod(op);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ValidateParameters_WithBooleanOrNumericTypedParameters_ShouldRejectAllNonStringEnums()
    {
        var sut = new HandEyeCalibrationOperator(NullLogger<HandEyeCalibrationOperator>.Instance);

        var boolMethodOp = CreateOperator(method: true);
        sut.ValidateParameters(boolMethodOp).IsValid.Should().BeFalse();

        var intMethodOp = CreateOperator(method: 0);
        sut.ValidateParameters(intMethodOp).IsValid.Should().BeFalse();

        using var jsonNumDoc = JsonDocument.Parse("0");
        var jsonNumMethodOp = CreateOperator(method: jsonNumDoc.RootElement.Clone());
        sut.ValidateParameters(jsonNumMethodOp).IsValid.Should().BeFalse();

        using var jsonBoolDoc = JsonDocument.Parse("true");
        var jsonBoolTypeOp = CreateOperator(calibrationType: jsonBoolDoc.RootElement.Clone());
        sut.ValidateParameters(jsonBoolTypeOp).IsValid.Should().BeFalse();

        var boolAssetOp = CreateOperator(assetId: false);
        sut.ValidateParameters(boolAssetOp).IsValid.Should().BeFalse();

        var validatorSut = new HandEyeCalibrationValidatorOperator(NullLogger<HandEyeCalibrationValidatorOperator>.Instance);
        var validatorOp = new Operator("validator", OperatorType.HandEyeCalibrationValidator, 0, 0);
        validatorOp.AddParameter(TestHelpers.CreateParameter("CalibrationType", true, "string"));
        validatorSut.ValidateParameters(validatorOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ValidateParameters_CameraMatrixAndDistortionCoeffs_ShouldEnforceInvariantFormatWhenNonEmpty()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var sut = new HandEyeCalibrationOperator(NullLogger<HandEyeCalibrationOperator>.Instance);

            // 空字符串默认合法
            sut.ValidateParameters(CreateOperator(cameraMatrix: "", distortionCoeffs: "   ")).IsValid.Should().BeTrue();

            // 合法 3x3 嵌套 JSON、9 元素平铺 JSON、CSV 文本及 4/5/8/12/14 维畸变系数均通过
            sut.ValidateParameters(CreateOperator(
                cameraMatrix: "[[800.5, 0, 320.25], [0, 801.25, 240.5], [0, 0, 1]]",
                distortionCoeffs: "[-0.12, 0.04, 0.001, -0.0005, 0.0]")).IsValid.Should().BeTrue();

            sut.ValidateParameters(CreateOperator(
                cameraMatrix: "800.5, 0, 320.25; 0, 801.25, 240.5; 0, 0, 1",
                distortionCoeffs: "-0.12, 0.04, 0.001, -0.0005")).IsValid.Should().BeTrue();

            // 非法内参：负焦距、第3行不为[0,0,1]、元素个数不对、NaN、布尔值
            sut.ValidateParameters(CreateOperator(cameraMatrix: "[[-800,0,320],[0,800,240],[0,0,1]]")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(cameraMatrix: "[[800,0,320],[0,800,240],[0,0,2]]")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(cameraMatrix: "[1,2,3,4]")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(cameraMatrix: "800,0,320,0,NaN,240,0,0,1")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(cameraMatrix: true)).IsValid.Should().BeFalse();

            // 非法畸变：维度不在 {0,4,5,8,12,14}、非数字、布尔值
            sut.ValidateParameters(CreateOperator(distortionCoeffs: "[0.1, 0.2, 0.3]")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(distortionCoeffs: "0.1, Infinity, 0, 0")).IsValid.Should().BeFalse();
            sut.ValidateParameters(CreateOperator(distortionCoeffs: false)).IsValid.Should().BeFalse();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void TryResolvePoseInputs_AcrossMultipleFormatsUnderCommaDecimalCulture_ShouldParseConsistentlyAndRejectMalformed()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            var (robotPoses, boardPoses, expectedCameraToTool) = CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind.EyeInHand);

            // 格式 1：4x4 嵌套 JSON 数组 + 平铺 16 元素 JSON 数组
            var nestedJson = JsonSerializer.Serialize(robotPoses.Select(ToRowMajorJagged).ToArray());
            var flatJson = JsonSerializer.Serialize(boardPoses.Select(ToRowMajorFlat).ToArray());

            var inputsJson = new Dictionary<string, object>
            {
                ["RobotPoses"] = nestedJson,
                ["CalibrationBoardPoses"] = flatJson
            };
            HandEyeCalibrationOperator.TryResolveInputs(inputsJson, out var parsedRobots1, out var parsedBoards1, out var err1)
                .Should().BeTrue(err1);
            parsedRobots1.Should().HaveCount(robotPoses.Count);
            parsedBoards1.Should().HaveCount(boardPoses.Count);

            // 格式 2：字典 {"rotation": double[3,3], "translation": {"x", "y", "z"}} + {"poses": [{"matrix": ...}]}
            var dictPoses = robotPoses.Select(p => (object)new Dictionary<string, object>
            {
                ["rotation"] = new[,]
                {
                    { p.M11, p.M12, p.M13 },
                    { p.M21, p.M22, p.M23 },
                    { p.M31, p.M32, p.M33 }
                },
                ["translation"] = new Dictionary<string, object>
                {
                    ["x"] = p.M41.ToString("R", CultureInfo.InvariantCulture),
                    ["y"] = p.M42.ToString("R", CultureInfo.InvariantCulture),
                    ["z"] = p.M43.ToString("R", CultureInfo.InvariantCulture)
                }
            }).ToList();

            var wrappedJson = JsonSerializer.Serialize(new
            {
                poses = boardPoses.Select(p => new { matrix = ToRowMajorFlat(p) }).ToArray()
            });

            var inputsDict = new Dictionary<string, object>
            {
                ["RobotPoses"] = dictPoses,
                ["CalibrationBoardPoses"] = wrappedJson
            };
            HandEyeCalibrationCore.TryResolvePoseInputs(inputsDict, out var coreRobots2, out var coreBoards2, out var err2)
                .Should().BeTrue(err2);
            MaxElementDiff(coreRobots2[0], robotPoses[0]).Should().BeLessThan(1e-14);
            MaxElementDiff(coreBoards2[0], boardPoses[0]).Should().BeLessThan(1e-14);

            // 格式 3：CalibrationBundleV2（列向量 4x4 存储）转回行向量位姿一致
            var expectedF = expectedCameraToTool.ToMatrix4x4();
            var bundle = new CalibrationBundleV2
            {
                CalibrationKind = CalibrationKindV2.HandEye,
                TransformModel = TransformModelV2.Rigid3D,
                SourceFrame = "camera",
                TargetFrame = "tool",
                Transform3D = new CalibrationTransform3DV2
                {
                    Model = TransformModelV2.Rigid3D,
                    Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(expectedF)
                }
            };
            var bundleJson = CalibrationBundleV2Json.Serialize(bundle);
            HandEyeCalibrationCore.TryParsePose(bundleJson, out var parsedFromBundleJson, out var bundleErr).Should().BeTrue(bundleErr);
            MaxElementDiff(parsedFromBundleJson, HandEyeCalibrationPoseMatrix.FromMatrix4x4(expectedF)).Should().BeLessThan(1e-6);

            // 拒绝参差不齐但总和恰好 16 的畸形嵌套数组
            const string ragged16Json = "[[[1,0,0,0,0],[0,1,0],[0,0,1,0],[0,0,0,1]]]";
            HandEyeCalibrationCore.TryParsePoseList(ragged16Json, out _, out var raggedErr).Should().BeFalse();
            raggedErr.Should().Contain("row 0");

            // 拒绝含布尔元素的 object[] 矩阵
            var boolObjectMatrix = new object[]
            {
                true, 0d, 0d, 0d,
                0d, 1d, 0d, 0d,
                0d, 0d, 1d, 0d,
                0d, 0d, 0d, 1d
            };
            HandEyeCalibrationCore.TryParsePose(boolObjectMatrix, out _, out var boolErr).Should().BeFalse();
            boolErr.Should().Contain("Boolean");

            // 拒绝千分位/逗号小数字符串 "1,000"
            var thousandStringMatrix = new object[]
            {
                "1", "0", "0", "0",
                "0", "1", "0", "0",
                "0", "0", "1", "0",
                "1,000", "0", "0", "1"
            };
            HandEyeCalibrationCore.TryParsePose(thousandStringMatrix, out _, out var thousandErr).Should().BeFalse();
            thousandErr.Should().Contain("1,000");

            // 拒绝含 NaN 的 Matrix4x4 列表
            var nanMatrix = Matrix4x4.Identity;
            nanMatrix.M41 = float.NaN;
            HandEyeCalibrationCore.TryParsePoseList(new List<Matrix4x4> { nanMatrix }, out _, out var nanErr).Should().BeFalse();
            nanErr.Should().Contain(HandEyeCalibrationCore.NonFinitePoseErrorCode);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void EvaluateRigidPose_ShouldRejectReflectionSingularScaledShearedAndProjectiveMatrices()
    {
        // 1. 合法右手刚体位姿 -> 通过
        var validPose = CreatePoseFromAxisAngle(new Vector3(0.25f, -0.1f, 0.4f), (0.3, -0.7, 0.64), 37.0);
        var validCheck = HandEyeCalibrationCore.EvaluateRigidPose(in validPose);
        validCheck.IsValid.Should().BeTrue();
        validCheck.Determinant.Should().BeApproximately(1.0, 1e-12);
        validCheck.OrthogonalityFrobeniusError.Should().BeLessThan(1e-12);

        // 2. 左手镜像反射矩阵 det(R) = -1 -> 严格拦截
        var reflectionPose = new HandEyeCalibrationPoseMatrix(
            -1d, 0d, 0d, 0d,
            0d, 1d, 0d, 0d,
            0d, 0d, 1d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        var reflectionCheck = HandEyeCalibrationCore.EvaluateRigidPose(in reflectionPose);
        reflectionCheck.IsValid.Should().BeFalse();
        reflectionCheck.ErrorCode.Should().Be(HandEyeCalibrationCore.ReflectionPoseErrorCode);
        reflectionCheck.Determinant.Should().BeApproximately(-1.0, 1e-12);

        // 3. 奇异/零矩阵 det(R) = 0 -> 严格拦截
        var singularPose = new HandEyeCalibrationPoseMatrix(
            1d, 0d, 0d, 0d,
            0d, 1d, 0d, 0d,
            1d, 0d, 0d, 0d,
            0d, 0d, 0d, 1d);
        var singularCheck = HandEyeCalibrationCore.EvaluateRigidPose(in singularPose);
        singularCheck.IsValid.Should().BeFalse();
        singularCheck.ErrorCode.Should().Be(HandEyeCalibrationCore.SingularPoseErrorCode);

        // 4. 缩放与剪切仿射矩阵 -> 严格拦截
        var scaledPose = new HandEyeCalibrationPoseMatrix(
            1.05d, 0d, 0d, 0d,
            0d, 1.05d, 0d, 0d,
            0d, 0d, 1.05d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        var scaledCheck = HandEyeCalibrationCore.EvaluateRigidPose(in scaledPose);
        scaledCheck.IsValid.Should().BeFalse();
        scaledCheck.ErrorCode.Should().Be(HandEyeCalibrationCore.NonOrthogonalPoseErrorCode);

        var shearedPose = new HandEyeCalibrationPoseMatrix(
            1d, 0.02d, 0d, 0d,
            0d, 1d, 0d, 0d,
            0d, 0d, 1d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        var shearedCheck = HandEyeCalibrationCore.EvaluateRigidPose(in shearedPose);
        shearedCheck.IsValid.Should().BeFalse();
        shearedCheck.ErrorCode.Should().Be(HandEyeCalibrationCore.NonOrthogonalPoseErrorCode);

        // 5. 齐次透视列或列向量误传（平移写在 M14..M34 或 M44 != 1） -> 严格拦截
        var columnMajorMisplacedPose = new HandEyeCalibrationPoseMatrix(
            1d, 0d, 0d, 0.25d,
            0d, 1d, 0d, -0.10d,
            0d, 0d, 1d, 0.40d,
            0d, 0d, 0d, 1d);
        var perspCheck = HandEyeCalibrationCore.EvaluateRigidPose(in columnMajorMisplacedPose);
        perspCheck.IsValid.Should().BeFalse();
        perspCheck.ErrorCode.Should().Be(HandEyeCalibrationCore.NonHomogeneousRigidErrorCode);
    }

    [Fact]
    public void ProjectToSo3_WithNoisyOrNegativeDeterminantOrRank2Matrix_ShouldAlwaysProduceProperSo3()
    {
        var basePose = CreatePoseFromAxisAngle(Vector3.Zero, (0.5, -0.3, 0.8), 63.0);
        var noisy = basePose.ExtractColumnRotation();
        noisy[0, 0] += 0.015;
        noisy[1, 2] -= 0.012;
        noisy[2, 1] += 0.008;

        var projected = HandEyeCalibrationCore.ProjectToSo3(noisy, out _);
        var check = HandEyeCalibrationCore.EvaluateRigidPose(
            HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(projected, (0d, 0d, 0d)),
            orthogonalityTolerance: 1e-12,
            determinantTolerance: 1e-12);
        check.IsValid.Should().BeTrue();
        check.Determinant.Should().BeApproximately(1.0, 1e-13);

        // 即使输入带负行列式（镜像），投影结果依然严格落在右手系 SO(3) (det = +1)
        var negDet = new[,]
        {
            { -1d, 0d, 0d },
            { 0d, 1d, 0d },
            { 0d, 0d, 1d }
        };
        var projectedFromNeg = HandEyeCalibrationCore.ProjectToSo3(negDet, out _);
        var negCheck = HandEyeCalibrationCore.EvaluateRigidPose(
            HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(projectedFromNeg, (0d, 0d, 0d)),
            orthogonalityTolerance: 1e-12,
            determinantTolerance: 1e-12);
        negCheck.IsValid.Should().BeTrue();
        negCheck.Determinant.Should().BeApproximately(1.0, 1e-13);
    }

    [Fact]
    public void TryAnalyzeTrajectoryMotion_ShouldRejectPureTranslationParallelSingleAxisAndIncompatibleTrajectories()
    {
        var expectedCameraToTool = CreatePoseFromAxisAngle(new Vector3(0.03f, -0.02f, 0.08f), (0.2, 0.5, 0.84), 18.0);
        var targetToBase = CreatePoseFromAxisAngle(new Vector3(0.45f, 0.12f, 0.25f), (0d, 0d, 1d), 0.0);
        var invCameraToTool = HandEyeCalibrationCore.InvertRigidPose(in expectedCameraToTool);

        // 1. 少于 3 组位姿
        var (validRobots, validBoards, _) = CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind.EyeInHand);
        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
            validRobots.Take(2).ToList(),
            validBoards.Take(2).ToList(),
            HandEyeCalibrationConfigurationKind.EyeInHand,
            out _,
            out var countErr).Should().BeFalse();
        countErr.Should().Contain(HandEyeCalibrationCore.InsufficientPosesErrorCode);

        // 2. 纯平移退化轨迹（旋转角全为 0°）
        var pureTransRobots = new List<HandEyeCalibrationPoseMatrix>();
        var pureTransBoards = new List<HandEyeCalibrationPoseMatrix>();
        foreach (var t in new[]
                 {
                     new Vector3(0.10f, 0.00f, 0.30f),
                     new Vector3(0.20f, 0.05f, 0.35f),
                     new Vector3(0.15f, -0.08f, 0.40f),
                     new Vector3(0.25f, 0.10f, 0.32f)
                 })
        {
            var baseToTool = CreatePoseFromAxisAngle(t, (0d, 0d, 1d), 0.0);
            var targetToCam = targetToBase * baseToTool * invCameraToTool;
            pureTransRobots.Add(baseToTool);
            pureTransBoards.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCam));
        }

        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
            pureTransRobots,
            pureTransBoards,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            out _,
            out var pureTransErr).Should().BeFalse();
        pureTransErr.Should().Contain(HandEyeCalibrationCore.PureTranslationTrajectoryErrorCode);

        // 3. 单轴平行旋转退化轨迹（全部绕同一倾斜轴旋转 + 任意三维平移）
        var singleAxisRobots = new List<HandEyeCalibrationPoseMatrix>();
        var singleAxisBoards = new List<HandEyeCalibrationPoseMatrix>();
        var fixedAxis = (0.3, -0.4, 0.8660254);
        foreach (var (t, angleDeg) in new[]
                 {
                     (new Vector3(0.10f, 0.02f, 0.30f), 0.0),
                     (new Vector3(0.16f, -0.04f, 0.34f), 15.0),
                     (new Vector3(0.08f, 0.07f, 0.38f), -22.0),
                     (new Vector3(0.20f, 0.01f, 0.32f), 35.0),
                     (new Vector3(0.12f, -0.06f, 0.36f), -12.0)
                 })
        {
            var baseToTool = CreatePoseFromAxisAngle(t, fixedAxis, angleDeg);
            var targetToCam = targetToBase * baseToTool * invCameraToTool;
            singleAxisRobots.Add(baseToTool);
            singleAxisBoards.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCam));
        }

        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
            singleAxisRobots,
            singleAxisBoards,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            out _,
            out var parallelErr).Should().BeFalse();
        parallelErr.Should().Contain(HandEyeCalibrationCore.ParallelAxesTrajectoryErrorCode);

        // 4. 机器人与标定板相对旋转角违背 AX=XB 迹不变量（乱序配对 / 错位采样）
        var mismatchedBoards = new List<HandEyeCalibrationPoseMatrix>
        {
            validBoards[0],
            validBoards[4],
            validBoards[1],
            validBoards[7],
            validBoards[2]
        };
        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
            validRobots.Take(5).ToList(),
            mismatchedBoards,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            out _,
            out var mismatchErr).Should().BeFalse();
        mismatchErr.Should().Contain(HandEyeCalibrationCore.IncompatibleMotionAnglesErrorCode);
    }

    [Theory]
    [InlineData("eye_in_hand", "PARK", "CameraToToolMatrix")]
    [InlineData("eye_in_hand", "TSAI", "CameraToToolMatrix")]
    [InlineData("eye_to_hand", "PARK", "CameraToBaseMatrix")]
    [InlineData("eye_to_hand", "TSAI", "CameraToBaseMatrix")]
    public void SolvePure_WithDoublePrecisionSyntheticTruth_ShouldRecoverExactTransformAndZeroResiduals(
        string configurationRaw,
        string solverRaw,
        string expectedConvention)
    {
        HandEyeCalibrationCore.TryParseCalibrationTypeString(configurationRaw, out var configuration, out _).Should().BeTrue();
        HandEyeCalibrationCore.TryParseMethodString(solverRaw, out var solver, out _, out _).Should().BeTrue();
        var (robotPoses, boardPoses, expectedHandEye) = CreateDoubleSyntheticDataset(configuration);

        var result = HandEyeCalibrationCore.SolvePure(robotPoses, boardPoses, configuration, solver);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.MatrixConvention.Should().Be(expectedConvention);

        TranslationDistance(result.HandEyeMatrix, expectedHandEye).Should().BeLessThan(1e-12);
        HandEyeCalibrationCore.GeodesicRotationDistanceDegrees(result.HandEyeMatrix, expectedHandEye).Should().BeLessThan(1e-10);

        var product = result.HandEyeMatrix * result.InverseHandEyeMatrix;
        MaxElementDiff(product, HandEyeCalibrationPoseMatrix.Identity).Should().BeLessThan(1e-13);

        result.Residuals.MeanTranslationError.Should().BeLessThan(1e-12);
        result.Residuals.MaxTranslationError.Should().BeLessThan(1e-12);
        result.Residuals.MeanRotationErrorDegrees.Should().BeLessThan(1e-10);
        result.Residuals.PairwiseMeanTranslationResidual.Should().BeLessThan(1e-12);
        result.Residuals.PairwiseMeanRotationResidualDegrees.Should().BeLessThan(1e-10);
        result.Residuals.Quality.Should().Be("good");
    }

    [Fact]
    public void SolvePure_WithMinimum3PosesAnd180DegreeHandEyeRotation_ShouldStillRecoverExactSe3()
    {
        // 极端场景：仅 3 组位姿（秩为 2 的对数协方差）且真实手眼安装存在 180° 翻转（Tsai 奇异自动回退 Park）
        var expectedCameraToTool = CreatePoseFromAxisAngle(new Vector3(0.045f, -0.025f, 0.110f), (0.0, 0.0, 1.0), 180.0);
        var targetToBase = CreatePoseFromAxisAngle(new Vector3(0.50f, 0.05f, 0.20f), (1.0, 0.0, 0.0), 5.0);
        var invCameraToTool = HandEyeCalibrationCore.InvertRigidPose(in expectedCameraToTool);

        var samples = new[]
        {
            (new Vector3(0.10f, 0.02f, 0.35f), (1.0, 0.0, 0.0), 0.0),
            (new Vector3(0.14f, -0.05f, 0.32f), (1.0, 0.2, 0.0), 25.0),
            (new Vector3(0.08f, 0.06f, 0.39f), (0.0, 1.0, 0.3), -28.0)
        };

        var robotPoses = new List<HandEyeCalibrationPoseMatrix>();
        var boardPoses = new List<HandEyeCalibrationPoseMatrix>();
        foreach (var (t, axis, deg) in samples)
        {
            var baseToTool = CreatePoseFromAxisAngle(t, axis, deg);
            var targetToCam = targetToBase * baseToTool * invCameraToTool;
            robotPoses.Add(baseToTool);
            boardPoses.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCam));
        }

        var parkResult = HandEyeCalibrationCore.SolvePure(
            robotPoses,
            boardPoses,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            HandEyeCalibrationSolverKind.Park);
        parkResult.Success.Should().BeTrue(parkResult.ErrorMessage);
        TranslationDistance(parkResult.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-12);
        HandEyeCalibrationCore.GeodesicRotationDistanceDegrees(parkResult.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-10);

        var tsaiFallbackResult = HandEyeCalibrationCore.SolvePure(
            robotPoses,
            boardPoses,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            HandEyeCalibrationSolverKind.Tsai);
        tsaiFallbackResult.Success.Should().BeTrue(tsaiFallbackResult.ErrorMessage);
        TranslationDistance(tsaiFallbackResult.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-12);
        HandEyeCalibrationCore.GeodesicRotationDistanceDegrees(tsaiFallbackResult.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-10);
    }

    [Fact]
    public void EvaluateResiduals_WithPerturbedHandEyeTransform_ShouldReflectErrorMagnitudeAndQualityGrades()
    {
        var (robotPoses, boardPoses, expectedCameraToBase) = CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind.EyeToHand);

        var exactMetrics = HandEyeCalibrationCore.EvaluateResiduals(
            robotPoses,
            boardPoses,
            in expectedCameraToBase,
            HandEyeCalibrationConfigurationKind.EyeToHand);
        exactMetrics.Quality.Should().Be("good");
        exactMetrics.MeanTranslationError.Should().BeLessThan(1e-12);

        var fairPerturbed = expectedCameraToBase with { M41 = expectedCameraToBase.M41 + 0.0045 };
        var fairOrPoorMetrics = HandEyeCalibrationCore.EvaluateResiduals(
            robotPoses,
            boardPoses,
            in fairPerturbed,
            HandEyeCalibrationConfigurationKind.EyeToHand);
        fairOrPoorMetrics.MeanTranslationError.Should().BeGreaterThan(0.0005);

        var largePerturbed = expectedCameraToBase with { M41 = expectedCameraToBase.M41 + 0.05 };
        var poorMetrics = HandEyeCalibrationCore.EvaluateResiduals(
            robotPoses,
            boardPoses,
            in largePerturbed,
            HandEyeCalibrationConfigurationKind.EyeToHand);
        poorMetrics.Quality.Should().Be("poor");
        poorMetrics.MeanTranslationError.Should().BeGreaterThan(0.005);
    }

    [Fact]
    public async Task OperatorExecuteAsync_ManagedGuardsAndCancellation_ShouldFailClosedOrPropagateCancellation()
    {
        var sut = new HandEyeCalibrationOperator(NullLogger<HandEyeCalibrationOperator>.Instance);
        var (coreRobots, coreBoards, _) = CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind.EyeInHand);
        var robotMatrices = coreRobots.Select(x => x.ToMatrix4x4()).ToList();
        var boardMatrices = coreBoards.Select(x => x.ToMatrix4x4()).ToList();

        // 1. 预取消令牌必须直接抛出 OperationCanceledException，绝不吞异常
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> canceledAct = () => sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object>
            {
                ["RobotPoses"] = robotMatrices,
                ["CalibrationBoardPoses"] = boardMatrices
            },
            cts.Token);
        await canceledAct.Should().ThrowAsync<OperationCanceledException>();

        // 2. 非法数字枚举字符串 "999" 直接走 ExecuteAsync（即使未先调 ValidateParameters）也必须失败关闭
        var badMethodResult = await sut.ExecuteAsync(
            CreateOperator(method: "999"),
            new Dictionary<string, object>
            {
                ["RobotPoses"] = robotMatrices,
                ["CalibrationBoardPoses"] = boardMatrices
            });
        badMethodResult.IsSuccess.Should().BeFalse();
        badMethodResult.ErrorMessage.Should().Contain(HandEyeCalibrationCore.InvalidParameterErrorCode);

        // 3. 镜像反射位姿 det(R)=-1 在进入 OpenCV 前被纯托管门禁拦截
        var reflectedRobots = robotMatrices.ToList();
        reflectedRobots[1] = new Matrix4x4(
            -1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0.1f, 0.2f, 0.3f, 1f);
        var reflectionResult = await sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object>
            {
                ["RobotPoses"] = reflectedRobots,
                ["CalibrationBoardPoses"] = boardMatrices
            });
        reflectionResult.IsSuccess.Should().BeFalse();
        reflectionResult.ErrorMessage.Should().Contain(HandEyeCalibrationCore.ReflectionPoseErrorCode);

        // 4. 纯平移退化轨迹在进入 OpenCV 前被纯托管门禁拦截
        var pureTransRobots = Enumerable.Range(0, 5)
            .Select(i => Matrix4x4.CreateTranslation(0.1f * i, 0.05f * i, 0.3f))
            .ToList();
        var pureTransBoards = Enumerable.Range(0, 5)
            .Select(i => Matrix4x4.CreateTranslation(-0.1f * i, -0.05f * i, 0.4f))
            .ToList();
        var degenerateResult = await sut.ExecuteAsync(
            CreateOperator(),
            new Dictionary<string, object>
            {
                ["RobotPoses"] = pureTransRobots,
                ["CalibrationBoardPoses"] = pureTransBoards
            });
        degenerateResult.IsSuccess.Should().BeFalse();
        degenerateResult.ErrorMessage.Should().Contain(HandEyeCalibrationCore.PureTranslationTrajectoryErrorCode);
    }

    [Fact]
    public void FloatMatrix4x4BenchmarkAndProductionDatasets_ShouldPassAllRigidAndMotionGatesAndRecoverAccurately()
    {
        // 验证单精度 float Matrix4x4（经历多次矩阵乘法与 Matrix4x4.Invert 舍入后）在生产与性能基准数据集上 100% 通过门禁
        var expectedCamToTool = CreateFloatYawPitchRollTransform(new Vector3(0.030f, -0.015f, 0.080f), 5f, -8f, 12f);
        var targetToBase = CreateFloatYawPitchRollTransform(new Vector3(0.450f, 0.120f, 0.250f), 0f, 0f, 0f);
        Matrix4x4.Invert(expectedCamToTool, out var invCamToTool).Should().BeTrue();

        var perfSamples = new[]
        {
            (new Vector3(0.10f, 0.02f, 0.35f), 0f, 5f, -8f),
            (new Vector3(0.12f, -0.04f, 0.32f), 6f, -4f, 15f),
            (new Vector3(0.08f, 0.06f, 0.38f), -10f, 7f, -12f),
            (new Vector3(0.15f, -0.01f, 0.40f), 8f, 9f, 4f),
            (new Vector3(0.18f, 0.03f, 0.34f), -6f, -7f, 18f)
        };

        var robotPoses = new List<Matrix4x4>();
        var boardPoses = new List<Matrix4x4>();
        foreach (var (t, r, p, y) in perfSamples)
        {
            var baseToTool = CreateFloatYawPitchRollTransform(t, r, p, y);
            var targetToCam = targetToBase * baseToTool * invCamToTool;
            Matrix4x4.Invert(targetToCam, out var camToTarget).Should().BeTrue();
            robotPoses.Add(baseToTool);
            boardPoses.Add(camToTarget);
        }

        var inputs = new Dictionary<string, object>
        {
            ["RobotPoses"] = robotPoses,
            ["CalibrationBoardPoses"] = boardPoses
        };
        HandEyeCalibrationOperator.TryResolveInputs(inputs, out var resolvedRobots, out var resolvedBoards, out var err)
            .Should().BeTrue(err);

        var coreRobots = resolvedRobots.Select(HandEyeCalibrationPoseMatrix.FromMatrix4x4).ToList();
        var coreBoards = resolvedBoards.Select(HandEyeCalibrationPoseMatrix.FromMatrix4x4).ToList();
        var solved = HandEyeCalibrationCore.SolvePure(
            coreRobots,
            coreBoards,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            HandEyeCalibrationSolverKind.Park);
        solved.Success.Should().BeTrue(solved.ErrorMessage);
        TranslationDistance(solved.HandEyeMatrix, HandEyeCalibrationPoseMatrix.FromMatrix4x4(expectedCamToTool))
            .Should().BeLessThan(1e-5);
        HandEyeCalibrationCore.GeodesicRotationDistanceDegrees(
                solved.HandEyeMatrix,
                HandEyeCalibrationPoseMatrix.FromMatrix4x4(expectedCamToTool))
            .Should().BeLessThan(1e-3);
    }

    [Fact]
    public void LargeCapture100Poses_TrajectoryValidationAndPureSolve_ShouldRunInQuadraticTimeWithoutQuarticBlowup()
    {
        // Codex P2 回归测试：100 组位姿对（4950 个相对运动对）须走 O(N^2) 有界/谱秩轨迹校验，消除 O(N^4) 千万级临时数组分配
        const int poseCount = 100;
        var expectedCameraToTool = CreatePoseFromAxisAngle(new Vector3(0.035f, -0.020f, 0.085f), (0.35, -0.55, 0.75), 17.5);
        var targetToBase = CreatePoseFromAxisAngle(new Vector3(0.450f, 0.120f, 0.250f), (0.1, 0.2, 0.97), 6.0);
        var invCameraToTool = HandEyeCalibrationCore.InvertRigidPose(in expectedCameraToTool);

        var robotPoses = new List<HandEyeCalibrationPoseMatrix>(poseCount);
        var boardPoses = new List<HandEyeCalibrationPoseMatrix>(poseCount);
        for (var i = 0; i < poseCount; i++)
        {
            var phase = i * 0.37;
            var t = new Vector3(
                (float)(0.10 + 0.08 * Math.Cos(phase)),
                (float)(-0.05 + 0.07 * Math.Sin(phase * 1.3)),
                (float)(0.30 + 0.06 * Math.Sin(phase * 0.7)));
            var axis = (Math.Cos(phase), Math.Sin(phase * 1.1), 0.6 * Math.Cos(phase * 0.5));
            var angleDeg = 12.0 + (i % 7) * 4.5;

            var baseToTool = CreatePoseFromAxisAngle(t, axis, angleDeg);
            var targetToCamera = targetToBase * baseToTool * invCameraToTool;
            robotPoses.Add(baseToTool);
            boardPoses.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCamera));
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var solved = HandEyeCalibrationCore.SolvePure(
            robotPoses,
            boardPoses,
            HandEyeCalibrationConfigurationKind.EyeInHand,
            HandEyeCalibrationSolverKind.Park);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        sw.Stop();

        solved.Success.Should().BeTrue(solved.ErrorMessage);
        solved.MotionDiagnostics.PosePairCount.Should().Be(poseCount);
        solved.MotionDiagnostics.TotalRelativePairs.Should().Be(poseCount * (poseCount - 1) / 2);
        solved.MotionDiagnostics.MaxRobotAxisSeparationDegrees.Should().BeGreaterThan(60.0);
        TranslationDistance(solved.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-11);
        HandEyeCalibrationCore.GeodesicRotationDistanceDegrees(solved.HandEyeMatrix, expectedCameraToTool).Should().BeLessThan(1e-9);
        sw.ElapsedMilliseconds.Should().BeLessThan(1500, "O(N^2) trajectory gate and solver for N=100 poses should finish in tens of milliseconds");
        allocatedBytes.Should().BeLessThan(16L * 1024 * 1024, "N=100 trajectory validation must avoid O(N^4) temporary Cross3 allocations");

        // N=100 单轴平行旋转退化轨迹依然严格拦截
        var singleAxisRobots = new List<HandEyeCalibrationPoseMatrix>(poseCount);
        var singleAxisBoards = new List<HandEyeCalibrationPoseMatrix>(poseCount);
        for (var i = 0; i < poseCount; i++)
        {
            var bt = CreatePoseFromAxisAngle(new Vector3(0.1f + 0.002f * i, -0.03f, 0.35f), (0.0, 0.0, 1.0), -30.0 + i * 0.65);
            var tc = targetToBase * bt * invCameraToTool;
            singleAxisRobots.Add(bt);
            singleAxisBoards.Add(HandEyeCalibrationCore.InvertRigidPose(in tc));
        }

        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
                singleAxisRobots,
                singleAxisBoards,
                HandEyeCalibrationConfigurationKind.EyeInHand,
                out _,
                out var parallel100Err)
            .Should().BeFalse();
        parallel100Err.Should().Contain(HandEyeCalibrationCore.ParallelAxesTrajectoryErrorCode);

        // N=100 采样错位/非共轭轨迹（打乱标定板位姿对应顺序，破坏 AX=XB SO(3) 共轭不变量）在 O(N^2) 门禁下依然严格拦截
        var axisCorruptedBoards = new List<HandEyeCalibrationPoseMatrix>(poseCount);
        for (var i = 0; i < poseCount; i++)
        {
            axisCorruptedBoards.Add(boardPoses[(i * 7 + 3) % poseCount]);
        }

        HandEyeCalibrationCore.TryAnalyzeTrajectoryMotion(
                robotPoses,
                axisCorruptedBoards,
                HandEyeCalibrationConfigurationKind.EyeInHand,
                out _,
                out var conjugacy100Err)
            .Should().BeFalse();
        conjugacy100Err.Should().Contain(HandEyeCalibrationCore.IncompatibleMotionAnglesErrorCode);
    }

    private static Matrix4x4 CreateFloatYawPitchRollTransform(Vector3 translation, float rollDeg, float pitchDeg, float yawDeg)
    {
        var radScale = MathF.PI / 180f;
        var m = Matrix4x4.CreateFromYawPitchRoll(yawDeg * radScale, pitchDeg * radScale, rollDeg * radScale);
        m.M41 = translation.X;
        m.M42 = translation.Y;
        m.M43 = translation.Z;
        m.M44 = 1f;
        return m;
    }

    private static Operator CreateOperator(
        object? calibrationType = null,
        object? method = null,
        object? cameraMatrix = null,
        object? distortionCoeffs = null,
        object? assetId = null)
    {
        var op = new Operator("handeye", OperatorType.HandEyeCalibration, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationType", calibrationType ?? "eye_in_hand", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Method", method ?? "TSAI", "string"));
        op.AddParameter(TestHelpers.CreateParameter("CameraMatrix", cameraMatrix ?? string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("DistortionCoeffs", distortionCoeffs ?? string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("CalibrationAssetId", assetId ?? "hand-eye-asset", "string"));
        return op;
    }

    private static (List<HandEyeCalibrationPoseMatrix> RobotPoses, List<HandEyeCalibrationPoseMatrix> BoardPoses, HandEyeCalibrationPoseMatrix ExpectedHandEye)
        CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind configuration)
    {
        var samples = new (Vector3 T, (double X, double Y, double Z) Axis, double AngleDeg)[]
        {
            (new Vector3(0.10f, 0.02f, 0.35f), (0.0, 0.5, -0.8), 10.0),
            (new Vector3(0.12f, -0.04f, 0.32f), (0.6, -0.4, 0.7), 18.0),
            (new Vector3(0.08f, 0.06f, 0.38f), (-0.8, 0.5, -0.3), 22.0),
            (new Vector3(0.15f, -0.01f, 0.40f), (0.7, 0.7, 0.2), 15.0),
            (new Vector3(0.18f, 0.03f, 0.34f), (-0.4, -0.6, 0.7), 24.0),
            (new Vector3(0.11f, -0.06f, 0.36f), (0.9, 0.2, -0.4), 19.0),
            (new Vector3(0.16f, 0.08f, 0.42f), (-0.6, 0.7, 0.4), 21.0),
            (new Vector3(0.09f, -0.02f, 0.31f), (0.2, -0.8, 0.6), 25.0),
            (new Vector3(0.14f, 0.01f, 0.39f), (-0.7, 0.5, -0.5), 14.0)
        };

        var robotPoses = new List<HandEyeCalibrationPoseMatrix>(samples.Length);
        var boardPoses = new List<HandEyeCalibrationPoseMatrix>(samples.Length);

        if (configuration == HandEyeCalibrationConfigurationKind.EyeInHand)
        {
            var expectedCameraToTool = CreatePoseFromAxisAngle(new Vector3(0.030f, -0.015f, 0.080f), (0.35, -0.55, 0.75), 16.5);
            var targetToBase = CreatePoseFromAxisAngle(new Vector3(0.450f, 0.120f, 0.250f), (0.1, 0.2, 0.97), 7.0);
            var invCameraToTool = HandEyeCalibrationCore.InvertRigidPose(in expectedCameraToTool);

            foreach (var (t, axis, deg) in samples)
            {
                var baseToTool = CreatePoseFromAxisAngle(t, axis, deg);
                var targetToCamera = targetToBase * baseToTool * invCameraToTool;
                robotPoses.Add(baseToTool);
                boardPoses.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCamera));
            }

            return (robotPoses, boardPoses, expectedCameraToTool);
        }
        else
        {
            var expectedCameraToBase = CreatePoseFromAxisAngle(new Vector3(-0.220f, 0.080f, 0.550f), (-0.2, 0.6, 0.77), 21.0);
            var targetToTool = CreatePoseFromAxisAngle(new Vector3(0.012f, -0.018f, 0.040f), (0.5, -0.3, 0.81), 9.5);
            var baseToCamera = HandEyeCalibrationCore.InvertRigidPose(in expectedCameraToBase);

            foreach (var (t, axis, deg) in samples)
            {
                var baseToTool = CreatePoseFromAxisAngle(t, axis, deg);
                var toolToBase = HandEyeCalibrationCore.InvertRigidPose(in baseToTool);
                var targetToCamera = targetToTool * toolToBase * baseToCamera;
                robotPoses.Add(baseToTool);
                boardPoses.Add(HandEyeCalibrationCore.InvertRigidPose(in targetToCamera));
            }

            return (robotPoses, boardPoses, expectedCameraToBase);
        }
    }

    private static HandEyeCalibrationPoseMatrix CreatePoseFromAxisAngle(
        Vector3 translation,
        (double X, double Y, double Z) axis,
        double angleDegrees)
    {
        var norm = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y + axis.Z * axis.Z);
        var ux = norm > 1e-12 ? axis.X / norm : 0d;
        var uy = norm > 1e-12 ? axis.Y / norm : 0d;
        var uz = norm > 1e-12 ? axis.Z / norm : 1d;

        var rad = angleDegrees * (Math.PI / 180d);
        var c = Math.Cos(rad);
        var s = Math.Sin(rad);
        var omc = 1d - c;

        // 列向量罗德里格斯旋转矩阵 R_col
        var rCol = new[,]
        {
            { c + ux * ux * omc, ux * uy * omc - uz * s, ux * uz * omc + uy * s },
            { uy * ux * omc + uz * s, c + uy * uy * omc, uy * uz * omc - ux * s },
            { uz * ux * omc - uy * s, uz * uy * omc + ux * s, c + uz * uz * omc }
        };

        return HandEyeCalibrationPoseMatrix.FromColumnRotationAndTranslation(
            rCol,
            (translation.X, translation.Y, translation.Z));
    }

    private static double[][] ToRowMajorJagged(HandEyeCalibrationPoseMatrix m) =>
    [
        [m.M11, m.M12, m.M13, m.M14],
        [m.M21, m.M22, m.M23, m.M24],
        [m.M31, m.M32, m.M33, m.M34],
        [m.M41, m.M42, m.M43, m.M44]
    ];

    private static double[] ToRowMajorFlat(HandEyeCalibrationPoseMatrix m) =>
    [
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44
    ];

    private static double TranslationDistance(in HandEyeCalibrationPoseMatrix a, in HandEyeCalibrationPoseMatrix b)
    {
        var dx = a.M41 - b.M41;
        var dy = a.M42 - b.M42;
        var dz = a.M43 - b.M43;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static double MaxElementDiff(in HandEyeCalibrationPoseMatrix a, in HandEyeCalibrationPoseMatrix b)
    {
        var fa = ToRowMajorFlat(a);
        var fb = ToRowMajorFlat(b);
        var max = 0d;
        for (var i = 0; i < 16; i++)
        {
            max = Math.Max(max, Math.Abs(fa[i] - fb[i]));
        }

        return max;
    }

    [Fact]
    public void TryResolvePoseInputs_CaseInsensitiveKeysAndDuplicateConflict_ShouldNormalizeOrFailClosed()
    {
        var (robots, boards, _) = CreateDoubleSyntheticDataset(HandEyeCalibrationConfigurationKind.EyeInHand);

        var ok = HandEyeCalibrationCore.TryResolvePoseInputs(
            new Dictionary<string, object>
            {
                ["robotposes"] = robots,
                ["calibrationboardposes"] = boards
            },
            out var resolvedRobots,
            out var resolvedBoards,
            out var error);
        ok.Should().BeTrue(error);
        resolvedRobots.Should().HaveCount(robots.Count);
        resolvedBoards.Should().HaveCount(boards.Count);

        var conflictOk = HandEyeCalibrationCore.TryResolvePoseInputs(
            new Dictionary<string, object>
            {
                ["RobotPoses"] = robots,
                ["robotposes"] = robots,
                ["CalibrationBoardPoses"] = boards
            },
            out _,
            out _,
            out var conflictError);
        conflictOk.Should().BeFalse();
        conflictError.Should().Contain("Duplicate case-colliding input key");
    }

    [Fact]
    public void TryParsePose_WithNestedTransform3DDictionary_ShouldNotDoubleTranspose()
    {
        var expected = CreatePoseFromAxisAngle(new Vector3(0.12f, -0.04f, 0.25f), (0.3, -0.5, 0.8), 22.0);
        // 列向量 4x4 矩阵（即 expected 的转置）
        double[][] colMajorMatrix =
        [
            [expected.M11, expected.M21, expected.M31, expected.M41],
            [expected.M12, expected.M22, expected.M32, expected.M42],
            [expected.M13, expected.M23, expected.M33, expected.M43],
            [expected.M14, expected.M24, expected.M34, expected.M44]
        ];

        var singleWrapped = new Dictionary<string, object?>
        {
            ["transform3D"] = new Dictionary<string, object?> { ["matrix"] = colMajorMatrix }
        };
        var nestedWrapped = new Dictionary<string, object?>
        {
            ["transform3D"] = singleWrapped
        };

        HandEyeCalibrationCore.TryParsePose(singleWrapped, out var p1, out var err1).Should().BeTrue(err1);
        HandEyeCalibrationCore.TryParsePose(nestedWrapped, out var p2, out var err2).Should().BeTrue(err2);

        MaxElementDiff(p1, expected).Should().BeLessThan(1e-12);
        MaxElementDiff(p2, expected).Should().BeLessThan(1e-12);
    }
}
