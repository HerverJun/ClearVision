using System.Collections;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Observation;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using OpenCvSharp;
using static ClearVision.Product.Desktop.Tests.ExecutionObservationProjectorTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class ExecutionObservationCalibrationAndCaliperTests
{
    [Fact]
    public void CreatePreviewObservation_ShouldProjectCaliperFitV2SuccessVisualScene()
    {
        var edgePortId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        var inlierPortId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
        var circlePortId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
        var targetOperator = CreateCaliperFitV2Operator();
        var edgePoints = Enumerable.Range(0, 8)
            .Select(index => CreateCaliperPoint(index, 100, 90, 30))
            .ToArray();
        var result = new CircleCaliperFitV2Result
        {
            Success = true,
            CenterX = 100,
            CenterY = 90,
            Radius = 30,
            EdgePoints = edgePoints,
            InlierPoints = edgePoints.Take(6).ToArray(),
            OutlierPoints = edgePoints.Skip(6).Take(1).ToArray(),
            CoverageRatio = 0.82,
            ResidualRmse = 0.41,
            ResidualMax = 0.9,
            CollectedPointCount = edgePoints.Length
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 240,
                ["Height"] = 180,
                ["Circle"] = new CircleData(100, 90, 30),
                ["CaliperFitV2Result"] = result,
                ["EdgePoints"] = edgePoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["InlierPoints"] = result.InlierPoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["OutlierPoints"] = result.OutlierPoints.Select(point => new Position(point.X, point.Y)).ToList()
            },
            [
                new ExecutionObservationOutputPortV1 { Id = edgePortId, Name = "EdgePoints" },
                new ExecutionObservationOutputPortV1 { Id = inlierPortId, Name = "InlierPoints" },
                new ExecutionObservationOutputPortV1 { Id = circlePortId, Name = "Circle" }
            ],
            targetOperator);

        var scene = observation.VisualScene!;
        scene.Primitives.Should().Contain(primitive => primitive.PrimitiveId.StartsWith("circle-search-region:min:", StringComparison.Ordinal));
        scene.Primitives.Should().Contain(primitive => primitive.PrimitiveId.StartsWith("circle-search-nominal:", StringComparison.Ordinal));
        scene.Primitives.Should().Contain(primitive => primitive.Layer == "circle-search-calipers" && primitive.Kind == "polyline");
        var fit = scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId.StartsWith("circle-search-fit:", StringComparison.Ordinal)).Subject;
        fit.OutputPortId.Should().Be(circlePortId);
        fit.ResultPath.Should().Be("$");
        fit.Selectable.Should().BeTrue();

        var accepted = scene.Primitives.Single(primitive => primitive.Layer == "circle-search-accepted" && primitive.ResultPath == "$[0]");
        accepted.OutputPortId.Should().Be(inlierPortId);
        accepted.ResultPathVersion.Should().Be(1);
        accepted.ResultPath.Should().Be("$[0]");
        accepted.Selectable.Should().BeTrue();
        scene.Diagnostics.Should().NotContain(item => item.Code == "visual-scene-circle-output-missing");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldUseLegacyCircleSceneWhenCircleSearchV2FeatureIsOff()
    {
        var targetOperator = CreateCaliperFitV2Operator();
        var result = new CircleCaliperFitV2Result
        {
            Success = true,
            CenterX = 100,
            CenterY = 90,
            Radius = 30,
            EdgePoints = [CreateCaliperPoint(0, 100, 90, 30)]
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Circle"] = new CircleData(100, 90, 30),
                ["CaliperFitV2Result"] = result
            },
            targetOperator: targetOperator,
            featureFlags: new Dictionary<string, bool>
            {
                ["Studio:CircleSearchV2ToolEnabled"] = false
            });

        var scene = observation.VisualScene!;
        scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "circle:primary");
        scene.Primitives.Should().NotContain(primitive => primitive.PrimitiveId.StartsWith("circle-search-", StringComparison.Ordinal));
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectCaliperFitV2FailureEvidenceWithoutFitCircle()
    {
        var targetOperator = CreateCaliperFitV2Operator();
        var edgePoints = Enumerable.Range(0, 6)
            .Select(index => CreateCaliperPoint(index, 100, 90, 30))
            .ToArray();
        var result = new CircleCaliperFitV2Result
        {
            Success = false,
            FailureCode = CircleCaliperFitV2FailureCode.InsufficientCoverage,
            FailureMessage = "coverage too low",
            EdgePoints = edgePoints,
            InlierPoints = edgePoints.Take(3).ToArray(),
            OutlierPoints = edgePoints.Skip(3).Take(2).ToArray(),
            CoverageRatio = 0.2,
            CollectedPointCount = edgePoints.Length
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 240,
                ["Height"] = 180,
                ["CaliperFitV2Result"] = result,
                ["EdgePoints"] = edgePoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["InlierPoints"] = result.InlierPoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["OutlierPoints"] = result.OutlierPoints.Select(point => new Position(point.X, point.Y)).ToList()
            },
            targetOperator: targetOperator);

        var scene = observation.VisualScene!;
        scene.Primitives.Should().Contain(primitive => primitive.Layer == "circle-search-region");
        scene.Primitives.Should().Contain(primitive => primitive.Layer == "circle-search-candidates");
        scene.Primitives.Should().Contain(primitive => primitive.Layer == "circle-search-accepted");
        scene.Primitives.Should().Contain(primitive => primitive.Layer == "circle-search-rejected");
        scene.Primitives.Should().NotContain(primitive => primitive.PrimitiveId.StartsWith("circle-search-fit:", StringComparison.Ordinal));
        scene.Primitives.Should().Contain(primitive =>
            primitive.Layer == "circle-search-quality" &&
            primitive.Geometry.Text!.Contains("InsufficientCoverage", StringComparison.Ordinal));
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectBoundedCaliperFitV2SummaryInsteadOfRawTypedResult()
    {
        var targetOperator = CreateCaliperFitV2Operator();
        var edgePoints = Enumerable.Range(0, 8)
            .Select(index => CreateCaliperPoint(index, 100, 90, 30))
            .ToArray();
        var result = new CircleCaliperFitV2Result
        {
            Success = true,
            CenterX = 100,
            CenterY = 90,
            Radius = 30,
            EdgePoints = edgePoints,
            InlierPoints = edgePoints.Take(6).ToArray(),
            OutlierPoints = edgePoints.Skip(6).Take(1).ToArray(),
            CoverageRatio = 0.82,
            AngularCoverageDegrees = 270,
            ResidualRmse = 0.41,
            ResidualMax = 0.9,
            CollectedPointCount = edgePoints.Length,
            ValidCaliperCount = 6,
            RejectedCaliperCount = 2,
            ResolvedPolarity = CircleCaliperFitV2EdgePolarity.LightToDark,
            Confidence = 0.72,
            UncertaintyPx = 0.44,
            Diagnostics =
            [
                new CircleCaliperFitV2Diagnostic("fit.residualRmse", "Final residual RMSE.", 0.41)
            ],
            ProfileEvidence =
            [
                new CircleCaliperFitV2ProfileEvidence(
                    CircleCaliperFitV2ProfileEvidence.ContractVersionValue,
                    0,
                    0,
                    80,
                    90,
                    120,
                    90,
                    129,
                    3,
                    4,
                    64,
                    18,
                    "LightToDark",
                    [1.0, 2.0, 3.0])
            ]
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 240,
                ["Height"] = 180,
                ["CaliperFitV2Result"] = result
            },
            targetOperator: targetOperator);

        var summary = observation.Detail.Children.Should().ContainSingle(child => child.Name == "CaliperFitV2Result").Subject;
        summary.Kind.Should().Be("caliperFitV2Summary");
        summary.Truncated.Should().BeTrue();
        summary.Children.Select(child => child.Name).Should().Contain(new[]
        {
            "Success",
            "FailureCode",
            "Circle",
            "PointCount",
            "CoverageRatio",
            "ResidualRmse",
            "Polarity",
            "Confidence",
            "UncertaintyPx",
            "ProfileEvidenceCount",
            "Diagnostics"
        });
        summary.Children.Select(child => child.Name).Should().NotContain(new[] { "EdgePoints", "InlierPoints", "OutlierPoints" });
    }

    [Fact]
    public void CreatePreviewObservation_ShouldDownsampleCaliperFitV2SceneWithinPrimitiveBudget()
    {
        var edgePortId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        var targetOperator = CreateCaliperFitV2Operator(caliperCount: 720);
        var edgePoints = Enumerable.Range(0, 720)
            .Select(index => CreateCaliperPoint(index, 100, 90, 30))
            .ToArray();
        var result = new CircleCaliperFitV2Result
        {
            Success = false,
            FailureCode = CircleCaliperFitV2FailureCode.InsufficientCoverage,
            EdgePoints = edgePoints,
            InlierPoints = edgePoints.Take(220).ToArray(),
            OutlierPoints = edgePoints.Skip(220).Take(140).ToArray(),
            CollectedPointCount = edgePoints.Length
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 240,
                ["Height"] = 180,
                ["CaliperFitV2Result"] = result,
                ["EdgePoints"] = edgePoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["InlierPoints"] = result.InlierPoints.Select(point => new Position(point.X, point.Y)).ToList(),
                ["OutlierPoints"] = result.OutlierPoints.Select(point => new Position(point.X, point.Y)).ToList()
            },
            [
                new ExecutionObservationOutputPortV1 { Id = edgePortId, Name = "EdgePoints" }
            ],
            targetOperator: targetOperator);

        var scene = observation.VisualScene!;
        scene.Primitives.Should().HaveCountLessThanOrEqualTo(ExecutionVisualSceneProjector.MaxPrimitives);
        scene.Primitives.Count(primitive => primitive.Layer == "circle-search-calipers").Should().BeLessThanOrEqualTo(48);
        var candidatePrimitives = scene.Primitives
            .Where(primitive => primitive.Layer == "circle-search-candidates")
            .ToArray();
        var candidateCaliperIndexes = candidatePrimitives
            .Select(primitive => int.Parse(primitive.PrimitiveId.Split(':').Last(), CultureInfo.InvariantCulture))
            .ToArray();
        candidateCaliperIndexes.Should().Contain(0);
        candidateCaliperIndexes.Max().Should().BeGreaterThan(650);
        candidateCaliperIndexes.Should().Contain(index => index > 80);
        var highCandidate = candidatePrimitives
            .OrderByDescending(primitive => int.Parse(primitive.PrimitiveId.Split(':').Last(), CultureInfo.InvariantCulture))
            .First();
        highCandidate.ResultPath.Should().Be($"$[{candidateCaliperIndexes.Max().ToString(CultureInfo.InvariantCulture)}]");
        scene.Truncated.Should().BeTrue();
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-circle-calipers-truncated");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectPixelToWorldPointsOnWorldNeutralPlane()
    {
        var targetOperator = CreateOperator(OperatorType.PixelToWorldTransform, []);
        var transformedPortId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var outputPorts = new[]
        {
            new ExecutionObservationOutputPortV1
            {
                Id = transformedPortId,
                Name = "TransformedPoints"
            }
        };
        var worldPoints = new List<Point3d>
        {
            new(-12.5, 4.0, 0),
            new(25.0, -8.0, 0)
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 320,
                ["Height"] = 240,
                ["TransformedPoints"] = worldPoints,
                ["TransformResult"] = new Dictionary<string, object>
                {
                    ["TransformMode"] = "PixelToWorld",
                    ["InputFrame"] = "roi.local.depth2",
                    ["CalibrationSourceFrame"] = "image.full",
                    ["CalibrationTargetFrame"] = "world.2d",
                    ["OutputFrame"] = "world.2d",
                    ["OutputUnit"] = "mm",
                    ["BundleId"] = "bundle-world",
                    ["Diagnostics"] = new List<string> { "Compatibility frame mapping: 'image' -> 'image.full' (ImageFull, px)." }
                }
            },
            outputPorts,
            targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.CoordinateSpace.Should().Be("world.2d.neutral-plane");
        scene.FrameId.Should().Be("world.2d");
        scene.FrameKind.Should().Be("World2D");
        scene.Unit.Should().Be("mm");
        scene.ImageWidth.Should().Be(512);
        scene.ImageHeight.Should().Be(512);
        scene.WorldMinX.Should().Be(-12.5);
        scene.WorldMaxX.Should().Be(25.0);
        scene.WorldMinY.Should().Be(-8.0);
        scene.WorldMaxY.Should().Be(4.0);
        scene.Diagnostics.Should().Contain(item =>
            item.Code == "visual-scene-pixel-to-world-world2d" &&
            item.Message.Contains("BundleId=bundle-world", StringComparison.Ordinal));
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-frame-compatibility");

        var first = scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "pixel-to-world:world-point:0").Subject;
        first.Selectable.Should().BeTrue();
        first.OutputPortId.Should().Be(transformedPortId);
        first.ResultPathVersion.Should().Be(1);
        first.ResultPath.Should().Be("$[0]");
        first.FrameId.Should().Be("world.2d");
        first.Unit.Should().Be("mm");
        first.Geometry.WorldX.Should().Be(-12.5);
        first.Geometry.WorldY.Should().Be(4.0);
        first.Geometry.X.Should().BeGreaterThanOrEqualTo(0);
        first.Geometry.Y.Should().BeGreaterThanOrEqualTo(0);
        first.Geometry.X.Should().BeLessThanOrEqualTo(512);
        first.Geometry.Y.Should().BeLessThanOrEqualTo(512);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectWorldToPixelPointsInImageCoordinateSpace()
    {
        var targetOperator = CreateOperator(OperatorType.PixelToWorldTransform, []);
        var transformedPortId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var outputPorts = new[]
        {
            new ExecutionObservationOutputPortV1
            {
                Id = transformedPortId,
                Name = "TransformedPoints"
            }
        };
        var pixelPoints = new List<Position> { new(42.0, 17.0) };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 320,
                ["Height"] = 240,
                ["TransformedPoints"] = pixelPoints,
                ["TransformResult"] = new Dictionary<string, object>
                {
                    ["TransformMode"] = "WorldToPixel",
                    ["InputFrame"] = "world.2d",
                    ["CalibrationSourceFrame"] = "image.full",
                    ["CalibrationTargetFrame"] = "world.2d",
                    ["OutputFrame"] = "image.full",
                    ["OutputUnit"] = "px",
                    ["BundleId"] = "bundle-world-to-pixel"
                }
            },
            outputPorts,
            targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.CoordinateSpace.Should().Be("image.pixel");
        scene.ImageWidth.Should().Be(320);
        scene.ImageHeight.Should().Be(240);
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-pixel-to-world-image-frame");
        var primitive = scene.Primitives.Should().ContainSingle().Subject;
        primitive.OutputPortId.Should().Be(transformedPortId);
        primitive.ResultPath.Should().Be("$[0]");
        primitive.FrameId.Should().Be("image.full");
        primitive.Unit.Should().Be("px");
        primitive.Geometry.X.Should().Be(42.0);
        primitive.Geometry.Y.Should().Be(17.0);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectCommonFiniteCollectionsWithStructuredCounts()
    {
        var readOnly = new StableReadOnlyCollection<int>([1, 2, 3, 4, 5]);
        var values = new Dictionary<string, object>
        {
            ["List"] = new List<int> { 1, 2, 3, 4, 5 },
            ["Array"] = new[] { 1, 2, 3, 4, 5 },
            ["IList"] = new ArrayList { 1, 2, 3, 4, 5 },
            ["ReadOnly"] = readOnly,
            ["Long"] = Enumerable.Range(0, 120).ToArray()
        };

        var observation = CreateObservation(values);

        foreach (var name in new[] { "List", "Array", "IList", "ReadOnly" })
        {
            var node = FindNode(observation.Detail, name)!;
            node.SemanticKind.Should().Be("collection");
            node.VisibleItemCount.Should().Be(5);
            node.TotalItemCount.Should().Be(5);
            node.Children.Should().HaveCount(5);
        }

        var longNode = FindNode(observation.Detail, "Long")!;
        longNode.VisibleItemCount.Should().Be(ExecutionObservationProjector.MaxCollectionItems);
        longNode.TotalItemCount.Should().Be(120);
        longNode.Truncated.Should().BeTrue();
        readOnly.MoveNextCount.Should().Be(5);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldPreferDeclaredPortSemanticsWithoutOutputNameHeuristics()
    {
        var blobPort = Guid.NewGuid();
        var featuresPort = Guid.NewGuid();
        var pointsPort = Guid.NewGuid();
        var detectionsPort = Guid.NewGuid();
        var pointPort = Guid.NewGuid();
        var rectanglePort = Guid.NewGuid();
        var regionPort = Guid.NewGuid();
        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["BusinessA"] = Enumerable.Range(0, 5).Select(index => new Dictionary<string, object> { ["Id"] = index }).ToList(),
                ["BusinessB"] = new List<Dictionary<string, object>>(),
                ["BusinessC"] = Enumerable.Range(0, 5).Select(index => new Position(index, index + 1)).ToList(),
                ["BusinessD"] = new DetectionList(Enumerable.Range(0, 5)
                    .Select(index => new DetectionResult($"d{index}", 0.9f, index, index, 2, 3))
                    .ToList()),
                ["GeometryA"] = new Position(12.5, 7.25),
                ["GeometryB"] = new Dictionary<string, object> { ["X"] = 1, ["Y"] = 2, ["Width"] = 30, ["Height"] = 40 },
                ["GeometryC"] = new ClearVision.Product.Core.ValueObjects.Region([
                    new RunLength(2, 3, 7),
                    new RunLength(3, 3, 7)
                ])
            },
            [
                new ExecutionObservationOutputPortV1 { Id = blobPort, Name = "BusinessA", DataType = PortDataType.BlobList },
                new ExecutionObservationOutputPortV1 { Id = featuresPort, Name = "BusinessB", DataType = PortDataType.BlobFeatureList },
                new ExecutionObservationOutputPortV1 { Id = pointsPort, Name = "BusinessC", DataType = PortDataType.PointList },
                new ExecutionObservationOutputPortV1 { Id = detectionsPort, Name = "BusinessD", DataType = PortDataType.DetectionList },
                new ExecutionObservationOutputPortV1 { Id = pointPort, Name = "GeometryA", DataType = PortDataType.Point },
                new ExecutionObservationOutputPortV1 { Id = rectanglePort, Name = "GeometryB", DataType = PortDataType.Rectangle },
                new ExecutionObservationOutputPortV1 { Id = regionPort, Name = "GeometryC", DataType = PortDataType.Region }
            ]);

        FindNode(observation.Detail, "BusinessA")!.Should().Match<ExecutionObservationDetailNodeV1>(node =>
            node.SemanticKind == "blob-list" && node.TotalItemCount == 5 && node.DeclaredPortDataType == "BlobList");
        FindNode(observation.Detail, "BusinessB")!.Should().Match<ExecutionObservationDetailNodeV1>(node =>
            node.SemanticKind == "blob-feature-list" && node.TotalItemCount == 0);
        FindNode(observation.Detail, "BusinessC")!.Should().Match<ExecutionObservationDetailNodeV1>(node =>
            node.SemanticKind == "collection" && node.TotalItemCount == 5);
        FindNode(observation.Detail, "BusinessD")!.Should().Match<ExecutionObservationDetailNodeV1>(node =>
            node.SemanticKind == "detection-list" && node.TotalItemCount == 5 && node.Children.Count == 2);
        FindNode(observation.Detail, "GeometryA")!.DisplayValue.Should().Be("(12.5, 7.25)");
        FindNode(observation.Detail, "GeometryB")!.DisplayValue.Should().Be("1, 2, 30 x 40");
        FindNode(observation.Detail, "GeometryC")!.Should().Match<ExecutionObservationDetailNodeV1>(node =>
            node.Kind == "region" && node.SemanticKind == "geometry" && node.DisplayValue!.Contains("Area 10"));
    }

}
