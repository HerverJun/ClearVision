using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class OperatorNamingSemanticContractTests
{
    [Fact]
    public void OperatorDtoType_ShouldWriteStableNameAndReadLegacyNumericValue()
    {
        var json = JsonSerializer.Serialize(new OperatorDto
        {
            Type = OperatorType.TemplateMatching,
            InputPorts =
            [
                new PortDto { Direction = PortDirection.Input, DataType = PortDataType.Image }
            ]
        });
        using var document = JsonDocument.Parse(json);

        document.RootElement.GetProperty(nameof(OperatorDto.Type)).GetString()
            .Should().Be(nameof(OperatorType.TemplateMatching));
        var port = document.RootElement.GetProperty(nameof(OperatorDto.InputPorts))[0];
        port.GetProperty(nameof(PortDto.Direction)).GetString().Should().Be(nameof(PortDirection.Input));
        port.GetProperty(nameof(PortDto.DataType)).GetString().Should().Be(nameof(PortDataType.Image));

        var legacy = JsonSerializer.Deserialize<OperatorDto>("""{"Type":7,"InputPorts":[{"Direction":0,"DataType":0}]}""");
        legacy!.Type.Should().Be(OperatorType.TemplateMatching);
        legacy.InputPorts.Single().Direction.Should().Be(PortDirection.Input);
        legacy.InputPorts.Single().DataType.Should().Be(PortDataType.Image);
    }

    [Theory]
    [InlineData(OperatorType.Thresholding, "二值化")]
    [InlineData(OperatorType.RoiManager, "ROI管理器")]
    [InlineData(OperatorType.ModbusCommunication, "Modbus通信")]
    public void LegacyDisplayNames_ShouldRemainSearchableInAiOperatorCatalog(
        OperatorType expectedType,
        string legacyAlias)
    {
        var factory = new OperatorFactory();
        var tools = new AgentV2VisionTools(
            factory,
            new AgentV2FlowDraftBuilder(factory),
            new AgentV2SandboxRunner(Substitute.For<IFlowExecutionService>()),
            new AgentV2SessionState(Path.GetTempPath()));

        using var payload = JsonDocument.Parse(tools.SearchOperators(query: legacyAlias, limit: 40));
        payload.RootElement.GetProperty("operators")
            .EnumerateArray()
            .Select(item => item.GetProperty("operatorType").GetString())
            .Should()
            .Contain(expectedType.ToString(), legacyAlias);
    }

    [Fact]
    public void LegacyNamedFlows_ShouldRoundTripWithoutIdentityOrContractDrift()
    {
        var factory = new OperatorFactory();
        var samples = new (OperatorType Type, string LegacyName)[]
        {
            (OperatorType.BlobLabeling, "连通域标注"),
            (OperatorType.Thresholding, "二值化"),
            (OperatorType.RectangleRegion, "矩形区域")
        };

        var created = samples
            .Select((sample, index) => factory.CreateOperator(sample.Type, sample.LegacyName, index * 10, index * 20))
            .ToList();
        var saved = new OperatorFlowDto
        {
            Name = "legacy-operator-name-roundtrip",
            Operators = created.Select(ToDto).ToList()
        };

        var json = JsonSerializer.Serialize(saved);
        var loaded = JsonSerializer.Deserialize<OperatorFlowDto>(json)!.ToEntity().Operators;

        loaded.Should().HaveCount(created.Count);
        for (var index = 0; index < created.Count; index++)
        {
            var before = created[index];
            var after = loaded[index];
            after.Id.Should().Be(before.Id);
            after.Type.Should().Be(before.Type);
            after.Name.Should().Be(before.Name);
            after.InputPorts.Select(PortIdentity).Should().Equal(before.InputPorts.Select(PortIdentity));
            after.OutputPorts.Select(PortIdentity).Should().Equal(before.OutputPorts.Select(PortIdentity));
            after.Parameters.Select(ParameterIdentity).Should().Equal(before.Parameters.Select(ParameterIdentity));
        }
    }

    [Fact]
    public async Task LegacyNamedFlow_ShouldExecuteAfterRoundTripUsingOperatorTypeIdentity()
    {
        var factory = new OperatorFactory();
        var created = factory.CreateOperator(OperatorType.RectangleRegion, "矩形区域", 12, 34);
        created.UpdateParameter("X", 7);
        created.UpdateParameter("Y", 9);
        created.UpdateParameter("Width", 40);
        created.UpdateParameter("Height", 22);

        var saved = new OperatorFlowDto
        {
            Name = "legacy-name-execution",
            Operators = [ToDto(created)]
        };
        var json = JsonSerializer.Serialize(saved);
        var loaded = JsonSerializer.Deserialize<OperatorFlowDto>(json)!.ToEntity();

        using var service = new FlowExecutionService(
            [new RectangleRegionOperator(NullLogger<RectangleRegionOperator>.Instance)],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var result = await service.ExecuteFlowAsync(loaded);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var operatorResult = result.OperatorResults.Should().ContainSingle().Subject;
        operatorResult.OperatorId.Should().Be(created.Id);
        operatorResult.OperatorName.Should().Be("矩形区域");
        var rectangle = operatorResult.OutputData!["Rectangle"]
            .Should().BeAssignableTo<IDictionary<string, object>>().Subject;
        Convert.ToInt32(rectangle["X"]).Should().Be(7);
        Convert.ToInt32(rectangle["Y"]).Should().Be(9);
        Convert.ToInt32(rectangle["Width"]).Should().Be(40);
        Convert.ToInt32(rectangle["Height"]).Should().Be(22);
    }

    private static OperatorDto ToDto(Operator source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Type = source.Type,
        X = source.Position.X,
        Y = source.Position.Y,
        IsEnabled = source.IsEnabled,
        InputPorts = source.InputPorts.Select(port => new PortDto
        {
            Id = port.Id,
            Name = port.Name,
            Direction = port.Direction,
            DataType = port.DataType,
            IsRequired = port.IsRequired
        }).ToList(),
        OutputPorts = source.OutputPorts.Select(port => new PortDto
        {
            Id = port.Id,
            Name = port.Name,
            Direction = port.Direction,
            DataType = port.DataType,
            IsRequired = port.IsRequired
        }).ToList(),
        Parameters = source.Parameters.Select(parameter => new ParameterDto
        {
            Id = parameter.Id,
            Name = parameter.Name,
            DisplayName = parameter.DisplayName,
            Description = parameter.Description,
            DataType = parameter.DataType,
            Value = parameter.Value,
            DefaultValue = parameter.DefaultValue,
            MinValue = parameter.MinValue,
            MaxValue = parameter.MaxValue,
            IsRequired = parameter.IsRequired,
            Options = parameter.Options
        }).ToList()
    };

    private static string PortIdentity(Port port) =>
        $"{port.Id:N}|{port.Name}|{port.Direction}|{port.DataType}|{port.IsRequired}";

    private static string ParameterIdentity(Parameter parameter) =>
        $"{parameter.Id:N}|{parameter.Name}|{parameter.DisplayName}|{parameter.DataType}|{parameter.IsRequired}";
}
