using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using System.Xml.Linq;
using Microsoft.Extensions.Hosting;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public sealed class ProgramStaticAssetsTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "clearvision-static-assets-tests",
        Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("app/index.html")]
    [InlineData("app/assets/main.js")]
    [InlineData("app/assets/module.mjs")]
    [InlineData("app/assets/main.css")]
    public async Task UseDesktopStaticAssets_ShouldDisableCachingForDesktopFrontendAssets(string relativePath)
    {
        var legacyRoot = Path.Combine(_tempRoot, "cache-wwwroot");
        var targetPath = Path.Combine(legacyRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        File.WriteAllText(targetPath, "asset");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production
        });
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        Program.UseDesktopStaticAssets(app, legacyRoot);
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();

            using var response = await client.GetAsync($"/{relativePath}");

            response.EnsureSuccessStatusCode();
            GetHeader(response, "Cache-Control").Should().Contain("no-store");
            GetHeader(response, "Cache-Control").Should().Contain("no-cache");
            GetHeader(response, "Cache-Control").Should().Contain("max-age=0");
            GetHeader(response, "Pragma").Should().Contain("no-cache");
            GetHeader(response, "Expires").Should().Be("0");
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task UseDesktopStaticAssets_ShouldServeStudioRootRedirectLegacyIndexAndRejectV2Assets()
    {
        var webRoot = Path.Combine(_tempRoot, "studio-wwwroot");
        var studioAppRoot = Path.Combine(webRoot, "app");
        var legacyV2Root = Path.Combine(webRoot, "v2");
        Directory.CreateDirectory(studioAppRoot);
        Directory.CreateDirectory(legacyV2Root);
        File.WriteAllText(Path.Combine(studioAppRoot, "index.html"), "studio-index");
        File.WriteAllText(Path.Combine(legacyV2Root, "index.html"), "legacy-v2-index");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        Program.UseDesktopStaticAssets(app, webRoot);
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();

            var studioIndex = await client.GetStringAsync("/app/index.html");
            using var rootRedirect = await client.GetAsync("/");
            using var v2Response = await client.GetAsync("/v2/index.html");

            studioIndex.Should().Be("studio-index");
            rootRedirect.StatusCode.Should().Be(System.Net.HttpStatusCode.Redirect);
            rootRedirect.Headers.Location?.ToString().Should().Be(StudioStartupPageResolver.StudioFrontendPagePath);
            v2Response.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void DesktopProjectTargets_ShouldNotGateStudioFrontendCopyTargetsOnDynamicItems()
    {
        var repoRoot = FindRepoRoot();
        var csprojPath = Path.Combine(
            repoRoot,
            "ClearVision.Product",
            "src",
            "ClearVision.Product.Desktop",
            "ClearVision.Product.Desktop.csproj");
        File.Exists(csprojPath).Should().BeTrue("Desktop project file must exist");

        var doc = XDocument.Load(csprojPath);
        var targets = doc.Descendants()
            .Where(e => e.Name.LocalName == "Target")
            .ToDictionary(e => (string?)e.Attribute("Name") ?? string.Empty, e => e);

        targets.Should().ContainKeys(
            "CollectStudioFrontendAssets",
            "CopyStudioFrontendAssetsToOutput",
            "CopyStudioFrontendAssetsToPublish");

        var collectTarget = targets["CollectStudioFrontendAssets"];
        ((string?)collectTarget.Attribute("Condition") ?? string.Empty)
            .Should().NotContain("Exists(", "Target Condition runs before DependsOnTargets='BuildStudioFrontend'");

        var assetInclude = collectTarget.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "StudioFrontendDistAsset");
        assetInclude.Should().NotBeNull();
        ((string?)assetInclude!.Attribute("Exclude") ?? string.Empty)
            .Should().Contain(".vite", "Vite build manifest must be excluded from copied runtime/publish assets");

        foreach (var targetName in new[] { "CopyStudioFrontendAssetsToOutput", "CopyStudioFrontendAssetsToPublish" })
        {
            var target = targets[targetName];
            ((string?)target.Attribute("Condition") ?? string.Empty)
                .Should().NotContain(
                    "StudioFrontendDistAsset",
                    $"{targetName} Condition is evaluated before DependsOnTargets='CollectStudioFrontendAssets'");
            target.Descendants().Any(e => e.Name.LocalName == "Copy")
                .Should().BeTrue($"{targetName} must copy collected StudioFrontend assets");
            target.Descendants().Any(e => e.Name.LocalName == "Error")
                .Should().BeTrue($"{targetName} must fail fast when StudioFrontend assets are missing");
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root (.git) from test base directory.");
    }

    private static string GetHeader(HttpResponseMessage response, string headerName)
    {
        if (response.Headers.TryGetValues(headerName, out var values))
        {
            return string.Join(", ", values);
        }

        return response.Content.Headers.TryGetValues(headerName, out var contentValues)
            ? string.Join(", ", contentValues)
            : string.Empty;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
