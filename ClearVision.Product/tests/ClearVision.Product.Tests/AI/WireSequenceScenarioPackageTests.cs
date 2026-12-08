using System.Text.Json;
using ClearVision.Product.Core.DTOs;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.AI;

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
        var validator = new AiFlowValidator(new OperatorFactory());

        foreach (var templatePath in templatePaths)
        {
            using var template = JsonDocument.Parse(File.ReadAllText(templatePath));
            var flow = ConvertScenarioPackageTemplate(template.RootElement);

            var result = validator.Validate(flow);

            result.IsValid.Should().BeTrue(string.Join(Environment.NewLine, result.Errors));
            result.Diagnostics
                .Where(IsPortContractDiagnostic)
                .Should().BeEmpty($"{Path.GetFileName(templatePath)} should only use declared operator ports and compatible port types");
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

    private static AiGeneratedFlowJson ConvertScenarioPackageTemplate(JsonElement root)
    {
        var flow = new AiGeneratedFlowJson
        {
            Explanation = root.GetProperty("description").GetString() ?? string.Empty
        };

        foreach (var op in root.GetProperty("operators").EnumerateArray())
        {
            var generated = new AiGeneratedOperator
            {
                TempId = op.GetProperty("id").GetString() ?? string.Empty,
                OperatorType = op.GetProperty("type").GetString() ?? string.Empty,
                DisplayName = op.GetProperty("name").GetString() ?? string.Empty
            };

            if (op.TryGetProperty("params", out var parameters))
            {
                foreach (var parameter in parameters.EnumerateObject())
                {
                    generated.Parameters[parameter.Name] = parameter.Value.ValueKind == JsonValueKind.String
                        ? parameter.Value.GetString() ?? string.Empty
                        : parameter.Value.GetRawText();
                }
            }

            flow.Operators.Add(generated);
        }

        foreach (var connection in root.GetProperty("connections").EnumerateArray())
        {
            flow.Connections.Add(new AiGeneratedConnection
            {
                SourceTempId = connection.GetProperty("source").GetString() ?? string.Empty,
                SourcePortName = connection.GetProperty("sourcePort").GetString() ?? string.Empty,
                TargetTempId = connection.GetProperty("target").GetString() ?? string.Empty,
                TargetPortName = connection.GetProperty("targetPort").GetString() ?? string.Empty
            });
        }

        return flow;
    }

    private static bool IsPortContractDiagnostic(AiValidationDiagnostic diagnostic)
    {
        return diagnostic.Code is
            "missing_source_operator" or
            "missing_target_operator" or
            "missing_output_port" or
            "missing_input_port" or
            "incompatible_port_type";
    }
}
