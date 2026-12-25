using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.UI;
using FluentAssertions;

namespace ClearVision.Product.Tests.Runtime;

[TestClassification(
    TestDomain.Runtime,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "runtime")]
public sealed class StationUiCapabilityResolverTests
{
    [Fact]
    public void Resolve_WhenPackageIsNull_ShouldReturnEmptyPlan()
    {
        var plan = StationUiCapabilityResolver.Resolve(null);

        plan.HasPackage.Should().BeFalse();
        plan.InputMode.Should().Be(StationInputMode.None);
        plan.ShowCameraStatus.Should().BeFalse();
        plan.ShowPlcStatus.Should().BeFalse();
        plan.ShowRuntimeParameters.Should().BeFalse();
        plan.ShowGlobalVariables.Should().BeFalse();
        plan.ShowPrimaryOutputs.Should().BeFalse();
        plan.ShowLeftToolsSection.Should().BeFalse();
        plan.ShowOfflineInputButtons.Should().BeTrue();
    }

    [Fact]
    public void Resolve_FileOnlyFlowWithoutHardwareOrVariables_ShouldHideUnusedCards()
    {
        var package = CreatePackage(
            operators:
            [
                CreateOperator(OperatorType.ImageAcquisition, isEnabled: true, ("SourceType", "File|图片文件")),
                CreateOperator(OperatorType.Thresholding, isEnabled: true)
            ]);

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.HasPackage.Should().BeTrue();
        plan.InputMode.Should().Be(StationInputMode.File);
        plan.ShowCameraStatus.Should().BeFalse();
        plan.ShowPlcStatus.Should().BeFalse();
        plan.ShowRuntimeParameters.Should().BeFalse();
        plan.ShowGlobalVariables.Should().BeFalse();
        plan.ShowLeftToolsSection.Should().BeFalse();
        plan.ShowPrimaryOutputs.Should().BeFalse();
        plan.ShowOfflineInputButtons.Should().BeTrue();
    }

    [Fact]
    public void Resolve_CameraAndNestedForEachPlcFlow_ShouldActivateHardwareCardsAndSubdueOfflineButtons()
    {
        var subGraph = new OperatorFlowDto
        {
            Name = "loop-plc",
            Operators =
            [
                CreateOperator(OperatorType.SiemensS7Communication, isEnabled: true),
                CreateOperator(OperatorType.OmronFinsCommunication, isEnabled: false)
            ]
        };

        var package = CreatePackage(
            operators:
            [
                CreateOperator(OperatorType.ImageAcquisition, isEnabled: true, ("SourceType", "Camera|现场相机")),
                CreateOperator(OperatorType.ModbusCommunication, isEnabled: true),
                CreateOperator(OperatorType.ForEach, isEnabled: true, ("SubGraph", JsonSerializer.Serialize(subGraph)))
            ]);

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.InputMode.Should().Be(StationInputMode.Camera);
        plan.ShowCameraStatus.Should().BeTrue();
        plan.ShowPlcStatus.Should().BeTrue();
        plan.PlcOperatorCount.Should().Be(2);
        plan.PlcProtocols.Should().BeEquivalentTo(["Modbus", "S7"]);
        plan.ShowOfflineInputButtons.Should().BeFalse();
    }

    [Fact]
    public void Resolve_RuntimeParametersAndGlobalVariables_ShouldComputeToolVisibilityAndEditPermissions()
    {
        var package = CreatePackage(
            operators: [CreateOperator(OperatorType.Thresholding, isEnabled: true)],
            parameters:
            [
                new RuntimeParameterDefinition
                {
                    Id = "p1",
                    SiteTunable = true,
                    ValueType = RuntimeParameterValueType.Number,
                    UiKind = RuntimeParameterUiKind.NumericInput
                },
                new RuntimeParameterDefinition
                {
                    Id = "p2",
                    SiteTunable = false,
                    ValueType = RuntimeParameterValueType.Number,
                    UiKind = RuntimeParameterUiKind.NumericInput
                }
            ],
            variables:
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = Guid.NewGuid(),
                    Name = "BatchCounter",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    ManualWriteAllowed = false
                }
            ]);

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.ShowRuntimeParameters.Should().BeTrue();
        plan.TunableParameterCount.Should().Be(1);
        plan.ShowGlobalVariables.Should().BeTrue();
        plan.GlobalVariableCount.Should().Be(1);
        plan.CanEditGlobalVariables.Should().BeFalse();
        plan.ShowLeftToolsSection.Should().BeTrue();
    }

    [Fact]
    public void Resolve_MeasurementAiAssetsAndObservedOutputs_ShouldEnablePrimaryOutputsAndAssetBadges()
    {
        var package = CreatePackage(
            operators:
            [
                CreateOperator(OperatorType.OcrRecognition, isEnabled: true),
                CreateOperator(OperatorType.WidthMeasurement, isEnabled: true)
            ],
            assets: new RuntimePackageAssets
            {
                CalibrationAssets = [new RuntimePackageProjectAsset { AssetId = "cal-1" }],
                SpatialAssets = [new RuntimePackageProjectAsset { AssetId = "sp-1" }]
            });

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.ShowPrimaryOutputs.Should().BeTrue();
        plan.HasDeepLearningOperators.Should().BeTrue();
        plan.HasProjectAssets.Should().BeTrue();
        plan.CalibrationAssetCount.Should().Be(1);
        plan.SpatialAssetCount.Should().Be(1);

        // Even a plain flow should surface PrimaryOutputs once observed at runtime
        var plainPackage = CreatePackage(operators: [CreateOperator(OperatorType.Thresholding, isEnabled: true)]);
        StationUiCapabilityResolver.Resolve(plainPackage, hasObservedPrimaryOutputs: false)
            .ShowPrimaryOutputs.Should().BeFalse();
        StationUiCapabilityResolver.Resolve(plainPackage, hasObservedPrimaryOutputs: true)
            .ShowPrimaryOutputs.Should().BeTrue();
    }

    private static RuntimePackage CreatePackage(
        List<OperatorDto> operators,
        List<RuntimeParameterDefinition>? parameters = null,
        List<ProjectGlobalVariableDefinition>? variables = null,
        RuntimePackageAssets? assets = null)
    {
        return new RuntimePackage
        {
            RootPath = "/tmp/test-package",
            Manifest = new RuntimePackageManifest
            {
                PackageId = "pkg-test",
                PackageName = "TestPackage",
                FlowHash = "sha256:1234567890abcdef",
                Assets = assets
            },
            Flow = new OperatorFlowDto
            {
                Name = "TestFlow",
                Operators = operators,
                Connections = []
            },
            FlowBytes = [],
            RuntimeProfile = new RuntimeProfile(),
            ValidationReport = new RuntimeValidationReport { IsValid = true },
            ParameterSchema = new RuntimeParameterSchema
            {
                PackageId = "pkg-test",
                Parameters = parameters ?? []
            },
            DefaultSiteProfile = new RuntimeSiteProfile { PackageId = "pkg-test" },
            GlobalVariables = new ProjectGlobalVariableSchema
            {
                Variables = variables ?? []
            }
        };
    }

    private static OperatorDto CreateOperator(OperatorType type, bool isEnabled, params (string Name, object? Value)[] parameters)
    {
        return new OperatorDto
        {
            Id = Guid.NewGuid(),
            Name = type.ToString(),
            Type = type,
            IsEnabled = isEnabled,
            Parameters = parameters.Select(item => new ParameterDto
            {
                Name = item.Name,
                Value = item.Value
            }).ToList()
        };
    }
}
