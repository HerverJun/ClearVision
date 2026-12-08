using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Observation;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using static ClearVision.Product.Desktop.Tests.ExecutionObservationProjectorTestHelpers;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class ExecutionObservationVisualSceneTests
{
    [Fact]
    public void CreatePreviewObservation_ShouldProjectRoiRectangleVisualSceneFromParameters()
    {
        var targetOperator = CreateOperator(OperatorType.RoiManager, [
            new Parameter(Guid.NewGuid(), "Shape", "Shape", string.Empty, "enum", "Rectangle"),
            new Parameter(Guid.NewGuid(), "X", "X", string.Empty, "int", 12),
            new Parameter(Guid.NewGuid(), "Y", "Y", string.Empty, "int", 14),
            new Parameter(Guid.NewGuid(), "Width", "Width", string.Empty, "int", 80),
            new Parameter(Guid.NewGuid(), "Height", "Height", string.Empty, "int", 40)
        ]);

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 640,
                ["Height"] = 480
            },
            targetOperator: targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.SchemaVersion.Should().Be("visual-scene.v1");
        scene.CoordinateSpace.Should().Be("image.pixel");
        scene.ImageWidth.Should().Be(640);
        scene.ImageHeight.Should().Be(480);
        scene.Primitives.Should().ContainSingle().Which.Should().Match<ExecutionVisualScenePrimitiveV1>(primitive =>
            primitive.Kind == "rectangle" &&
            primitive.Layer == "roi" &&
            primitive.Selectable == false &&
            primitive.Geometry.X == 12 &&
            primitive.Geometry.Y == 14 &&
            primitive.Geometry.Width == 80 &&
            primitive.Geometry.Height == 40 &&
            primitive.ResultPath == null);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectRoiCropSpatialContextBackToFullImage()
    {
        var localFrame = new FrameRefV1(
            "roi.local.test.image",
            SpatialFrameKindV1.RoiLocal,
            SpatialUnitV1.Pixel,
            "image.full");
        var spatialContext = new SpatialContextV1(
            localFrame,
            [
                SpatialTransform2DV1.Identity(FrameRefV1.ImageFull()),
                new SpatialTransform2DV1(
                    localFrame,
                    FrameRefV1.ImageFull(),
                    [
                        [1, 0, 5],
                        [0, 1, 6],
                        [0, 0, 1]
                    ])
            ]);
        var targetOperator = CreateOperator(OperatorType.RoiManager, [
            new Parameter(Guid.NewGuid(), "Shape", "Shape", string.Empty, "enum", "Circle"),
            new Parameter(Guid.NewGuid(), "Operation", "Operation", string.Empty, "enum", "Crop"),
            new Parameter(Guid.NewGuid(), "CenterX", "CenterX", string.Empty, "int", 7),
            new Parameter(Guid.NewGuid(), "CenterY", "CenterY", string.Empty, "int", 8),
            new Parameter(Guid.NewGuid(), "Radius", "Radius", string.Empty, "int", 2)
        ]);

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 4,
                ["Height"] = 3,
                ["ParentWidth"] = 20,
                ["ParentHeight"] = 18,
                [RoiManagerOperator.SpatialContextOutputKey] = JsonSerializer.SerializeToElement(spatialContext, CamelCaseJson)
            },
            targetOperator: targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.ImageWidth.Should().Be(20);
        scene.ImageHeight.Should().Be(18);
        scene.Diagnostics.Should().BeEmpty();
        var circle = scene.Primitives.Should().ContainSingle(primitive => primitive.Kind == "circle").Subject;
        circle.PrimitiveId.Should().Be($"roi:circle:{targetOperator.Id:D}");
        circle.Geometry.CenterX.Should().Be(7);
        circle.Geometry.CenterY.Should().Be(8);
        circle.Geometry.Radius.Should().Be(2);
        circle.Selectable.Should().BeFalse();
        var bounds = scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == $"roi:crop-bounds:{targetOperator.Id:D}").Subject;
        bounds.Kind.Should().Be("rectangle");
        bounds.Label.Should().Be("Crop Bounds");
        bounds.Geometry.X.Should().Be(5);
        bounds.Geometry.Y.Should().Be(6);
        bounds.Geometry.Width.Should().Be(4);
        bounds.Geometry.Height.Should().Be(3);
        bounds.Selectable.Should().BeFalse();
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectPrimaryCircleWithoutMisusingRadiusMapping()
    {
        var radiusPortId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Center"] = new Position(50, 60),
                ["Radius"] = 12.5d,
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = radiusPortId, Name = "Radius" }
            ],
            targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        var circle = scene.Primitives.Should().ContainSingle(primitive => primitive.Kind == "circle").Subject;
        circle.PrimitiveId.Should().Be("circle:primary");
        circle.Geometry.CenterX.Should().Be(50);
        circle.Geometry.CenterY.Should().Be(60);
        circle.Geometry.Radius.Should().Be(12.5d);
        circle.OutputPortId.Should().BeNull();
        circle.ResultPathVersion.Should().BeNull();
        circle.ResultPath.Should().BeNull();
        circle.Selectable.Should().BeFalse();
        FindNode(observation.Detail, "Radius")!.OutputPortId.Should().Be(radiusPortId);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldMapCircleDataListItemsToCanonicalIndexPaths()
    {
        var circlesPortId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var circles = new List<CircleData>
        {
            new(10, 20, 5),
            new(30, 40, 7)
        };
        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["CircleDataList"] = circles,
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlesPortId, Name = "CircleDataList" }
            ],
            targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        var first = scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "circle:data-list:0").Subject;
        first.OutputPortId.Should().Be(circlesPortId);
        first.ResultPathVersion.Should().Be(1);
        first.ResultPath.Should().Be("$[0]");
        first.Selectable.Should().BeTrue();
        var second = scene.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "circle:data-list:1").Subject;
        second.ResultPath.Should().Be("$[1]");
        second.Selectable.Should().BeTrue();

        var listNode = FindNode(observation.Detail, "CircleDataList")!;
        listNode.Locatable.Should().BeTrue();
        listNode.Addressable.Should().BeFalse();
        listNode.BindableVariableTypes.Should().BeNull();
        listNode.OutputPortId.Should().Be(circlesPortId);
        listNode.ResultPathVersion.Should().Be(1);
        listNode.ResultPath.Should().Be("$");

        var firstItemNode = FindNode(observation.Detail, "0")!;
        firstItemNode.Locatable.Should().BeTrue();
        firstItemNode.Addressable.Should().BeFalse();
        firstItemNode.BindableVariableTypes.Should().BeNull();
        firstItemNode.OutputPortId.Should().Be(circlesPortId);
        firstItemNode.ResultPathVersion.Should().Be(1);
        firstItemNode.ResultPath.Should().Be("$[0]");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldMapCircleRootObjectToCanonicalRootPath()
    {
        var circlePortId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Circle"] = new CircleData(10, 20, 5),
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlePortId, Name = "Circle" }
            ],
            targetOperator);

        var primitive = observation.VisualScene!.Primitives.Should().ContainSingle(item => item.PrimitiveId == "circle:primary").Subject;
        primitive.OutputPortId.Should().Be(circlePortId);
        primitive.ResultPathVersion.Should().Be(1);
        primitive.ResultPath.Should().Be("$");
        primitive.Selectable.Should().BeTrue();

        var detailNode = FindNode(observation.Detail, "Circle")!;
        detailNode.Locatable.Should().BeTrue();
        detailNode.Addressable.Should().BeFalse();
        detailNode.BindableVariableTypes.Should().BeNull();
        detailNode.OutputPortId.Should().Be(circlePortId);
        detailNode.ResultPathVersion.Should().Be(1);
        detailNode.ResultPath.Should().Be("$");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldMapCirclesDictionaryListItemsToCanonicalIndexPaths()
    {
        var circlesPortId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Circles"] = new List<Dictionary<string, object>>
                {
                    new() { ["CenterX"] = 10d, ["CenterY"] = 20d, ["Radius"] = 5d },
                    new() { ["CenterX"] = 30d, ["CenterY"] = 40d, ["Radius"] = 7d }
                },
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlesPortId, Name = "Circles" }
            ],
            targetOperator);

        var first = observation.VisualScene!.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "circle:circles:0").Subject;
        first.OutputPortId.Should().Be(circlesPortId);
        first.ResultPathVersion.Should().Be(1);
        first.ResultPath.Should().Be("$[0]");
        first.Selectable.Should().BeTrue();
        FindNode(observation.Detail, "0")!.ResultPath.Should().Be("$[0]");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldDisableSceneSelectionWhenDetailBudgetOmitsLocator()
    {
        var circlesPortId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var circles = Enumerable.Range(0, ExecutionObservationProjector.MaxCollectionItems + 2)
            .Select(index => new CircleData(index + 10, index + 20, 5))
            .ToList();

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["CircleDataList"] = circles,
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlesPortId, Name = "CircleDataList" }
            ],
            targetOperator);

        var retained = observation.VisualScene!.Primitives.Should().ContainSingle(primitive => primitive.PrimitiveId == "circle:data-list:0").Subject;
        retained.Selectable.Should().BeTrue();
        var omitted = observation.VisualScene!.Primitives.Should().ContainSingle(primitive =>
            primitive.PrimitiveId == $"circle:data-list:{ExecutionObservationProjector.MaxCollectionItems.ToString(CultureInfo.InvariantCulture)}").Subject;
        omitted.ResultPath.Should().Be($"$[{ExecutionObservationProjector.MaxCollectionItems.ToString(CultureInfo.InvariantCulture)}]");
        omitted.Selectable.Should().BeFalse();
        observation.VisualScene!.Diagnostics.Should().Contain(item => item.Code == "visual-scene-detail-locator-missing");
    }

    [Fact]
    public void CreatePreviewObservation_ShouldBoundSceneLocatorDiagnosticsForLargeCircleList()
    {
        var circlesPortId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var circles = Enumerable.Range(0, ExecutionVisualSceneProjector.MaxPrimitives)
            .Select(index => new CircleData(index + 10, index + 20, 5))
            .ToList();

        var first = CreateObservation(
            new Dictionary<string, object>
            {
                ["CircleDataList"] = circles,
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlesPortId, Name = "CircleDataList" }
            ],
            targetOperator);
        var second = CreateObservation(
            new Dictionary<string, object>
            {
                ["CircleDataList"] = circles,
                ["Width"] = 320,
                ["Height"] = 240
            },
            [
                new ExecutionObservationOutputPortV1 { Id = circlesPortId, Name = "CircleDataList" }
            ],
            targetOperator);

        var scene = first.VisualScene!;
        scene.Primitives.Should().HaveCount(ExecutionVisualSceneProjector.MaxPrimitives);
        FindNode(first.Detail, "CircleDataList")!.Children.Should().HaveCount(ExecutionObservationProjector.MaxCollectionItems);
        scene.Primitives
            .Where(primitive => ParseCircleDataListIndex(primitive.ResultPath) >= ExecutionObservationProjector.MaxCollectionItems)
            .Should()
            .OnlyContain(primitive => primitive.Selectable == false);
        scene.Diagnostics.Should().HaveCount(ExecutionVisualSceneProjector.MaxDiagnostics);
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-detail-locator-diagnostics-truncated");
        scene.Truncated.Should().BeTrue();

        JsonSerializer.Serialize(first.VisualScene, CamelCaseJson)
            .Should()
            .Be(JsonSerializer.Serialize(second.VisualScene, CamelCaseJson));
    }

    [Fact]
    public void ReconcileVisualSceneWithDetail_ShouldRespectDiagnosticBudgetBoundary()
    {
        var outputPortId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var detail = new ExecutionObservationDetailNodeV1 { Kind = "object", PathHint = "$" };
        var primitives = new List<ExecutionVisualScenePrimitiveV1>
        {
            CreateScenePrimitive("circle:missing:0", outputPortId, "$[0]"),
            CreateScenePrimitive("circle:missing:1", outputPortId, "$[1]")
        };

        var withSixtyThree = ReconcileVisualSceneForTest(
            CreateVisualSceneForTest(primitives, existingDiagnosticCount: 63),
            detail);
        withSixtyThree.Diagnostics.Should().HaveCount(ExecutionVisualSceneProjector.MaxDiagnostics);
        withSixtyThree.Diagnostics.Last().Code.Should().Be("visual-scene-detail-locator-diagnostics-truncated");
        withSixtyThree.Diagnostics.Last().Message.Should().Contain("2");
        withSixtyThree.Truncated.Should().BeTrue();

        var withSixtyFour = ReconcileVisualSceneForTest(
            CreateVisualSceneForTest(primitives, existingDiagnosticCount: 64),
            detail);
        withSixtyFour.Diagnostics.Should().HaveCount(ExecutionVisualSceneProjector.MaxDiagnostics);
        withSixtyFour.Diagnostics.Should().OnlyContain(item => item.Code.StartsWith("existing-", StringComparison.Ordinal));
        withSixtyFour.Truncated.Should().BeTrue();

        var withSixtyFive = ReconcileVisualSceneForTest(
            CreateVisualSceneForTest([], existingDiagnosticCount: 65),
            detail);
        withSixtyFive.Diagnostics.Should().HaveCount(ExecutionVisualSceneProjector.MaxDiagnostics);
        withSixtyFive.Diagnostics.Last().Code.Should().Be("existing-63");
        withSixtyFive.Truncated.Should().BeTrue();
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectNPointImageSamplesWithoutWorldProjection()
    {
        var targetOperator = CreateOperator(OperatorType.NPointCalibration, [
            new Parameter(
                Guid.NewGuid(),
                "PointPairs",
                "PointPairs",
                string.Empty,
                "string",
                """
                [
                  {"ImagePoint":{"X":10,"Y":20},"WorldPoint":{"X":1,"Y":2}},
                  {"ImageX":30,"ImageY":40,"WorldX":3,"WorldY":4},
                  {"ImageX":50,"ImageY":60,"WorldX":5,"WorldY":6,"Enabled":false}
                ]
                """)
        ]);

        var observation = CreateObservation(new Dictionary<string, object>(), targetOperator: targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.Primitives.Should().Contain(primitive => primitive.Kind == "polyline");
        scene.Primitives.Where(primitive => primitive.Kind == "point").Should().HaveCount(2);
        scene.Primitives.Where(primitive => primitive.Kind == "text").Should().HaveCount(2);
        scene.Primitives.Should().OnlyContain(primitive =>
            primitive.ResultPath == null && primitive.OutputPortId == null && primitive.Selectable == false);
    }

    [Fact]
    public void CreatePreviewObservation_ShouldProjectNPointDraftSceneLayersAndResultPaths()
    {
        var draftPortId = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
        var targetOperator = CreateOperator(OperatorType.NPointCalibration, []);
        var draft = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["SchemaVersion"] = "calibration-draft-session.v1",
            ["SessionId"] = "session-scene",
            ["Mode"] = "Affine",
            ["Unit"] = "mm",
            ["Status"] = "Solved",
            ["LastSolveResult"] = new Dictionary<string, object>
            {
                ["Accepted"] = true,
                ["InlierCount"] = 1,
                ["MeanError"] = 0.25,
                ["MaxError"] = 4.2
            },
            ["Samples"] = new List<Dictionary<string, object>>
            {
                new()
                {
                    ["SampleId"] = "s1",
                    ["Order"] = 1,
                    ["PixelX"] = 10d,
                    ["PixelY"] = 20d,
                    ["WorldX"] = 1d,
                    ["WorldY"] = 2d,
                    ["Enabled"] = true,
                    ["Inlier"] = true,
                    ["ReprojectionX"] = 10.5d,
                    ["ReprojectionY"] = 20.25d,
                    ["Error"] = 0.56d
                },
                new()
                {
                    ["SampleId"] = "s2",
                    ["Order"] = 2,
                    ["PixelX"] = 30d,
                    ["PixelY"] = 40d,
                    ["WorldX"] = 3d,
                    ["WorldY"] = 4d,
                    ["Enabled"] = false,
                    ["Inlier"] = false,
                    ["ReprojectionX"] = 33d,
                    ["ReprojectionY"] = 43d,
                    ["Error"] = 4.2d
                }
            }
        };

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["Width"] = 320,
                ["Height"] = 240,
                ["CalibrationDraft"] = draft
            },
            [
                new ExecutionObservationOutputPortV1
                {
                    Id = draftPortId,
                    Name = "CalibrationDraft"
                }
            ],
            targetOperator);

        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.Primitives.Select(primitive => primitive.Layer).Should().Contain(new[]
        {
            "calibration-samples",
            "calibration-disabled",
            "calibration-inliers",
            "calibration-outliers",
            "calibration-reprojection",
            "calibration-error-vectors",
            "calibration-labels",
            "calibration-quality"
        });

        var firstSample = scene.Primitives.Should()
            .ContainSingle(primitive => primitive.PrimitiveId == "calibration-draft:session-scene:s1:calibration-samples")
            .Subject;
        firstSample.OutputPortId.Should().Be(draftPortId);
        firstSample.ResultPathVersion.Should().Be(1);
        firstSample.ResultPath.Should().Be("$[\"Samples\"][0]");
        firstSample.Selectable.Should().BeTrue();

        scene.Primitives.Should().Contain(primitive =>
            primitive.PrimitiveId == "calibration-draft:session-scene:s2:calibration-error-vectors" &&
            primitive.ResultPath == "$[\"Samples\"][1]");
        scene.Primitives.Should().ContainSingle(primitive =>
            primitive.Layer == "calibration-quality" &&
            primitive.Selectable == false &&
            primitive.Geometry.Text!.Contains("accepted=true", StringComparison.Ordinal));
    }

    [Fact]
    public void CreatePreviewObservation_ShouldFailSoftAndTruncateInvalidVisualScenePrimitives()
    {
        var targetOperator = CreateOperator(OperatorType.CircleMeasurement, []);
        var circles = Enumerable.Range(0, ExecutionVisualSceneProjector.MaxPrimitives + 20)
            .Select(index => new CircleData(index + 1, index + 2, 5))
            .ToList();
        circles.Insert(0, new CircleData(10, 10, -1));

        var observation = CreateObservation(
            new Dictionary<string, object>
            {
                ["CircleDataList"] = circles
            },
            targetOperator: targetOperator);

        observation.Outcome.Success.Should().BeTrue();
        observation.VisualScene.Should().NotBeNull();
        var scene = observation.VisualScene!;
        scene.Primitives.Count.Should().Be(ExecutionVisualSceneProjector.MaxPrimitives);
        scene.Truncated.Should().BeTrue();
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-geometry-invalid");
        scene.Diagnostics.Should().Contain(item => item.Code == "visual-scene-primitive-limit");
    }

}
