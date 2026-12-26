using ClearVision.Product.Station;
using FluentAssertions;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StationLocalSettingsStoreTests
{
    [Fact]
    public void Load_ShouldRecoverFromBackup_WhenPrimarySettingsJsonIsCorrupt()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationLocalSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var store = new StationLocalSettingsStore(root);
            store.UpdateStationIdentity("station-stable", "line-a");
            File.Copy(
                Path.Combine(root, "station-settings.json"),
                Path.Combine(root, "station-settings.json.bak"),
                overwrite: true);
            File.WriteAllText(Path.Combine(root, "station-settings.json"), "{not-valid-json");

            var recovered = new StationLocalSettingsStore(root);

            recovered.Current.StationId.Should().Be("station-stable");
            recovered.Current.LineName.Should().Be("line-a");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolvePersistedStationIdentity_ShouldPreserveExistingId_WhenInputIsEmpty()
    {
        var (stationId, lineName) = StationLocalSettingsStore.ResolvePersistedStationIdentity(
            inputStationId: "   ",
            inputLineName: "Line-1",
            existingStationId: "pc-0c5fa537");

        stationId.Should().Be("pc-0c5fa537");
        lineName.Should().Be("Line-1");

        var (explicitId, _) = StationLocalSettingsStore.ResolvePersistedStationIdentity(
            inputStationId: "custom-station-01",
            inputLineName: null,
            existingStationId: "pc-0c5fa537");

        explicitId.Should().Be("custom-station-01");
    }

    [Fact]
    public void ThemePreference_ShouldDefaultToLight_AndPersistNormalizedDarkOrLight()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionStationThemeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var initial = new StationLocalSettingsStore(root);
            initial.Current.Theme.Should().Be("light");

            initial.UpdateTheme("  DARK ");
            var reloadedDark = new StationLocalSettingsStore(root);
            reloadedDark.Current.Theme.Should().Be("dark");

            reloadedDark.UpdateTheme("unknown-mode");
            var reloadedFallback = new StationLocalSettingsStore(root);
            reloadedFallback.Current.Theme.Should().Be("light");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
