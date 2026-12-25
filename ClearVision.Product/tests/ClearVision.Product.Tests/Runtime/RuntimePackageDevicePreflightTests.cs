using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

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
public sealed class RuntimePackageDevicePreflightTests
{
    [Fact]
    public async Task ExportAndLoad_ShouldPersistAndReloadLogicalDeviceRequirementsIncludingNestedForEach()
    {
        var root = CreateTempDirectory();
        try
        {
            var nestedSubGraph = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "nested-loop",
                Operators =
                [
                    CreateOperatorDto(
                        "SubCamera",
                        OperatorType.ImageAcquisition,
                        CreateParameter("SourceType", "enum", "Camera|相机"),
                        CreateParameter("CameraId", "cameraBinding", "cam-side")),
                    CreateOperatorDto(
                        "SubOmronWrite",
                        OperatorType.OmronFinsCommunication,
                        CreateParameter("ProfileId", "string", "plc-omron"),
                        CreateParameter("Address", "string", "DM200"),
                        CreateParameter("Operation", "enum", "Write|写入")),
                    CreateOperatorDto(
                        "SubTcpReceive",
                        OperatorType.TcpCommunication,
                        CreateParameter("ProfileId", "string", "tcp-scanner"),
                        CreateParameter("Operation", "enum", "ReceiveOnly|仅接收")),
                    CreateOperatorDto(
                        "SubDisabledPlc",
                        OperatorType.SiemensS7Communication,
                        isEnabled: false,
                        CreateParameter("ProfileId", "string", "plc-disabled-nested"),
                        CreateParameter("Address", "string", "DB9.DBW0"),
                        CreateParameter("Operation", "enum", "Read"))
                ]
            };

            var project = new ProjectDto
            {
                Id = Guid.NewGuid(),
                Name = "preflight-full-flow",
                Flow = new OperatorFlowDto
                {
                    Id = Guid.NewGuid(),
                    Name = "main",
                    Operators =
                    [
                        CreateOperatorDto(
                            "TopCameraA",
                            OperatorType.ImageAcquisition,
                            CreateParameter("SourceType", "enum", "Camera"),
                            CreateParameter("CameraId", "cameraBinding", "cam-top")),
                        CreateOperatorDto(
                            "TopCameraB",
                            OperatorType.ImageAcquisition,
                            CreateParameter("SourceType", "enum", "Camera"),
                            CreateParameter("CameraId", "cameraBinding", "cam-top")),
                        CreateOperatorDto(
                            "FileInput",
                            OperatorType.ImageAcquisition,
                            CreateParameter("SourceType", "enum", "File"),
                            CreateParameter("CameraId", "cameraBinding", "cam-ignored-file")),
                        CreateOperatorDto(
                            "S7Read",
                            OperatorType.SiemensS7Communication,
                            CreateParameter("ProfileId", "string", "plc-s7"),
                            CreateParameter("Address", "string", "DB1.DBW100"),
                            CreateParameter("Operation", "enum", "Read")),
                        CreateOperatorDto(
                            "S7Write",
                            OperatorType.SiemensS7Communication,
                            CreateParameter("ProfileId", "string", "plc-s7"),
                            CreateParameter("Address", "string", "DB1.DBW100"),
                            CreateParameter("Operation", "enum", "Write")),
                        CreateOperatorDto(
                            "McRead",
                            OperatorType.MitsubishiMcCommunication,
                            CreateParameter("ProfileId", "string", "plc-mc"),
                            CreateParameter("Address", "string", "D100"),
                            CreateParameter("Operation", "enum", "Read")),
                        CreateOperatorDto(
                            "ModbusRead",
                            OperatorType.ModbusCommunication,
                            CreateParameter("ProfileId", "string", "plc-modbus"),
                            CreateParameter("RegisterAddress", "int", 100),
                            CreateParameter("FunctionCode", "enum", "ReadHolding|读取保持寄存器(03)")),
                        CreateOperatorDto(
                            "ModbusWrite",
                            OperatorType.ModbusCommunication,
                            CreateParameter("ProfileId", "string", "plc-modbus"),
                            CreateParameter("RegisterAddress", "int", 100),
                            CreateParameter("FunctionCode", "enum", "WriteSingle")),
                        CreateOperatorDto(
                            "TcpSend",
                            OperatorType.TcpCommunication,
                            CreateParameter("ProfileId", "string", "tcp-scanner"),
                            CreateParameter("Operation", "enum", "SendOnly")),
                        CreateOperatorDto(
                            "DisabledCamera",
                            OperatorType.ImageAcquisition,
                            isEnabled: false,
                            CreateParameter("SourceType", "enum", "Camera"),
                            CreateParameter("CameraId", "cameraBinding", "cam-disabled")),
                        CreateOperatorDto(
                            "LoopSubGraph",
                            OperatorType.ForEach,
                            CreateParameter("SubGraph", "string", JsonSerializer.Serialize(nestedSubGraph)))
                    ]
                }
            };

            AttachValidFinalDecision(project.Flow);

            var export = await CreateExporter().ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var stationProfilePath = Path.Combine(export.PackageRootPath, "field", "station-profile.json");
            File.Exists(stationProfilePath).Should().BeTrue();

            var rawJson = await File.ReadAllTextAsync(stationProfilePath);
            using (var doc = JsonDocument.Parse(rawJson))
            {
                doc.RootElement.TryGetProperty("stationId", out _).Should().BeTrue();
                doc.RootElement.TryGetProperty("lineName", out _).Should().BeTrue();
                doc.RootElement.TryGetProperty("notes", out _).Should().BeTrue();
                doc.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
                doc.RootElement.GetProperty("packageId").GetString().Should().Be(export.Manifest.PackageId);
                doc.RootElement.GetProperty("flowHash").GetString().Should().Be(export.Manifest.FlowHash);
            }

            rawJson.Should().NotContain("127.0.0.1");
            rawJson.Should().NotContain("192.168.");

            var loader = new RuntimePackageLoader(
                new RuntimePackageValidator(),
                NullLogger<RuntimePackageLoader>.Instance);
            var loaded = await loader.LoadAsync(export.PackageRootPath);

            loaded.DeviceRequirements.Should().NotBeNull();
            var req = loaded.DeviceRequirements!;
            req.SchemaVersion.Should().Be(1);
            req.PackageId.Should().Be(export.Manifest.PackageId);
            req.FlowHash.Should().Be(export.Manifest.FlowHash);

            req.RequiredCameras.Should().HaveCount(2);
            req.RequiredCameras.Single(c => c.CameraId == "cam-top").NodeNames
                .Should().ContainInOrder("TopCameraA", "TopCameraB");
            req.RequiredCameras.Single(c => c.CameraId == "cam-side").NodeNames
                .Should().ContainSingle().Which.Should().Be("SubCamera");
            req.RequiredCameras.Should().NotContain(c => c.CameraId == "cam-ignored-file" || c.CameraId == "cam-disabled");

            req.RequiredPlcProfiles.Should().HaveCount(4);
            var s7 = req.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-s7");
            s7.Protocol.Should().Be(ExecutionPlcProtocols.SiemensS7);
            s7.RequiredBindings.Should().ContainSingle().Which.Should().BeEquivalentTo(new RuntimeRequiredPlcBinding
            {
                Address = "DB1.DBW100",
                Operation = "ReadWrite",
                NeedRead = true,
                NeedWrite = true,
                FunctionCode = string.Empty,
                MaxReadElementCount = 1,
                MaxWriteElementCount = 1
            });

            var mc = req.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-mc");
            mc.Protocol.Should().Be(ExecutionPlcProtocols.MitsubishiMc);
            mc.RequiredBindings.Should().ContainSingle(b => b.Address == "D100" && b.NeedRead && !b.NeedWrite);

            var omron = req.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-omron");
            omron.Protocol.Should().Be(ExecutionPlcProtocols.OmronFins);
            omron.RequiredBindings.Should().ContainSingle(b => b.Address == "DM200" && !b.NeedRead && b.NeedWrite);

            var modbus = req.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-modbus");
            modbus.Protocol.Should().Be(ExecutionPlcProtocols.ModbusTcp);
            modbus.RequiredBindings.Should().HaveCount(2);
            modbus.RequiredBindings.Should().Contain(b => b.Address == "100" && b.FunctionCode == "ReadHolding" && b.NeedRead && !b.NeedWrite);
            modbus.RequiredBindings.Should().Contain(b => b.Address == "100" && b.FunctionCode == "WriteSingle" && !b.NeedRead && b.NeedWrite);

            req.RequiredTcpProfiles.Should().ContainSingle(p => p.ProfileId == "tcp-scanner")
                .Which.RequiredOperations.Should().BeEquivalentTo(["ReceiveOnly", "SendOnly"]);
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("legacy-placeholder")]
    [InlineData("missing-file")]
    [InlineData("malformed-json")]
    public async Task LoadAsync_LegacyOrMalformedStationProfile_ShouldRemainCompatibleAndFallbackToFlowExtraction(string mode)
    {
        var root = CreateTempDirectory();
        try
        {
            var project = new ProjectDto
            {
                Id = Guid.NewGuid(),
                Name = $"legacy-{mode}",
                Flow = new OperatorFlowDto
                {
                    Id = Guid.NewGuid(),
                    Name = "main",
                    Operators =
                    [
                        CreateOperatorDto(
                            "Cam1",
                            OperatorType.ImageAcquisition,
                            CreateParameter("SourceType", "enum", "Camera"),
                            CreateParameter("CameraId", "cameraBinding", "cam-legacy")),
                        CreateOperatorDto(
                            "Plc1",
                            OperatorType.SiemensS7Communication,
                            CreateParameter("ProfileId", "string", "plc-legacy"),
                            CreateParameter("Address", "string", "DB1.DBW0"),
                            CreateParameter("Operation", "enum", "Read"))
                    ]
                }
            };

            AttachValidFinalDecision(project.Flow);

            var export = await CreateExporter().ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            var stationProfilePath = Path.Combine(export.PackageRootPath, "field", "station-profile.json");
            if (mode == "legacy-placeholder")
            {
                await File.WriteAllTextAsync(
                    stationProfilePath,
                    """{"stationId":"","lineName":"","notes":"Reserved for field deployment. Station MVP may ignore this file."}""");
            }
            else if (mode == "missing-file")
            {
                File.Delete(stationProfilePath);
            }
            else
            {
                await File.WriteAllTextAsync(stationProfilePath, "{ not-valid-json");
            }

            var loader = new RuntimePackageLoader(
                new RuntimePackageValidator(),
                NullLogger<RuntimePackageLoader>.Instance);
            var loaded = await loader.LoadAsync(export.PackageRootPath);

            loaded.DeviceRequirements.Should().BeNull();

            var evaluation = RuntimeDevicePreflightEvaluator.Evaluate(loaded, new AppConfig());
            evaluation.IsReady.Should().BeFalse();
            evaluation.Issues.Should().Contain(issue => issue.ResourceType == "Camera" && issue.ResourceId == "cam-legacy" && issue.Code == "CAMERA_NOT_FOUND");
            evaluation.Issues.Should().Contain(issue => issue.ResourceType == "PLC" && issue.ResourceId == "plc-legacy" && issue.Code == "PLC_PROFILE_NOT_FOUND");
        }
        finally
        {
            SafeDeleteDirectory(root);
        }
    }

