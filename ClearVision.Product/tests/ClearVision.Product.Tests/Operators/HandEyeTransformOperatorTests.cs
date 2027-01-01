using System.Numerics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class HandEyeTransformOperatorTests
{
    private readonly HandEyeTransformOperator _sut = new(NullLogger<HandEyeTransformOperator>.Instance);

    [Fact]
    public void MetadataScan_ShouldExposeHandEyeTransformPorts()
    {
        var metadata = new OperatorMetadataScanner().Scan()
            .Single(item => item.Type == OperatorType.HandEyeTransform);

        metadata.InputPorts.Select(p => p.Name).Should().Contain(["CalibrationData", "ObjectPoseInCamera", "RobotFlangePose"]);
        metadata.OutputPorts.Select(p => p.Name).Should().Contain(["TargetPoseInBase", "X", "Y", "Z", "Rx", "Ry", "Rz", "CalibrationUnit", "OutputUnit", "UnitNotice"]);
    }

    [Fact]
    public async Task ExecuteAsync_EyeInHandWithMillimeterOutput_ShouldComputeExactBasePose()
    {
        var cameraToTool = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 0.0, 0.0, 0.1, 0, 0, 0);
        var flangeInBase = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 1.0, 0.0, 0.5, 0, 0, 90);
        var objInCamera = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 0.2, 0.0, 0.3, 0, 0, 0);
        var bundleJson = BuildHandEyeBundle("tool", cameraToTool, unit: "m", accepted: true);

        var op = CreateOperator(outputLengthUnit: "mm", outputAngleFormat: "ZYX_Deg");
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["CalibrationData"] = bundleJson,
            ["ObjectPoseInCamera"] = objInCamera,
            ["RobotFlangePose"] = flangeInBase
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["CalibrationUnit"].Should().Be("m");
        data["OutputUnit"].Should().Be("mm");
        data["CalibrationType"].Should().Be("eye_in_hand");
        ((string)data["UnitNotice"]).Should().Contain("m").And.Contain("mm");

        // Tool rotated +90 deg around Z: camera +X (0.2m) maps to base +Y (+200mm), Z = 0.5 + 0.1 + 0.3 = 900mm
        Convert.ToDouble(data["X"]).Should().BeApproximately(1000.0, 1e-3);
        Convert.ToDouble(data["Y"]).Should().BeApproximately(200.0, 1e-3);
        Convert.ToDouble(data["Z"]).Should().BeApproximately(900.0, 1e-3);
        Convert.ToDouble(data["Rz"]).Should().BeApproximately(90.0, 1e-3);
    }

    [Fact]
    public async Task ExecuteAsync_EyeToHandWithoutFlangePose_ShouldComputeCameraToBaseTransform()
    {
        var cameraToBase = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 0.5, -0.2, 1.0, 0, 0, 0);
        var objInCamera = new double[] { 0.1, 0.3, 0.2, 0.0, 0.0, 0.0 };
        var bundleJson = BuildHandEyeBundle("base", cameraToBase, unit: "m", accepted: true);

        var op = CreateOperator(outputLengthUnit: "Preserve", outputAngleFormat: "RotVec_Rad");
        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["CalibrationData"] = bundleJson,
            ["ObjectPoseInCamera"] = objInCamera
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["CalibrationType"].Should().Be("eye_to_hand");
        data["OutputUnit"].Should().Be("m");
        Convert.ToDouble(data["X"]).Should().BeApproximately(0.6, 1e-5);
        Convert.ToDouble(data["Y"]).Should().BeApproximately(0.1, 1e-5);
        Convert.ToDouble(data["Z"]).Should().BeApproximately(1.2, 1e-5);
    }

    [Fact]
    public async Task ExecuteAsync_EyeInHandMissingFlangeOrUnacceptedBundle_ShouldFailClosed()
    {
        var identity = Matrix4x4.Identity;
        var acceptedBundle = BuildHandEyeBundle("tool", identity, unit: "m", accepted: true);
        var op = CreateOperator();

        var missingFlange = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["CalibrationData"] = acceptedBundle,
            ["ObjectPoseInCamera"] = Matrix4x4.Identity
        });
        missingFlange.IsSuccess.Should().BeFalse();
        missingFlange.ErrorMessage.Should().Contain("RobotFlangePose");

        var rejectedBundle = BuildHandEyeBundle("base", identity, unit: "m", accepted: false);
        var unacceptedResult = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["CalibrationData"] = rejectedBundle,
            ["ObjectPoseInCamera"] = Matrix4x4.Identity
        });
        unacceptedResult.IsSuccess.Should().BeFalse();
    }

    private static Operator CreateOperator(string outputLengthUnit = "Preserve", string outputAngleFormat = "ZYX_Deg")
    {
        var op = new Operator("handeye_xform", OperatorType.HandEyeTransform, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("CalibrationData", string.Empty, "string"));
        op.AddParameter(TestHelpers.CreateParameter("RequireAcceptedQuality", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("InputPoseFormat", "ZYX_Deg", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("OutputAngleFormat", outputAngleFormat, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("OutputLengthUnit", outputLengthUnit, "enum"));
        return op;
    }

    private static string BuildHandEyeBundle(string targetFrame, Matrix4x4 handEyeMatrix, string unit, bool accepted)
    {
        var bundle = new CalibrationBundleV2
        {
            CalibrationKind = CalibrationKindV2.HandEye,
            TransformModel = TransformModelV2.Rigid3D,
            SourceFrame = "camera",
            TargetFrame = targetFrame,
            Unit = unit,
            Transform3D = new CalibrationTransform3DV2
            {
                Model = TransformModelV2.Rigid3D,
                Matrix = CalibrationBundleV2PoseHelpers.ToJaggedMatrix4x4(handEyeMatrix)
            },
            Quality = new CalibrationQualityV2
            {
                Accepted = accepted,
                MeanError = 0.0002,
                MaxError = 0.0005,
                InlierCount = 10,
                TotalSampleCount = 10
            }
        };
        return CalibrationBundleV2Json.Serialize(bundle);
    }
}
