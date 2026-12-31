using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using ClearVision.Product.Station.UI;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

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

    [Fact]
    public void Resolve_OperatorPresetWithExplicitOverrides_ShouldRespectPrecedence()
    {
        var package = CreatePackage(
            operators:
            [
                CreateOperator(OperatorType.ImageAcquisition, isEnabled: true, ("SourceType", "File|图片文件")),
                CreateOperator(OperatorType.Thresholding, isEnabled: true)
            ],
            parameters:
            [
                new RuntimeParameterDefinition
                {
                    Id = "p1",
                    SiteTunable = true,
                    ValueType = RuntimeParameterValueType.Number,
                    UiKind = RuntimeParameterUiKind.NumericInput
                }
            ],
            variables:
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = Guid.NewGuid(),
                    Name = "Counter",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    ManualWriteAllowed = true
                }
            ],
            stationUiProfile: new StationUiProfile
            {
                Preset = StationUiPreset.Operator,
                Cards = new StationUiCardOverrides
                {
                    RuntimeLog = StationCardVisibility.Show,
                    YieldMetrics = StationCardVisibility.Hide
                },
                Toolbar = new StationUiToolbarPolicy
                {
                    AllowHardwareSettings = true
                },
                HighlightedOutputs = [" WidthMm ", "Barcode", "widthmm"]
            });

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.ActivePreset.Should().Be(StationUiPreset.Operator);
        // Operator defaults lock runtime parameters, global var editing, offline test buttons and local package picker
        plan.ShowRuntimeParameters.Should().BeFalse();
        plan.CanEditGlobalVariables.Should().BeFalse();
        plan.ShowOfflineInputButtons.Should().BeFalse();
        plan.AllowLocalPackagePicker.Should().BeFalse();
        // Explicit overrides win over Operator preset
        plan.ShowRuntimeLog.Should().BeTrue();
        plan.ShowYieldMetrics.Should().BeFalse();
        plan.AllowHardwareSettings.Should().BeTrue();
        // HighlightedOutputs activates PrimaryOutputs card and deduplicates case-insensitively
        plan.ShowPrimaryOutputs.Should().BeTrue();
        plan.HighlightedOutputs.Should().Equal("WidthMm", "Barcode");
    }

    [Fact]
    public void Resolve_EngineerPreset_ShouldKeepOfflineTestingAvailableInCameraMode()
    {
        var package = CreatePackage(
            operators:
            [
                CreateOperator(OperatorType.ImageAcquisition, isEnabled: true, ("SourceType", "Camera|现场相机"))
            ],
            stationUiProfile: new StationUiProfile
            {
                Preset = StationUiPreset.Engineer
            });

        var plan = StationUiCapabilityResolver.Resolve(package);

        plan.ActivePreset.Should().Be(StationUiPreset.Engineer);
        plan.ShowCameraStatus.Should().BeTrue();
        plan.ShowOfflineInputButtons.Should().BeTrue();
        plan.AllowLocalPackagePicker.Should().BeTrue();
        plan.AllowHardwareSettings.Should().BeTrue();
        plan.ShowRuntimeLog.Should().BeTrue();
    }

    [Fact]
    public async Task ExportAndLoadRuntimePackage_WithAndWithoutStationUiProfile_ShouldRoundTripCleanly()
    {
        var exportRoot = Path.Combine(
            Path.GetTempPath(),
            "ClearVisionStationUiRoundTripTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportRoot);

        try
        {
            var exporter = new RuntimePackageExporter(
                new OperatorFactory(),
                NullLogger<RuntimePackageExporter>.Instance);
            var loader = new RuntimePackageLoader(
                new RuntimePackageValidator(),
                NullLogger<RuntimePackageLoader>.Instance);

            var judgmentOperatorId = Guid.NewGuid();
            var decisionPortId = Guid.NewGuid();
            var project = new ProjectDto
            {
                Id = Guid.NewGuid(),
                Name = "StationUiRoundTrip",
                Flow = new OperatorFlowDto
                {
                    Name = "MainFlow",
                    DecisionConfiguration = new DecisionConfiguration
                    {
                        FinalDecisionBinding = new FinalDecisionBinding
                        {
                            SourceOperatorId = judgmentOperatorId,
                            SourceOutputPortId = decisionPortId,
                            SourceOutputName = "JudgmentResult",
                            DataType = DecisionValueType.String,
                            Rule = DecisionInterpretationRule.StringMap,
                            OkValue = "OK",
                            NgValue = "NG"
                        }
                    },
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = judgmentOperatorId,
                            Name = "ResultJudgment",
                            Type = OperatorType.ResultJudgment,
                            IsEnabled = true,
                            OutputPorts =
                            [
                                new PortDto
                                {
                                    Id = decisionPortId,
                                    Name = "JudgmentResult",
                                    Direction = PortDirection.Output,
                                    DataType = PortDataType.String
                                }
                            ]
                        }
                    ]
                }
            };

            // 1. Default export omits field/station-ui.json for full backwards compatibility
            var defaultExport = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = exportRoot
            });
            defaultExport.Manifest.FieldExtensions.StationUiProfile.Should().BeNull();
            File.Exists(Path.Combine(defaultExport.PackageRootPath, "field", "station-ui.json")).Should().BeFalse();

            var defaultLoaded = await loader.LoadAsync(
                defaultExport.PackageRootPath,
                RuntimePathTrustMode.UserInteractiveSelection);
            defaultLoaded.StationUiProfile.Should().BeNull();

            // 2. Custom StationUiProfile writes field/station-ui.json, passes validator and round-trips
            var customExport = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = exportRoot,
                StationUiProfile = new StationUiProfile
                {
                    Preset = StationUiPreset.Operator,
                    Cards = new StationUiCardOverrides
                    {
                        RecentResults = StationCardVisibility.Hide
                    },
                    Toolbar = new StationUiToolbarPolicy
                    {
                        AllowLocalPackagePicker = false
                    },
                    HighlightedOutputs = ["WidthMm", "Barcode"]
                }
            });

            customExport.Manifest.FieldExtensions.StationUiProfile.Should().Be("field/station-ui.json");
            customExport.ValidationReport.Notes.Should().Contain("StationUiPreset=Operator");
            File.Exists(Path.Combine(customExport.PackageRootPath, "field", "station-ui.json")).Should().BeTrue();

            var customLoaded = await loader.LoadAsync(
                customExport.PackageRootPath,
                RuntimePathTrustMode.UserInteractiveSelection);
            customLoaded.StationUiProfile.Should().NotBeNull();
            customLoaded.StationUiProfile!.Preset.Should().Be(StationUiPreset.Operator);
            customLoaded.StationUiProfile.Cards.RecentResults.Should().Be(StationCardVisibility.Hide);
            customLoaded.StationUiProfile.Toolbar.AllowLocalPackagePicker.Should().BeFalse();
            customLoaded.StationUiProfile.HighlightedOutputs.Should().Equal("WidthMm", "Barcode");

            var plan = StationUiCapabilityResolver.Resolve(customLoaded);
            plan.ActivePreset.Should().Be(StationUiPreset.Operator);
            plan.ShowRecentResults.Should().BeFalse();
            plan.ShowRuntimeLog.Should().BeFalse();
            plan.AllowLocalPackagePicker.Should().BeFalse();
            plan.ShowPrimaryOutputs.Should().BeTrue();
            plan.HighlightedOutputs.Should().Equal("WidthMm", "Barcode");
        }
        finally
        {
            if (Directory.Exists(exportRoot))
            {
                Directory.Delete(exportRoot, recursive: true);
            }
        }
    }

    private static RuntimePackage CreatePackage(
        List<OperatorDto> operators,
        List<RuntimeParameterDefinition>? parameters = null,
        List<ProjectGlobalVariableDefinition>? variables = null,
        RuntimePackageAssets? assets = null,
        StationUiProfile? stationUiProfile = null)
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
            },
            StationUiProfile = stationUiProfile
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
