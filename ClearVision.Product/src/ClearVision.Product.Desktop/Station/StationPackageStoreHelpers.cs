using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Enums;

namespace ClearVision.Product.Desktop.Station;

internal static class StationPackageStoreHelpers
{
    public static async Task RewriteHashBoundMetadataAsync(
        string packageRoot,
        string flowHash,
        string decisionConfigurationHash,
        JsonSerializerOptions jsonOptions,
        CancellationToken cancellationToken)
    {
        var files = new[]
        {
            Path.Combine(packageRoot, "package.json"),
            Path.Combine(packageRoot, "quality", "validation-report.json"),
            Path.Combine(packageRoot, "field", "runtime-parameters.json"),
            Path.Combine(packageRoot, "field", "station-profile.default.json"),
            Path.Combine(packageRoot, "field", "station-profile.json"),
            Path.Combine(packageRoot, "field", "result-mapping-profile.json")
        };

        foreach (var file in files.Where(File.Exists))
        {
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(await File.ReadAllTextAsync(file, cancellationToken));
            }
            catch (JsonException)
            {
                continue;
            }

            if (root == null)
            {
                continue;
            }

            RewriteHashProperties(root, flowHash, decisionConfigurationHash);
            await File.WriteAllTextAsync(file, root.ToJsonString(jsonOptions), cancellationToken);
        }
    }

    public static void RewriteHashProperties(JsonNode node, string flowHash, string decisionConfigurationHash)
    {
        if (node is JsonObject obj)
        {
            foreach (var property in obj.ToList())
            {
                if (property.Key.Equals("flowHash", StringComparison.OrdinalIgnoreCase) ||
                    property.Key.Equals("packageFlowHash", StringComparison.OrdinalIgnoreCase) ||
                    property.Key.Equals("executionFlowHash", StringComparison.OrdinalIgnoreCase))
                {
                    obj[property.Key] = flowHash;
                }
                else if (property.Key.Equals("decisionConfigurationHash", StringComparison.OrdinalIgnoreCase))
                {
                    obj[property.Key] = decisionConfigurationHash;
                }
                else if (property.Value != null)
                {
                    RewriteHashProperties(property.Value, flowHash, decisionConfigurationHash);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item != null)
                {
                    RewriteHashProperties(item, flowHash, decisionConfigurationHash);
                }
            }
        }
    }

    public static OperatorFlowDto CreateSmokeFlow(string packageId)
    {
        var judgmentId = Guid.NewGuid();
        var decisionPortId = Guid.NewGuid();
        return new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = $"Station deploy smoke {packageId}",
            DecisionConfiguration = new DecisionConfiguration
            {
                FinalDecisionBinding = new FinalDecisionBinding
                {
                    SourceOperatorId = judgmentId, SourceOutputPortId = decisionPortId,
                    SourceOutputName = "JudgmentResult", DataType = DecisionValueType.String,
                    Rule = DecisionInterpretationRule.StringMap, OkValue = "OK", NgValue = "NG"
                }
            },
            Operators =
            [
                new OperatorDto
                {
                    Id = judgmentId, Name = "DeploymentSmokeJudgment", Type = OperatorType.ResultJudgment,
                    OutputPorts = [new PortDto { Id = decisionPortId, Name = "JudgmentResult", Direction = PortDirection.Output, DataType = PortDataType.String }]
                }
            ],
            Connections = []
        };
    }

    public static void CopyDirectory(string sourceDirectory, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);
        foreach (var directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, directory);
            Directory.CreateDirectory(Path.Combine(targetDirectory, relativePath));
        }

        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            var targetPath = Path.Combine(targetDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(file, targetPath, overwrite: true);
        }
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
