using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.AI.Tools;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.Tools;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product", Suites = "ServicesRegression")]
public sealed class OperatorProductMetadataGovernanceTests
{
    [Fact]
    public void AllFormalOperators_ShouldUseValidCategoriesAndUniqueDisplayNames()
    {
        var metadata = new OperatorFactory().GetAllMetadata().OrderBy(item => item.Type).ToList();

        metadata.Should().HaveCount(
            OperatorExposureCatalog.Entries.Count(entry =>
                entry.Exposure is OperatorExposure.PackagePublic or OperatorExposure.PackageInternal));
        OperatorCategoryCatalog.All.Should().NotBeEmpty();
        OperatorCategoryCatalog.All.Select(item => item.Id).Should().OnlyHaveUniqueItems();
        OperatorCategoryCatalog.All.Select(item => item.DisplayName).Should().OnlyHaveUniqueItems();
        OperatorCategoryCatalog.All.Select(item => item.Order)
            .Should().Equal(Enumerable.Range(1, OperatorCategoryCatalog.All.Count));

        metadata.Select(item => item.DisplayName).Should().OnlyHaveUniqueItems();
        metadata.Should().OnlyContain(item =>
            Enum.IsDefined(item.CategoryId) &&
            item.Category == OperatorCategoryCatalog.GetDisplayName(item.CategoryId));
    }

    [Fact]
    public async Task RuntimeApplicationAndAiCatalogs_ShouldProjectTheSameEffectiveMetadata()
    {
        var factory = new OperatorFactory();
        var runtime = factory.GetAllMetadata().ToDictionary(item => item.Type);
        var scanned = new OperatorMetadataScanner().Scan()
            .Where(item => OperatorExposureCatalog.IsProductVisible(item.Type))
            .ToDictionary(item => item.Type);
        var service = new OperatorService(Substitute.For<IOperatorRepository>(), factory);
        var application = (await service.GetLibraryAsync())
            .ToDictionary(item => Enum.Parse<OperatorType>(item.Type));
        var aiContracts = new VisionAgentOperatorContractCatalog(factory).Operators
            .ToDictionary(item => Enum.Parse<OperatorType>(item.OperatorType));

        scanned.Should().HaveCount(runtime.Count);
        application.Should().HaveCount(runtime.Count);
        aiContracts.Should().HaveCount(runtime.Count);
        VisionAgentReadOnlyCatalog.Operators.Should().HaveCount(runtime.Count);
        VisionAgentReadOnlyCatalog.Schemas.Should().HaveCount(runtime.Count);

        foreach (var (type, metadata) in runtime)
        {
            var source = scanned[type];
            source.DisplayName.Should().Be(metadata.DisplayName, type.ToString());
            source.CategoryId.Should().Be(metadata.CategoryId, type.ToString());
            source.Category.Should().Be(metadata.Category, type.ToString());
            source.Lifecycle.Should().Be(metadata.Lifecycle, type.ToString());
            source.QualityState.Should().BeEquivalentTo(metadata.QualityState, type.ToString());

            var dto = application[type];
            dto.DisplayName.Should().Be(metadata.DisplayName, type.ToString());
            dto.CategoryId.Should().Be(metadata.CategoryId.ToString(), type.ToString());
            dto.CategoryOrder.Should().Be(OperatorCategoryCatalog.GetOrder(metadata.CategoryId), type.ToString());
            dto.Category.Should().Be(metadata.Category, type.ToString());
            dto.Lifecycle.Should().Be(metadata.Lifecycle.ToString(), type.ToString());
            dto.QualityState.Should().BeEquivalentTo(metadata.QualityState, type.ToString());
            dto.DefaultHidden.Should().Be(metadata.DefaultHidden, type.ToString());
            dto.Inputs.Select(item => item.Name).Should().Equal(metadata.InputPorts.Select(item => item.Name));
            dto.Outputs.Select(item => item.Name).Should().Equal(metadata.OutputPorts.Select(item => item.Name));
            dto.Parameters.Select(item => item.Name).Should().Equal(metadata.Parameters.Select(item => item.Name));
            dto.ParameterConstraints.Should().BeEquivalentTo(metadata.ParameterConstraints);
            dto.OutputAvailabilityRules.Should().BeEquivalentTo(metadata.OutputAvailabilityRules);
            dto.ImageInputContracts.Should().BeEquivalentTo(metadata.ImageInputContracts);
            dto.ImageInputContractPresentations.Should().BeEquivalentTo(metadata.ImageInputContractPresentations);

            var ai = aiContracts[type];
            ai.DisplayName.Should().Be(metadata.DisplayName, type.ToString());
            ai.CategoryId.Should().Be(metadata.CategoryId, type.ToString());
            ai.CategoryOrder.Should().Be(OperatorCategoryCatalog.GetOrder(metadata.CategoryId), type.ToString());
            ai.Category.Should().Be(metadata.Category, type.ToString());
            ai.Lifecycle.Should().Be(metadata.Lifecycle, type.ToString());
            ai.QualityState.Should().BeEquivalentTo(metadata.QualityState, type.ToString());
            ai.DefaultHidden.Should().Be(metadata.DefaultHidden, type.ToString());
            ai.DefaultAiRecommendation.Should().Be(
                ImageContractPresentationBuilder.IsDefaultAiRecommendation(
                    metadata.Lifecycle,
                    metadata.ImageInputContracts),
                type.ToString());
            ai.RequiresLifecycleDisclosure.Should().Be(
                ImageContractPresentationBuilder.RequiresAiDisclosure(
                    metadata.Lifecycle,
                    metadata.ImageInputContracts),
                type.ToString());
            ai.InputPorts.Select(item => item.Name).Should().Equal(metadata.InputPorts.Select(item => item.Name));
            ai.OutputPorts.Select(item => item.Name).Should().Equal(metadata.OutputPorts.Select(item => item.Name));
            ai.Parameters.Select(item => item.Name).Should().Equal(metadata.Parameters.Select(item => item.Name));
            ai.ParameterConstraints.Should().BeEquivalentTo(metadata.ParameterConstraints);
            ai.OutputAvailabilityRules.Should().BeEquivalentTo(metadata.OutputAvailabilityRules);
            ai.ImageInputContracts.Should().BeEquivalentTo(metadata.ImageInputContracts);

            var schema = VisionAgentReadOnlyCatalog.Schemas[type.ToString()];
            schema.Metadata.Type.Should().Be(metadata.Type);
            schema.CategoryId.Should().Be(metadata.CategoryId);
            schema.Lifecycle.Should().Be(metadata.Lifecycle);
            schema.QualityState.Should().BeEquivalentTo(metadata.QualityState, type.ToString());
            schema.InputPorts.Should().Equal(metadata.InputPorts.Select(item => item.Name));
            schema.OutputPorts.Should().Equal(metadata.OutputPorts.Select(item => item.Name));
            schema.Parameters.Select(item => item.Name).Should().Equal(metadata.Parameters.Select(item => item.Name));
            schema.ParameterConstraints.Should().BeEquivalentTo(metadata.ParameterConstraints);
            schema.OutputAvailabilityRules.Should().BeEquivalentTo(metadata.OutputAvailabilityRules);
            schema.ImageInputContracts.Should().BeEquivalentTo(metadata.ImageInputContracts);
        }
    }

