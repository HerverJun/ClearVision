using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCvSharp;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class Stage3P1DeoverengineeringRegressionTests
{
    [Theory]
    [InlineData("NG", false)]
    [InlineData("Fail", false)]
    [InlineData("no", false)]
    [InlineData("OFF", false)]
    [InlineData("0", false)]
    [InlineData("OK", true)]
    [InlineData("Pass", true)]
    [InlineData("YES", true)]
    [InlineData("on", true)]
    [InlineData("1", true)]
    public async Task TypeConvert_And_TriggerModule_ShouldShareConsistentIndustrialBooleanSemantics(string token, bool expected)
    {
        var typeConvert = new TypeConvertOperator(Substitute.For<ILogger<TypeConvertOperator>>());
        var tcOp = new Operator("tc", OperatorType.TypeConvert, 0, 0);
        var tcRes = await typeConvert.ExecuteAsync(tcOp, new Dictionary<string, object> { ["Input"] = token });
        tcRes.IsSuccess.Should().BeTrue(tcRes.ErrorMessage);
        tcRes.OutputData!["AsBoolean"].Should().Be(expected);

        OperatorValueConverter.TryParseIndustrialBoolean(token, out var parsed).Should().BeTrue();
        parsed.Should().Be(expected);

        using var authorityScope = TestExecutionAuthorityScope.Enter();
        var trigger = new TriggerModuleOperator(Substitute.For<ILogger<TriggerModuleOperator>>());
        var trigOp = new Operator("trig", OperatorType.TriggerModule, 0, 0);
        trigOp.AddParameter(TestHelpers.CreateParameter("TriggerMode", "ExternalSignal", "enum"));
        var trigRes = await trigger.ExecuteAsync(trigOp, new Dictionary<string, object> { ["Signal"] = token });
        trigRes.IsSuccess.Should().BeTrue(trigRes.ErrorMessage);
        trigRes.OutputData!["Triggered"].Should().Be(expected);
    }

    [Fact]
    public async Task TextSaveOperator_JsonFormatWithTimestamp_ShouldEmitValidParseableJson()
    {
        var sut = new TextSaveOperator(Substitute.For<ILogger<TextSaveOperator>>());
        var path = Path.Combine(Path.GetTempPath(), $"cv-stage3-json-{Guid.NewGuid():N}.json");
        try
        {
            var op = new Operator("text_save", OperatorType.TextSave, 0, 0);
            op.AddParameter(TestHelpers.CreateParameter("FilePath", path, "file"));
            op.AddParameter(TestHelpers.CreateParameter("Format", "JSON", "enum"));
            op.AddParameter(TestHelpers.CreateParameter("AppendMode", false, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("AddTimestamp", true, "bool"));
            op.AddParameter(TestHelpers.CreateParameter("Encoding", "UTF8", "enum"));

            var res = await sut.ExecuteAsync(op, new Dictionary<string, object>
            {
                ["Data"] = new Dictionary<string, object> { ["Result"] = "OK", ["Score"] = 99.5 }
            });
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);

            var raw = await File.ReadAllTextAsync(path);
            using var doc = JsonDocument.Parse(raw);
            doc.RootElement.TryGetProperty("Timestamp", out var tsProp).Should().BeTrue();
            tsProp.GetString().Should().NotBeNullOrWhiteSpace();
            doc.RootElement.GetProperty("Data").GetProperty("Result").GetString().Should().Be("OK");
            doc.RootElement.GetProperty("Data").GetProperty("Score").GetDouble().Should().Be(99.5);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ResultOutputStorage_IncrementalIndex_ShouldAvoidRecursiveDiskScanOnSubsequentSaves()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cv-stage3-ros-{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        try
        {
            var storage = new ResultOutputStorage(root, maxFiles: 3, maxBytes: 1024 * 1024, utcNow: () => now);
            for (var i = 0; i < 6; i++)
            {
                now = now.AddSeconds(1);
                storage.Save($"{{\"seq\":{i}}}", "JSON");
            }

            // Only the initial hydration scans disk; subsequent 5 saves (including quota trims) must use incremental index.
            storage.DiskScanCountForTests.Should().Be(1);

            var health = storage.GetHealth();
            health.FileCount.Should().Be(3);
            health.TrimmedFileCount.Should().Be(3);
            health.Degraded.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ScriptOperator_ValidateParameters_ShouldAllowDivisionByInputFormula()
    {
        var sut = new ScriptOperator(Substitute.For<ILogger<ScriptOperator>>());
        var op = new Operator("script", OperatorType.ScriptOperator, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ScriptLanguage", "CSharpExpression", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Code", "Output1 = 100 / Input1", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Timeout", 1000, "int"));

        sut.ValidateParameters(op).IsValid.Should().BeTrue("valid division formulas must not be falsely rejected by 0-value dry-run");

        var exec = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Input1"] = 4.0 });
        exec.IsSuccess.Should().BeTrue(exec.ErrorMessage);
        Convert.ToDouble(exec.OutputData!["Output1"]).Should().BeApproximately(25.0, 1e-6);
    }

    [Fact]
    public void ImageInputRuntimeContractEvaluator_IsFloat32Representable_ShouldHandleContinuousAndStridedCv64FWithoutSplit()
    {
        using var full = new Mat(16, 16, MatType.CV_64FC3, new Scalar(1.5, -2.5, 3.5));
        ImageInputRuntimeContractEvaluator.IsFloat32Representable(full).Should().BeTrue();

        using var sub = new Mat(full, new Rect(2, 2, 8, 8));
        sub.IsContinuous().Should().BeFalse();
        ImageInputRuntimeContractEvaluator.IsFloat32Representable(sub).Should().BeTrue();

        // Write an out-of-float32-range value inside the ROI
        full.Set(4, 4, new Vec3d(1.0, 1e300, 1.0));
        ImageInputRuntimeContractEvaluator.IsFloat32Representable(sub).Should().BeFalse();
        ImageInputRuntimeContractEvaluator.IsFloat32Representable(full).Should().BeFalse();
    }

    [Fact]
    public void Stage3ArchitectureGuard_DuplicateConvertJsonElementMethodsShouldBeRemoved()
    {
        var refactoredTypes = new[]
        {
            typeof(ConditionalBranchOperator),
            typeof(TcpCommunicationOperator),
            typeof(VariableReadOperator),
            typeof(VariableWriteOperator)
        };

        foreach (var type in refactoredTypes)
        {
            type.GetMethod("ConvertJsonElement", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Should().BeNull($"{type.Name} must delegate to OperatorValueConverter.ConvertJsonElement");
        }
    }

    [Fact]
    public void OperatorValueConverter_NonFiniteFloatingPoint_ShouldBeRejectedConsistentlyAcrossNumericAndStringInputs()
    {
        object[] nonFiniteInputs =
        [
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
            float.NaN,
            float.PositiveInfinity,
            float.NegativeInfinity,
            "NaN",
            "Infinity",
            "-Infinity"
        ];

        foreach (var raw in nonFiniteInputs)
        {
            OperatorValueConverter.TryParseIndustrialBoolean(raw, out _).Should().BeFalse(
                $"non-finite input '{raw}' must not be silently accepted as a valid industrial boolean");
        }
    }

    [Fact]
    public void ResultOutputStorage_CleanupDeleteFailure_ShouldKeepIncrementalIndexConsistentWithDisk()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cv-stage3-ros-lock-{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        try
        {
            var storage = new ResultOutputStorage(root, maxFiles: 2, maxBytes: 1024 * 1024, utcNow: () => now);
            now = now.AddSeconds(1);
            var oldestPath = storage.Save("{\"seq\":1}", "JSON");
            now = now.AddSeconds(1);
            storage.Save("{\"seq\":2}", "JSON");

            if (OperatingSystem.IsWindows())
            {
                // Lock the oldest file on Windows to force File.Delete failure during quota trim.
                using (new FileStream(oldestPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    now = now.AddSeconds(1);
                    Action blockedSave = () => storage.Save("{\"seq\":3}", "JSON");
                    blockedSave.Should().Throw<IOException>();
                }

                // Oldest file is still on disk and must still be tracked in index (so next Save trims it properly).
                File.Exists(oldestPath).Should().BeTrue();
            }

            now = now.AddSeconds(1);
            var newestPath = storage.Save("{\"seq\":4}", "JSON");
            File.Exists(newestPath).Should().BeTrue();
            File.Exists(oldestPath).Should().BeFalse("oldest file must remain indexed after failed delete and be reclaimed on next save");

            // Only initial hydration ran before GetHealth(); failed delete did not require a full rescan.
            storage.DiskScanCountForTests.Should().Be(1);

            var health = storage.GetHealth();
            health.FileCount.Should().Be(2);
            health.TrimmedFileCount.Should().Be(1);
            health.Degraded.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
