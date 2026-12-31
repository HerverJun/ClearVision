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
public sealed class PoseConvertOperatorTests
{
    private readonly PoseConvertOperator _sut = new(NullLogger<PoseConvertOperator>.Instance);

    [Fact]
    public void MetadataScan_ShouldExposePoseConvertPortsAndParameters()
    {
        var metadata = new OperatorMetadataScanner().Scan()
            .Single(item => item.Type == OperatorType.PoseConvert);

        metadata.InputPorts.Select(p => p.Name).Should().Contain(["Pose", "X", "Y", "Z", "Rx", "Ry", "Rz"]);
        metadata.OutputPorts.Select(p => p.Name).Should().Contain(["PoseMatrix", "PoseArray", "X", "Y", "Z", "Rx", "Ry", "Rz", "TargetLengthUnit", "TargetAngleFormat"]);
        metadata.Parameters.Select(p => p.Name).Should().Equal(["SourceLengthUnit", "TargetLengthUnit", "SourceAngleFormat", "TargetAngleFormat"]);
    }

    [Fact]
    public async Task ExecuteAsync_MetersMatrixToMillimetersZyxDeg_ShouldScale1000xAndExtractAngles()
    {
        var sourceMatrix = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 0.25, -0.1, 0.4, 15, -20, 35);
        var op = CreateOperator("m", "mm", "Matrix4x4", "ZYX_Deg");

        var result = await _sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Pose"] = sourceMatrix
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var data = result.OutputData!;
        data["TargetLengthUnit"].Should().Be("mm");
        Convert.ToDouble(data["X"]).Should().BeApproximately(250.0, 1e-3);
        Convert.ToDouble(data["Y"]).Should().BeApproximately(-100.0, 1e-3);
        Convert.ToDouble(data["Z"]).Should().BeApproximately(400.0, 1e-3);
        Convert.ToDouble(data["Rx"]).Should().BeApproximately(15.0, 1e-3);
        Convert.ToDouble(data["Ry"]).Should().BeApproximately(-20.0, 1e-3);
        Convert.ToDouble(data["Rz"]).Should().BeApproximately(35.0, 1e-3);
    }

    [Theory]
    [InlineData("ZYX_Deg", "RotVec_Rad")]
    [InlineData("XYZ_Deg", "ZYX_Deg")]
    [InlineData("ZXZ_Deg", "XYZ_Deg")]
    [InlineData("RotVec_Rad", "ZXZ_Deg")]
    public async Task ExecuteAsync_AllRotationRepresentations_ShouldPreserveRotationMatrixAcrossRoundTrip(
        string sourceFormat,
        string middleFormat)
    {
        var originalMatrix = Pose3DRotationMath.FromPose6D(PoseAngleFormat.ZYX_Deg, 0.12, -0.34, 0.56, 22.5, -18.0, 47.0);

        var toMiddle = await _sut.ExecuteAsync(
            CreateOperator("m", "mm", "Matrix4x4", middleFormat),
            new Dictionary<string, object> { ["Pose"] = originalMatrix });
        toMiddle.IsSuccess.Should().BeTrue(toMiddle.ErrorMessage);

        var backToMeters = await _sut.ExecuteAsync(
            CreateOperator("mm", "m", middleFormat, sourceFormat),
            new Dictionary<string, object>
            {
                ["X"] = toMiddle.OutputData!["X"],
                ["Y"] = toMiddle.OutputData["Y"],
                ["Z"] = toMiddle.OutputData["Z"],
                ["Rx"] = toMiddle.OutputData["Rx"],
                ["Ry"] = toMiddle.OutputData["Ry"],
                ["Rz"] = toMiddle.OutputData["Rz"]
            });
        backToMeters.IsSuccess.Should().BeTrue(backToMeters.ErrorMessage);

        var reconstructed = (Matrix4x4)backToMeters.OutputData!["PoseMatrix"];
        reconstructed.M41.Should().BeApproximately(originalMatrix.M41, 1e-4f);
        reconstructed.M42.Should().BeApproximately(originalMatrix.M42, 1e-4f);
        reconstructed.M43.Should().BeApproximately(originalMatrix.M43, 1e-4f);

        var q1 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(originalMatrix));
        var q2 = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(reconstructed));
        Math.Abs(Quaternion.Dot(q1, q2)).Should().BeGreaterThan(0.99999f);
    }

    [Fact]
    public async Task ExecuteAsync_MatrixModeWithoutPoseOrNonFiniteInput_ShouldFailClosed()
    {
        var op = CreateOperator("m", "mm", "Matrix4x4", "ZYX_Deg");
        var missing = await _sut.ExecuteAsync(op, new Dictionary<string, object>());
        missing.IsSuccess.Should().BeFalse();

        var scalarOp = CreateOperator("mm", "m", "ZYX_Deg", "Matrix4x4");
        var nanResult = await _sut.ExecuteAsync(scalarOp, new Dictionary<string, object> { ["X"] = double.NaN });
        nanResult.IsSuccess.Should().BeFalse();
    }

    private static Operator CreateOperator(string srcUnit, string dstUnit, string srcFmt, string dstFmt)
    {
        var op = new Operator("pose_convert", OperatorType.PoseConvert, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("SourceLengthUnit", srcUnit, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("TargetLengthUnit", dstUnit, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SourceAngleFormat", srcFmt, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("TargetAngleFormat", dstFmt, "enum"));
        return op;
    }
}