    [Fact]
    public async Task LifecyclePolicy_ShouldHideCompatibilityOperatorsAndDiscloseNonStableOperators()
    {
        var factory = new OperatorFactory();
        var metadata = factory.GetAllMetadata().ToDictionary(item => item.Type);

        foreach (var item in metadata.Values)
        {
            item.DefaultHidden.Should().Be(item.Lifecycle is OperatorLifecycle.Legacy or OperatorLifecycle.Deprecated, item.Type.ToString());
            OperatorLifecyclePolicy.RequiresDisclosure(item.Lifecycle).Should().Be(item.Lifecycle != OperatorLifecycle.Stable, item.Type.ToString());
        }

        metadata.Values.Should().NotContain(item => item.Lifecycle == OperatorLifecycle.Deprecated);
        metadata[OperatorType.Morphology].DefaultHidden.Should().BeTrue();
        metadata[OperatorType.SubpixelEdgeDetection].DefaultHidden.Should().BeFalse();
        OperatorLifecyclePolicy.IsDefaultAiRecommendation(OperatorLifecycle.Reference).Should().BeFalse();
        OperatorLifecyclePolicy.IsDefaultAiRecommendation(OperatorLifecycle.Legacy).Should().BeFalse();

        var tool = new OperatorCatalogTool();
        var defaultResult = await tool.ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new { keyword = "形态学（旧版）", topN = 50 }),
            CancellationToken.None);
        GetOperatorTypes(defaultResult).Should().NotContain(nameof(OperatorType.Morphology));

        var compatibilityResult = await tool.ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new { keyword = "形态学（旧版）", topN = 50, includeCompatibility = true }),
            CancellationToken.None);
        GetOperatorTypes(compatibilityResult).Should().Contain(nameof(OperatorType.Morphology));

        var referenceResult = await tool.ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new { keyword = "亚像素边缘", topN = 50 }),
            CancellationToken.None);
        var referencePayload = JsonSerializer.SerializeToElement(referenceResult.Data);
        var reference = referencePayload.GetProperty("operators")
            .EnumerateArray()
            .Single(item => item.GetProperty("operatorType").GetString() == nameof(OperatorType.SubpixelEdgeDetection));
        reference.GetProperty("defaultAiRecommendation").GetBoolean().Should().BeFalse();
        reference.GetProperty("requiresLifecycleDisclosure").GetBoolean().Should().BeTrue();

        var compatibilityOnlyMetadata = metadata.Values
            .FirstOrDefault(item => ImageContractPresentationBuilder.Summarize(item.ImageInputContracts).CompatibilityOnly);
        if (compatibilityOnlyMetadata is not null)
        {
            var compatibilityOnlyResult = await tool.ExecuteAsync(
                new VisionAgentToolContext(),
                JsonSerializer.SerializeToElement(new
                {
                    keyword = compatibilityOnlyMetadata.Type.ToString(),
                    topN = 50
                }),
                CancellationToken.None);
            var compatibilityOnlyPayload = JsonSerializer.SerializeToElement(compatibilityOnlyResult.Data);
            var compatibilityOnly = compatibilityOnlyPayload.GetProperty("operators")
                .EnumerateArray()
                .Single(item => item.GetProperty("operatorType").GetString() == compatibilityOnlyMetadata.Type.ToString());
            compatibilityOnly.GetProperty("defaultAiRecommendation").GetBoolean().Should().BeFalse();
            compatibilityOnly.GetProperty("requiresLifecycleDisclosure").GetBoolean().Should().BeTrue();
            var imageContractSummary = compatibilityOnly.GetProperty("imageContract");
            imageContractSummary.GetProperty("CompatibilityOnly").GetBoolean().Should().BeTrue();
            imageContractSummary.GetProperty("HasProductionSupport").GetBoolean().Should().BeFalse();
            imageContractSummary.GetProperty("EvidenceSummary").GetString()
                .Should().Be(ImageContractPresentationBuilder.LegacyCompatibilityNotice);
        }

        factory.CreateOperator(OperatorType.Morphology, "旧版形态学", 1, 2).Type
            .Should().Be(OperatorType.Morphology);
    }

    [Fact]
    public void LegacyOperatorFlow_ShouldRoundTripWithoutIdentityOrContractDrift()
    {
        var factory = new OperatorFactory();
        var created = factory.CreateOperator(OperatorType.Morphology, "旧版形态学", 12, 34);
        var flow = new OperatorFlowDto
        {
            Name = "legacy-morphology-roundtrip",
            Operators = [ToDto(created)]
        };

        var json = JsonSerializer.Serialize(flow);
        var loaded = JsonSerializer.Deserialize<OperatorFlowDto>(json)!.ToEntity().Operators.Single();

        loaded.Id.Should().Be(created.Id);
        loaded.Type.Should().Be(created.Type);
        loaded.Name.Should().Be(created.Name);
        loaded.InputPorts.Select(PortIdentity).Should().Equal(created.InputPorts.Select(PortIdentity));
        loaded.OutputPorts.Select(PortIdentity).Should().Equal(created.OutputPorts.Select(PortIdentity));
        loaded.Parameters.Select(ParameterIdentity).Should().Equal(created.Parameters.Select(ParameterIdentity));
    }

    [Fact]
    public async Task LegacyOperatorFlow_ShouldExecuteAfterRoundTripUsingOperatorTypeIdentity()
    {
        var factory = new OperatorFactory();
        var created = factory.CreateOperator(OperatorType.Morphology, "旧版形态学", 12, 34);
        var flow = new OperatorFlowDto
        {
            Name = "legacy-morphology-execution",
            Operators = [ToDto(created)]
        };
        var loaded = JsonSerializer.Deserialize<OperatorFlowDto>(JsonSerializer.Serialize(flow))!.ToEntity();
        var loadedOperator = loaded.Operators.Single();

        using var source = new Mat(5, 5, MatType.CV_8UC1, Scalar.Black);
        using var image = new ImageWrapper(source.Clone());
        using var service = new FlowExecutionService(
            [new MorphologyOperator(NullLogger<MorphologyOperator>.Instance)],
            NullLogger<FlowExecutionService>.Instance,
            new VariableContext());

        var result = await service.ExecuteFlowAsync(
            loaded,
            new Dictionary<string, object> { ["Image"] = image });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        loadedOperator.Id.Should().Be(created.Id);
        loadedOperator.Type.Should().Be(OperatorType.Morphology);
        loadedOperator.Name.Should().Be("旧版形态学");
        var operatorResult = result.OperatorResults.Should().ContainSingle().Subject;
        operatorResult.OperatorId.Should().Be(created.Id);
        operatorResult.OperatorName.Should().Be("旧版形态学");
        operatorResult.OutputData.Should().ContainKey("Image");
        operatorResult.OutputData.Should().ContainKey("LegacyCompatible")
            .WhoseValue.Should().Be(true);
    }

    [Fact]
    public void EveryConditionContract_ShouldReferenceExistingParametersPortsAndOutputs()
    {
        var metadata = new OperatorFactory().GetAllMetadata().ToList();

        foreach (var item in metadata)
        {
            var parameterNames = item.Parameters.Select(parameter => parameter.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var inputNames = item.InputPorts.Select(port => port.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outputNames = item.OutputPorts.Select(port => port.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var constraint in item.ParameterConstraints)
            {
                if (string.IsNullOrWhiteSpace(constraint.AliasFor))
                {
                    parameterNames.Should().Contain(constraint.Parameter, item.Type.ToString());
                }
                else
                {
                    parameterNames.Should().Contain(
                        constraint.AliasFor,
                        $"{item.Type}:{constraint.Parameter} must alias a real canonical parameter");
                }

                foreach (var condition in EnumerateConditions(constraint.RequiredWhen)
                             .Concat(EnumerateConditions(constraint.EnabledWhen))
                             .Concat(EnumerateConditions(constraint.DisabledWhen))
                             .Concat(EnumerateConditions(constraint.VisibleWhen))
                             .Concat(EnumerateConditions(constraint.HiddenWhen))
                             .Concat(EnumerateConditions(constraint.IgnoredWhen)))
                {
                    parameterNames.Should().Contain(condition.Parameter, $"{item.Type}:{constraint.Parameter}");
                }

                foreach (var inputPort in constraint.SatisfiedByInputPorts ?? [])
                {
                    inputNames.Should().Contain(inputPort, $"{item.Type}:{constraint.Parameter}");
                }
            }

            foreach (var rule in item.OutputAvailabilityRules)
            {
                outputNames.Should().Contain(rule.Output, item.Type.ToString());
                foreach (var condition in EnumerateConditions(rule.AvailableWhen))
                {
                    parameterNames.Should().Contain(condition.Parameter, $"{item.Type}:{rule.Output}");
                }
            }
        }
    }

    [Fact]
    public void GenerationFingerprint_ShouldReactOnlyToEffectiveMetadataAndDeclaredDependencies()
    {
        var metadata = new OperatorMetadata
        {
            Type = OperatorType.Comment,
            DisplayName = "注释",
            Description = "test",
            CategoryId = OperatorCategoryId.OutputAndAuxiliary,
            Category = OperatorCategoryCatalog.GetDisplayName(OperatorCategoryId.OutputAndAuxiliary),
            Lifecycle = OperatorLifecycle.Stable,
            GenerationDependencies = ["type:Tests.SharedHelper"]
        };
        var dependencies = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type:Tests.SharedHelper"] = "helper-v1",
            ["type:Tests.UnrelatedHelper"] = "unrelated-v1"
        };

        var baseline = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1", dependencies);
        var sameWithUnrelatedChange = OperatorGenerationFingerprintBuilder.Compute(
            metadata,
            "operator-v1",
            new Dictionary<string, string>(dependencies, StringComparer.Ordinal)
            {
                ["type:Tests.UnrelatedHelper"] = "unrelated-v2"
            });
        var helperChanged = OperatorGenerationFingerprintBuilder.Compute(
            metadata,
            "operator-v1",
            new Dictionary<string, string>(dependencies, StringComparer.Ordinal)
            {
                ["type:Tests.SharedHelper"] = "helper-v2"
            });
        var sourceChanged = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v2", dependencies);
        metadata.DisplayName = "注释节点";
        var metadataChanged = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1", dependencies);

        sameWithUnrelatedChange.Should().Be(baseline);
        helperChanged.Should().NotBe(baseline);
        sourceChanged.Should().NotBe(baseline);
        metadataChanged.Should().NotBe(baseline);
    }

    [Fact]
    public void GenerationFingerprint_ShouldReactToExactImageCombinationAndVerificationChanges()
    {
        var contract = new ImageInputContract(
            "Image",
            ["CV_64F"],
            [1],
            ["CV_64F"],
            "Exact input contract",
            "None",
            "Preserve",
            "Preserve",
            [
                new ImageContractVariant(
                    "Fixed",
                    "CV_64F",
                    1,
                    "Fixed threshold",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None",
                    "Preserve",
                    "Preserve",
                    ImageContractInputValuePolicy.Any,
                    "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_STAGE2_RUNTIME")
            ],
            "RejectNonFinite",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion);
        var metadata = new OperatorMetadata
        {
            Type = OperatorType.Comment,
            DisplayName = "fingerprint-image-contract",
            Description = "test",
            CategoryId = OperatorCategoryId.OutputAndAuxiliary,
            Category = OperatorCategoryCatalog.GetDisplayName(OperatorCategoryId.OutputAndAuxiliary),
            Lifecycle = OperatorLifecycle.Stable,
            ImageInputContracts = [contract]
        };

        var baseline = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1");
        metadata.ImageInputContracts =
        [
            contract with
            {
                SupportedChannels = [3],
                Variants = [contract.Variants.Single() with { Channels = 3 }]
            }
        ];
        var combinationChanged = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1");
        metadata.ImageInputContracts =
        [
            contract with
            {
                Variants =
                [
                    contract.Variants.Single() with
                    {
                        Admission = ImageContractAdmission.Rejected,
                        Verification = ImageContractVerification.VerifiedRejection
                    }
                ]
            }
        ];
        var verificationChanged = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1");
        metadata.ImageInputContracts =
        [
            contract with
            {
                Variants = [contract.Variants.Single() with { Condition = "Different condition" }]
            }
        ];
        var conditionChanged = OperatorGenerationFingerprintBuilder.Compute(metadata, "operator-v1");

        combinationChanged.Should().NotBe(baseline);
        verificationChanged.Should().NotBe(baseline);
        conditionChanged.Should().NotBe(baseline);
        combinationChanged.Should().NotBe(verificationChanged);
    }

    [Fact]
    public async Task OperatorSchemaTool_ShouldReturnCompactCompleteExactImageContract()
    {
        var result = await new OperatorSchemaTool().ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new { operatorType = nameof(OperatorType.SharpnessEvaluation) }),
            CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var json = JsonSerializer.Serialize(result.Data);
        json.Length.Should().BeLessThanOrEqualTo(new VisionAgentToolContext().MaxToolResultChars);
        json.Should().Contain("VerifiedSupport");
        json.Should().Contain("VerifiedRejection");

        var detailResult = await new OperatorSchemaTool().ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new
            {
                operatorType = nameof(OperatorType.SharpnessEvaluation),
                imageMode = "Laplacian:PerMethodDefault:FullOverlay"
            }),
            CancellationToken.None);
        detailResult.Success.Should().BeTrue(detailResult.ErrorMessage);
        var detailJson = JsonSerializer.Serialize(detailResult.Data);
        detailJson.Length.Should().BeLessThanOrEqualTo(new VisionAgentToolContext().MaxToolResultChars);
        detailJson.Should().Contain("\"Variants\"");
    }

    [Fact]
    public async Task OperatorSchemaTool_ScriptOperator_ShouldExposeOnlyExpressionLanguage()
    {
        var result = await new OperatorSchemaTool().ExecuteAsync(
            new VisionAgentToolContext(),
            JsonSerializer.SerializeToElement(new { operatorType = nameof(OperatorType.ScriptOperator) }),
            CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var json = JsonSerializer.Serialize(result.Data);
        json.Should().Contain("CSharpExpression");
        json.Should().NotContain("CSharpScript");
    }

    private static IReadOnlyList<string> GetOperatorTypes(VisionAgentToolResult result)
    {
        result.Success.Should().BeTrue();
        var payload = JsonSerializer.SerializeToElement(result.Data);
        return payload.GetProperty("operators")
            .EnumerateArray()
            .Select(item => item.GetProperty("operatorType").GetString()!)
            .ToList();
    }

    private static IEnumerable<OperatorParameterCondition> EnumerateConditions(
        OperatorParameterConditionSet? conditionSet)
    {
        if (conditionSet is null)
        {
            return [];
        }

        return (conditionSet.All ?? []).Concat(conditionSet.Any ?? []);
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
