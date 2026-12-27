using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class Wave7OutputAuditRegressionTests
{
    [Fact]
    public void ServerExecutionResourceAuthority_FormalDraftWithFileWriteOutsideApprovedRoot_ShouldReject()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), $"cv-w7b6-draft-fw-{Guid.NewGuid():N}");
        var approvedRoot = Path.Combine(baseDirectory, "approved");
        var outsideRoot = Path.Combine(baseDirectory, "outside");
        Directory.CreateDirectory(approvedRoot);
        Directory.CreateDirectory(outsideRoot);
        try
        {
            var config = new AppConfig();
            config.Normalize();
            config.Storage.ImageSavePath = approvedRoot;

            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(config);
            var authority = new ServerExecutionResourceAuthority(configService);

            // 1. TextSave Draft targeting outside approved root (even with valid server manifest) must be rejected.
            var textSave = new Operator(Guid.NewGuid(), "DraftTextSave", OperatorType.TextSave, 0, 0);
            AddParam(textSave, "FilePath", Path.Combine(outsideRoot, "escape.csv"));
            var textResult = authority.Validate(CreateFormalDraftSnapshot(textSave));
            textResult.Allowed.Should().BeFalse();
            textResult.Code.Should().Be("RESOURCE_PATH_OUTSIDE_APPROVED_ROOT");

            // 2. ImageSave Draft targeting outside approved root must be rejected.
            var imageSave = new Operator(Guid.NewGuid(), "DraftImageSave", OperatorType.ImageSave, 0, 0);
            AddParam(imageSave, "Directory", outsideRoot);
            AddParam(imageSave, "FileNameTemplate", "escape.png");
            var imageResult = authority.Validate(CreateFormalDraftSnapshot(imageSave));
            imageResult.Allowed.Should().BeFalse();
            imageResult.Code.Should().Be("RESOURCE_PATH_OUTSIDE_APPROVED_ROOT");

            // 3. TextSave Draft without server-issued resource manifest must be rejected (no silent bypass).
            var unmanifestedFlow = new OperatorFlow("draft-unmanifested");
            unmanifestedFlow.AddOperator(textSave);
            var unmanifestedSnapshot = new ExecutionSnapshot(
                Guid.NewGuid(),
                unmanifestedFlow,
                1,
                ExecutionSnapshotSource.Draft,
                ExecutionRunMode.FormalPrimary,
                new Dictionary<string, string>
                {
                    ["ProjectRevision"] = "1",
                    ["FlowHash"] = ExecutionFlowIdentity.ComputeFlowHash(unmanifestedFlow)
                },
                principal: new ExecutionPrincipal("eng-1", "Engineer", "Engineer", true),
                capabilityManifest: new ExecutionCapabilityManifest(
                    ExecutionCapabilityManifest.Derive(unmanifestedFlow).Capabilities,
                    isExplicit: true),
                expectedProjectRevision: 1,
                confirmationId: "confirm-1",
                auditId: "audit-1");
            var unmanifestedResult = authority.Validate(unmanifestedSnapshot);
            unmanifestedResult.Allowed.Should().BeFalse();
            unmanifestedResult.Code.Should().Be("RESOURCE_BINDING_MANIFEST_INVALID");

            // 4. TextSave Draft targeting inside approved root with valid manifest should succeed.
            var allowedSave = new Operator(Guid.NewGuid(), "DraftTextSaveApproved", OperatorType.TextSave, 0, 0);
            AddParam(allowedSave, "FilePath", Path.Combine(approvedRoot, "ok.csv"));
            var allowedResult = authority.Validate(CreateFormalDraftSnapshot(allowedSave));
            allowedResult.Allowed.Should().BeTrue(allowedResult.Message);
        }
        finally
        {
            if (Directory.Exists(baseDirectory))
            {
                Directory.Delete(baseDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DatabaseWrite_NonFiniteFloatDataAndDuplicateParameters_ShouldReturnStructuredFailure()
    {
        var tableName = $"Inspection_{Guid.NewGuid():N}"[..20];
        var connectionString = $"Data Source=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync();

        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveDatabase("inspection-db", tableName).Returns(
            ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource>.Allow(
                new ResolvedDatabaseExecutionResource("inspection-db", "SQLite", connectionString, tableName)));
        var sut = new DatabaseWriteOperator(Substitute.For<ILogger<DatabaseWriteOperator>>(), resolver);

        var op = new Operator("DatabaseWrite", OperatorType.DatabaseWrite, 0, 0);
        AddParam(op, "ProfileId", "inspection-db");
        AddParam(op, "TableName", tableName);

        // 1. Nested double.NaN must return structured failure (no unhandled ArgumentException).
        var nanResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = new Dictionary<string, object> { ["score"] = double.NaN }
        });
        nanResult.IsSuccess.Should().BeFalse();
        nanResult.ErrorMessage.Should().Contain("DATABASE_PAYLOAD_NONFINITE");

        // 2. Top-level double.PositiveInfinity must return structured failure.
        var infResult = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = double.PositiveInfinity
        });
        infResult.IsSuccess.Should().BeFalse();
        infResult.ErrorMessage.Should().Contain("DATABASE_PAYLOAD_NONFINITE");

        // 3. Duplicate case-insensitive parameters must be rejected in both ValidateParameters and ExecuteAsync.
        var dupOp = new Operator("DatabaseWriteDup", OperatorType.DatabaseWrite, 0, 0);
        AddParam(dupOp, "ProfileId", "inspection-db");
        AddParam(dupOp, "profileid", "other-db");
        AddParam(dupOp, "TableName", tableName);

        sut.ValidateParameters(dupOp).IsValid.Should().BeFalse();
        var dupExec = await sut.ExecuteAsync(dupOp, new Dictionary<string, object> { ["Data"] = new { Ok = true } });
        dupExec.IsSuccess.Should().BeFalse();
        dupExec.ErrorMessage.Should().Contain("Duplicate case-insensitive parameter");
    }

    [Fact]
    public async Task TextSave_CsvWithTimestamp_ShouldEmitRfc4180TimestampColumnAndSafeJsonForNonFinite()
    {
        var sut = new TextSaveOperator(Substitute.For<ILogger<TextSaveOperator>>());
        var csvPath = Path.Combine(Path.GetTempPath(), $"cv_w7b6_ts_{Guid.NewGuid():N}.csv");
        var jsonPath = Path.Combine(Path.GetTempPath(), $"cv_w7b6_nan_{Guid.NewGuid():N}.json");
        try
        {
            // 1. CSV + AddTimestamp=true must place timestamp as a separate first CSV column, preserving quoted cells.
            var csvOp = new Operator("TextSaveCsv", OperatorType.TextSave, 0, 0);
            AddParam(csvOp, "FilePath", csvPath);
            AddParam(csvOp, "Format", "CSV|CSV表格");
            AddParam(csvOp, "AppendMode", false);
            AddParam(csvOp, "AddTimestamp", true);
            AddParam(csvOp, "Encoding", "UTF8");

            var csvResult = await sut.ExecuteAsync(csvOp, new Dictionary<string, object>
            {
                ["Data"] = new object[] { "a,b", "=CMD", 42 }
            });
            csvResult.IsSuccess.Should().BeTrue(csvResult.ErrorMessage);
            var line = File.ReadAllText(csvPath).Trim();
            line.Should().NotStartWith("[");
            var firstComma = line.IndexOf(',');
            firstComma.Should().Be(19, "first column must be yyyy-MM-dd HH:mm:ss without brackets");
            line[(firstComma + 1)..].Should().Be("\"a,b\",'=CMD,42");

            // 2. JSON + NaN/Infinity must serialize cleanly via AllowNamedFloatingPointLiterals without throwing.
            var jsonOp = new Operator("TextSaveJson", OperatorType.TextSave, 0, 0);
            AddParam(jsonOp, "FilePath", jsonPath);
            AddParam(jsonOp, "Format", "JSON|JSON格式");
            AddParam(jsonOp, "AppendMode", false);
            AddParam(jsonOp, "AddTimestamp", true);
            AddParam(jsonOp, "Encoding", "UTF8");

            var jsonResult = await sut.ExecuteAsync(jsonOp, new Dictionary<string, object>
            {
                ["Data"] = new Dictionary<string, object>
                {
                    ["NaNVal"] = double.NaN,
                    ["InfVal"] = double.PositiveInfinity
                }
            });
            jsonResult.IsSuccess.Should().BeTrue(jsonResult.ErrorMessage);
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            doc.RootElement.GetProperty("Data").GetProperty("NaNVal").GetString().Should().Be("NaN");
            doc.RootElement.GetProperty("Data").GetProperty("InfVal").GetString().Should().Be("Infinity");

            // 3. Duplicate case-insensitive parameters must be rejected.
            var dupOp = new Operator("TextSaveDup", OperatorType.TextSave, 0, 0);
            AddParam(dupOp, "FilePath", csvPath);
            AddParam(dupOp, "filepath", jsonPath);
            sut.ValidateParameters(dupOp).IsValid.Should().BeFalse();
        }
        finally
        {
            if (File.Exists(csvPath)) File.Delete(csvPath);
            if (File.Exists(jsonPath)) File.Delete(jsonPath);
        }
    }

    [Theory]
    [InlineData("JSON|JSON结构化", "JSON")]
    [InlineData("CSV|CSV表格", "CSV")]
    [InlineData("Text|纯文本", "Text")]
    public void ResultOutputCore_LabeledFormatOption_ShouldCanonicalizeAndRejectDuplicateParams(string rawFormat, string expected)
    {
        var op = new Operator("ResultOutput", OperatorType.ResultOutput, 0, 0);
        AddParam(op, "Format", rawFormat);

        ResultOutputCore.TryParseParameters(op, out var parsed, out var error).Should().BeTrue(error);
        parsed.Format.Should().Be(expected);

        var dupOp = new Operator("ResultOutputDup", OperatorType.ResultOutput, 0, 0);
        AddParam(dupOp, "SaveToFile", false);
        AddParam(dupOp, "savetofile", true);
        ResultOutputCore.TryParseParameters(dupOp, out _, out var dupError).Should().BeFalse();
        dupError.Should().Contain("Duplicate case-insensitive parameter");
    }

    [Fact]
    public void ImageSaveCore_DuplicateCaseInsensitiveParameters_ShouldReject()
    {
        var op = new Operator("ImageSaveDup", OperatorType.ImageSave, 0, 0);
        AddParam(op, "Directory", "/tmp/approved");
        AddParam(op, "directory", "/tmp/outside");
        AddParam(op, "FileNameTemplate", "ok.png");

        ImageSaveCore.TryParseParameters(op, out _, out var error).Should().BeFalse();
        error.Should().Contain("Duplicate case-insensitive parameter");
    }

    [Fact]
    public void AgentV2SandboxRunner_PassthroughOriginalImageOperators_ShouldIncludeComment()
    {
        var field = typeof(AgentV2SandboxRunner).GetField(
            "PassthroughOriginalImageOperators",
            BindingFlags.NonPublic | BindingFlags.Static);
        field.Should().NotBeNull();
        var set = field!.GetValue(null).Should().BeAssignableTo<HashSet<OperatorType>>().Subject;
        set.Should().Contain(OperatorType.Comment);
    }

    private static ExecutionSnapshot CreateFormalDraftSnapshot(Operator @operator)
    {
        const long revision = 5;
        var flow = new OperatorFlow($"draft-{@operator.Type}");
        flow.AddOperator(@operator);
        var bindings = ExecutionResourceBindingManifest.Build(
            flow,
            "Draft",
            new Dictionary<string, string>
            {
                ["ProjectRevision"] = revision.ToString(),
                ["FlowHash"] = ExecutionFlowIdentity.ComputeFlowHash(flow)
            });
        return new ExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            revision,
            ExecutionSnapshotSource.Draft,
            ExecutionRunMode.FormalPrimary,
            bindings,
            principal: new ExecutionPrincipal("eng-1", "Engineer", "Engineer", true),
            capabilityManifest: new ExecutionCapabilityManifest(
                ExecutionCapabilityManifest.Derive(flow).Capabilities,
                isExplicit: true),
            expectedProjectRevision: revision,
            confirmationId: "confirm-1",
            auditId: "audit-1");
    }

    private static void AddParam(Operator @operator, string name, object value)
    {
        @operator.AddParameter(new Parameter(Guid.NewGuid(), name, name, string.Empty, "string", value));
    }
}
