using System.Reflection;
using System.Runtime.Versioning;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class Stage4ComplianceRegressionTests
{
    [Fact]
    public void CodeRecognitionOperator_ShouldBeCrossPlatformWithoutWindowsOnlyBitmapHelper()
    {
        var type = typeof(CodeRecognitionOperator);
        type.GetCustomAttributes<SupportedOSPlatformAttribute>().Should().BeEmpty(
            "CodeRecognitionOperator uses cross-platform ZXing.Net + ArrayPool and must not be locked to Windows");
        type.GetMethod("MatToBitmap", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Should().BeNull("unused Windows-only System.Drawing.Bitmap helper must stay removed");
    }

    [Fact]
    public void OperatorLibraryCompliance_SbomNoticesAndPackages_ShouldDiscloseHslAndPatchedMySqlConnector()
    {
        var repoRoot = ResolveRepoRoot();
        var productProps = File.ReadAllText(Path.Combine(repoRoot, "ClearVision.Product", "Directory.Packages.props"));
        var libProps = File.ReadAllText(Path.Combine(repoRoot, "ClearVision.OperatorLibrary", "Directory.Packages.props"));
        var sbom = File.ReadAllText(Path.Combine(repoRoot, "ClearVision.OperatorLibrary", "SBOM.md"));
        var notices = File.ReadAllText(Path.Combine(repoRoot, "ClearVision.OperatorLibrary", "THIRD-PARTY-NOTICES.md"));

        productProps.Should().Contain("Include=\"MySqlConnector\" Version=\"2.6.2\"");
        libProps.Should().Contain("Include=\"MySqlConnector\" Version=\"2.6.2\"");
        sbom.Should().Contain("| HslCommunication | 12.7.0 |");
        sbom.Should().Contain("| MySqlConnector | 2.6.2 |");
        notices.Should().Contain("| HslCommunication | 12.7.0 | Commercial / Proprietary |");
        notices.Should().Contain("| MySqlConnector | 2.6.2 | MIT |");
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null &&
               (!File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) ||
                !Directory.Exists(Path.Combine(dir.FullName, "ClearVision.OperatorLibrary"))))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
