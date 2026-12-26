using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.AI.Unsupervised;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Runtime;

[TestClassification(TestDomain.Runtime, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "unsupervised-runtime")]
public sealed class UnsupervisedRuntimePackagingTests
{
    [Fact]
    public async Task ExportAsync_VariationModelAndColorAnomaly_ShouldBundleModelAssetsAndRewritePaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv-unsup-pkg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var variationPath = Path.Combine(tempRoot, "golden.cvvar");
            var varAsset = VariationModelCore.BuildFromSamples(8, 8, 1, [
                Enumerable.Repeat((byte)100, 64).ToArray(),
                Enumerable.Repeat((byte)102, 64).ToArray()
            ]);
            VariationModelCore.Save(variationPath, varAsset);

            var colorPath = Path.Combine(tempRoot, "color.cvcolor.json");
            var colorAsset = ColorAnomalyCore.BuildFromLabSamples([
                (8, 8, Enumerable.Repeat((byte)128, 8 * 8 * 3).ToArray()),
                (8, 8, Enumerable.Repeat((byte)130, 8 * 8 * 3).ToArray())
            ], new ColorAnomalyBuildOptions { PatchSize = 4, PatchStride = 4 });
            ColorAnomalyCore.Save(colorPath, colorAsset);

            var varOp = CreateOp("GoldenTemplate", OperatorType.VariationModel,
                new ParameterDto { Id = Guid.NewGuid(), Name = "ModelPath", DataType = "file", Value = variationPath });
            var varDecisionPort = new PortDto { Id = Guid.NewGuid(), Name = "IsAnomaly", Direction = PortDirection.Output, DataType = PortDataType.Boolean };
            varOp.OutputPorts.Add(varDecisionPort);
            var colorOp = CreateOp("ColorCheck", OperatorType.ColorAnomaly,
                new ParameterDto { Id = Guid.NewGuid(), Name = "ModelPath", DataType = "file", Value = colorPath });

