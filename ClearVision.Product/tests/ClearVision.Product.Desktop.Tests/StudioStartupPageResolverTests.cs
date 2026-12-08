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
    public void Resolve_WhenStudioBuilt_ShouldUseStudioFrontendEntry()
    {
        var webRoot = CreateWebRootWithStudioEntry();

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions(),
            webRoot: webRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.StudioFrontend);
        decision.IsNavigable.Should().BeTrue();
        decision.PagePath.Should().Be(StudioStartupPageResolver.StudioFrontendPagePath);
        decision.RequiredFilePath.Should().Be(Path.Combine(webRoot, "app", "index.html"));
        StudioStartupPageResolver.CreateInitialPageUri(5000, decision)
            .ToString()
            .Should()
            .Be("https://app.local/app/index.html");
    }

    [Fact]
    public void Resolve_WhenStudioEntryIsMissing_ShouldReturnNonNavigableWelcomeDecision()
    {
        var missingRoot = Path.Combine(_tempRoot, "missing-wwwroot");
        Directory.CreateDirectory(missingRoot);

        var decision = StudioStartupPageResolver.Resolve(
            new StudioOptions(),
            webRoot: missingRoot);

        decision.Kind.Should().Be(StudioStartupPageKind.Welcome);
        decision.IsNavigable.Should().BeFalse();
        decision.PagePath.Should().BeNull();
        decision.DiagnosticMessage.Should().Contain("index.html");
    }

    [Fact]
    public void StudioOptions_ShouldNotExposeDeprecatedFrontendSwitches()
    {
        typeof(StudioOptions).GetProperty("WorkspaceV2Enabled").Should().BeNull();
        typeof(StudioOptions).GetProperty("StudioFrontendPreviewEnabled").Should().BeNull();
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

    private string CreateWebRootWithStudioEntry()
    {
        var root = Path.Combine(_tempRoot, "wwwroot");
        var appDir = Path.Combine(root, "app");
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(appDir, "index.html"), "<!doctype html>studio");
        return root;
    }
}
