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

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public sealed class HandEyeCalibrationValidatorCoreTests
{
    [Fact]
    public void Metadata_ShouldKeepVersion101AndDeclareAllGenerationDependenciesWithoutImagePorts()
    {
        var operatorClrType = typeof(HandEyeCalibrationValidatorOperator);
        var meta = operatorClrType.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.0.1");
        meta.DisplayName.Should().Be("手眼标定验证");
        meta.CategoryId.Should().Be(OperatorCategoryId.CalibrationAndCoordinates);

        var dependencies = operatorClrType
            .GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
            .Select(attr => attr.DependencyType)
            .Where(type => type is not null)
            .ToArray();

        dependencies.Should().Contain(
        [
            typeof(HandEyeCalibrationValidatorCore),
            typeof(HandEyeCalibrationValidator),
            typeof(CalibrationBundleV2),
            typeof(CalibrationBundleV2Json),
            typeof(CalibrationBundleV2PoseHelpers),
            typeof(Pose3DSerialization)
        ]);

        var runtimeMeta = new OperatorFactory().GetMetadata(OperatorType.HandEyeCalibrationValidator);
        runtimeMeta.Should().NotBeNull();
        runtimeMeta!.InputPorts.Should().NotContain(p => p.DataType == PortDataType.Image);
        runtimeMeta.OutputPorts.Should().NotContain(p => p.DataType == PortDataType.Image);
        runtimeMeta.InputPorts.Select(p => p.Name).Should().Equal("RobotPoses", "CalibrationBoardPoses", "CalibrationData");
        runtimeMeta.OutputPorts.Select(p => p.Name).Should().Equal(
            "CalibrationData",
            "MeanError",
            "MaxError",
            "MeanRotationError",
            "Quality",
            "HtmlReport",
            "Suggestions",
            "SuggestedValidationPoses");
    }

    [Theory]
    [InlineData(null, RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData("eye_in_hand", RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData("EYE_IN_HAND", RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData("  eye_in_hand  ", RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData("eye_in_hand|眼在手上", RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData(" EYE_IN_HAND | 眼在手上 ", RobotHandEyeCalibrationType.EyeInHand, "eye_in_hand")]
    [InlineData("eye_to_hand", RobotHandEyeCalibrationType.EyeToHand, "eye_to_hand")]
    [InlineData("EYE_TO_HAND", RobotHandEyeCalibrationType.EyeToHand, "eye_to_hand")]
    [InlineData("  eye_to_hand  ", RobotHandEyeCalibrationType.EyeToHand, "eye_to_hand")]
    [InlineData("eye_to_hand|眼在手外", RobotHandEyeCalibrationType.EyeToHand, "eye_to_hand")]
    [InlineData(" EYE_TO_HAND | 眼在手外 ", RobotHandEyeCalibrationType.EyeToHand, "eye_to_hand")]
    public void TryParseParameters_WithValidCalibrationTypeVariants_ShouldSucceed(
        string? rawType,
        RobotHandEyeCalibrationType expectedRobotType,
        string expectedCanonical)
    {
        var op = CreateOperator(rawType, omitWhenNull: rawType is null);

        HandEyeCalibrationValidatorCore.ValidateParameters(op).IsValid.Should().BeTrue();
        HandEyeCalibrationValidatorCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        HandEyeCalibrationValidatorCore.ToRobotCalibrationType(parsed.Configuration).Should().Be(expectedRobotType);
        parsed.CanonicalCalibrationType.Should().Be(expectedCanonical);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("eye_on_elbow")]
    [InlineData("EyeInHand")]
    [InlineData("EyeToHand")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("eye_in_hand|眼在手外")]
    [InlineData("eye_in_hand|眼在手上|extra")]
    public void ValidateParameters_WithUnknownOrEmptyCalibrationTypeStrings_ShouldFailClosed(string invalidType)
    {
        var op = CreateOperator(invalidType);

        var validation = HandEyeCalibrationValidatorCore.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().Contain(HandEyeCalibrationValidatorCore.InvalidParameterErrorCode);
    }

    [Fact]
    public void ValidateParameters_WithDuplicateOrNonStringCalibrationType_ShouldFailClosed()
    {
        var duplicateOp = new Operator("dup", OperatorType.HandEyeCalibrationValidator, 0, 0);
        duplicateOp.AddParameter(TestHelpers.CreateParameter("CalibrationType", "eye_in_hand", "string"));
        duplicateOp.AddParameter(TestHelpers.CreateParameter("calibrationtype", "eye_to_hand", "string"));
        var dupValidation = HandEyeCalibrationValidatorCore.ValidateParameters(duplicateOp);
        dupValidation.IsValid.Should().BeFalse();
        dupValidation.Errors.Should().ContainSingle().Which.Should().Contain(HandEyeCalibrationValidatorCore.DuplicateParameterErrorCode);

        foreach (object invalidValue in new object[]
                 {
                     true,
                     false,
                     0,
                     1.0,
                     (RobotHandEyeCalibrationType)999,
                     JsonDocument.Parse("true").RootElement.Clone(),
                     JsonDocument.Parse("0").RootElement.Clone(),
                     JsonDocument.Parse("[]").RootElement.Clone()
                 })
        {
            var op = CreateOperator(invalidValue);
            HandEyeCalibrationValidatorCore.ValidateParameters(op).IsValid.Should().BeFalse();
        }
    }

    [Fact]
    public void TryResolvePoseInputs_AcrossAllSupportedFormatsUnderCommaCulture_ShouldParseInDoubleAndRejectInvalidInputs()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var (robotPoses, boardPoses, _) = CreateDoubleSyntheticDataset(HandEyeCalibrationValidatorConfigurationKind.EyeInHand, count: 6);

            // 1. 4x4 嵌套 JSON 与 16 元素平铺 JSON
            var nestedJson = JsonSerializer.Serialize(robotPoses.Select(ToRowMajorJagged).ToArray());
            var flatJson = JsonSerializer.Serialize(boardPoses.Select(ToRowMajorFlat).ToArray());
            HandEyeCalibrationValidatorCore.TryResolvePoseInputs(
                new Dictionary<string, object>
                {
                    ["RobotPoses"] = nestedJson,
                    ["CalibrationBoardPoses"] = flatJson
                },
                out var resolvedRobots1,
                out var resolvedBoards1,
                out var err1).Should().BeTrue(err1);
            resolvedRobots1.Should().HaveCount(6);
            resolvedBoards1.Should().HaveCount(6);
            MaxElementDiff(resolvedRobots1[0], robotPoses[0]).Should().BeLessThan(1e-15);

            // 2. 字典 (rotation + translation) 与 double[,] 列表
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
            var array2dPoses = boardPoses.Select(ToRowMajor2D).ToList();

            HandEyeCalibrationValidatorCore.TryResolvePoseInputs(
                new Dictionary<string, object>
                {
                    ["RobotPoses"] = dictPoses,
                    ["CalibrationBoardPoses"] = array2dPoses
                },
                out var resolvedRobots2,
                out var resolvedBoards2,
                out var err2).Should().BeTrue(err2);
            MaxElementDiff(resolvedRobots2[2], robotPoses[2]).Should().BeLessThan(1e-15);
            MaxElementDiff(resolvedBoards2[2], boardPoses[2]).Should().BeLessThan(1e-15);

            // 3. 拦截仅 1 组位姿（0 自由度闭环伪零残差风险）
            HandEyeCalibrationValidatorCore.TryResolvePoseInputs(
                new Dictionary<string, object>
                {
                    ["RobotPoses"] = robotPoses.Take(1).ToList(),
                    ["CalibrationBoardPoses"] = boardPoses.Take(1).ToList()
                },
                out _,
                out _,
                out var singlePoseError).Should().BeFalse();
            singlePoseError.Should().Contain(HandEyeCalibrationValidatorCore.InsufficientPosesErrorCode);

            // 4. 拦截数量不匹配
            HandEyeCalibrationValidatorCore.TryResolvePoseInputs(
                new Dictionary<string, object>
                {
                    ["RobotPoses"] = robotPoses,
                    ["CalibrationBoardPoses"] = boardPoses.Take(4).ToList()
                },
                out _,
                out _,
                out var mismatchError).Should().BeFalse();
            mismatchError.Should().Contain(HandEyeCalibrationValidatorCore.PoseCountMismatchErrorCode);

            // 5. 拦截千分位/逗号小数字符串、布尔值与非有限值
            var commaElement = new object[]
            {
                "1", "0", "0", "0",
                "0", "1", "0", "0",
                "0", "0", "1", "0",
                "1,250", "0", "0", "1"
            };
            HandEyeCalibrationValidatorCore.TryParsePose(commaElement, out _, out var commaErr).Should().BeFalse();
            commaErr.Should().Contain("1,250");

            var boolElement = new object[]
            {
                true, 0d, 0d, 0d,
                0d, 1d, 0d, 0d,
                0d, 0d, 1d, 0d,
                0d, 0d, 0d, 1d
            };
            HandEyeCalibrationValidatorCore.TryParsePose(boolElement, out _, out var boolErr).Should().BeFalse();
            boolErr.Should().Contain("Boolean");

            var nanMatrix = Matrix4x4.Identity;
            nanMatrix.M42 = float.PositiveInfinity;
            HandEyeCalibrationValidatorCore.TryParsePoseList(new[] { nanMatrix, Matrix4x4.Identity }, out _, out var infErr).Should().BeFalse();
            infErr.Should().Contain(HandEyeCalibrationValidatorCore.NonFinitePoseErrorCode);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void EvaluateRigidPose_AndBundleGate_ShouldRejectNonRigidSingularReflectionScaledShearedAndWrongHomogeneousMatrices()
    {
        var valid = CreatePoseFromAxisAngle((0.15, -0.22, 0.38), (0.3, -0.6, 0.7416198487095663), 42.5);
        HandEyeCalibrationValidatorCore.EvaluateRigidPose(in valid).IsValid.Should().BeTrue();

        // 零矩阵 / 奇异矩阵
        var zeroRot = new HandEyeCalibrationValidatorPoseMatrix(
            0d, 0d, 0d, 0d,
            0d, 0d, 0d, 0d,
            0d, 0d, 0d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        var singularRes = HandEyeCalibrationValidatorCore.EvaluateRigidPose(in zeroRot);
        singularRes.IsValid.Should().BeFalse();
        singularRes.ErrorCode.Should().Be(HandEyeCalibrationValidatorCore.SingularPoseErrorCode);

        // 左手镜像反射 det(R) = -1
        var reflection = new HandEyeCalibrationValidatorPoseMatrix(
            -1d, 0d, 0d, 0d,
            0d, 1d, 0d, 0d,
            0d, 0d, 1d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        var reflectionRes = HandEyeCalibrationValidatorCore.EvaluateRigidPose(in reflection);
        reflectionRes.IsValid.Should().BeFalse();
        reflectionRes.ErrorCode.Should().Be(HandEyeCalibrationValidatorCore.ReflectionPoseErrorCode);

        // 缩放与剪切矩阵
        var scaled = new HandEyeCalibrationValidatorPoseMatrix(
            1.02d, 0d, 0d, 0d,
            0d, 1.02d, 0d, 0d,
            0d, 0d, 1.02d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        HandEyeCalibrationValidatorCore.EvaluateRigidPose(in scaled).ErrorCode
            .Should().Be(HandEyeCalibrationValidatorCore.NonOrthogonalPoseErrorCode);

        var sheared = new HandEyeCalibrationValidatorPoseMatrix(
            1d, 0.01d, 0d, 0d,
            0d, 1d, 0d, 0d,
            0d, 0d, 1d, 0d,
            0.1d, 0.2d, 0.3d, 1d);
        HandEyeCalibrationValidatorCore.EvaluateRigidPose(in sheared).ErrorCode
            .Should().Be(HandEyeCalibrationValidatorCore.NonOrthogonalPoseErrorCode);

        // 齐次行/列破坏
        var badHomogeneous = valid with { M24 = 1e-3 };
        HandEyeCalibrationValidatorCore.EvaluateRigidPose(in badHomogeneous).ErrorCode
            .Should().Be(HandEyeCalibrationValidatorCore.NonHomogeneousRigidErrorCode);

        // CalibrationBundleV2 Transform3D.Matrix 中混入左手反射矩阵必须被拦截
        var badBundleJson = CalibrationBundleV2Json.Serialize(new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = "camera",
            TargetFrame = "tool",
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = reflection.ToBundleColumnVectorJagged()
            },
            Quality = new CalibrationQualityV2 { Accepted = true }
        });

        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            badBundleJson,
            HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
            out _,
            out var bundleErr).Should().BeFalse();
        bundleErr.Should().Contain(HandEyeCalibrationValidatorCore.ReflectionPoseErrorCode);
    }

    [Fact]
    public void TryParseAndValidateCalibrationBundleJson_ShouldEnforceConfigurationConsistencyWhilePreservingCustomFrames()
    {
        var handEye = CreatePoseFromAxisAngle((0.03, -0.015, 0.08), (0.2, -0.5, 0.8426149773176358), 15.0);

        // 1. 自定义坐标系名称（如 inspection_camera -> robot_tool）完全兼容
        var customFrameBundle = CreateBundleJson(
            handEye,
            sourceFrame: "inspection_camera",
            targetFrame: "robot_tool",
            diagnostics: ["calibration_type=EyeInHand"]);
        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            customFrameBundle,
            HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
            out var customCtx,
            out var customErr).Should().BeTrue(customErr);
        customCtx!.SourceBundle.SourceFrame.Should().Be("inspection_camera");
        customCtx.SourceBundle.TargetFrame.Should().Be("robot_tool");

        // 2. Diagnostics 中声明 EyeInHand 但算子配置为 eye_to_hand -> 失配拦截
        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            customFrameBundle,
            HandEyeCalibrationValidatorConfigurationKind.EyeToHand,
            out _,
            out var diagMismatchErr).Should().BeFalse();
        diagMismatchErr.Should().Contain(HandEyeCalibrationValidatorCore.ConfigurationMismatchErrorCode);

        // 3. TargetFrame 显式为 "base"（标准眼在手外）但算子配置为 eye_in_hand -> 失配拦截
        var baseTargetBundle = CreateBundleJson(handEye, sourceFrame: "camera", targetFrame: "base");
        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            baseTargetBundle,
            HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
            out _,
            out var frameMismatchErr).Should().BeFalse();
        frameMismatchErr.Should().Contain(HandEyeCalibrationValidatorCore.ConfigurationMismatchErrorCode);

        // 4. 原始 JSON 携带顶层 handEyeType 字段与算子参数冲突 -> 失配拦截
        var jsonWithHandEyeType = $$"""
        {
          "schemaVersion": 2,
          "calibrationKind": "handEye",
          "transformModel": "rigid3D",
          "handEyeType": "eye_to_hand",
          "sourceFrame": "cam_custom",
          "targetFrame": "frame_custom",
          "unit": "m",
          "transform3D": {
            "model": "rigid3D",
            "matrix": {{JsonSerializer.Serialize(handEye.ToBundleColumnVectorJagged())}}
          },
          "quality": { "accepted": true }
        }
        """;
        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            jsonWithHandEyeType,
            HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
            out _,
            out var jsonTypeMismatchErr).Should().BeFalse();
        jsonTypeMismatchErr.Should().Contain(HandEyeCalibrationValidatorCore.ConfigurationMismatchErrorCode);
    }

    [Fact]
    public void GeodesicRotationDistanceDegrees_UsingAtan2AndHypot_ShouldBeAccurateAtMicroAnglesAnd180DegreesWithoutNaN()
    {
        var axis = (0.36, -0.48, 0.80);
        var basePose = CreatePoseFromAxisAngle((0d, 0d, 0d), axis, 23.0);

        // 1. 极小角度 1e-10 deg（传统 Acos((trace-1)/2) 因 1 - cos(theta) 下溢会退化为 0）
        const double microAngleDeg = 1e-10;
        var microShifted = CreatePoseFromAxisAngle((0d, 0d, 0d), axis, 23.0 + microAngleDeg);
        var recoveredMicro = HandEyeCalibrationValidatorCore.GeodesicRotationDistanceDegrees(in basePose, in microShifted);
        recoveredMicro.Should().BeApproximately(microAngleDeg, 1e-14);

        // 2. 精确 180° 与接近 180° (179.999999°)
        var rot180 = CreatePoseFromAxisAngle((0d, 0d, 0d), axis, 203.0);
        var recovered180 = HandEyeCalibrationValidatorCore.GeodesicRotationDistanceDegrees(in basePose, in rot180);
        double.IsFinite(recovered180).Should().BeTrue();
        recovered180.Should().BeApproximately(180.0, 1e-11);

        var rotNear180 = CreatePoseFromAxisAngle((0d, 0d, 0d), axis, 23.0 + 179.999999);
        var recoveredNear180 = HandEyeCalibrationValidatorCore.GeodesicRotationDistanceDegrees(in basePose, in rotNear180);
        double.IsFinite(recoveredNear180).Should().BeTrue();
        recoveredNear180.Should().BeApproximately(179.999999, 1e-8);

        // 3. 浮点舍入导致 trace < -1（cosTheta = -1.000000000002）时绝不产生 NaN
        var slightlyBeyondMinusOne = new[,]
        {
            { 1.0, 0.0, 0.0 },
            { 0.0, -1.000000000002, 0.0 },
            { 0.0, 0.0, -1.000000000002 }
        };
        var rad = HandEyeCalibrationValidatorCore.RotationAngleRadiansFromDeltaMatrix(slightlyBeyondMinusOne);
        double.IsFinite(rad).Should().BeTrue();
        rad.Should().BeApproximately(Math.PI, 1e-12);
    }

    [Fact]
    public void TryEvaluate_WithLargeScaleTranslations1e200AndExtremeOverflow1e308_ShouldPreventSquareOverflowAndGateNonFinite()
    {
        // 1. 1e200 尺度下残差 1e195（直接平方 (1e195)^2 会上溢为 +Infinity，SafeHypot3D 保持精确有限值）
        // EyeToHand: reference[i] = Invert(cameraToTarget[i]) * cameraToBase * baseToTool[i]
        // 当 cameraToBase = I 时：
        // sample 0: cameraToTarget[0] = baseToTool[0] => reference[0] = I (translation = 0)
        // sample 1: baseToTool[1] 在平移上偏移 +2e195 => reference[1] 平移精确为 (2e195, 0, 0)，均值 (1e195, 0, 0)，各样本残差精确为 1e195
        var r1 = CreatePoseFromAxisAngle((1e200, -1e200, 1e200), (1d, 0d, 0d), 10.0);
        var r2Clean = CreatePoseFromAxisAngle((1e200, -1e200, 1e200), (0d, 1d, 0d), 20.0);
        var r2Perturbed = CreatePoseFromAxisAngle((1e200 + 2e195, -1e200, 1e200), (0d, 1d, 0d), 20.0);
        var b1 = r1;
        var b2 = r2Clean;

        var identityBundleJson = CreateBundleJson(HandEyeCalibrationValidatorPoseMatrix.Identity, "camera", "base");
        HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
            identityBundleJson,
            HandEyeCalibrationValidatorConfigurationKind.EyeToHand,
            out var ctx,
            out var parseErr).Should().BeTrue(parseErr);

        HandEyeCalibrationValidatorCore.TryEvaluate(
            [r1, r2Perturbed],
            [b1, b2],
            ctx!,
            HandEyeCalibrationValidatorConfigurationKind.EyeToHand,
            out var eval200,
            out var evalErr).Should().BeTrue(evalErr);

        double.IsFinite(eval200!.MeanError).Should().BeTrue();
        double.IsFinite(eval200.MaxError).Should().BeTrue();
        eval200.MeanError.Should().BeApproximately(1e195, 1e184);
        eval200.MaxError.Should().BeApproximately(1e195, 1e184);
        eval200.Quality.Should().Be("poor");
        eval200.OutputBundle.Quality.Accepted.Should().BeFalse();

        // 2. 超出三维欧氏双精度上限 (1.5e308, 1.5e308, 1.5e308) 的位姿在刚体门禁处直接失败关闭
        var overflowPose = CreatePoseFromAxisAngle((1.5e308, 1.5e308, 1.5e308), (0d, 0d, 1d), 0.0);
        HandEyeCalibrationValidatorCore.EvaluateRigidPose(in overflowPose).IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryEvaluate_UnderCommaDecimalCultureWithUntrustedBundleStrings_ShouldFormatInvariantNumbersAndEscapeHtml()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            var (robotPoses, boardPoses, expectedHandEye) = CreateDoubleSyntheticDataset(
                HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
                count: 6);

            var untrustedBundleJson = CreateBundleJson(
                expectedHandEye,
                sourceFrame: "cam<script>alert(1)</script>",
                targetFrame: "tool\"onload=\"evil()",
                unit: "m&mm",
                producer: "Producer<img src=x onerror=alert(2)>");

            HandEyeCalibrationValidatorCore.TryParseAndValidateCalibrationBundleJson(
                untrustedBundleJson,
                HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
                out var ctx,
                out var bundleErr).Should().BeTrue(bundleErr);

            HandEyeCalibrationValidatorCore.TryEvaluate(
                robotPoses,
                boardPoses,
                ctx!,
                HandEyeCalibrationValidatorConfigurationKind.EyeInHand,
                out var evaluation,
                out var evalErr).Should().BeTrue(evalErr);

            evaluation!.MeanError.Should().BeLessThan(1e-14);
            evaluation.MaxError.Should().BeLessThan(1e-14);
            evaluation.MeanRotationErrorDegrees.Should().BeLessThan(1e-12);
            evaluation.Quality.Should().Be("good");

            // HTML 报告必须不含法语小数逗号 "0,000000"，且所有自由文本均已完成 HTML 实体转义
            evaluation.HtmlReport.Should().Contain("0.000000");
            evaluation.HtmlReport.Should().Contain("0.000");
            evaluation.HtmlReport.Should().NotContain("0,000000");
            evaluation.HtmlReport.Should().NotContain("<script>");
            evaluation.HtmlReport.Should().NotContain("<img");
            evaluation.HtmlReport.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt;");
            evaluation.HtmlReport.Should().Contain("m&amp;mm");

            using var suggestedDoc = JsonDocument.Parse(evaluation.SuggestedValidationPosesJson);
            suggestedDoc.RootElement.ValueKind.Should().Be(JsonValueKind.Array);
            suggestedDoc.RootElement.GetArrayLength().Should().Be(8);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static Operator CreateOperator(object? calibrationType, bool omitWhenNull = false)
    {
        var op = new Operator("validator_core_test", OperatorType.HandEyeCalibrationValidator, 0, 0);
        if (!omitWhenNull || calibrationType is not null)
        {
            op.AddParameter(TestHelpers.CreateParameter("CalibrationType", calibrationType!, "string"));
        }

        return op;
    }

    private static string CreateBundleJson(
        HandEyeCalibrationValidatorPoseMatrix handEye,
        string sourceFrame = "camera",
        string targetFrame = "tool",
        string unit = "m",
        string producer = "UnitTest",
        List<string>? diagnostics = null)
    {
        var inv = HandEyeCalibrationValidatorCore.InvertRigidPose(in handEye);
        return CalibrationBundleV2Json.Serialize(new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = sourceFrame,
            TargetFrame = targetFrame,
            Unit = unit,
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = handEye.ToBundleColumnVectorJagged(),
                InverseMatrix = inv.ToBundleColumnVectorJagged()
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = true,
                InlierCount = 6,
                TotalSampleCount = 6,
                Diagnostics = diagnostics ?? []
            },
            ProducerOperator = producer
        });
    }

    private static (
        List<HandEyeCalibrationValidatorPoseMatrix> RobotPoses,
        List<HandEyeCalibrationValidatorPoseMatrix> BoardPoses,
        HandEyeCalibrationValidatorPoseMatrix ExpectedHandEye)
        CreateDoubleSyntheticDataset(HandEyeCalibrationValidatorConfigurationKind kind, int count = 9)
    {
        var samples = new (double Tx, double Ty, double Tz, (double Ax, double Ay, double Az) Axis, double AngleDeg)[]
        {
            (0.10, 0.02, 0.35, (0.2, 0.5, -0.84), 14.0),
            (0.12, -0.04, 0.32, (0.6, -0.3, 0.74), 18.0),
            (0.08, 0.06, 0.38, (-0.7, 0.5, -0.51), 21.0),
            (0.15, -0.01, 0.40, (0.5, 0.7, 0.51), 16.0),
            (0.18, 0.03, 0.34, (-0.4, -0.5, 0.77), 22.0),
            (0.11, -0.06, 0.36, (0.7, 0.2, -0.68), 19.0),
            (0.16, 0.08, 0.42, (-0.6, 0.6, 0.53), 24.0),
            (0.09, -0.02, 0.31, (0.3, -0.6, 0.74), 20.0),
            (0.14, 0.01, 0.39, (-0.7, 0.6, -0.38), 15.0)
        };

        var robotPoses = new List<HandEyeCalibrationValidatorPoseMatrix>(count);
        var boardPoses = new List<HandEyeCalibrationValidatorPoseMatrix>(count);

        if (kind == HandEyeCalibrationValidatorConfigurationKind.EyeInHand)
        {
            var expectedCameraToTool = CreatePoseFromAxisAngle((0.030, -0.015, 0.080), (0.35, -0.55, 0.7582875444051551), 14.5);
            var targetToBase = CreatePoseFromAxisAngle((0.450, 0.120, 0.250), (0.0, 0.0, 1.0), 5.0);
            var invCameraToTool = HandEyeCalibrationValidatorCore.InvertRigidPose(in expectedCameraToTool);

            for (var i = 0; i < count; i++)
            {
                var s = samples[i % samples.Length];
                var baseToTool = CreatePoseFromAxisAngle((s.Tx, s.Ty, s.Tz), s.Axis, s.AngleDeg);
                var targetToCamera = targetToBase * baseToTool * invCameraToTool;
                robotPoses.Add(baseToTool);
                boardPoses.Add(HandEyeCalibrationValidatorCore.InvertRigidPose(in targetToCamera));
            }

            return (robotPoses, boardPoses, expectedCameraToTool);
        }
        else
        {
            var expectedCameraToBase = CreatePoseFromAxisAngle((-0.220, 0.080, 0.550), (-0.15, 0.55, 0.8215838362577491), 21.0);
            var targetToTool = CreatePoseFromAxisAngle((0.012, -0.018, 0.040), (0.4, -0.3, 0.8660254037844386), 9.0);
            var baseToCamera = HandEyeCalibrationValidatorCore.InvertRigidPose(in expectedCameraToBase);

            for (var i = 0; i < count; i++)
            {
                var s = samples[i % samples.Length];
                var baseToTool = CreatePoseFromAxisAngle((s.Tx, s.Ty, s.Tz), s.Axis, s.AngleDeg);
                var toolToBase = HandEyeCalibrationValidatorCore.InvertRigidPose(in baseToTool);
                var targetToCamera = targetToTool * toolToBase * baseToCamera;
                robotPoses.Add(baseToTool);
                boardPoses.Add(HandEyeCalibrationValidatorCore.InvertRigidPose(in targetToCamera));
            }

            return (robotPoses, boardPoses, expectedCameraToBase);
        }
    }

    private static HandEyeCalibrationValidatorPoseMatrix CreatePoseFromAxisAngle(
        (double X, double Y, double Z) translation,
        (double X, double Y, double Z) axis,
        double angleDegrees)
    {
        var norm = HandEyeCalibrationValidatorCore.SafeHypot3D(axis.X, axis.Y, axis.Z);
        var ux = axis.X / norm;
        var uy = axis.Y / norm;
        var uz = axis.Z / norm;

        var rad = angleDegrees * (Math.PI / 180d);
        var c = Math.Cos(rad);
        var s = Math.Sin(rad);
        var omc = 1d - c;

        var rCol = new[,]
        {
            { c + ux * ux * omc, ux * uy * omc - uz * s, ux * uz * omc + uy * s },
            { uy * ux * omc + uz * s, c + uy * uy * omc, uy * uz * omc - ux * s },
            { uz * ux * omc - uy * s, uz * uy * omc + ux * s, c + uz * uz * omc }
        };
        return HandEyeCalibrationValidatorPoseMatrix.FromColumnRotationAndTranslation(rCol, translation);
    }

    private static double[][] ToRowMajorJagged(HandEyeCalibrationValidatorPoseMatrix m) =>
    [
        [m.M11, m.M12, m.M13, m.M14],
        [m.M21, m.M22, m.M23, m.M24],
        [m.M31, m.M32, m.M33, m.M34],
        [m.M41, m.M42, m.M43, m.M44]
    ];

    private static double[] ToRowMajorFlat(HandEyeCalibrationValidatorPoseMatrix m) =>
    [
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44
    ];

    private static double[,] ToRowMajor2D(HandEyeCalibrationValidatorPoseMatrix m) => new[,]
    {
        { m.M11, m.M12, m.M13, m.M14 },
        { m.M21, m.M22, m.M23, m.M24 },
        { m.M31, m.M32, m.M33, m.M34 },
        { m.M41, m.M42, m.M43, m.M44 }
    };

    private static double MaxElementDiff(
        HandEyeCalibrationValidatorPoseMatrix a,
        HandEyeCalibrationValidatorPoseMatrix b)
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
    public void TryParsePose_WithNestedTransform3DDictionary_ShouldNotDoubleTranspose()
    {
        var expected = CreatePoseFromAxisAngle((0.12, -0.04, 0.25), (0.3, -0.5, 0.8), 22.0);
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

        HandEyeCalibrationValidatorCore.TryParsePose(singleWrapped, out var p1, out var err1).Should().BeTrue(err1);
        HandEyeCalibrationValidatorCore.TryParsePose(nestedWrapped, out var p2, out var err2).Should().BeTrue(err2);

        MaxElementDiff(p1, expected).Should().BeLessThan(1e-12);
        MaxElementDiff(p2, expected).Should().BeLessThan(1e-12);
    }
}
