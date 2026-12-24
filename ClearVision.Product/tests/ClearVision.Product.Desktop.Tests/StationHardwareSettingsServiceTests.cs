using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Station;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationHardwareSettingsServiceTests
{
    [Fact]
    public async Task ApplyCurrentAsync_ShouldLoadLocalCameraBindingsIntoRuntimeManager()
    {
        var configService = new InMemoryAppConfigAuthority(new AppConfig
        {
            Cameras =
            [
                new CameraBindingConfig
                {
                    Id = "cam-line-a",
                    DisplayName = "Line A",
                    SerialNumber = "SN-A",
                    ExposureTimeUs = 8200,
                    GainDb = 2.5
                }
            ],
            ActiveCameraId = "cam-line-a",
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "fins-main",
                        Name = "FINS Main",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.OmronFins,
                        Host = "192.168.30.20",
                        Port = 9600,
                        Bindings = [new PlcExecutionResourceBinding { Address = "DM100", DataType = "Word", CanRead = true }]
                    }
                ]
            }
        });

        var cameraManager = Substitute.For<ICameraManager>();
        var sut = CreateService(configService, cameraManager);

        await sut.ApplyCurrentAsync();

        cameraManager.Received(1).LoadBindings(
            Arg.Is<List<CameraBindingConfig>>(bindings =>
                bindings.Count == 1 &&
                bindings[0].Id == "cam-line-a" &&
                bindings[0].SerialNumber == "SN-A" &&
                Math.Abs(bindings[0].ExposureTimeUs - 8200) < 0.01),
            "cam-line-a");
        configService.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task SaveCameraBindingsAsync_ShouldPersistAndPreserveUnifiedCommunicationProfiles()
    {
        var currentConfig = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "s7-line-1",
                        Name = "S7 Line 1",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "192.168.10.5",
                        Port = 102,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Word", CanRead = true }]
                    }
                ]
            }
        };
        var configService = new InMemoryAppConfigAuthority(currentConfig);
        var cameraManager = Substitute.For<ICameraManager>();
        var sut = CreateService(configService, cameraManager);

        var inputBindings = new List<CameraBindingConfig>
        {
            new()
            {
                Id = " cam-disabled ",
                DisplayName = " Disabled Camera ",
                SerialNumber = " SN-DISABLED ",
                TriggerMode = "External",
                HardwareTriggerSource = "Line2",
                TargetFrameRateFps = 45,
                IsEnabled = false
            },
            new()
            {
                Id = "cam-enabled",
                DisplayName = "",
                SerialNumber = "SN-ENABLED",
                IsEnabled = true,
                TriggerMode = "Software",
                SoftwareTriggerSource = "SerialPhotoelectric",
                SerialPhotoelectricPortName = " COM7 ",
                SerialPhotoelectricBaudRate = 115200,
                SerialPhotoelectricDebounceMs = 120,
                SerialPhotoelectricTimeoutMs = 45000,
                IgnoreSerialPhotoelectricTriggerWhileBusy = false
            }
        };

        var snapshot = await sut.SaveCameraBindingsAsync(inputBindings, "missing-active", 0);
        var savedConfig = configService.GetCurrent();

        savedConfig.ActiveCameraId.Should().Be("cam-enabled");
        savedConfig.Cameras.Should().HaveCount(2);
        savedConfig.ExecutionResources.PlcProfiles.Should().ContainSingle(p => p.Id == "s7-line-1" && p.Host == "192.168.10.5");
        snapshot.ActiveCameraId.Should().Be("cam-enabled");
        snapshot.PlcProfiles.Should().ContainSingle(p => p.Id == "s7-line-1");
    }

    [Fact]
    public async Task SaveCommunicationProfilesAsync_ShouldPersistUnifiedProfilesAndKeepCameraBindings()
    {
        var configService = new InMemoryAppConfigAuthority(new AppConfig
        {
            Cameras = [new CameraBindingConfig { Id = "cam-main", DisplayName = "Main", SerialNumber = "SN-MAIN" }],
            ActiveCameraId = "cam-main"
        });
        var cameraManager = Substitute.For<ICameraManager>();
        var lifecycle = Substitute.For<ICommunicationLifecycleCoordinator>();
        var sut = CreateService(configService, cameraManager, lifecycle);

        var plcProfiles = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "modbus-line-1",
                Name = "Modbus Line 1",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = "10.20.30.40",
                Port = 502,
                UnitId = 1,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "100",
                        DataType = "Int16",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 10,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle"]
                    }
                ]
            }
        };
        var tcpProfiles = new List<TcpCommunicationProfile>
        {
            new()
            {
                Id = "robot-tcp",
                Name = "Robot TCP",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "10.20.30.50",
                RemotePort = 9000,
                TimeoutMs = 3000
            }
        };
        var serialProfiles = new List<SerialExecutionResourceProfile>
        {
            new()
            {
                Id = "scanner-1",
                Name = "Scanner 1",
                Enabled = true,
                PortName = "COM3",
                BaudRate = 115200,
                DataBits = 8,
                StopBits = "One",
                Parity = "None"
            }
        };

        var snapshot = await sut.SaveCommunicationProfilesAsync(plcProfiles, tcpProfiles, serialProfiles, 0);
        var saved = configService.GetCurrent();

        saved.Cameras.Should().ContainSingle(c => c.Id == "cam-main");
        saved.ExecutionResources.PlcProfiles.Should().ContainSingle(p => p.Id == "modbus-line-1");
        saved.ExecutionResources.TcpProfiles.Should().ContainSingle(p => p.Id == "robot-tcp");
        saved.ExecutionResources.SerialProfiles.Should().ContainSingle(p => p.Id == "scanner-1");
        snapshot.PlcProfiles.Should().ContainSingle(p => p.Id == "modbus-line-1");
        await lifecycle.Received(1).OnProfilesUpdatedAsync(Arg.Any<ExecutionResourceProfilesConfig>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveCommunicationProfilesAsync_WithInvalidProfile_ShouldRejectAndNotPersist()
    {
        var configService = new InMemoryAppConfigAuthority(new AppConfig());
        var cameraManager = Substitute.For<ICameraManager>();
        var sut = CreateService(configService, cameraManager);

        var invalidPlc = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "bad-s7",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.SiemensS7,
                Host = "",
                Port = 102,
                Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Word", CanRead = true }]
            }
        };

        var act = async () => await sut.SaveCommunicationProfilesAsync(invalidPlc, [], [], 0);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*APP_CONFIG_VALIDATION_FAILED*");
        configService.MutationCount.Should().Be(0);
    }

    [Fact]
    public async Task TestPlcConnectionAsync_ShouldUsePersistedProfileViaSharedService()
    {
        var configService = new InMemoryAppConfigAuthority(new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "s7-main",
                        Name = "S7 Main",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "192.0.2.44",
                        Port = 1102,
                        CpuType = "S71500",
                        Rack = 2,
                        Slot = 3,
                        Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW0", DataType = "Word", CanRead = true }]
                    }
                ]
            }
        });

        var cameraManager = Substitute.For<ICameraManager>();
        PlcExecutionResourceProfile? probed = null;
        var profileService = new CommunicationProfileService(
            configService,
            Substitute.For<ICommunicationLifecycleCoordinator>(),
            NullLogger<CommunicationProfileService>.Instance,
            (profile, _) =>
            {
                probed = profile;
                return Task.FromResult((true, "connected"));
            });
        var sut = new StationHardwareSettingsService(
            configService,
            cameraManager,
            profileService,
            NullLogger<StationHardwareSettingsService>.Instance);

        var result = await sut.TestPlcConnectionAsync("s7-main", CancellationToken.None);

        result.Success.Should().BeTrue();
        probed.Should().NotBeNull();
        probed!.Host.Should().Be("192.0.2.44");
        probed.Port.Should().Be(1102);
        probed.Slot.Should().Be(3);
    }

    private static StationHardwareSettingsService CreateService(
        IConfigurationService configurationService,
        ICameraManager cameraManager,
        ICommunicationLifecycleCoordinator? lifecycle = null)
    {
        var profileService = new CommunicationProfileService(
            configurationService,
            lifecycle ?? Substitute.For<ICommunicationLifecycleCoordinator>(),
            NullLogger<CommunicationProfileService>.Instance);
        return new StationHardwareSettingsService(
            configurationService,
            cameraManager,
            profileService,
            NullLogger<StationHardwareSettingsService>.Instance);
    }
}