            var export = await CreateExporter().ExportAsync(new RuntimePackageExportRequest
            {
                Project = new ProjectDto
                {
                    Id = Guid.NewGuid(),
                    Name = "unsupervised-bundle-check",
                    Flow = new OperatorFlowDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "main",
                        Operators = [varOp, colorOp],
                        Connections = [],
                        DecisionConfiguration = CreateAnomalyDecision(varOp.Id, varDecisionPort.Id)
                    }
                },
                TargetRootDirectory = Path.Combine(tempRoot, "out")
            });

            var flow = DeserializeFlow(Path.Combine(export.PackageRootPath, "flow.json"));
            var exportedVarPath = ReadParam(flow.Operators.Single(o => o.Type == OperatorType.VariationModel), "ModelPath");
            var exportedColorPath = ReadParam(flow.Operators.Single(o => o.Type == OperatorType.ColorAnomaly), "ModelPath");

            Path.IsPathFullyQualified(exportedVarPath).Should().BeFalse();
            Path.IsPathFullyQualified(exportedColorPath).Should().BeFalse();
            File.Exists(Path.Combine(export.PackageRootPath, exportedVarPath.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();
            File.Exists(Path.Combine(export.PackageRootPath, exportedColorPath.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_AnomalyFeatureBankWithOnnxFeatureMap_ShouldBundleCompanionModelAndManifest()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cv-anomaly-pkg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var onnxPath = Path.Combine(tempRoot, "backbone.onnx");
            await File.WriteAllBytesAsync(onnxPath, [0x08, 0x07, 0x12, 0x04, 0x74, 0x65, 0x73, 0x74]);
            var onnxSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(onnxPath))).ToLowerInvariant();

            var manifestPath = Path.Combine(tempRoot, "backbone.manifest.json");
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
            {
                modelSha256 = onnxSha,
                preprocess = new
                {
                    resizeMode = "stretch",
                    interpolation = "linear",
                    colorOrder = "RGB",
                    scale = 1.0 / 255.0,
                    mean = new[] { 0.485, 0.456, 0.406 },
                    std = new[] { 0.229, 0.224, 0.225 },
                    tensorLayout = "NCHW",
                    inputDataType = "float32",
                    outputNormalization = "l2"
                }
            }));

            var bankPath = Path.Combine(tempRoot, "feature_bank.json");
            await File.WriteAllTextAsync(bankPath, JsonSerializer.Serialize(new
            {
                patch_size = 32,
                patch_stride = 16,
                feature_length = 4,
                features = new[] { new[] { 0.5f, 0.5f, 0.5f, 0.5f } },
                feature_schema_version = "simple_patchcore:onnx_feature_map:v1",
                backbone = "simple_patchcore",
                feature_extractor_id = "onnx_feature_map",
                embedding_model_path = onnxPath,
                embedding_manifest_path = manifestPath,
                embedding_model_sha256 = onnxSha,
                preprocess_fingerprint = "fp",
                feature_bank_identity_sha256 = "id"
            }));

            var anomalyOp = CreateOp("SurfaceAnomaly", OperatorType.AnomalyDetection,
                new ParameterDto { Id = Guid.NewGuid(), Name = "Mode", DataType = "enum", Value = "inference" },
                new ParameterDto { Id = Guid.NewGuid(), Name = "FeatureBankPath", DataType = "file", Value = bankPath },
                new ParameterDto { Id = Guid.NewGuid(), Name = "FeatureExtractorId", DataType = "string", Value = "lab_gradient_stats" },
                new ParameterDto { Id = Guid.NewGuid(), Name = "EmbeddingModelPath", DataType = "file", Value = "" },
                new ParameterDto { Id = Guid.NewGuid(), Name = "EmbeddingManifestPath", DataType = "file", Value = "" });
            var anomalyDecisionPort = new PortDto { Id = Guid.NewGuid(), Name = "IsAnomaly", Direction = PortDirection.Output, DataType = PortDataType.Boolean };
            anomalyOp.OutputPorts.Add(anomalyDecisionPort);

            var export = await CreateExporter().ExportAsync(new RuntimePackageExportRequest
            {
                Project = new ProjectDto
                {
                    Id = Guid.NewGuid(),
                    Name = "anomaly-companion-bundle",
                    Flow = new OperatorFlowDto
                    {
                        Id = Guid.NewGuid(),
                        Name = "main",
                        Operators = [anomalyOp],
                        Connections = [],
                        DecisionConfiguration = CreateAnomalyDecision(anomalyOp.Id, anomalyDecisionPort.Id)
                    }
                },
                TargetRootDirectory = Path.Combine(tempRoot, "out")
            });

            var flow = DeserializeFlow(Path.Combine(export.PackageRootPath, "flow.json"));
            var packagedOp = flow.Operators.Single();
            var relBank = ReadParam(packagedOp, "FeatureBankPath");
            var relEmb = ReadParam(packagedOp, "EmbeddingModelPath");
            var relMan = ReadParam(packagedOp, "EmbeddingManifestPath");
            var extractor = ReadParam(packagedOp, "FeatureExtractorId");

            extractor.Should().Be("onnx_feature_map");
            relBank.Should().NotBeNullOrWhiteSpace();
            relEmb.Should().NotBeNullOrWhiteSpace();
            relMan.Should().NotBeNullOrWhiteSpace();
            Path.IsPathFullyQualified(relEmb).Should().BeFalse();
            Path.IsPathFullyQualified(relMan).Should().BeFalse();
            File.Exists(Path.Combine(export.PackageRootPath, relEmb.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();
            File.Exists(Path.Combine(export.PackageRootPath, relMan.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static RuntimePackageExporter CreateExporter()
    {
        var executors = new IOperatorExecutor[]
        {
            new ImageAcquisitionOperator(NullLogger<ImageAcquisitionOperator>.Instance, Substitute.For<ICameraManager>()),
            new VariationModelOperator(NullLogger<VariationModelOperator>.Instance),
            new ColorAnomalyOperator(NullLogger<ColorAnomalyOperator>.Instance),
            new AnomalyDetectionOperator(NullLogger<AnomalyDetectionOperator>.Instance),
            new ResultOutputOperator(NullLogger<ResultOutputOperator>.Instance)
        };
        return new RuntimePackageExporter(new OperatorFactory(), NullLogger<RuntimePackageExporter>.Instance, executors);
    }

    private static OperatorDto CreateOp(string name, OperatorType type, params ParameterDto[] parameters) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Type = type,
        Parameters = parameters.ToList(),
        ExecutionStatus = OperatorExecutionStatus.NotExecuted
    };

    private static OperatorFlowDto DeserializeFlow(string path) =>
        JsonSerializer.Deserialize<OperatorFlowDto>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        })!;

    private static DecisionConfiguration CreateAnomalyDecision(Guid operatorId, Guid portId) => new()
    {
        FinalDecisionBinding = new FinalDecisionBinding
        {
            SourceOperatorId = operatorId,
            SourceOutputPortId = portId,
            SourceOutputName = "IsAnomaly",
            DataType = DecisionValueType.Boolean,
            Rule = DecisionInterpretationRule.Boolean,
            TrueMeansOk = false
        },
        MissingDecisionPolicy = MissingDecisionPolicy.Invalid
    };

    private static string ReadParam(OperatorDto op, string name) =>
        op.Parameters.Single(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.ToString() ?? string.Empty;
}
