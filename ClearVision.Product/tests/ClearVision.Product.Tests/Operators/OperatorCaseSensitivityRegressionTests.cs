using System.Globalization;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "operator-quality")]
public class OperatorCaseSensitivityRegressionTests
{
    [Theory]
    [InlineData("BGR2Lab")]
    [InlineData("bgr2lab")]
    [InlineData("BGR2LAB")]
    [InlineData("Lab2BGR")]
    [InlineData("lab2bgr")]
    public async Task ColorConversion_AiFlowValidatorAndRuntimePackageExporter_ShouldAcceptLabConversionCodes(string conversionCode)
    {
        var factory = new OperatorFactory();
        var aiValidator = new AiFlowValidator(factory);

        if (conversionCode == "BGR2Lab")
        {
            var aiFlow = new AiGeneratedFlowJson
            {
                Operators =
                [
                    new AiGeneratedOperator
                    {
                        TempId = "op_1",
                        OperatorType = nameof(OperatorType.ColorConversion),
                        DisplayName = "颜色转换",
                        Parameters = new Dictionary<string, string>
                        {
                            ["ConversionCode"] = conversionCode
                        }
                    },
                    new AiGeneratedOperator
                    {
                        TempId = "op_2",
                        OperatorType = nameof(OperatorType.ResultOutput),
                        DisplayName = "结果输出",
                        Parameters = new Dictionary<string, string>()
                    }
                ],
                Connections = []
            };

            var aiResult = aiValidator.Validate(aiFlow);
            aiResult.IsValid.Should().BeTrue();
            aiResult.Diagnostics.Should().NotContain(item => item.Code == "invalid_enum_value");
        }

        var root = Path.Combine(Path.GetTempPath(), "ClearVisionRuntimeExporterTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exporter = new RuntimePackageExporter(
                factory,
                NullLogger<RuntimePackageExporter>.Instance,
                new IOperatorExecutor[]
                {
                    new ColorConversionOperator(NullLogger<ColorConversionOperator>.Instance),
                    new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance),
                    new ResultOutputOperator(NullLogger<ResultOutputOperator>.Instance)
                });

