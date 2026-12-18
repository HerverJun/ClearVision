using System.Text.Json;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Nightly, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "vision-agent")]
public class WireSequenceScenarioPackageTests
{
    [Fact]
    public void ScenarioPackage_ActiveTemplates_ShouldUseDeclaredOperatorPorts()
    {
        var repoRoot = ResolveRepoRoot();
        var packageRoot = Path.Combine(repoRoot, "线序检测", "scenario-package-wire-sequence");
        Directory.Exists(packageRoot).Should().BeTrue(
            "the tests must read the tracked canonical package, not an ignored publish copy");

        var templatePaths = new[]
        {
            Path.Combine(packageRoot, "template", "terminal-wire-sequence.flow.template.json"),
            Path.Combine(packageRoot, "template", "terminal-wire-sequence-video-stream.flow.template.json")
        };
        var builder = new AgentV2FlowDraftBuilder(new OperatorFactory());

        foreach (var templatePath in templatePaths)
        {
            using var template = JsonDocument.Parse(File.ReadAllText(templatePath));
            var (nodes, connections) = ConvertScenarioPackageTemplate(template.RootElement);

            var result = builder.BuildDraft(nodes, connections, new AgentV2SessionState(Path.GetTempPath()), Path.GetFileName(templatePath));

            result.Success.Should().BeTrue(string.Join(Environment.NewLine, result.Errors));
            result.Errors.Should().BeEmpty($"{Path.GetFileName(templatePath)} should only use declared operator ports and compatible port types");
        }
    }

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "ClearVision.Product")) &&
                Directory.Exists(Path.Combine(current.FullName, "线序检测", "scenario-package-wire-sequence")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Failed to resolve repository root for wire-sequence scenario package tests.");
    }

    private static (List<DraftNodeInput> Nodes, List<DraftConnectionInput> Connections) ConvertScenarioPackageTemplate(JsonElement root)
    {
        var nodes = new List<DraftNodeInput>();
        foreach (var op in root.GetProperty("operators").EnumerateArray())
        {
            Dictionary<string, JsonElement>? parameters = null;
            if (op.TryGetProperty("params", out var paramEl) && paramEl.ValueKind == JsonValueKind.Object)
            {
                parameters = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var parameter in paramEl.EnumerateObject())
                {
                    parameters[parameter.Name] = parameter.Value.Clone();
                }
            }

            nodes.Add(new DraftNodeInput(
                op.GetProperty("id").GetString() ?? string.Empty,
                op.GetProperty("type").GetString() ?? string.Empty,
                op.TryGetProperty("name", out var name) ? name.GetString() : null,
                parameters));
        }

        var connections = new List<DraftConnectionInput>();
        foreach (var connection in root.GetProperty("connections").EnumerateArray())
        {
            connections.Add(new DraftConnectionInput(
                connection.GetProperty("source").GetString() ?? string.Empty,
                connection.GetProperty("sourcePort").GetString() ?? string.Empty,
                connection.GetProperty("target").GetString() ?? string.Empty,
                connection.GetProperty("targetPort").GetString() ?? string.Empty));
        }

        return (nodes, connections);
    }
}
