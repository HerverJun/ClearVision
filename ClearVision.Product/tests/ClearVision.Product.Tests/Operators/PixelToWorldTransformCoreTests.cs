using System.Collections;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Calibration, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class PixelToWorldTransformCoreTests
{
    private readonly struct PublicFieldPoint2d(double x, double y)
    {
        public readonly double X = x;
        public readonly double Y = y;
    }

    private readonly struct PublicFieldPoint3f(float x, float y, float z)
    {
        public readonly float X = x;
        public readonly float Y = y;
        public readonly float Z = z;
    }

    [Fact]
    public void TryParseParameters_WithDefaults_ShouldSucceed()
    {
        var op = new Operator("PixelToWorldTransform", OperatorType.PixelToWorldTransform, 0, 0);

        var ok = PixelToWorldTransformCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.TransformMode.Should().Be("PixelToWorld");
        p.IsPixelToWorld.Should().BeTrue();
        p.InputFrame.Should().Be("Auto");
        p.OutputFrame.Should().Be("Auto");
        p.WorldPlaneZ.Should().Be(0.0);
        p.UnitScale.Should().Be(1.0);
        p.InputPointX.Should().Be(0.0);
        p.InputPointY.Should().Be(0.0);
        p.UseDistortion.Should().BeTrue();
        p.GenerateReport.Should().BeTrue();
        p.CalibrationAssetId.Should().BeEmpty();
        p.CalibrationBundleId.Should().BeEmpty();
    }

    [Theory]
    [InlineData("TransformMode", "InvalidMode")]
    [InlineData("TransformMode", "")]
    [InlineData("InputFrame", "UnknownFrame")]
    [InlineData("OutputFrame", "UnknownFrame")]
    [InlineData("UnitScale", "0")]
    [InlineData("UnitScale", "-1.0")]
    [InlineData("UnitScale", "0.00001")]
    [InlineData("UnitScale", "10001")]
    [InlineData("UnitScale", "1,000")]
    [InlineData("UnitScale", "NaN")]
    [InlineData("UnitScale", "Infinity")]
    [InlineData("WorldPlaneZ", "NaN")]
    [InlineData("WorldPlaneZ", "-Infinity")]
    [InlineData("WorldPlaneZ", "1,234.5")]
    [InlineData("InputPointX", "NaN")]
    [InlineData("InputPointY", "1,000")]
    [InlineData("UseDistortion", "   ")]
    [InlineData("UseDistortion", "yes")]
    [InlineData("GenerateReport", "")]
    [InlineData("GenerateReport", "2")]
    public void TryParseParameters_WithInvalidValue_ShouldFailClosed(string name, string rawValue)
    {
        var op = new Operator("PixelToWorldTransform", OperatorType.PixelToWorldTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter(name, rawValue));

        var ok = PixelToWorldTransformCore.TryParseParameters(op, out _, out var error);

        ok.Should().BeFalse($"parameter {name}='{rawValue}' must be rejected");
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryParseParameters_WithInvariantCultureStrings_ShouldSucceed()
    {
        var op = new Operator("PixelToWorldTransform", OperatorType.PixelToWorldTransform, 0, 0);
        op.Parameters.Add(TestHelpers.CreateParameter("TransformMode", "WorldToPixel"));
        op.Parameters.Add(TestHelpers.CreateParameter("InputFrame", "World2D"));
        op.Parameters.Add(TestHelpers.CreateParameter("OutputFrame", "RoiLocal"));
        op.Parameters.Add(TestHelpers.CreateParameter("WorldPlaneZ", "12.5"));
        op.Parameters.Add(TestHelpers.CreateParameter("UnitScale", "0.001"));
        op.Parameters.Add(TestHelpers.CreateParameter("UseDistortion", "false"));
        op.Parameters.Add(TestHelpers.CreateParameter("GenerateReport", "true"));

        var ok = PixelToWorldTransformCore.TryParseParameters(op, out var p, out var error);

        ok.Should().BeTrue(error);
        p.IsPixelToWorld.Should().BeFalse();
        p.InputFrame.Should().Be("World2D");
        p.OutputFrame.Should().Be("RoiLocal");
        p.WorldPlaneZ.Should().Be(12.5);
        p.UnitScale.Should().Be(0.001);
        p.UseDistortion.Should().BeFalse();
        p.GenerateReport.Should().BeTrue();
    }

    [Fact]
    public void TryNormalizeInputPorts_ShouldNormalizeInPlaceAndPreserveUnknownKeys()
    {
        var inputs = new Dictionary<string, object>
        {
            ["image"] = "img-placeholder",
            ["pOiNtS"] = "pts-placeholder",
            ["calibrationdata"] = "cal-placeholder",
            ["PointsSpatialContext"] = "ctx-placeholder",
            ["CustomInjectedKey"] = 42
        };

        var ok = PixelToWorldTransformCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeTrue(error);
        inputs.ContainsKey("Image").Should().BeTrue();
        inputs.ContainsKey("Points").Should().BeTrue();
        inputs.ContainsKey("CalibrationData").Should().BeTrue();
        inputs.ContainsKey("image").Should().BeFalse();
        inputs.ContainsKey("pOiNtS").Should().BeFalse();
        inputs.ContainsKey("calibrationdata").Should().BeFalse();
        inputs["PointsSpatialContext"].Should().Be("ctx-placeholder");
        inputs["CustomInjectedKey"].Should().Be(42);
    }

    [Fact]
    public void TryNormalizeInputPorts_WithDuplicateCaseConflict_ShouldFailClosed()
    {
        var inputs = new Dictionary<string, object>
        {
            ["Points"] = "a",
            ["points"] = "b"
        };

        var ok = PixelToWorldTransformCore.TryNormalizeInputPorts(inputs, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("Points");
    }

    [Fact]
    public void TryAppendInputPoints_ShouldSupportPublicFieldsPropertiesDictionariesAndJson()
    {
        var list = new List<ManagedPoint3D>();

        // Public-field structs (mirroring OpenCvSharp.Point2d / Point3f without native dependency)
        PixelToWorldTransformCore.TryAppendInputPoints(new object[]
        {
            new PublicFieldPoint2d(10.5, 20.25),
            new PublicFieldPoint3f(1.0f, 2.0f, 3.0f),
            new { x = 4.0, y = 5.0 },
            new Dictionary<string, object> { ["x"] = 6.0, ["Y"] = 7.0, ["z"] = 8.0 },
            new Hashtable { ["X"] = 9.0, ["y"] = 10.0 },
            new[] { 11.0, 12.0, 13.0 }
        }, list, out var error).Should().BeTrue(error);

        // JSON array of objects and arrays
        PixelToWorldTransformCore.TryAppendInputPoints("[{\"X\":14,\"Y\":15,\"Z\":16},[17,18,19]]", list, out error)
            .Should().BeTrue(error);

        // Position list
        PixelToWorldTransformCore.TryAppendInputPoints(new List<Position> { new(20, 21) }, list, out error)
            .Should().BeTrue(error);

        list.Should().HaveCount(9);
        list[0].Should().Be(new ManagedPoint3D(10.5, 20.25, 0.0));
        list[1].Should().Be(new ManagedPoint3D(1.0, 2.0, 3.0));
        list[2].Should().Be(new ManagedPoint3D(4.0, 5.0, 0.0));
        list[3].Should().Be(new ManagedPoint3D(6.0, 7.0, 8.0));
        list[4].Should().Be(new ManagedPoint3D(9.0, 10.0, 0.0));
        list[5].Should().Be(new ManagedPoint3D(11.0, 12.0, 13.0));
        list[6].Should().Be(new ManagedPoint3D(14.0, 15.0, 16.0));
        list[7].Should().Be(new ManagedPoint3D(17.0, 18.0, 19.0));
        list[8].Should().Be(new ManagedPoint3D(20.0, 21.0, 0.0));
    }

    [Fact]
    public void TryAppendInputPoints_WithNaNOrThousandsSeparator_ShouldFailClosed()
    {
        var output = new List<ManagedPoint3D>();

        PixelToWorldTransformCore.TryAppendInputPoints(
            new object[] { new PublicFieldPoint2d(double.NaN, 1.0) }, output, out var nanErr).Should().BeFalse();
        nanErr.Should().Contain("finite");

        PixelToWorldTransformCore.TryAppendInputPoints(
            new object[] { new PublicFieldPoint2d(1.0, double.PositiveInfinity) }, output, out var infErr).Should().BeFalse();
        infErr.Should().Contain("finite");

        PixelToWorldTransformCore.TryAppendInputPoints(
            "[{\"X\":\"1,000\",\"Y\":2}]", output, out var commaErr).Should().BeFalse();
        commaErr.Should().Contain("Points[0]");

        using var doc = JsonDocument.Parse("{\"X\":\"NaN\",\"Y\":2}");
        PixelToWorldTransformCore.TryAppendPointObject(doc.RootElement, output, out var jsonNanErr).Should().BeFalse();
        jsonNanErr.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryInvert4x4_AndRayPlaneIntersection_ShouldBeAccurate()
    {
        double[][] cameraToWorld =
        [
            [1.0, 0.0, 0.0, 10.0],
            [0.0, 1.0, 0.0, -5.0],
            [0.0, 0.0, 1.0, -100.0],
            [0.0, 0.0, 0.0, 1.0]
        ];

        PixelToWorldTransformCore.TryInvert4x4(cameraToWorld, out var worldToCamera).Should().BeTrue();
        var originRoundTrip = PixelToWorldTransformCore.TransformPoint(
            worldToCamera,
            PixelToWorldTransformCore.TransformPoint(cameraToWorld, new ManagedPoint3D(3.0, 4.0, 5.0)));
        originRoundTrip.X.Should().BeApproximately(3.0, 1e-12);
        originRoundTrip.Y.Should().BeApproximately(4.0, 1e-12);
        originRoundTrip.Z.Should().BeApproximately(5.0, 1e-12);

        // Intersect ray (0.1, -0.2, 1.0) from (10, -5, -100) with plane Z=0 => scale = 100
        PixelToWorldTransformCore.TryIntersectRayWithWorldPlane(cameraToWorld, 0.1, -0.2, 0.0, out var worldPt, out var error)
            .Should().BeTrue(error);
        worldPt.X.Should().BeApproximately(20.0, 1e-12);
        worldPt.Y.Should().BeApproximately(-25.0, 1e-12);
        worldPt.Z.Should().BeApproximately(0.0, 1e-12);

        // Singular matrix must fail
        double[][] singular =
        [
            [1.0, 0.0, 0.0, 0.0],
            [0.0, 0.0, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [0.0, 0.0, 0.0, 1.0]
        ];
        PixelToWorldTransformCore.TryInvert4x4(singular, out _).Should().BeFalse();

        // Behind camera plane must fail
        PixelToWorldTransformCore.TryIntersectRayWithWorldPlane(cameraToWorld, 0.0, 0.0, -200.0, out _, out var behindErr)
            .Should().BeFalse();
        behindErr.Should().Contain("behind");
    }

    [Fact]
    public void ImageContractProvider_ShouldExpose28ExactVariantsWithZeroUnknown()
    {
        var provider = new PixelToWorldTransformImageContractProvider();
        var contracts = provider.GetContracts(
            OperatorType.PixelToWorldTransform,
            ["Image"],
            OperatorLifecycle.Stable);

        contracts.Should().HaveCount(1);
        var contract = contracts[0];
        contract.InputPort.Should().Be("Image");
        contract.Variants.Should().HaveCount(28);
        contract.Variants.Should().NotContain(v => v.Admission == ImageContractAdmission.Unknown);

        var allowed = contract.Variants.Where(v => v.Admission == ImageContractAdmission.Allowed).ToList();
        allowed.Should().HaveCount(15);
        allowed.Where(v => v.Depth is "CV_32F" or "CV_64F")
            .Should().OnlyContain(v =>
                v.InputValuePolicy == ImageContractInputValuePolicy.RejectNonFinite &&
                v.FailureCode == "IMAGE_NONFINITE_INPUT");

        var rejectedChannels = contract.Variants.Where(v => v.FailureCode == "IMAGE_CHANNELS_UNSUPPORTED").ToList();
        rejectedChannels.Should().HaveCount(5);

        var rejectedDepths = contract.Variants.Where(v => v.FailureCode == "IMAGE_DEPTH_UNSUPPORTED").ToList();
        rejectedDepths.Should().HaveCount(8);
    }

    private sealed class DualCasePoint
    {
        public double X { get; init; }
        public double x { get; init; }
        public double Y { get; init; }
        public double y { get; init; }
    }

    [Fact]
    public void TryAppendInputPoints_ShouldRejectBoolOrCharCoordinatesAndHandleDualCaseMembersWithoutAmbiguousMatch()
    {
        var boolList = new List<ManagedPoint3D>();
        var boolDict = new Dictionary<string, object> { ["X"] = true, ["Y"] = 10.0 };
        var boolOk = PixelToWorldTransformCore.TryAppendInputPoints(new object[] { boolDict }, boolList, out var boolErr);
        boolOk.Should().BeFalse();
        boolErr.Should().Contain("boolean");

        var charList = new List<ManagedPoint3D>();
        var charDict = new Dictionary<string, object> { ["X"] = 'A', ["Y"] = 10.0 };
        var charOk = PixelToWorldTransformCore.TryAppendInputPoints(new object[] { charDict }, charList, out var charErr);
        charOk.Should().BeFalse();
        charErr.Should().Contain("character");

        var dualList = new List<ManagedPoint3D>();
        var dualCase = new DualCasePoint { X = 12.5, x = -1.0, Y = 34.5, y = -2.0 };
        var dualOk = PixelToWorldTransformCore.TryAppendInputPoints(new object[] { dualCase }, dualList, out var dualErr);
        dualOk.Should().BeTrue(dualErr);
        dualList.Should().ContainSingle();
        dualList[0].X.Should().Be(12.5);
        dualList[0].Y.Should().Be(34.5);
    }
}