            var judgmentPortId = Guid.NewGuid();
            var judgmentId = Guid.NewGuid();
            var project = new ProjectDto
            {
                Id = Guid.NewGuid(),
                Name = $"color-conversion-{conversionCode}",
                Flow = new OperatorFlowDto
                {
                    Id = Guid.NewGuid(),
                    Name = "main",
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "Color Conversion",
                            Type = OperatorType.ColorConversion,
                            Parameters =
                            [
                                new ParameterDto
                                {
                                    Id = Guid.NewGuid(),
                                    Name = "ConversionCode",
                                    DisplayName = "ConversionCode",
                                    DataType = "enum",
                                    Value = conversionCode
                                },
                                new ParameterDto
                                {
                                    Id = Guid.NewGuid(),
                                    Name = "SourceChannels",
                                    DisplayName = "SourceChannels",
                                    DataType = "int",
                                    Value = 3
                                }
                            ]
                        },
                        new OperatorDto
                        {
                            Id = judgmentId,
                            Name = "Final Decision",
                            Type = OperatorType.ResultJudgment,
                            OutputPorts =
                            [
                                new PortDto
                                {
                                    Id = judgmentPortId,
                                    Name = "JudgmentResult",
                                    Direction = PortDirection.Output,
                                    DataType = PortDataType.String
                                }
                            ]
                        }
                    ],
                    DecisionConfiguration = new DecisionConfiguration
                    {
                        FinalDecisionBinding = new FinalDecisionBinding
                        {
                            SourceOperatorId = judgmentId,
                            SourceOutputPortId = judgmentPortId,
                            SourceOutputName = "JudgmentResult",
                            DataType = DecisionValueType.String,
                            Rule = DecisionInterpretationRule.StringMap,
                            OkValue = "OK",
                            NgValue = "NG"
                        }
                    }
                }
            };

            var exportResult = await exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            Directory.Exists(exportResult.PackageRootPath).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ColorConversion_RuntimePackageExporter_WithInvalidConversionCode_ShouldRejectExport()
    {
        var root = Path.Combine(Path.GetTempPath(), "ClearVisionRuntimeExporterTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var exporter = new RuntimePackageExporter(
                new OperatorFactory(),
                NullLogger<RuntimePackageExporter>.Instance,
                new IOperatorExecutor[]
                {
                    new ColorConversionOperator(NullLogger<ColorConversionOperator>.Instance),
                    new ResultJudgmentOperator(NullLogger<ResultJudgmentOperator>.Instance)
                });

            var judgmentPortId = Guid.NewGuid();
            var judgmentId = Guid.NewGuid();
            var project = new ProjectDto
            {
                Id = Guid.NewGuid(),
                Name = "color-conversion-invalid",
                Flow = new OperatorFlowDto
                {
                    Id = Guid.NewGuid(),
                    Name = "main",
                    Operators =
                    [
                        new OperatorDto
                        {
                            Id = Guid.NewGuid(),
                            Name = "Color Conversion",
                            Type = OperatorType.ColorConversion,
                            Parameters =
                            [
                                new ParameterDto
                                {
                                    Id = Guid.NewGuid(),
                                    Name = "ConversionCode",
                                    DisplayName = "ConversionCode",
                                    DataType = "enum",
                                    Value = "BGR2CMYK"
                                }
                            ]
                        },
                        new OperatorDto
                        {
                            Id = judgmentId,
                            Name = "Final Decision",
                            Type = OperatorType.ResultJudgment,
                            OutputPorts =
                            [
                                new PortDto
                                {
                                    Id = judgmentPortId,
                                    Name = "JudgmentResult",
                                    Direction = PortDirection.Output,
                                    DataType = PortDataType.String
                                }
                            ]
                        }
                    ],
                    DecisionConfiguration = new DecisionConfiguration
                    {
                        FinalDecisionBinding = new FinalDecisionBinding
                        {
                            SourceOperatorId = judgmentId,
                            SourceOutputPortId = judgmentPortId,
                            SourceOutputName = "JudgmentResult",
                            DataType = DecisionValueType.String,
                            Rule = DecisionInterpretationRule.StringMap,
                            OkValue = "OK",
                            NgValue = "NG"
                        }
                    }
                }
            };

            var act = () => exporter.ExportAsync(new RuntimePackageExportRequest
            {
                Project = project,
                TargetRootDirectory = root
            });

            await act.Should().ThrowAsync<RuntimePackageException>();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("resize", "Resize")]
    [InlineData("  fAiL  ", "Fail")]
    [InlineData("crop", "Crop")]
    [InlineData("croptooverlap", "Crop")]
    [InlineData("anchorpaste", "AnchorPaste")]
    public void ImageAdd_NormalizePolicyAndValidateParameters_ShouldBeCaseInsensitive(
        string rawPolicy,
        string expectedCanonical)
    {
        ImageAddOperator.NormalizePolicy(rawPolicy).Should().Be(expectedCanonical);

        if (!rawPolicy.Equals("croptooverlap", StringComparison.OrdinalIgnoreCase))
        {
            var sut = new ImageAddOperator(NullLogger<ImageAddOperator>.Instance);
            var op = new Operator("add", OperatorType.ImageAdd, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("SizeMismatchPolicy", rawPolicy, "enum"));
            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
    }

    [Fact]
    public async Task StringFormat_WithUppercaseJoinUnderTurkishCulture_ShouldSucceedConsistentlyWithValidation()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var sut = new StringFormatOperator(NullLogger<StringFormatOperator>.Instance);
            var op = new Operator("fmt", OperatorType.StringFormat, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Mode", "  JOIN  ", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("Separator", "-", "string"));

            sut.ValidateParameters(op).IsValid.Should().BeTrue();

            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Arg1"] = "OK",
                ["Arg2"] = "42"
            });

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Result"].Should().Be("OK-42");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void HttpRequest_ValidateParameters_WithTrimmedMixedCaseMethodUnderTurkishCulture_ShouldBeValid()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var sut = new HttpRequestOperator(
                NullLogger<HttpRequestOperator>.Instance,
                Substitute.For<IHttpResourceBroker>());
            var op = new Operator("http", OperatorType.HttpRequest, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("Url", "https://example.com/api/ping", "string"));
            op.AddParameter(TestHelpers.CreateParameter("Method", "  patch  ", "enum"));

            sut.ValidateParameters(op).IsValid.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
