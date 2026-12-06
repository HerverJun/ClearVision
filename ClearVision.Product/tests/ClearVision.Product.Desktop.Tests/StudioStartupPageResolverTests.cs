using ClearVision.Product.Desktop.Configuration;
using FluentAssertions;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class StudioStartupPageResolverTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "clearvision-startup-page-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void Resolve_WhenDefaultOptionsAndStudioBuilt_ShouldUseStudioFrontendEntry()
    {
        var legacyRoot = CreateProductionRoot();
        CreateStudioAppIndex(legacyRoot);

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions(),
            legacyWebRoot: legacyRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.StudioFrontendPreview);
        decision.IsNavigable.Should().BeTrue();
        decision.PagePath.Should().Be(StudioStartupPageResolver.StudioFrontendPreviewPagePath);
        StudioStartupPageResolver.CreateInitialPageUri(5000, decision)
            .ToString()
            .Should()
            .Be("https://app.local/app/index.html");
    }

    [Fact]
    public void Resolve_WhenStudioEntryIsMissing_ShouldFallbackToLegacyIndex()
    {
        var legacyRoot = CreateProductionRoot();

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions(),
            legacyWebRoot: legacyRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.Legacy);
        decision.PagePath.Should().Be(StudioStartupPageResolver.LegacyPagePath);
        decision.RequiredFilePath.Should().Be(Path.Combine(legacyRoot, "index.html"));
        StudioStartupPageResolver.CreateInitialPageUri(5000, decision)
            .ToString()
            .Should()
            .Be("https://app.local/index.html");
    }

    [Fact]
    public void Resolve_WhenProductionIndexIsMissing_ShouldReturnNonNavigableWelcomeDecision()
    {
        var missingRoot = Path.Combine(_tempRoot, "missing-wwwroot");
        Directory.CreateDirectory(missingRoot);

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions(),
            legacyWebRoot: missingRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.Welcome);
        decision.IsNavigable.Should().BeFalse();
        decision.PagePath.Should().BeNull();
        decision.DiagnosticMessage.Should().Contain("index.html");
    }

    [Fact]
    public void Resolve_WhenStudioFrontendDisabledByOption_ShouldUseLegacyIndex()
    {
        var legacyRoot = CreateProductionRoot();
        CreateStudioAppIndex(legacyRoot);

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions { StudioFrontendPreviewEnabled = false },
            legacyWebRoot: legacyRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.Legacy);
        decision.PagePath.Should().Be(StudioStartupPageResolver.LegacyPagePath);
    }

    [Theory]
    [InlineData("0", false, StudioStartupPageResolver.LegacyPagePath)]
    [InlineData("false", false, StudioStartupPageResolver.LegacyPagePath)]
    [InlineData("1", true, StudioStartupPageResolver.StudioFrontendPreviewPagePath)]
    [InlineData("true", true, StudioStartupPageResolver.StudioFrontendPreviewPagePath)]
    public void Resolve_WhenEnvVarOverridesOption_ShouldHonorEnvVar(
        string envValue,
        bool expectStudio,
        string expectedPath)
    {
        var legacyRoot = CreateProductionRoot();
        CreateStudioAppIndex(legacyRoot);
        var original = Environment.GetEnvironmentVariable(StudioStartupPageResolver.StudioFrontendPreviewEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(StudioStartupPageResolver.StudioFrontendPreviewEnvVar, envValue);
            var options = new StudioOptions { StudioFrontendPreviewEnabled = !expectStudio };

            var decision = StudioStartupPageResolver.Resolve(options, legacyWebRoot: legacyRoot);

            decision.Kind.Should().Be(expectStudio ? StudioStartupPageKind.StudioFrontendPreview : StudioStartupPageKind.Legacy);
            decision.PagePath.Should().Be(expectedPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable(StudioStartupPageResolver.StudioFrontendPreviewEnvVar, original);
        }
    }

    [Fact]
    public void ResolveLegacy_ShouldAlwaysReturnLegacyEntryEvenWhenStudioEntryExists()
    {
        var legacyRoot = CreateProductionRoot();
        CreateStudioAppIndex(legacyRoot);

        var decision = StudioStartupPageResolver.ResolveLegacy(legacyWebRoot: legacyRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.Legacy);
        decision.PagePath.Should().Be(StudioStartupPageResolver.LegacyPagePath);
    }

    [Fact]
    public void StudioOptions_ShouldNotExposeWorkspaceV2RuntimeSwitch()
    {
        typeof(StudioOptions).GetProperty("WorkspaceV2Enabled").Should().BeNull();
    }

    [Fact]
    public void TryParseStableError_ShouldPreserveWorkflowArtifactQuarantinedCode()
    {
        var parsed = ClearVision.Product.Desktop.Endpoints.ApiEndpoints.TryParseStableError(
            "WORKFLOW_ARTIFACT_QUARANTINED: Workflow artifact was quarantined.",
            out var code,
            out var message);

        parsed.Should().BeTrue();
        code.Should().Be("WORKFLOW_ARTIFACT_QUARANTINED");
        message.Should().Be("Workflow artifact was quarantined.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private string CreateProductionRoot()
    {
        var root = Path.Combine(_tempRoot, "wwwroot");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "index.html"), "<!doctype html>production");
        return root;
    }

    private static void CreateStudioAppIndex(string webRoot)
    {
        var appDir = Path.Combine(webRoot, "app");
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(appDir, "index.html"), "<!doctype html>studio");
    }
}