    [Fact]
    public void Evaluate_WhenAllCamerasPlcAndTcpRequirementsAreSatisfied_ShouldReturnReady()
    {
        var requirements = new RuntimeStationProfileRequirements
        {
            SchemaVersion = 1,
            RequiredCameras =
            [
                new RuntimeRequiredCamera { CameraId = "cam-top", NodeNames = ["TopCam"] }
            ],
            RequiredPlcProfiles =
            [
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-s7",
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding
                        {
                            Address = "DB1.DBW100",
                            Operation = "ReadWrite",
                            NeedRead = true,
                            NeedWrite = true
                        }
                    ]
                },
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-modbus",
                    Protocol = ExecutionPlcProtocols.ModbusTcp,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding
                        {
                            Address = "00100",
                            Operation = "Read",
                            NeedRead = true,
                            NeedWrite = false,
                            FunctionCode = "ReadHolding"
                        },
                        new RuntimeRequiredPlcBinding
                        {
                            Address = "100",
                            Operation = "Write",
                            NeedRead = false,
                            NeedWrite = true,
                            FunctionCode = "WriteSingle"
                        }
                    ]
                }
            ],
            RequiredTcpProfiles =
            [
                new RuntimeRequiredTcpProfile
                {
                    ProfileId = "tcp-robot",
                    RequiredOperations = ["SendAndReceive", "SendOnly"]
                },
                new RuntimeRequiredTcpProfile
                {
                    ProfileId = "tcp-open-all",
                    RequiredOperations = ["ReceiveOnly"]
                }
            ]
        };

        var config = CreateReadyConfig();
        var result = RuntimeDevicePreflightEvaluator.Evaluate(requirements, config);

        result.IsReady.Should().BeTrue();
        result.Issues.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_CameraIssues_ShouldReportMissingDisabledAndMissingSerialNumber()
    {
        var requirements = new RuntimeStationProfileRequirements
        {
            RequiredCameras =
            [
                new RuntimeRequiredCamera { CameraId = "", NodeNames = ["BlankCam"] },
                new RuntimeRequiredCamera { CameraId = "cam-missing", NodeNames = ["MissingCam"] },
                new RuntimeRequiredCamera { CameraId = "cam-disabled", NodeNames = ["DisabledCam"] },
                new RuntimeRequiredCamera { CameraId = "cam-no-sn", NodeNames = ["NoSnCam"] }
            ]
        };

        var config = new AppConfig
        {
            Cameras =
            [
                new CameraBindingConfig { Id = "cam-disabled", IsEnabled = false, SerialNumber = "SN-001" },
                new CameraBindingConfig { Id = "cam-no-sn", IsEnabled = true, SerialNumber = "   " }
            ]
        };

        var result = RuntimeDevicePreflightEvaluator.Evaluate(requirements, config);

        result.IsReady.Should().BeFalse();
        result.Issues.Select(i => (i.ResourceType, i.ResourceId, i.Code)).Should().BeEquivalentTo(
        [
            ("Camera", "(unspecified)", "CAMERA_ID_MISSING"),
            ("Camera", "cam-missing", "CAMERA_NOT_FOUND"),
            ("Camera", "cam-disabled", "CAMERA_DISABLED"),
            ("Camera", "cam-no-sn", "CAMERA_SERIAL_MISSING")
        ]);
    }

    [Fact]
    public void Evaluate_PlcAndTcpIssues_ShouldReportProfileProtocolAddressPermissionAndOperationGaps()
    {
        var requirements = new RuntimeStationProfileRequirements
        {
            RequiredPlcProfiles =
            [
                new RuntimeRequiredPlcProfile { ProfileId = "plc-missing", Protocol = ExecutionPlcProtocols.SiemensS7 },
                new RuntimeRequiredPlcProfile { ProfileId = "plc-disabled", Protocol = ExecutionPlcProtocols.SiemensS7 },
                new RuntimeRequiredPlcProfile { ProfileId = "plc-wrong-proto", Protocol = ExecutionPlcProtocols.MitsubishiMc },
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-s7",
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding { Address = "DB1.DBW999", Operation = "Read", NeedRead = true },
                        new RuntimeRequiredPlcBinding { Address = "DB1.DBW100", Operation = "Write", NeedWrite = true }
                    ]
                },
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-modbus",
                    Protocol = ExecutionPlcProtocols.ModbusTcp,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding
                        {
                            Address = "100",
                            Operation = "Write",
                            NeedWrite = true,
                            FunctionCode = "WriteMultiple"
                        }
                    ]
                }
            ],
            RequiredTcpProfiles =
            [
                new RuntimeRequiredTcpProfile { ProfileId = "tcp-missing", RequiredOperations = ["SendOnly"] },
                new RuntimeRequiredTcpProfile { ProfileId = "tcp-disabled", RequiredOperations = ["SendOnly"] },
                new RuntimeRequiredTcpProfile { ProfileId = "tcp-restricted", RequiredOperations = ["SendOnly", "ReceiveOnly"] }
            ]
        };

        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile { Id = "plc-disabled", Enabled = false, Protocol = ExecutionPlcProtocols.SiemensS7 },
                    new PlcExecutionResourceProfile { Id = "plc-wrong-proto", Enabled = true, Protocol = ExecutionPlcProtocols.SiemensS7 },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding { Address = "DB1.DBW100", CanRead = true, CanWrite = false }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-modbus",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "100",
                                CanRead = true,
                                CanWrite = false,
                                AllowedFunctionCodes = ["ReadHolding"]
                            }
                        ]
                    }
                ],
                TcpProfiles =
                [
                    new TcpCommunicationProfile { Id = "tcp-disabled", Enabled = false },
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-restricted",
                        Enabled = true,
                        AllowedOperations = ["SendOnly"]
                    }
                ]
            }
        };

        var result = RuntimeDevicePreflightEvaluator.Evaluate(requirements, config);

        result.IsReady.Should().BeFalse();
        result.Issues.Select(i => (i.ResourceType, i.ResourceId, i.Code)).Should().BeEquivalentTo(
        [
            ("PLC", "plc-missing", "PLC_PROFILE_NOT_FOUND"),
            ("PLC", "plc-disabled", "PLC_PROFILE_DISABLED"),
            ("PLC", "plc-wrong-proto", "PLC_PROTOCOL_MISMATCH"),
            ("PLC", "plc-s7:DB1.DBW999", "PLC_ADDRESS_NOT_ALLOWED"),
            ("PLC", "plc-s7:DB1.DBW100", "PLC_WRITE_NOT_ALLOWED"),
            ("PLC", "plc-modbus:100", "PLC_FUNCTION_CODE_NOT_ALLOWED"),
            ("PLC", "plc-modbus:100", "PLC_WRITE_NOT_ALLOWED"),
            ("TCP", "tcp-missing", "TCP_PROFILE_NOT_FOUND"),
            ("TCP", "tcp-disabled", "TCP_PROFILE_DISABLED"),
            ("TCP", "tcp-restricted:ReceiveOnly", "TCP_OPERATION_NOT_ALLOWED")
        ]);
    }

    [Fact]
    public void EvaluatePlcWithResolver_ShouldDetectMissingAddressAndUnauthorizedWriteThroughServerResolver()
    {
        var config = CreateReadyConfig();
        config.ExecutionResources.PlcProfiles.Single(p => p.Id == "plc-s7").Bindings.Single().CanWrite = false;
        config.ExecutionResources.PlcProfiles.Single(p => p.Id == "plc-modbus").Bindings.Single().AllowedFunctionCodes = ["ReadHolding"];

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);

        var requirements = new RuntimeStationProfileRequirements
        {
            RequiredPlcProfiles =
            [
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-s7",
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding { Address = "DB1.DBW100", Operation = "ReadWrite", NeedRead = true, NeedWrite = true },
                        new RuntimeRequiredPlcBinding { Address = "DB2.DBW0", Operation = "Read", NeedRead = true }
                    ]
                },
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-modbus",
                    Protocol = ExecutionPlcProtocols.ModbusTcp,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding { Address = "100", Operation = "Write", NeedWrite = true, FunctionCode = "WriteSingle" }
                    ]
                }
            ]
        };

        var result = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);

        result.IsReady.Should().BeFalse();
        result.Issues.Select(i => (i.ResourceId, i.Code)).Should().BeEquivalentTo(
        [
            ("plc-s7:DB1.DBW100", "PLC_WRITE_NOT_ALLOWED"),
            ("plc-s7:DB2.DBW0", "PLC_ADDRESS_NOT_ALLOWED"),
            ("plc-modbus:100", "PLC_OPERATION_NOT_ALLOWED")
        ]);
        RuntimeDevicePreflightEvaluator.FormatCompactSummary(result).Should().Contain("等 3 项");
    }

    private static AppConfig CreateReadyConfig()
    {
        return new AppConfig
        {
            Cameras =
            [
                new CameraBindingConfig
                {
                    Id = "cam-top",
                    DisplayName = "Top Camera",
                    IsEnabled = true,
                    SerialNumber = "SN-TOP-001"
                }
            ],
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "127.0.0.1",
                        Port = 102,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "db1.dbw100",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 10
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-modbus",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "100",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 10,
                                AllowedFunctionCodes = ["ReadHolding", "WriteSingle"]
                            }
                        ]
                    }
                ],
                TcpProfiles =
                [
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-robot",
                        Enabled = true,
                        AllowedOperations = ["SendAndReceive", "SendOnly"]
                    },
                    new TcpCommunicationProfile
                    {
                        Id = "tcp-open-all",
                        Enabled = true,
                        AllowedOperations = []
                    }
                ]
            }
        };
    }

    private static RuntimePackageExporter CreateExporter()
    {
        var factory = Substitute.For<IOperatorFactory>();
        factory.GetSupportedOperatorTypes().Returns(
        [
            OperatorType.ImageAcquisition,
            OperatorType.SiemensS7Communication,
            OperatorType.MitsubishiMcCommunication,
            OperatorType.OmronFinsCommunication,
            OperatorType.ModbusCommunication,
            OperatorType.TcpCommunication,
            OperatorType.ForEach,
            OperatorType.ResultJudgment
        ]);
        return new RuntimePackageExporter(
            factory,
            NullLogger<RuntimePackageExporter>.Instance);
    }

    private static void AttachValidFinalDecision(OperatorFlowDto flow)
    {
        var judge = CreateOperatorDto("FinalJudge", OperatorType.ResultJudgment);
        var portId = Guid.NewGuid();
        judge.OutputPorts.Add(new PortDto
        {
            Id = portId,
            Name = "IsOk",
            Direction = PortDirection.Output,
            DataType = PortDataType.Boolean,
            IsRequired = false
        });
        flow.Operators.Add(judge);
        flow.DecisionConfiguration = new DecisionConfiguration
        {
            FinalDecisionBinding = new FinalDecisionBinding
            {
                SourceOperatorId = judge.Id,
                SourceOutputPortId = portId,
                SourceOutputName = "IsOk",
                DataType = DecisionValueType.Boolean,
                Rule = DecisionInterpretationRule.Boolean,
                TrueMeansOk = true
            }
        };
    }

    private static OperatorDto CreateOperatorDto(
        string name,
        OperatorType type,
        params ParameterDto[] parameters) =>
        CreateOperatorDto(name, type, isEnabled: true, parameters);

    [Fact]
    public void ExtractAndEvaluate_McReadExceedingMaxElementCount_ShouldFailBothLocalAndResolverPreflight()
    {
        var flow = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "McLengthExceedFlow",
            Operators =
            [
                CreateOperatorDto(
                    "MC批量读",
                    OperatorType.MitsubishiMcCommunication,
                    CreateParameter("ProfileId", "string", "plc-mc"),
                    CreateParameter("Address", "string", "D100"),
                    CreateParameter("Operation", "enum", "Read"),
                    CreateParameter("Length", "int", 2))
            ]
        };

        var requirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-mc-count", "sha256:mc");
        var requiredBinding = requirements.RequiredPlcProfiles.Single().RequiredBindings.Single();
        requiredBinding.MaxReadElementCount.Should().Be(2);

        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mc",
                        Name = "MC",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.MitsubishiMc,
                        Host = "127.0.0.1",
                        Port = 5002,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "D100",
                                DataType = "Word",
                                CanRead = true,
                                CanWrite = false,
                                MaxElementCount = 1
                            }
                        ]
                    }
                ]
            }
        };

        var localResult = RuntimeDevicePreflightEvaluator.Evaluate(requirements, config);
        localResult.IsReady.Should().BeFalse();
        localResult.Issues.Should().Contain(i => i.Code == "PLC_ELEMENT_COUNT_EXCEEDED" && i.ResourceId == "plc-mc:D100");

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);
        var resolverResult = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);
        resolverResult.IsReady.Should().BeFalse();
        resolverResult.Issues.Should().Contain(i => i.ResourceId == "plc-mc:D100");

        // 放宽本地授权上限到 2 后，两条预检路径均通过
        config.ExecutionResources.PlcProfiles[0].Bindings[0].MaxElementCount = 2;
        RuntimeDevicePreflightEvaluator.Evaluate(requirements, config).IsReady.Should().BeTrue();
        RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver).IsReady.Should().BeTrue();
    }

    [Fact]
    public void Evaluate_MultiWordDataTypesAndModbusWriteSingle_ShouldValidateProtocolUnitExpansion()
    {
        var flow = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "MultiWordPreflightFlow",
            Operators =
            [
                CreateOperatorDto(
                    "MC读浮点",
                    OperatorType.MitsubishiMcCommunication,
                    CreateParameter("ProfileId", "string", "plc-mc-float"),
                    CreateParameter("Address", "string", "D100"),
                    CreateParameter("Operation", "enum", "Read"),
                    CreateParameter("Length", "int", 1)),
                CreateOperatorDto(
                    "S7读浮点",
                    OperatorType.SiemensS7Communication,
                    CreateParameter("ProfileId", "string", "plc-s7-float"),
                    CreateParameter("Address", "string", "DB1.DBW0"),
                    CreateParameter("Operation", "enum", "Read"),
                    CreateParameter("Length", "int", 1)),
                CreateOperatorDto(
                    "Modbus单写浮点",
                    OperatorType.ModbusCommunication,
                    CreateParameter("ProfileId", "string", "plc-mb-float"),
                    CreateParameter("RegisterAddress", "int", 10),
                    CreateParameter("FunctionCode", "enum", "WriteSingle"),
                    CreateParameter("WriteValue", "string", "1.5"))
            ]
        };

        var requirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-multiword", "sha256:mw");
        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mc-float",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.MitsubishiMc,
                        Host = "127.0.0.1",
                        Port = 5002,
                        Bindings = [new PlcExecutionResourceBinding { Address = "D100", DataType = "Float", CanRead = true, MaxElementCount = 1 }]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7-float",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "127.0.0.1",
                        Port = 102,
                        CpuType = "S71200",
                        Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Float", CanRead = true, MaxElementCount = 1 }]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mb-float",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 1502,
                        UnitId = 1,
                        Bindings = [new PlcExecutionResourceBinding { Address = "10", DataType = "Float", CanWrite = true, MaxElementCount = 2, AllowedFunctionCodes = ["WriteSingle"] }]
                    }
                ]
            }
        };

        var localResult = RuntimeDevicePreflightEvaluator.Evaluate(requirements, config);
        localResult.IsReady.Should().BeFalse();
        localResult.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mc-float:D100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-float:DB1.DBW0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mb-float:10", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);
        var resolverResult = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);
        resolverResult.IsReady.Should().BeFalse();
        resolverResult.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mc-float:D100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-float:DB1.DBW0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mb-float:10", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);
    }

    [Fact]
    public void Evaluate_S7StringReadMatchingMaxElementCount_ShouldPassBothLocalAndResolverPreflight()
    {
        var requirements = new RuntimeStationProfileRequirements
        {
            RequiredPlcProfiles =
            [
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-s7-str",
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding
                        {
                            Address = "DB1.DBB0",
                            Operation = "Read",
                            NeedRead = true,
                            MaxReadElementCount = 10
                        }
                    ]
                }
            ]
        };

        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7-str",
                        Name = "S7 String PLC",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "127.0.0.1",
                        Port = 102,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "DB1.DBB0",
                                DataType = "String",
                                CanRead = true,
                                CanWrite = false,
                                MaxElementCount = 10
                            }
                        ]
                    }
                ]
            }
        };
        config.Normalize();

        // 1. Length=10 与 MaxElementCount=10 精确匹配，不应按数值字宽翻倍为 20
        var localReady = RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, config);
        localReady.IsReady.Should().BeTrue();
        localReady.Issues.Should().BeEmpty();

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);
        var resolverReady = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);
        resolverReady.IsReady.Should().BeTrue();
        resolverReady.Issues.Should().BeEmpty();

        // 2. Length=11 超出 MaxElementCount=10 时仍须在两条路径均报错
        requirements.RequiredPlcProfiles[0].RequiredBindings[0].MaxReadElementCount = 11;
        RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, config).Issues
            .Should().Contain(i => i.ResourceId == "plc-s7-str:DB1.DBB0" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");
        RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver).Issues
            .Should().Contain(i => i.ResourceId == "plc-s7-str:DB1.DBB0" && i.Code == "RESOURCE_PLC_COUNT_NOT_AUTHORIZED");

        // 3. Length=255 超出 S7 STRING 协议上限 254 时即使 MaxElementCount 足够也必须报错
        config.ExecutionResources.PlcProfiles[0].Bindings[0].MaxElementCount = 300;
        requirements.RequiredPlcProfiles[0].RequiredBindings[0].MaxReadElementCount = 255;
        RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, config).Issues
            .Should().Contain(i => i.ResourceId == "plc-s7-str:DB1.DBB0" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");
        RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver).Issues
            .Should().Contain(i => i.ResourceId == "plc-s7-str:DB1.DBB0" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");
    }

    [Fact]
    public void Evaluate_WithActiveSiteProfileLengthOverride_ShouldReflectEffectiveFlowRequirements()
    {
        var mcOpId = Guid.NewGuid();
        var package = new RuntimePackage
        {
            RootPath = Path.GetTempPath(),
            Manifest = new RuntimePackageManifest
            {
                PackageId = "pkg-override-preflight",
                PackageName = "Override PreFlight Package",
                FlowHash = "overridehash123"
            },
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "mc-override-flow",
                Operators =
                [
                    new OperatorDto
                    {
                        Id = mcOpId,
                        Name = "读配方",
                        Type = OperatorType.MitsubishiMcCommunication,
                        IsEnabled = true,
                        Parameters =
                        [
                            CreateParameter("ProfileId", "string", "plc-mc-ov"),
                            CreateParameter("Address", "string", "D100"),
                            CreateParameter("Operation", "enum", "Read"),
                            CreateParameter("Length", "int", 1)
                        ]
                    }
                ]
            },
            FlowBytes = [],
            RuntimeProfile = new RuntimeProfile(),
            ValidationReport = new RuntimeValidationReport(),
            ParameterSchema = new RuntimeParameterSchema
            {
                PackageId = "pkg-override-preflight",
                FlowHash = "overridehash123",
                Parameters =
                [
                    new RuntimeParameterDefinition
                    {
                        Id = "mc_read_length",
                        OperatorId = mcOpId,
                        OperatorName = "读配方",
                        ParameterName = "Length",
                        DisplayName = "读取长度",
                        SiteTunable = true,
                        ValueType = RuntimeParameterValueType.Number,
                        RequiresInteger = true,
                        DefaultValue = JsonSerializer.SerializeToElement(1),
                        Min = 1,
                        Max = 10
                    }
                ]
            },
            DefaultSiteProfile = new RuntimeSiteProfile(),
            GlobalVariables = new ProjectGlobalVariableSchema(),
            DeviceRequirements = new RuntimeStationProfileRequirements
            {
                SchemaVersion = 1,
                PackageId = "pkg-override-preflight",
                FlowHash = "overridehash123",
                RequiredPlcProfiles =
                [
                    new RuntimeRequiredPlcProfile
                    {
                        ProfileId = "plc-mc-ov",
                        Protocol = ExecutionPlcProtocols.MitsubishiMc,
                        RequiredBindings =
                        [
                            new RuntimeRequiredPlcBinding
                            {
                                Address = "D100",
                                Operation = "Read",
                                NeedRead = true,
                                MaxReadElementCount = 1
                            }
                        ]
                    }
                ]
            }
        };

        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mc-ov",
                        Name = "MC Override PLC",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.MitsubishiMc,
                        Host = "127.0.0.1",
                        Port = 5000,
                        ByteOrder = "Default",
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "D100",
                                DataType = "Word",
                                CanRead = true,
                                CanWrite = false,
                                MaxElementCount = 1
                            }
                        ]
                    }
                ]
            }
        };
        config.Normalize();

        // 1. 无现场覆盖时，导出 Length=1 满足 MaxElementCount=1
        RuntimeDevicePreflightEvaluator.Evaluate(package, config).IsReady.Should().BeTrue();

        // 2. 现场把 Length 覆盖为 2 时，必须基于生效流程报超限
        var enlargedProfile = new RuntimeSiteProfile
        {
            PackageId = "pkg-override-preflight",
            FlowHash = "overridehash123",
            Revision = 2,
            Overrides =
            [
                new RuntimeParameterOverride
                {
                    ParameterId = "mc_read_length",
                    Value = JsonSerializer.SerializeToElement(2)
                }
            ]
        };
        var enlargedResult = RuntimeDevicePreflightEvaluator.Evaluate(package, config, enlargedProfile);
        enlargedResult.IsReady.Should().BeFalse();
        enlargedResult.Issues.Should().Contain(i =>
            i.ResourceId == "plc-mc-ov:D100" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");

        // 3. 反之，导出持久化需求超限（Length=2）但现场覆盖降为 Length=1 时，预检应通过
        package.Flow.Operators[0].Parameters.Single(p => p.Name == "Length").Value = 2;
        package.DeviceRequirements!.RequiredPlcProfiles[0].RequiredBindings[0].MaxReadElementCount = 2;
        RuntimeDevicePreflightEvaluator.Evaluate(package, config).IsReady.Should().BeFalse();

        var reducedProfile = new RuntimeSiteProfile
        {
            PackageId = "pkg-override-preflight",
            FlowHash = "overridehash123",
            Revision = 3,
            Overrides =
            [
                new RuntimeParameterOverride
                {
                    ParameterId = "mc_read_length",
                    Value = JsonSerializer.SerializeToElement(1)
                }
            ]
        };
        var reducedResult = RuntimeDevicePreflightEvaluator.Evaluate(package, config, reducedProfile);
        reducedResult.IsReady.Should().BeTrue();
        reducedResult.Issues.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_S7DbrAndEaAliasesAndFinsEmWordAddress_ShouldMatchExecutionAddressWidths()
    {
        var requirements = new RuntimeStationProfileRequirements
        {
            RequiredPlcProfiles =
            [
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-s7-widths",
                    Protocol = ExecutionPlcProtocols.SiemensS7,
                    RequiredBindings =
                    [
                        new RuntimeRequiredPlcBinding { Address = "DB1.DBR0", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 },
                        new RuntimeRequiredPlcBinding { Address = "ED0", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 },
                        new RuntimeRequiredPlcBinding { Address = "AD4", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 },
                        new RuntimeRequiredPlcBinding { Address = "EW0", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 },
                        new RuntimeRequiredPlcBinding { Address = "E10", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 }
                    ]
                },
                new RuntimeRequiredPlcProfile
                {
                    ProfileId = "plc-fins-em",
                    Protocol = ExecutionPlcProtocols.OmronFins,
                    RequiredBindings =
                    [
                        // EM0.100 是字地址（含 Bank 分隔点），读取 Float 必须展开为 2 个字
                        new RuntimeRequiredPlcBinding { Address = "EM0.100", Operation = "Read", NeedRead = true, MaxReadElementCount = 1 }
                    ]
                }
            ]
        };

        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7-widths",
                        Name = "S7 Widths PLC",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "127.0.0.1",
                        Port = 102,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding { Address = "DB1.DBR0", DataType = "Float", CanRead = true, MaxElementCount = 1 },
                            new PlcExecutionResourceBinding { Address = "ED0", DataType = "Float", CanRead = true, MaxElementCount = 1 },
                            new PlcExecutionResourceBinding { Address = "AD4", DataType = "Int32", CanRead = true, MaxElementCount = 1 },
                            new PlcExecutionResourceBinding { Address = "EW0", DataType = "Word", CanRead = true, MaxElementCount = 1 },
                            new PlcExecutionResourceBinding { Address = "E10", DataType = "Word", CanRead = true, MaxElementCount = 1 }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-fins-em",
                        Name = "FINS EM PLC",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.OmronFins,
                        Host = "127.0.0.1",
                        Port = 9600,
                        ByteOrder = "Default",
                        Bindings =
                        [
                            new PlcExecutionResourceBinding { Address = "EM0.100", DataType = "Float", CanRead = true, MaxElementCount = 1 }
                        ]
                    }
                ]
            }
        };
        config.Normalize();

        var local = RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, config);
        // S7 全部 5 个地址（含 DBR / ED / AD / EW / E）均应以 1 单元通过，仅 FINS EM0.100 Float 超限报 1 项
        local.IsReady.Should().BeFalse();
        local.Issues.Should().ContainSingle(i =>
            i.ResourceId == "plc-fins-em:EM0.100" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(configService);
        var resolved = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);
        resolved.IsReady.Should().BeFalse();
        resolved.Issues.Should().ContainSingle(i =>
            i.ResourceId == "plc-fins-em:EM0.100" && i.Code == "PLC_ELEMENT_COUNT_EXCEEDED");
    }

    [Fact]
    public void ExtractAndEvaluate_ModbusAndStandardPlcStaticStringWrite_ShouldValidateEncodedRegisterOrWordCount()
    {
        var flow = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "string-write-preflight",
            Operators =
            [
                CreateOperatorDto(
                    "ModbusWriteHello",
                    OperatorType.ModbusCommunication,
                    isEnabled: true,
                    CreateParameter("ProfileId", "string", "plc-mb-str"),
                    CreateParameter("RegisterAddress", "int", 100),
                    CreateParameter("FunctionCode", "enum", "WriteMultiple"),
                    CreateParameter("WriteValue", "string", "HELLO")),
                CreateOperatorDto(
                    "S7WriteHello",
                    OperatorType.SiemensS7Communication,
                    isEnabled: true,
                    CreateParameter("ProfileId", "string", "plc-s7-strw"),
                    CreateParameter("Address", "string", "DB1.DBB0"),
                    CreateParameter("Operation", "enum", "Write"),
                    CreateParameter("WriteValue", "string", "HELLO")),
                CreateOperatorDto(
                    "McWriteHello",
                    OperatorType.MitsubishiMcCommunication,
                    isEnabled: true,
                    CreateParameter("ProfileId", "string", "plc-mc-strw"),
                    CreateParameter("Address", "string", "D100"),
                    CreateParameter("Operation", "enum", "Write"),
                    CreateParameter("WriteValue", "string", "HELLO"))
            ]
        };

        var requirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-strw", "hash-strw");
        requirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-mb-str")
            .RequiredBindings.Single().MaxWriteStringByteLength.Should().Be(5);
        requirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-s7-strw")
            .RequiredBindings.Single().MaxWriteStringByteLength.Should().Be(5);
        requirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-mc-strw")
            .RequiredBindings.Single().MaxWriteStringByteLength.Should().Be(5);

        // 1. 授权不足：Modbus "HELLO" 需 3 寄存器 (>1)，S7 需 5 字节 (>4)，MC 需 3 字 (>2)
        var insufficientConfig = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mb-str", Name = "MB String", Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp, Host = "127.0.0.1", Port = 502, UnitId = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "100", DataType = "String", CanRead = false, CanWrite = true,
                                MaxElementCount = 1, AllowedFunctionCodes = ["WriteMultiple"]
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7-strw", Name = "S7 String", Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7, Host = "127.0.0.1", Port = 102, CpuType = "S71200", Rack = 0, Slot = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "DB1.DBB0", DataType = "String", CanRead = false, CanWrite = true,
                                MaxElementCount = 4
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mc-strw", Name = "MC String", Enabled = true,
                        Protocol = ExecutionPlcProtocols.MitsubishiMc, Host = "127.0.0.1", Port = 5000, ByteOrder = "Default",
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "D100", DataType = "String", CanRead = false, CanWrite = true,
                                MaxElementCount = 2
                            }
                        ]
                    }
                ]
            }
        };
        insufficientConfig.Normalize();

        var localFail = RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, insufficientConfig);
        localFail.IsReady.Should().BeFalse();
        localFail.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mb-str:100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-strw:DB1.DBB0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mc-strw:D100", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);

        var cfgSvc = Substitute.For<IConfigurationService>();
        cfgSvc.GetCurrent().Returns(insufficientConfig);
        var resolver = new ServerExecutionResourceProfileResolver(cfgSvc);
        var resolverFail = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver);
        resolverFail.IsReady.Should().BeFalse();
        resolverFail.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mb-str:100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-strw:DB1.DBB0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mc-strw:D100", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);

        // 2. 放宽至精确匹配编码单元数（Modbus=3, S7=5, MC=3）后双路径均通过
        insufficientConfig.ExecutionResources.PlcProfiles[0].Bindings[0].MaxElementCount = 3;
        insufficientConfig.ExecutionResources.PlcProfiles[1].Bindings[0].MaxElementCount = 5;
        insufficientConfig.ExecutionResources.PlcProfiles[2].Bindings[0].MaxElementCount = 3;

        RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, insufficientConfig).IsReady.Should().BeTrue();
        RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver).IsReady.Should().BeTrue();

        // 3. 带尾部空格的静态字符串 "HELLO  "（7 字节）不得被 Trim，Modbus 需 4 寄存器、S7 需 7 字节、MC 需 4 字
        flow.Operators[0].Parameters.Single(p => p.Name == "WriteValue").Value = "HELLO  ";
        flow.Operators[1].Parameters.Single(p => p.Name == "WriteValue").Value = "HELLO  ";
        flow.Operators[2].Parameters.Single(p => p.Name == "WriteValue").Value = "HELLO  ";
        var paddedRequirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-strw", "hash-strw");
        paddedRequirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-mb-str")
            .RequiredBindings.Single().MaxWriteStringByteLength.Should().Be(7);

        var paddedLocalFail = RuntimeDevicePreflightEvaluator.EvaluatePlc(paddedRequirements, insufficientConfig);
        paddedLocalFail.IsReady.Should().BeFalse();
        paddedLocalFail.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mb-str:100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-strw:DB1.DBB0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mc-strw:D100", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);

        var paddedResolverFail = RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(paddedRequirements, resolver);
        paddedResolverFail.IsReady.Should().BeFalse();
        paddedResolverFail.Issues.Select(i => (i.ResourceId, i.Code)).Should().Contain(
        [
            ("plc-mb-str:100", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-s7-strw:DB1.DBB0", "PLC_ELEMENT_COUNT_EXCEEDED"),
            ("plc-mc-strw:D100", "PLC_ELEMENT_COUNT_EXCEEDED")
        ]);
    }

    [Fact]
    public void ExtractAndEvaluate_ConnectedDynamicWriteInput_ShouldNotTreatLeftoverStaticPayloadAsMandatoryCount()
    {
        var judgeId = Guid.NewGuid();
        var judgeOutPortId = Guid.NewGuid();
        var mbId = Guid.NewGuid();
        var mbDataPortId = Guid.NewGuid();
        var s7Id = Guid.NewGuid();
        var s7DataPortId = Guid.NewGuid();

        var flow = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "dynamic-write-override",
            Operators =
            [
                new OperatorDto
                {
                    Id = judgeId,
                    Name = "结果判定",
                    Type = OperatorType.ResultJudgment,
                    IsEnabled = true,
                    OutputPorts = [new PortDto { Id = judgeOutPortId, Name = "JudgmentValue", DataType = PortDataType.String }]
                },
                new OperatorDto
                {
                    Id = mbId,
                    Name = "Modbus动态写",
                    Type = OperatorType.ModbusCommunication,
                    IsEnabled = true,
                    InputPorts = [new PortDto { Id = mbDataPortId, Name = "Data", DataType = PortDataType.Any }],
                    Parameters =
                    [
                        CreateParameter("ProfileId", "string", "plc-mb-dyn"),
                        CreateParameter("RegisterAddress", "int", 10),
                        CreateParameter("FunctionCode", "enum", "WriteMultiple"),
                        CreateParameter("WriteValue", "string", "1,2,3")
                    ]
                },
                new OperatorDto
                {
                    Id = s7Id,
                    Name = "S7动态写",
                    Type = OperatorType.SiemensS7Communication,
                    IsEnabled = true,
                    InputPorts = [new PortDto { Id = s7DataPortId, Name = "Data", DataType = PortDataType.Any }],
                    Parameters =
                    [
                        CreateParameter("ProfileId", "string", "plc-s7-dyn"),
                        CreateParameter("Address", "string", "DB1.DBB0"),
                        CreateParameter("Operation", "enum", "Write"),
                        CreateParameter("WriteValue", "string", "LONG_LEFTOVER_STATIC_TEXT")
                    ]
                }
            ],
            Connections =
            [
                new OperatorConnectionDto { Id = Guid.NewGuid(), SourceOperatorId = judgeId, SourcePortId = judgeOutPortId, TargetOperatorId = mbId, TargetPortId = mbDataPortId },
                new OperatorConnectionDto { Id = Guid.NewGuid(), SourceOperatorId = judgeId, SourcePortId = judgeOutPortId, TargetOperatorId = s7Id, TargetPortId = s7DataPortId }
            ]
        };

        var requirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-dyn", "hash-dyn");
        var mbBinding = requirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-mb-dyn").RequiredBindings.Single();
        mbBinding.MaxWriteElementCount.Should().Be(1);
        mbBinding.MaxWriteStringByteLength.Should().Be(0);

        var s7Binding = requirements.RequiredPlcProfiles.Single(p => p.ProfileId == "plc-s7-dyn").RequiredBindings.Single();
        s7Binding.MaxWriteElementCount.Should().Be(1);
        s7Binding.MaxWriteStringByteLength.Should().Be(0);

        var singleElementStationConfig = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-mb-dyn", Name = "MB Single", Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp, Host = "127.0.0.1", Port = 502, UnitId = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "10", DataType = "Int16", CanRead = false, CanWrite = true,
                                MaxElementCount = 1, AllowedFunctionCodes = ["WriteMultiple"]
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "plc-s7-dyn", Name = "S7 Single", Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7, Host = "127.0.0.1", Port = 102, CpuType = "S71200", Rack = 0, Slot = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "DB1.DBB0", DataType = "String", CanRead = false, CanWrite = true,
                                MaxElementCount = 1
                            }
                        ]
                    }
                ]
            }
        };
        singleElementStationConfig.Normalize();

        RuntimeDevicePreflightEvaluator.EvaluatePlc(requirements, singleElementStationConfig).IsReady.Should().BeTrue();

        var cfgSvc = Substitute.For<IConfigurationService>();
        cfgSvc.GetCurrent().Returns(singleElementStationConfig);
        var resolver = new ServerExecutionResourceProfileResolver(cfgSvc);
        RuntimeDevicePreflightEvaluator.EvaluatePlcWithResolver(requirements, resolver).IsReady.Should().BeTrue();
    }

    private static OperatorDto CreateOperatorDto(
        string name,
        OperatorType type,
        bool isEnabled,
        params ParameterDto[] parameters)
    {
        return new OperatorDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            Type = type,
            IsEnabled = isEnabled,
            Parameters = parameters.ToList()
        };
    }

    private static ParameterDto CreateParameter(string name, string dataType, object? value)
    {
        return new ParameterDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            DisplayName = name,
            DataType = dataType,
            Value = value,
            DefaultValue = value
        };
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "ClearVisionPreflightTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
