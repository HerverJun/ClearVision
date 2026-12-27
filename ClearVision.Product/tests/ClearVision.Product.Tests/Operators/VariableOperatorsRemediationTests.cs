using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class VariableOperatorsRemediationTests
{
    [Theory]
    [InlineData(typeof(VariableReadOperator))]
    [InlineData(typeof(VariableWriteOperator))]
    [InlineData(typeof(VariableIncrementOperator))]
    public void VariableOperators_ShouldDeclareVersionIncrementAndCoreDependency(Type operatorType)
    {
        var meta = operatorType.GetCustomAttribute<OperatorMetaAttribute>();
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("1.1.0");

        var deps = operatorType.GetCustomAttributes<OperatorGenerationDependencyAttribute>().ToArray();
        deps.Should().Contain(d => d.DependencyType == typeof(VariableOperatorCore));
    }

    [Theory]
    [InlineData("Global")]
    [InlineData("Local")]
    [InlineData("Session")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AllOperators_WithInvalidScope_ShouldRejectInValidateAndExecute(string invalidScope)
    {
        var context = new VariableContext();

        var readSut = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, context);
        var readOp = new Operator("read", OperatorType.VariableRead, 0, 0);
        readOp.AddParameter(TestHelpers.CreateParameter("Scope", invalidScope, "enum"));
        readOp.AddParameter(TestHelpers.CreateParameter("VariableName", "x", "string"));
        readSut.ValidateParameters(readOp).IsValid.Should().BeFalse();
        (await readSut.ExecuteAsync(readOp)).IsSuccess.Should().BeFalse();

        var writeSut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var writeOp = new Operator("write", OperatorType.VariableWrite, 0, 0);
        writeOp.AddParameter(TestHelpers.CreateParameter("Scope", invalidScope, "enum"));
        writeOp.AddParameter(TestHelpers.CreateParameter("VariableName", "x", "string"));
        writeSut.ValidateParameters(writeOp).IsValid.Should().BeFalse();
        (await writeSut.ExecuteAsync(writeOp, new Dictionary<string, object> { ["Value"] = "1" })).IsSuccess.Should().BeFalse();

        var incSut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var incOp = new Operator("inc", OperatorType.VariableIncrement, 0, 0);
        incOp.AddParameter(TestHelpers.CreateParameter("Scope", invalidScope, "enum"));
        incOp.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        incSut.ValidateParameters(incOp).IsValid.Should().BeFalse();
        (await incSut.ExecuteAsync(incOp)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task VariableWrite_ShouldNormalizeValuePortInPlaceAndPreserveDynamicKeys()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "target", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "String", "enum"));

        var inputs = new Dictionary<string, object>
        {
            ["value"] = "hello",
            ["__frameworkMeta"] = "keep-me",
            ["ParsedFields"] = new Dictionary<string, object> { ["score"] = 99 }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        context.GetValue<string>("target").Should().Be("hello");
        inputs.Should().ContainKey("Value").WhoseValue.Should().Be("hello");
        inputs.Should().NotContainKey("value");
        inputs.Should().ContainKey("__frameworkMeta").WhoseValue.Should().Be("keep-me");
        inputs.Should().ContainKey("ParsedFields");
    }

    [Fact]
    public async Task VariableWrite_WithDuplicateCaseVariantValuePorts_ShouldFail()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "target", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "String", "enum"));

        var inputs = new Dictionary<string, object>
        {
            ["Value"] = "first",
            ["value"] = "second"
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Duplicate input port keys");
        context.Contains("target").Should().BeFalse();
    }

    [Theory]
    [InlineData("Int", "1,000")]
    [InlineData("Double", "1,000.5")]
    [InlineData("Double", "NaN")]
    [InlineData("Double", "Infinity")]
    [InlineData("Double", "-Infinity")]
    public async Task VariableWrite_WithThousandsOrNonFiniteStaticValue_ShouldFail(string dataType, string staticValue)
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "target", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", dataType, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("UseInputValue", false, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("StaticValue", staticValue, "string"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        context.Contains("target").Should().BeFalse();
    }

    [Fact]
    public async Task VariableWrite_WithBoolInputToDouble_ShouldRejectInsteadOfConvertingToOne()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "target", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "Double", "enum"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = true });

        result.IsSuccess.Should().BeFalse();
        context.Contains("target").Should().BeFalse();
    }

    [Fact]
    public async Task VariableWrite_WithArbitraryObjectToBool_ShouldFailWithoutUnhandledException()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "flag", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "Bool", "enum"));

        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = new object() });

        result.IsSuccess.Should().BeFalse();
        context.Contains("flag").Should().BeFalse();
    }

    [Fact]
    public async Task VariableWrite_WithNonFiniteJsonValue_ShouldFailWithoutThrowingFromGetValueKind()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "metric", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "Double", "enum"));

        var nanNode = JsonValue.Create(double.NaN)!;
        var infNode = JsonValue.Create(double.PositiveInfinity)!;

        var nanResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = nanNode });
        var infResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = infNode });

        nanResult.IsSuccess.Should().BeFalse();
        infResult.IsSuccess.Should().BeFalse();
        context.Contains("metric").Should().BeFalse();
    }

    [Fact]
    public async Task VariableWrite_WithValidJsonValueAndJsonElement_ShouldUnwrapAndStore()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);

        var intOp = new Operator("write_int", OperatorType.VariableWrite, 0, 0);
        intOp.AddParameter(TestHelpers.CreateParameter("VariableName", "count", "string"));
        intOp.AddParameter(TestHelpers.CreateParameter("DataType", "Int", "enum"));
        var intResult = await sut.ExecuteAsync(intOp, new Dictionary<string, object> { ["Value"] = JsonValue.Create(42L)! });
        intResult.IsSuccess.Should().BeTrue(intResult.ErrorMessage);
        context.GetValue<long>("count").Should().Be(42L);

        var dblOp = new Operator("write_dbl", OperatorType.VariableWrite, 0, 0);
        dblOp.AddParameter(TestHelpers.CreateParameter("VariableName", "ratio", "string"));
        dblOp.AddParameter(TestHelpers.CreateParameter("DataType", "Double", "enum"));
        var dblResult = await sut.ExecuteAsync(dblOp, new Dictionary<string, object> { ["Value"] = JsonSerializer.SerializeToElement(3.25) });
        dblResult.IsSuccess.Should().BeTrue(dblResult.ErrorMessage);
        context.GetValue<double>("ratio").Should().Be(3.25);
    }

    [Theory]
    [InlineData("Int", "1,000")]
    [InlineData("Double", "1,000.5")]
    [InlineData("Bool", "1,000")]
    public async Task VariableRead_WithThousandsFormattedString_ShouldFail(string dataType, string rawValue)
    {
        var context = new VariableContext();
        context.SetValue("num", rawValue);
        var sut = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, context);
        var op = new Operator("read", OperatorType.VariableRead, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "num", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", dataType, "enum"));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task VariableRead_WithInt64OverflowValues_ShouldFailCleanly()
    {
        var context = new VariableContext();
        var sut = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, context);
        var op = new Operator("read", OperatorType.VariableRead, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "big", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", "Int", "enum"));

        context.SetValue("big", double.MaxValue);
        (await sut.ExecuteAsync(op)).IsSuccess.Should().BeFalse();

        context.SetValue("big", decimal.MaxValue);
        (await sut.ExecuteAsync(op)).IsSuccess.Should().BeFalse();

        context.SetValue("big", "9223372036854775808");
        (await sut.ExecuteAsync(op)).IsSuccess.Should().BeFalse();

        context.SetValue("big", true);
        (await sut.ExecuteAsync(op)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task VariableRead_WithJsonValueScalarsAndNonFinite_ShouldUnwrapWithoutThrowing()
    {
        var context = new VariableContext();
        var sut = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, context);

        context.SetValue("jv_int", JsonValue.Create(17L)!);
        var intOp = new Operator("read_int", OperatorType.VariableRead, 0, 0);
        intOp.AddParameter(TestHelpers.CreateParameter("VariableName", "jv_int", "string"));
        intOp.AddParameter(TestHelpers.CreateParameter("DataType", "Int", "enum"));
        var intResult = await sut.ExecuteAsync(intOp);
        intResult.IsSuccess.Should().BeTrue(intResult.ErrorMessage);
        intResult.OutputData!["Value"].Should().Be(17L);

        context.SetValue("jv_bool", JsonValue.Create(true)!);
        var boolOp = new Operator("read_bool", OperatorType.VariableRead, 0, 0);
        boolOp.AddParameter(TestHelpers.CreateParameter("VariableName", "jv_bool", "string"));
        boolOp.AddParameter(TestHelpers.CreateParameter("DataType", "Bool", "enum"));
        var boolResult = await sut.ExecuteAsync(boolOp);
        boolResult.IsSuccess.Should().BeTrue(boolResult.ErrorMessage);
        boolResult.OutputData!["Value"].Should().Be(true);

        context.SetValue("jv_nan", JsonValue.Create(double.NaN)!);
        var nanOp = new Operator("read_nan", OperatorType.VariableRead, 0, 0);
        nanOp.AddParameter(TestHelpers.CreateParameter("VariableName", "jv_nan", "string"));
        nanOp.AddParameter(TestHelpers.CreateParameter("DataType", "Double", "enum"));
        (await sut.ExecuteAsync(nanOp)).IsSuccess.Should().BeFalse();

        context.SetValue("jv_inf", JsonValue.Create(double.PositiveInfinity)!);
        var infOp = new Operator("read_inf", OperatorType.VariableRead, 0, 0);
        infOp.AddParameter(TestHelpers.CreateParameter("VariableName", "jv_inf", "string"));
        infOp.AddParameter(TestHelpers.CreateParameter("DataType", "Double", "enum"));
        (await sut.ExecuteAsync(infOp)).IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("Delta", "abc")]
    [InlineData("Delta", "1.5")]
    [InlineData("Delta", "9223372036854775808")]
    [InlineData("ResetThreshold", "bad")]
    [InlineData("ResetValue", "1,000")]
    public async Task VariableIncrement_WithInvalidIntegerParameter_ShouldRejectWithoutSilentFallback(string paramName, string badValue)
    {
        var context = new VariableContext();
        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter(paramName, badValue, "string"));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        (await sut.ExecuteAsync(op)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task VariableIncrement_WithInvalidResetCondition_ShouldRejectInExecute()
    {
        var context = new VariableContext();
        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter("ResetCondition", "NotEqual", "enum"));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await sut.ExecuteAsync(op);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("不支持的重置条件");
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, -1L)]
    public async Task VariableIncrement_WhenResetValuePlusDeltaOverflows_ShouldFailCleanly(long resetValue, long delta)
    {
        var context = new VariableContext();
        context.SetValue("counter", 10L);
        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Delta", delta, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetCondition", "GreaterThan", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ResetThreshold", 5L, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetValue", resetValue, "int"));

        sut.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await sut.ExecuteAsync(op);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("overflows Int64 range");
        context.GetValue<long>("counter").Should().Be(10L);
    }

    [Fact]
    public async Task ProjectWriteAndIncrement_InsideForEachSubGraph_ShouldStillRejectWithGv042()
    {
        var variableId = Guid.NewGuid();
        var schema = new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = variableId,
                    Name = "stats.count",
                    DisplayName = "Count",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(0L)
                }
            ]
        };
        using var session = new ProjectVariableSession(schema);
        var accessor = new ProjectVariableExecutionContextAccessor();
        using var scope = accessor.BeginScope(new ProjectVariableExecutionContext(
            session,
            ProjectVariableBindingIndex.Build(schema),
            Guid.NewGuid(),
            allowWrites: false));

        var writeSut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, new VariableContext(), accessor);
        var writeOp = new Operator("write", OperatorType.VariableWrite, 0, 0);
        writeOp.AddParameter(TestHelpers.CreateParameter("Scope", "Project", "enum"));
        writeOp.AddParameter(TestHelpers.CreateParameter("VariableId", variableId.ToString(), "string"));
        writeOp.AddParameter(TestHelpers.CreateParameter("VariableName", "stats.count", "string"));
        writeOp.AddParameter(TestHelpers.CreateParameter("DataType", "Int", "enum"));
        var writeResult = await writeSut.ExecuteAsync(writeOp, new Dictionary<string, object> { ["Value"] = 5L });
        writeResult.IsSuccess.Should().BeFalse();
        writeResult.ErrorMessage.Should().Contain("GV042");

        var incSut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, new VariableContext(), accessor);
        var incOp = new Operator("inc", OperatorType.VariableIncrement, 0, 0);
        incOp.AddParameter(TestHelpers.CreateParameter("Scope", "Project", "enum"));
        incOp.AddParameter(TestHelpers.CreateParameter("VariableId", variableId.ToString(), "string"));
        incOp.AddParameter(TestHelpers.CreateParameter("VariableName", "stats.count", "string"));
        incOp.AddParameter(TestHelpers.CreateParameter("Delta", 1L, "int"));
        var incResult = await incSut.ExecuteAsync(incOp);
        incResult.IsSuccess.Should().BeFalse();
        incResult.ErrorMessage.Should().Contain("GV042");
    }

    [Fact]
    public async Task VariableIncrement_WithWhitespacePaddedResetCondition_ShouldResetInRunAndProjectScope()
    {
        var runContext = new VariableContext();
        runContext.SetValue("counter", 10L);
        var runSut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, runContext);
        var runOp = new Operator("inc-run", OperatorType.VariableIncrement, 0, 0);
        runOp.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        runOp.AddParameter(TestHelpers.CreateParameter("Delta", 2L, "int"));
        runOp.AddParameter(TestHelpers.CreateParameter("ResetCondition", " GreaterThan ", "enum"));
        runOp.AddParameter(TestHelpers.CreateParameter("ResetThreshold", 5L, "int"));
        runOp.AddParameter(TestHelpers.CreateParameter("ResetValue", 0L, "int"));

        runSut.ValidateParameters(runOp).IsValid.Should().BeTrue();
        var runResult = await runSut.ExecuteAsync(runOp);
        runResult.IsSuccess.Should().BeTrue(runResult.ErrorMessage);
        runResult.OutputData!["WasReset"].Should().Be(true);
        runResult.OutputData["NewValue"].Should().Be(2L);
        runContext.GetValue<long>("counter").Should().Be(2L);

        var variableId = Guid.NewGuid();
        var schema = new ProjectGlobalVariableSchema
        {
            Variables =
            [
                new ProjectGlobalVariableDefinition
                {
                    Id = variableId,
                    Name = "stats.counter",
                    DisplayName = "Counter",
                    ValueType = ProjectGlobalVariableValueType.Int64,
                    InitialValue = JsonSerializer.SerializeToElement(10L)
                }
            ]
        };
        using var session = new ProjectVariableSession(schema);
        var accessor = new ProjectVariableExecutionContextAccessor();
        using var scope = accessor.BeginScope(new ProjectVariableExecutionContext(
            session,
            ProjectVariableBindingIndex.Build(schema),
            Guid.NewGuid(),
            allowWrites: true));

        var projSut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, new VariableContext(), accessor);
        var projOp = new Operator("inc-proj", OperatorType.VariableIncrement, 0, 0);
        projOp.AddParameter(TestHelpers.CreateParameter("Scope", "Project", "enum"));
        projOp.AddParameter(TestHelpers.CreateParameter("VariableId", variableId.ToString(), "string"));
        projOp.AddParameter(TestHelpers.CreateParameter("VariableName", "stats.counter", "string"));
        projOp.AddParameter(TestHelpers.CreateParameter("Delta", 2L, "int"));
        projOp.AddParameter(TestHelpers.CreateParameter("ResetCondition", " GreaterThan ", "enum"));
        projOp.AddParameter(TestHelpers.CreateParameter("ResetThreshold", 5L, "int"));
        projOp.AddParameter(TestHelpers.CreateParameter("ResetValue", 0L, "int"));

        projSut.ValidateParameters(projOp).IsValid.Should().BeTrue();
        var projResult = await projSut.ExecuteAsync(projOp);
        projResult.IsSuccess.Should().BeTrue(projResult.ErrorMessage);
        projResult.OutputData!["WasReset"].Should().Be(true);
        projResult.OutputData["NewValue"].Should().Be(2L);
    }

    [Fact]
    public async Task VariableWrite_WithWhitespacePaddedDataType_ShouldConvertAsValidatedType()
    {
        var context = new VariableContext();
        var sut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var op = new Operator("write", OperatorType.VariableWrite, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "count", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataType", " Int ", "enum"));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        var result = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Value"] = "42" });
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Value"].Should().Be(42L);
        result.OutputData["ValueType"].Should().Be("Int");
        context.GetValue<long>("count").Should().Be(42L);
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, -1L)]
    public async Task VariableIncrement_RunScope_WhenInt64Overflows_ShouldFailWithoutWrappingOrMutating(
        long initialValue,
        long delta)
    {
        var context = new VariableContext();
        context.SetValue("counter", initialValue);

        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc-overflow", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Delta", delta, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetCondition", "None", "enum"));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        context.GetValue<long>("counter").Should().Be(initialValue);
    }

    [Fact]
    public async Task VariableIncrement_RunScope_ConcurrentIncrements_ShouldBeAtomicWithoutLostUpdates()
    {
        var context = new VariableContext();
        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc-concurrent", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "shared_counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Delta", 1L, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetCondition", "None", "enum"));

        const int workerCount = 16;
        const int incrementsPerWorker = 100;
        const int totalIncrements = workerCount * incrementsPerWorker;

        var results = new System.Collections.Concurrent.ConcurrentBag<(long Prev, long Next)>();
        var tasks = Enumerable.Range(0, workerCount)
            .Select(_ => Task.Run(async () =>
            {
                for (var i = 0; i < incrementsPerWorker; i++)
                {
                    var output = await sut.ExecuteAsync(op);
                    output.IsSuccess.Should().BeTrue(output.ErrorMessage);
                    results.Add((
                        Convert.ToInt64(output.OutputData!["PreviousValue"]),
                        Convert.ToInt64(output.OutputData["NewValue"])));
                }
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        context.GetValue<long>("shared_counter").Should().Be(totalIncrements);
        results.Should().HaveCount(totalIncrements);
        results.Select(r => r.Prev).Distinct().Should().HaveCount(totalIncrements);
        results.Select(r => r.Next).Distinct().Should().HaveCount(totalIncrements);
        results.Should().OnlyContain(r => r.Next == r.Prev + 1L);
    }

    [Fact]
    public async Task VariableIncrement_RunScope_ConcurrentConditionalReset_ShouldNeverLoseTransitions()
    {
        var context = new VariableContext();
        var sut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var op = new Operator("inc-reset-concurrent", OperatorType.VariableIncrement, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("VariableName", "cycle_counter", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Delta", 1L, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetCondition", "GreaterThan", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ResetThreshold", 9L, "int"));
        op.AddParameter(TestHelpers.CreateParameter("ResetValue", 0L, "int"));

        var resets = 0;
        var tasks = Enumerable.Range(0, 10)
            .Select(_ => Task.Run(async () =>
            {
                for (var i = 0; i < 10; i++)
                {
                    var output = await sut.ExecuteAsync(op);
                    output.IsSuccess.Should().BeTrue(output.ErrorMessage);
                    var prev = Convert.ToInt64(output.OutputData!["PreviousValue"]);
                    var next = Convert.ToInt64(output.OutputData["NewValue"]);
                    var wasReset = Convert.ToBoolean(output.OutputData["WasReset"]);
                    if (wasReset)
                    {
                        prev.Should().Be(10L);
                        next.Should().Be(1L);
                        Interlocked.Increment(ref resets);
                    }
                    else
                    {
                        next.Should().Be(prev + 1L);
                    }
                }
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        // 0->1..10 (10 calls), then 9 cycles of 10->1..10 (90 calls) => exactly 9 resets and final value 10
        resets.Should().Be(9);
        context.GetValue<long>("cycle_counter").Should().Be(10L);
    }

    [Fact]
    public async Task VariableIncrement_RunScope_WhenStoredAsNumericString_ShouldConvertForResetAndIncrement()
    {
        var context = new VariableContext();
        var writeSut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        var writeOp = new Operator("write-str", OperatorType.VariableWrite, 0, 0);
        writeOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        writeOp.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        writeOp.AddParameter(TestHelpers.CreateParameter("DataType", "String", "enum"));
        (await writeSut.ExecuteAsync(writeOp, new Dictionary<string, object> { ["Value"] = "10" })).IsSuccess.Should().BeTrue();

        var incSut = new VariableIncrementOperator(NullLogger<VariableIncrementOperator>.Instance, context);
        var resetOp = new Operator("inc-reset-str", OperatorType.VariableIncrement, 0, 0);
        resetOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        resetOp.AddParameter(TestHelpers.CreateParameter("VariableName", "counter", "string"));
        resetOp.AddParameter(TestHelpers.CreateParameter("Delta", 1L, "int"));
        resetOp.AddParameter(TestHelpers.CreateParameter("ResetCondition", "GreaterThan", "enum"));
        resetOp.AddParameter(TestHelpers.CreateParameter("ResetThreshold", 5L, "int"));
        resetOp.AddParameter(TestHelpers.CreateParameter("ResetValue", 100L, "int"));

        var resetResult = await incSut.ExecuteAsync(resetOp);
        resetResult.IsSuccess.Should().BeTrue(resetResult.ErrorMessage);
        resetResult.OutputData!["PreviousValue"].Should().Be(10L);
        resetResult.OutputData["WasReset"].Should().Be(true);
        resetResult.OutputData["NewValue"].Should().Be(101L);
        context.GetValue<long>("counter").Should().Be(101L);

        // Non-numeric string still falls back safely to 0 without throwing
        context.SetValue("bad_counter", "not-a-number");
        var plainOp = new Operator("inc-bad-str", OperatorType.VariableIncrement, 0, 0);
        plainOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        plainOp.AddParameter(TestHelpers.CreateParameter("VariableName", "bad_counter", "string"));
        plainOp.AddParameter(TestHelpers.CreateParameter("Delta", 2L, "int"));
        plainOp.AddParameter(TestHelpers.CreateParameter("ResetCondition", "None", "enum"));

        var plainResult = await incSut.ExecuteAsync(plainOp);
        plainResult.IsSuccess.Should().BeTrue(plainResult.ErrorMessage);
        plainResult.OutputData!["PreviousValue"].Should().Be(0L);
        plainResult.OutputData["WasReset"].Should().Be(false);
        plainResult.OutputData["NewValue"].Should().Be(2L);
    }

    [Fact]
    public async Task VariableReadAndWrite_WithIndexerPropertyLowercaseDataTypeAndImageWrapper_ShouldHandleSafely()
    {
        var context = new VariableContext();
        context.SetValue("indexed_list", new List<string> { "alpha", "beta" });

        // 1. Accessing "Item" on List<string> must not throw TargetParameterCountException
        var readSut = new VariableReadOperator(NullLogger<VariableReadOperator>.Instance, context);
        var readIndexedOp = new Operator("read-idx", OperatorType.VariableRead, 0, 0);
        readIndexedOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        readIndexedOp.AddParameter(TestHelpers.CreateParameter("VariableName", "indexed_list", "string"));
        readIndexedOp.AddParameter(TestHelpers.CreateParameter("datatype", "String", "enum"));
        readIndexedOp.AddParameter(TestHelpers.CreateParameter("OutputFieldName", "Item", "string"));
        readIndexedOp.AddParameter(TestHelpers.CreateParameter("FailOnMissingOutputField", true, "bool"));

        var idxRes = await readSut.ExecuteAsync(readIndexedOp);
        idxRes.IsSuccess.Should().BeFalse();
        idxRes.ErrorMessage.Should().Contain("was not found");

        // 2. Lowercase DataType parameter should take effect in Run scope
        context.SetValue("num_val", "42");
        var readLowerOp = new Operator("read-lower", OperatorType.VariableRead, 0, 0);
        readLowerOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        readLowerOp.AddParameter(TestHelpers.CreateParameter("VariableName", "num_val", "string"));
        readLowerOp.AddParameter(TestHelpers.CreateParameter("datatype", "Int", "enum"));
        var lowerRes = await readSut.ExecuteAsync(readLowerOp);
        lowerRes.IsSuccess.Should().BeTrue(lowerRes.ErrorMessage);
        lowerRes.OutputData!["Value"].Should().Be(42L);

        // 3. Writing and reading an ImageWrapper in Object mode preserves native handle lifetime
        var writeSut = new VariableWriteOperator(NullLogger<VariableWriteOperator>.Instance, context);
        using var img = new ImageWrapper(new OpenCvSharp.Mat(8, 8, OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(77)));
        img.AddRef(); // lifecycle releases one input ref
        var writeImgOp = new Operator("write-img", OperatorType.VariableWrite, 0, 0);
        writeImgOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        writeImgOp.AddParameter(TestHelpers.CreateParameter("VariableName", "cached_img", "string"));
        writeImgOp.AddParameter(TestHelpers.CreateParameter("DataType", "Object", "enum"));
        var wRes = await writeSut.ExecuteAsync(writeImgOp, new Dictionary<string, object> { ["Value"] = img });
        wRes.IsSuccess.Should().BeTrue(wRes.ErrorMessage);
        var wOut = wRes.OutputData!["Value"].Should().BeOfType<ImageWrapper>().Subject;
        wOut.MatReadOnly.Empty().Should().BeFalse();

        var readImgOp = new Operator("read-img", OperatorType.VariableRead, 0, 0);
        readImgOp.AddParameter(TestHelpers.CreateParameter("Scope", "Run", "enum"));
        readImgOp.AddParameter(TestHelpers.CreateParameter("VariableName", "cached_img", "string"));
        readImgOp.AddParameter(TestHelpers.CreateParameter("DataType", "Object", "enum"));
        var rRes = await readSut.ExecuteAsync(readImgOp);
        rRes.IsSuccess.Should().BeTrue(rRes.ErrorMessage);
        var rOut = rRes.OutputData!["Value"].Should().BeOfType<ImageWrapper>().Subject;
        rOut.MatReadOnly.Empty().Should().BeFalse();

        wOut.Release();
        rOut.Release();
        ((ImageWrapper)context.GetValue<object>("cached_img")!).Release();
        img.RefCount.Should().Be(1);
    }
}
