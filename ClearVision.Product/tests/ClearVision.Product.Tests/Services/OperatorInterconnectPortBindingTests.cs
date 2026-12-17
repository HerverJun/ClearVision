using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class OperatorInterconnectPortBindingTests
{
    [Fact]
    public void PortDataTypeCompatibility_ShouldPreserveAnyWildcardAndMatchFrontendFamilies()
    {
        // Critical redline: Any must remain a static wildcard (including Any -> Region).
        PortDataTypeCompatibility.AreCompatible(PortDataType.Any, PortDataType.Region).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Region, PortDataType.Any).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Any, PortDataType.Integer).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Any, PortDataType.Image).Should().BeTrue();

        // Family equivalences: Number, Geometry, Detection.
        PortDataTypeCompatibility.AreCompatible(PortDataType.Integer, PortDataType.Float).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Float, PortDataType.Integer).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Point, PortDataType.Rectangle).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Point, PortDataType.PointList).Should().BeTrue();
        PortDataTypeCompatibility.AreCompatible(PortDataType.DetectionResult, PortDataType.DetectionList).Should().BeTrue();

        // Strict mismatches.
        PortDataTypeCompatibility.AreCompatible(PortDataType.Image, PortDataType.Region).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Contour, PortDataType.Region).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.BlobList, PortDataType.Region).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Image, PortDataType.Integer).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.Contour, PortDataType.Integer).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.CircleData, PortDataType.LineData).Should().BeFalse();
        PortDataTypeCompatibility.AreCompatible(PortDataType.BlobFeatureList, PortDataType.BlobList).Should().BeFalse();
    }

    [Fact]
    public void ValidateFlow_WhenBypassedIncompatibleConnectionExists_ShouldReportPortTypeMismatch()
    {
        var source = new Operator("ImageSource", OperatorType.ImageAcquisition, 0, 0);
        source.AddOutputPort("Image", PortDataType.Image);

        var target = new Operator("RegionConsumer", OperatorType.RegionDilation, 120, 0);
        target.AddInputPort("Region", PortDataType.Region, isRequired: true);

        var flow = new OperatorFlow("InvalidStaticPortFlow");
        flow.AddOperator(source);
        flow.AddOperator(target);
        // Simulate JSON/API deserialization bypassing OperatorFlow.AddConnection.
        flow.Connections.Add(new OperatorConnection(
            source.Id,
            source.OutputPorts[0].Id,
            target.Id,
            target.InputPorts[0].Id));

        var service = CreateFlowExecutionService([]);
        var validation = service.ValidateFlow(flow);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle(err =>
            err.Contains("PORT_TYPE_MISMATCH", StringComparison.Ordinal) &&
            err.Contains("BinaryImageToRegion", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidateFlow_WhenAnyConnectedToRegion_ShouldRemainValid()
    {
        var source = new Operator("VariableRead", OperatorType.VariableRead, 0, 0);
        source.AddOutputPort("Value", PortDataType.Any);

        var target = new Operator("RegionConsumer", OperatorType.RegionDilation, 120, 0);
        target.AddInputPort("Region", PortDataType.Region, isRequired: true);

        var flow = new OperatorFlow("AnyWildcardFlow");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(
            source.Id,
            source.OutputPorts[0].Id,
            target.Id,
            target.InputPorts[0].Id));

        var service = CreateFlowExecutionService([]);
        var validation = service.ValidateFlow(flow);

        validation.IsValid.Should().BeTrue();
        validation.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteFlowAsync_WhenStaticPortTypesMismatchViaJson_ShouldFailTargetOperatorWithoutFallback(bool enableParallel)
    {
        var source = new Operator("ContourProducer", OperatorType.ContourDetection, 0, 0);
        source.AddOutputPort("Contours", PortDataType.Contour);

        var target = new Operator("IntConsumer", OperatorType.VariableWrite, 120, 0);
        target.AddInputPort("Count", PortDataType.Integer, isRequired: false);
        target.AddParameter(new Parameter(Guid.NewGuid(), "Count", "Count", string.Empty, "int", 99));

        var flow = new OperatorFlow("BypassedStaticMismatch");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.Connections.Add(new OperatorConnection(
            source.Id,
            source.OutputPorts[0].Id,
            target.Id,
            target.InputPorts[0].Id));

        var targetExecuted = false;
        var sourceExecutor = new StubOperatorExecutor(OperatorType.ContourDetection, (_, _) =>
            OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Contours"] = new List<Position> { new(1, 2), new(3, 4) }
            }));
        var targetExecutor = new StubOperatorExecutor(OperatorType.VariableWrite, (_, _) =>
        {
            targetExecuted = true;
            return OperatorExecutionOutput.Success();
        });

        var service = CreateFlowExecutionService([sourceExecutor, targetExecutor]);
        var result = await service.ExecuteFlowAsync(flow, enableParallel: enableParallel);

        result.IsSuccess.Should().BeFalse();
        targetExecuted.Should().BeFalse("incompatible port connections must never reach ExecuteCoreAsync or fall back to default parameters");
        var targetResult = result.OperatorResults.Single(r => r.OperatorId == target.Id);
        targetResult.IsSuccess.Should().BeFalse();
        targetResult.ErrorMessage.Should().Contain("PORT_TYPE_MISMATCH");
    }

    [Fact]
    public async Task ExecuteFlowDebugAsync_WhenAnyPortEmitsMismatchedRuntimePayload_ShouldFailTargetOperatorExplicitly()
    {
        var source = new Operator("AnySource", OperatorType.VariableRead, 0, 0);
        source.AddOutputPort("Value", PortDataType.Any);

        var target = new Operator("IntConsumer", OperatorType.VariableWrite, 120, 0);
        target.AddInputPort("Count", PortDataType.Integer, isRequired: false);
        target.AddParameter(new Parameter(Guid.NewGuid(), "Count", "Count", string.Empty, "int", 7));

        var flow = new OperatorFlow("AnyToIntMismatchDebug");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(
            source.Id,
            source.OutputPorts[0].Id,
            target.Id,
            target.InputPorts[0].Id));

        var targetExecuted = false;
        using var nonNumericPayload = new ImageWrapper(new byte[] { 1, 2, 3, 4 });
        var sourceExecutor = new StubOperatorExecutor(OperatorType.VariableRead, (_, _) =>
            OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["Value"] = nonNumericPayload.AddRef()
            }));
        var targetExecutor = new StubOperatorExecutor(OperatorType.VariableWrite, (_, _) =>
        {
            targetExecuted = true;
            return OperatorExecutionOutput.Success();
        });

        var service = CreateFlowExecutionService([sourceExecutor, targetExecutor]);
        var debugResult = await service.ExecuteFlowDebugAsync(flow, new DebugOptions { DebugSessionId = Guid.NewGuid() });

        debugResult.IsSuccess.Should().BeFalse();
        targetExecuted.Should().BeFalse();
        var targetDebugResult = debugResult.DebugOperatorResults.Single(r => r.OperatorId == target.Id);
        targetDebugResult.IsSuccess.Should().BeFalse();
        targetDebugResult.ErrorMessage.Should().Contain("PORT_RUNTIME_TYPE_MISMATCH");
    }

    [Fact]
    public async Task ExecuteFlowAsync_WhenAnyPortEmitsInvalidStringIntoFloatOrIntIntoRegion_ShouldFailTargetOperator()
    {
        // Case 1: Any ("not_a_number") -> Float
        var anyTextSource = new Operator("AnyText", OperatorType.VariableRead, 0, 0);
        anyTextSource.AddOutputPort("Value", PortDataType.Any);
        var floatTarget = new Operator("FloatTarget", OperatorType.VariableWrite, 120, 0);
        floatTarget.AddInputPort("Threshold", PortDataType.Float);

        var flow1 = new OperatorFlow("AnyStringToFloatMismatch");
        flow1.AddOperator(anyTextSource);
        flow1.AddOperator(floatTarget);
        flow1.AddConnection(new OperatorConnection(anyTextSource.Id, anyTextSource.OutputPorts[0].Id, floatTarget.Id, floatTarget.InputPorts[0].Id));

        var service1 = CreateFlowExecutionService([
            new StubOperatorExecutor(OperatorType.VariableRead, (_, _) =>
                OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Value"] = "not_a_number" })),
            new StubOperatorExecutor(OperatorType.VariableWrite, (_, _) => OperatorExecutionOutput.Success())
        ]);
        var res1 = await service1.ExecuteFlowAsync(flow1);
        res1.IsSuccess.Should().BeFalse();
        res1.OperatorResults.Single(r => r.OperatorId == floatTarget.Id).ErrorMessage.Should().Contain("PORT_RUNTIME_TYPE_MISMATCH");

        // Case 2: Any (123) -> Region
        var anyIntSource = new Operator("AnyInt", OperatorType.VariableRead, 0, 0);
        anyIntSource.AddOutputPort("Value", PortDataType.Any);
        var regionTarget = new Operator("RegionTarget", OperatorType.RegionDilation, 120, 0);
        regionTarget.AddInputPort("Region", PortDataType.Region);

        var flow2 = new OperatorFlow("AnyIntToRegionMismatch");
        flow2.AddOperator(anyIntSource);
        flow2.AddOperator(regionTarget);
        flow2.AddConnection(new OperatorConnection(anyIntSource.Id, anyIntSource.OutputPorts[0].Id, regionTarget.Id, regionTarget.InputPorts[0].Id));

        var service2 = CreateFlowExecutionService([
            new StubOperatorExecutor(OperatorType.VariableRead, (_, _) =>
                OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Value"] = 123 })),
            new StubOperatorExecutor(OperatorType.RegionDilation, (_, _) => OperatorExecutionOutput.Success())
        ]);
        var res2 = await service2.ExecuteFlowAsync(flow2);
        res2.IsSuccess.Should().BeFalse();
        res2.OperatorResults.Single(r => r.OperatorId == regionTarget.Id).ErrorMessage.Should().Contain("PORT_RUNTIME_TYPE_MISMATCH");
    }

    [Fact]
    public async Task ExecuteFlowAsync_WhenConditionalBranchAnyPortForwardsToTypedPort_ShouldValidateRuntimePayload()
    {
        var branch = new Operator("Branch", OperatorType.ConditionalBranch, 0, 0);
        branch.AddOutputPort("True", PortDataType.Any);
        var consumer = new Operator("IntConsumer", OperatorType.VariableWrite, 120, 0);
        consumer.AddInputPort("Count", PortDataType.Integer);

        var flow = new OperatorFlow("ConditionalBranchAnyToInt");
        flow.AddOperator(branch);
        flow.AddOperator(consumer);
        flow.AddConnection(new OperatorConnection(branch.Id, branch.OutputPorts[0].Id, consumer.Id, consumer.InputPorts[0].Id));

        int observedCount = 0;
        var validService = CreateFlowExecutionService([
            new StubOperatorExecutor(OperatorType.ConditionalBranch, (_, _) =>
                OperatorExecutionOutput.Success(new Dictionary<string, object> { ["True"] = 108, ["Result"] = true })),
            new InputReadingProbeOperator(OperatorType.VariableWrite, (probe, inputs) =>
            {
                probe.ReadInput(inputs, "Count", out observedCount).Should().BeTrue();
                return OperatorExecutionOutput.Success();
            })
        ]);

        var validResult = await validService.ExecuteFlowAsync(flow);
        validResult.IsSuccess.Should().BeTrue(validResult.ErrorMessage);
        observedCount.Should().Be(108);

        var targetExecutedOnMismatch = false;
        var invalidService = CreateFlowExecutionService([
            new StubOperatorExecutor(OperatorType.ConditionalBranch, (_, _) =>
                OperatorExecutionOutput.Success(new Dictionary<string, object> { ["True"] = "bad_int", ["Result"] = true })),
            new StubOperatorExecutor(OperatorType.VariableWrite, (_, _) =>
            {
                targetExecutedOnMismatch = true;
                return OperatorExecutionOutput.Success();
            })
        ]);

        var invalidResult = await invalidService.ExecuteFlowAsync(flow);
        invalidResult.IsSuccess.Should().BeFalse();
        targetExecutedOnMismatch.Should().BeFalse();
        invalidResult.OperatorResults.Single(r => r.OperatorId == consumer.Id).ErrorMessage.Should().Contain("PORT_RUNTIME_TYPE_MISMATCH");
    }

    [Fact]
    public async Task ExecuteFlowAsync_WhenAnyPortEmitsValidJsonAndTypedPayloads_ShouldBindAndConvertCleanly()
    {
        using var jsonDoc = JsonDocument.Parse("""{"count": 42, "flag": true, "ratio": 1.25}""");
        var countElem = jsonDoc.RootElement.GetProperty("count").Clone();
        var flagElem = jsonDoc.RootElement.GetProperty("flag").Clone();
        var ratioElem = jsonDoc.RootElement.GetProperty("ratio").Clone();

        var source = new Operator("AnyBundle", OperatorType.VariableRead, 0, 0);
        source.AddOutputPort("CountOut", PortDataType.Any);
        source.AddOutputPort("FlagOut", PortDataType.Any);
        source.AddOutputPort("RatioOut", PortDataType.Any);
        source.AddOutputPort("RegionOut", PortDataType.Any);

        var target = new Operator("TypedConsumer", OperatorType.VariableWrite, 120, 0);
        target.AddInputPort("Count", PortDataType.Integer);
        target.AddInputPort("Enabled", PortDataType.Boolean);
        target.AddInputPort("Ratio", PortDataType.Float);
        target.AddInputPort("Region", PortDataType.Region);

        var flow = new OperatorFlow("AnyValidPayloads");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(source.Id, source.OutputPorts[0].Id, target.Id, target.InputPorts[0].Id));
        flow.AddConnection(new OperatorConnection(source.Id, source.OutputPorts[1].Id, target.Id, target.InputPorts[1].Id));
        flow.AddConnection(new OperatorConnection(source.Id, source.OutputPorts[2].Id, target.Id, target.InputPorts[2].Id));
        flow.AddConnection(new OperatorConnection(source.Id, source.OutputPorts[3].Id, target.Id, target.InputPorts[3].Id));

        var expectedRegion = new Region([new RunLength(2, 4, 10)]);
        int observedCount = 0;
        bool observedEnabled = false;
        double observedRatio = 0;
        Region? observedRegion = null;

        var sourceExec = new StubOperatorExecutor(OperatorType.VariableRead, (_, _) =>
            OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                ["CountOut"] = countElem,
                ["FlagOut"] = flagElem,
                ["RatioOut"] = ratioElem,
                ["RegionOut"] = expectedRegion
            }));

        var targetExec = new InputReadingProbeOperator(OperatorType.VariableWrite, (probe, inputs) =>
        {
            probe.ReadInput(inputs, "Count", out observedCount).Should().BeTrue();
            probe.ReadInput(inputs, "Enabled", out observedEnabled).Should().BeTrue();
            probe.ReadInput(inputs, "Ratio", out observedRatio).Should().BeTrue();
            probe.ReadInput(inputs, "Region", out observedRegion).Should().BeTrue();
            return OperatorExecutionOutput.Success();
        });

        var service = CreateFlowExecutionService([sourceExec, targetExec]);
        var result = await service.ExecuteFlowAsync(flow);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        observedCount.Should().Be(42);
        observedEnabled.Should().BeTrue();
        observedRatio.Should().BeApproximately(1.25, 1e-6);
        observedRegion.Should().BeSameAs(expectedRegion);
    }

    [Fact]
    public void PortRuntimeValueValidator_ShouldValidateStructuredAndPrimitiveTargetsAccurately()
    {
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Integer, 16.0, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Integer, 16.5, out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Float, "3.14", out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Float, double.NaN, out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Boolean, "true", out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Boolean, 1, out _).Should().BeFalse();

        using var byteImg = new ImageWrapper(new byte[] { 10, 20 });
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Image, byteImg, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Image, new byte[] { 1, 2 }, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Image, 42, out _).Should().BeFalse();

        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.CircleData, new CircleData(10, 20, 5), out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(
            PortDataType.CircleData,
            new Dictionary<string, object> { ["CenterX"] = 10.0, ["CenterY"] = 20.0, ["Radius"] = 5.0 },
            out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.CircleData, "not_a_circle", out _).Should().BeFalse();

        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.LineData, new LineData(0, 0, 10, 10), out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(
            PortDataType.LineData,
            new Dictionary<string, object> { ["X1"] = 0, ["Y1"] = 0, ["X2"] = 5, ["Y2"] = 5 },
            out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.LineData, 99, out _).Should().BeFalse();

        var detList = new DetectionList([new ClearVision.Product.Core.ValueObjects.DetectionResult("bolt", 0.9f, 1, 2, 10, 12)]);
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.DetectionList, detList, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.DetectionList, "invalid_detections", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("BGRA2BGR", 4, "BGRA2BGR")]
    [InlineData("rgba2bgr", 4, "RGBA2BGR")]
    [InlineData("  BGRA2GRAY  ", 4, "BGRA2GRAY")]
    [InlineData("rgba2gray", 4, "RGBA2GRAY")]
    [InlineData("BGR2BGRA", 3, "BGR2BGRA")]
    [InlineData("bgr2lab", 3, "BGR2Lab")]
    [InlineData("LAB2BGR", 3, "Lab2BGR")]
    [InlineData("gray2bgr", 1, "GRAY2BGR")]
    public void ColorConversionOperator_ShouldResolveFourChannelAndCaseInsensitiveCodes(
        string inputCode,
        int expectedSourceChannels,
        string expectedCanonicalCode)
    {
        var sut = new ColorConversionOperator(Substitute.For<ILogger<ColorConversionOperator>>());
        ColorConversionOperator.TryResolveConversionSpec(inputCode, out _, out var reqChannels, out var canonical)
            .Should().BeTrue();
        reqChannels.Should().Be(expectedSourceChannels);
        canonical.Should().Be(expectedCanonicalCode);

        var op = new Operator("ColorConvert", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", inputCode));
        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ColorConversionOperator_WithUnknownConversionCode_ShouldFailExplicitlyWithoutSilentFallback()
    {
        var sut = new ColorConversionOperator(Substitute.For<ILogger<ColorConversionOperator>>());
        ColorConversionOperator.TryResolveConversionSpec("UNKNOWN2FOO", out _, out _, out _).Should().BeFalse();

        var op = new Operator("ColorConvert", OperatorType.ColorConversion, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ConversionCode", "ConversionCode", string.Empty, "enum", "UNKNOWN2FOO"));
        sut.ValidateParameters(op).IsValid.Should().BeFalse();

        var executeCore = typeof(ColorConversionOperator).GetMethod(
            "ExecuteCoreAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var dummyImage = new ImageWrapper(new byte[] { 1, 2, 3 });
        var task = (Task<OperatorExecutionOutput>)executeCore.Invoke(
            sut,
            [op, new Dictionary<string, object> { ["Image"] = dummyImage }, CancellationToken.None])!;
        var execResult = await task;
        execResult.IsSuccess.Should().BeFalse();
        execResult.ErrorMessage.Should().Contain("UNKNOWN2FOO");

        var paramAttr = typeof(ColorConversionOperator)
            .GetCustomAttributes(typeof(OperatorParamAttribute), inherit: false)
            .Cast<OperatorParamAttribute>()
            .Single(a => a.Name == "ConversionCode");
        paramAttr.Options.Should().NotBeNull();
        var optionValues = paramAttr.Options!.Select(o => o.Split('|')[0]).ToArray();
        optionValues.Should().Contain(["BGRA2BGR", "RGBA2BGR", "BGRA2GRAY", "RGBA2GRAY", "BGR2BGRA", "BGR2Lab", "Lab2BGR"]);
    }

    [Fact]
    public async Task PortRuntimeValueValidator_ShouldAcceptPointPocosAndArcCaliperPointList_WhileRejectingRectanglesAndNaN()
    {
        var arcPoints = new List<ArcCaliperPoint>
        {
            new() { X = 12.5, Y = 24.25, Angle = 15.0, Radius = 20.0, Contrast = 80.0 },
            new() { X = 30.0, Y = 40.5, Angle = 45.0, Radius = 20.0, Contrast = 90.0 }
        };
        var devernayPoints = new List<DevernayEdgePoint>
        {
            new(5.25, 6.75, 0.6, 0.8, 12.0, 0)
        };
        var subpixelPoints = new List<SubpixelEdgePoint>
        {
            new() { X = 1.5, Y = 2.5, NormalX = 1.0, NormalY = 0.0, Strength = 50.0 }
        };
        var geoPoints = new List<GeoPoint2D> { new(3.0, 4.0) };
        var customPoints = new List<CustomPointPoco> { new(10.0, 20.0) };

        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, arcPoints[0], out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.PointList, arcPoints, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.PointList, devernayPoints, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.PointList, subpixelPoints, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.PointList, geoPoints, out _).Should().BeTrue();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.PointList, customPoints, out _).Should().BeTrue();

        // Non-finite coordinates and non-point shapes (rect / detection / circle) must stay rejected.
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, new ArcCaliperPoint { X = double.NaN, Y = 1.0 }, out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, new CustomPointPoco(double.PositiveInfinity, 2.0), out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, new RegionOfInterest("roi", 1, 2, 10, 20), out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, new ClearVision.Product.Core.ValueObjects.DetectionResult("bolt", 0.9f, 1, 2, 10, 20), out _).Should().BeFalse();
        PortRuntimeValueValidator.IsRuntimeValueCompatible(PortDataType.Point, new CustomBoxPoco(1, 2, 10, 20), out _).Should().BeFalse();

        // End-to-end flow binding: ArcCaliper.Points(Any) -> GeometricFitting.Points(PointList)
        var source = new Operator("ArcCaliper", OperatorType.ArcCaliper, 0, 0);
        source.AddOutputPort("Points", PortDataType.Any);

        var target = new Operator("GeometricFitting", OperatorType.GeometricFitting, 120, 0);
        target.AddInputPort("Points", PortDataType.PointList);

        var flow = new OperatorFlow("ArcCaliperToGeometricFitting");
        flow.AddOperator(source);
        flow.AddOperator(target);
        flow.AddConnection(new OperatorConnection(source.Id, source.OutputPorts[0].Id, target.Id, target.InputPorts[0].Id));

        List<ArcCaliperPoint>? received = null;
        var service = CreateFlowExecutionService([
            new StubOperatorExecutor(OperatorType.ArcCaliper, (_, _) =>
                OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Points"] = arcPoints })),
            new StubOperatorExecutor(OperatorType.GeometricFitting, (_, inputs) =>
            {
                received = inputs?["Points"] as List<ArcCaliperPoint>;
                return OperatorExecutionOutput.Success();
            })
        ]);

        var result = await service.ExecuteFlowAsync(flow);
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        received.Should().NotBeNull();
        received!.Count.Should().Be(2);
    }

    private sealed record CustomPointPoco(double X, double Y);

    private sealed record CustomBoxPoco(double X, double Y, double Width, double Height);

    private static FlowExecutionService CreateFlowExecutionService(IEnumerable<IOperatorExecutor> executors)
    {
        return new FlowExecutionService(
            executors,
            Substitute.For<ILogger<FlowExecutionService>>(),
            Substitute.For<IVariableContext>());
    }

    private sealed class StubOperatorExecutor : IOperatorExecutor
    {
        private readonly Func<Operator, Dictionary<string, object>?, OperatorExecutionOutput> _handler;

        public StubOperatorExecutor(
            OperatorType operatorType,
            Func<Operator, Dictionary<string, object>?, OperatorExecutionOutput> handler)
        {
            OperatorType = operatorType;
            _handler = handler;
        }

        public OperatorType OperatorType { get; }

        public Task<OperatorExecutionOutput> ExecuteAsync(
            Operator @operator,
            Dictionary<string, object>? inputs = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_handler(@operator, inputs));

        public ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    private sealed class InputReadingProbeOperator : OperatorBase
    {
        private readonly Func<InputReadingProbeOperator, Dictionary<string, object>?, OperatorExecutionOutput> _handler;

        public InputReadingProbeOperator(
            OperatorType operatorType,
            Func<InputReadingProbeOperator, Dictionary<string, object>?, OperatorExecutionOutput> handler)
            : base(Substitute.For<ILogger>())
        {
            OperatorType = operatorType;
            _handler = handler;
        }

        public override OperatorType OperatorType { get; }

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();

        public bool ReadInput<T>(Dictionary<string, object>? inputs, string key, out T? value) =>
            TryGetInputValue(inputs, key, out value);

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken) =>
            Task.FromResult(_handler(this, inputs));
    }
}
