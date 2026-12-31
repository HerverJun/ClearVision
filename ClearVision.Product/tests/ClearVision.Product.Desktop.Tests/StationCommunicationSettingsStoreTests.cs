using System.Text.Json;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationCommunicationSettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "clearvision-station-communication-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveSettings_ShouldAtomicallyPersistStudioOnlyAndClearLegacyLocalStationFlags()
    {
        var store = new StationCommunicationSettingsStore(_root);
        var running = new StationIngressOptions
        {
            Enabled = false,
            ListenMode = StationIngressListenMode.Loopback,
            Port = 5000,
            SharedToken = string.Empty,
            AllowInsecureDevelopment = false
        };

        var result = store.SaveSettings(
            new StationCommunicationSettingsUpdateRequest
            {
                Mode = "LocalLoopback",
                Port = 5010,
                LanHost = "192.168.1.20",
                LocalStationSyncEnabled = true
            },
            running);

        result.Success.Should().BeTrue();
        result.Settings.Should().NotBeNull();
        result.Settings!.Mode.Should().Be("LocalLoopback");
        result.Settings.LocalStationSyncEnabled.Should().BeFalse();
        result.Settings.RequiresRestart.Studio.Should().BeTrue();
        result.Settings.RequiresRestart.LocalStation.Should().BeFalse();
        result.Settings.Paths.LocalStation.Should().BeEmpty();
        result.Settings.Token.HasToken.Should().BeTrue();

        File.Exists(store.StudioSettingsPath).Should().BeTrue();
        File.Exists(store.StationSyncSettingsPath).Should().BeFalse();
        File.Exists(store.StudioSettingsPath + ".station-communication.commit.json").Should().BeFalse();
        Directory.Exists(store.StudioSettingsPath + ".station-communication.generations").Should().BeFalse();

        using var studioDocument = JsonDocument.Parse(File.ReadAllText(store.StudioSettingsPath));
        var generationId = studioDocument.RootElement.GetProperty("GenerationId").GetString();
        generationId.Should().MatchRegex("^[0-9a-f]{32}$");
        var ingress = studioDocument.RootElement.GetProperty("StationIngress");
        ingress.GetProperty("Enabled").GetBoolean().Should().BeTrue();
        ingress.GetProperty("ListenMode").GetString().Should().Be("Loopback");
        ingress.GetProperty("Port").GetInt32().Should().Be(5010);
        ingress.GetProperty("SharedToken").GetString().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public void SaveSettings_WhenOnlyTokenOrAuthModeChangesOnSamePort_ShouldHotApplyWithoutStudioRestart()
    {
        var store = new StationCommunicationSettingsStore(_root);
        var running = new StationIngressOptions
        {
            Enabled = true,
            ListenMode = StationIngressListenMode.Lan,
            AuthMode = StationIngressAuthMode.SharedToken,
            Port = 5025,
            SharedToken = "initial-token",
            BoundAnyIp = true
        };

        var saveResult = store.SaveSettings(
            new StationCommunicationSettingsUpdateRequest
            {
                Mode = "LanController",
                AuthMode = "TrustedLan",
                Port = 5025,
                LanHost = "10.0.0.25"
            },
            running);

        saveResult.Success.Should().BeTrue();
        saveResult.Settings!.RequiresRestart.Studio.Should().BeFalse();
        saveResult.Settings.RequiresRestart.LocalStation.Should().BeFalse();

        store.TryHotApplyToRunningIngress(running).Should().BeTrue();
        running.AuthMode.Should().Be(StationIngressAuthMode.TrustedLan);
        running.SharedToken.Should().BeEmpty();
    }

    [Fact]
    public void RevealAndRegenerateToken_ShouldRespectTrustedLanAndUpdateStudioConfig()
    {
        var store = new StationCommunicationSettingsStore(_root);
        var running = new StationIngressOptions { Port = 5030 };

        var firstSave = store.SaveSettings(
            new StationCommunicationSettingsUpdateRequest
            {
                Mode = "LanController",
                AuthMode = "SharedToken",
                Port = 5030,
                SharedToken = "initial-secret-token"
            },
            running);
        firstSave.Success.Should().BeTrue();

        var revealed = store.RevealToken(running);
        revealed.Success.Should().BeTrue();
        revealed.Token.Should().Be("initial-secret-token");

        var regenerated = store.RegenerateToken(running);
        regenerated.Success.Should().BeTrue();
        regenerated.Token.Should().NotBe("initial-secret-token");
        regenerated.Token.Should().MatchRegex("^[0-9a-f]{32}$");

        var switchToTrusted = store.SaveSettings(
            new StationCommunicationSettingsUpdateRequest
            {
                Mode = "LanController",
                AuthMode = "TrustedLan",
                Port = 5030
            },
            running);
        switchToTrusted.Success.Should().BeTrue();

        var blockedRegen = store.RegenerateToken(running);
        blockedRegen.Success.Should().BeFalse();
        blockedRegen.Errors.Should().ContainSingle(e => e.Field == "authMode");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
