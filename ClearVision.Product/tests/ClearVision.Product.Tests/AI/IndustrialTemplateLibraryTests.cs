using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.AI;

[TestClassification(TestDomain.Ai, TestPurpose.Regression, TestLane.Nightly, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "vision-agent")]
public sealed class IndustrialTemplateLibraryTests
{
    private static readonly string[] NewTraditionalTemplateNames =
    [
        "梯度形状匹配定位检测",
        "平面特征匹配定位检测",
        "Blob缺陷区域分析",
        "卡尺宽度测量",
        "圆孔孔径与圆度检测",
        "Lab色差检测",
        "条码二维码追溯检测",
        "参考图表面缺陷检测",
        "清晰度对焦质量门"
    ];

    [Fact(DisplayName = "FlowTemplateService - 新增传统视觉模板应可解析且不依赖深度学习")]
    public async Task FlowTemplateService_NewIndustrialTemplates_ShouldBeParseableAndTraditional()
    {
        var tempRoot = CreateTempRoot();
        try
        {
            var service = new FlowTemplateService(tempRoot);
            await service.RunStartupMigrationAsync();
            var templates = await service.GetTemplatesAsync();
            var byName = templates.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);

            foreach (var name in NewTraditionalTemplateNames)
            {
                byName.Should().ContainKey(name);
                var template = byName[name];
                template.TemplateVersion.Should().Be("1.0.0");
                template.ScenarioKey.Should().NotBeNullOrWhiteSpace();
                template.ScenarioPackage.Should().NotBeNull();
                template.ScenarioPackage!.RequiredResources.Should().BeEmpty();
                template.ScenarioPackage.AssetVersionIds.Should()
                    .Contain(item => item.StartsWith("template:", StringComparison.OrdinalIgnoreCase));
                template.ScenarioPackage.AssetVersionIds.Should()
                    .Contain(item => item.StartsWith("rule:", StringComparison.OrdinalIgnoreCase));

                using var document = JsonDocument.Parse(template.FlowJson);
                document.RootElement.GetProperty("explanation").GetString().Should().NotBeNullOrWhiteSpace();
                document.RootElement.GetProperty("tunableParameters").GetArrayLength().Should().BeGreaterThan(0);
                document.RootElement.GetProperty("parametersNeedingReview").EnumerateObject()
                    .Should().NotBeEmpty();

                var (nodes, connections) = ParseTemplateDraft(template);
                nodes.Select(item => item.OperatorType).Should().NotContain("DeepLearning");
                nodes.Select(item => item.OperatorType).Should().Contain("ResultOutput");
                connections.Should().NotBeEmpty();
            }
        }
        finally
        {
            DeleteTempRoot(tempRoot);
        }
    }

    [Fact(DisplayName = "FlowTemplateService - 新增工业模板端口应通过流程建图校验")]
    public async Task FlowTemplateService_NewIndustrialTemplates_ShouldUseValidOperatorPorts()
    {
        var tempRoot = CreateTempRoot();
        try
        {
            var service = new FlowTemplateService(tempRoot);
            await service.RunStartupMigrationAsync();
            var templates = (await service.GetTemplatesAsync())
                .Where(item => NewTraditionalTemplateNames.Contains(item.Name, StringComparer.OrdinalIgnoreCase))
                .ToList();

            templates.Should().HaveCount(NewTraditionalTemplateNames.Length);
            var builder = new AgentV2FlowDraftBuilder(new OperatorFactory());

            foreach (var template in templates)
            {
                var (nodes, connections) = ParseTemplateDraft(template);
                var result = builder.BuildDraft(nodes, connections, new AgentV2SessionState(tempRoot), template.Name);

                result.Success.Should().BeTrue($"{template.Name} should be structurally valid: {string.Join(Environment.NewLine, result.Errors)}");
                result.Errors.Should().BeEmpty($"{template.Name} should only use declared operator ports and compatible port types");
            }
        }
        finally
        {
            DeleteTempRoot(tempRoot);
        }
    }

    [Fact(DisplayName = "FlowTemplateService - built-in templates should disable ResultOutput file persistence by default")]
    public async Task FlowTemplateService_BuiltInTemplates_ShouldDisableResultOutputFilePersistenceByDefault()
    {
        var tempRoot = CreateTempRoot();
        try
        {
            var service = new FlowTemplateService(tempRoot);
            await service.RunStartupMigrationAsync();
            var templates = await service.GetTemplatesAsync();

            templates.Should().NotBeEmpty();
            foreach (var template in templates)
            {
                using var document = JsonDocument.Parse(template.FlowJson);
                var resultOutputs = document.RootElement.GetProperty("operators")
                    .EnumerateArray()
                    .Where(item =>
                        item.TryGetProperty("operatorType", out var operatorType) &&
                        string.Equals(operatorType.GetString(), "ResultOutput", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                resultOutputs.Should().NotBeEmpty($"{template.Name} should expose a ResultOutput operator");
                foreach (var resultOutput in resultOutputs)
                {
                    var hasSaveToFile = resultOutput.GetProperty("parameters")
                        .TryGetProperty("SaveToFile", out var saveToFile);

                    hasSaveToFile.Should().BeTrue($"{template.Name} ResultOutput should declare SaveToFile explicitly");
                    saveToFile.GetString().Should().Be("false", $"{template.Name} should not write per-result files unless explicitly enabled");
                }
            }
        }
        finally
        {
            DeleteTempRoot(tempRoot);
        }
    }

    private static (List<DraftNodeInput> Nodes, List<DraftConnectionInput> Connections) ParseTemplateDraft(FlowTemplate template)
    {
        using var document = JsonDocument.Parse(template.FlowJson);
        var root = document.RootElement;
        var nodes = new List<DraftNodeInput>();
        foreach (var op in root.GetProperty("operators").EnumerateArray())
        {
            Dictionary<string, JsonElement>? parameters = null;
            if (op.TryGetProperty("parameters", out var paramEl) && paramEl.ValueKind == JsonValueKind.Object)
            {
                parameters = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in paramEl.EnumerateObject())
                {
                    parameters[prop.Name] = prop.Value.Clone();
                }
            }

            nodes.Add(new DraftNodeInput(
                op.GetProperty("tempId").GetString() ?? string.Empty,
                op.GetProperty("operatorType").GetString() ?? string.Empty,
                op.TryGetProperty("displayName", out var displayName) ? displayName.GetString() : null,
                parameters));
        }

        var connections = new List<DraftConnectionInput>();
        foreach (var conn in root.GetProperty("connections").EnumerateArray())
        {
            connections.Add(new DraftConnectionInput(
                conn.GetProperty("sourceTempId").GetString() ?? string.Empty,
                conn.GetProperty("sourcePortName").GetString() ?? string.Empty,
                conn.GetProperty("targetTempId").GetString() ?? string.Empty,
                conn.GetProperty("targetPortName").GetString() ?? string.Empty));
        }

        return (nodes, connections);
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "clearvision-industrial-template-test-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string tempRoot)
    {
        if (Directory.Exists(tempRoot))
            Directory.Delete(tempRoot, recursive: true);
    }
}
