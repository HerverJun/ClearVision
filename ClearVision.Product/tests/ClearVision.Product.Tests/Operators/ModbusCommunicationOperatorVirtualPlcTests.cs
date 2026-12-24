using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Trait("Category", "VirtualPLC")]
[Collection("PLC Operator Integration")]
public class ModbusCommunicationOperatorVirtualPlcTests
{
    private readonly ModbusCommunicationOperator _operator;

    public ModbusCommunicationOperatorVirtualPlcTests()
    {
        _operator = new ModbusCommunicationOperator(
            Substitute.For<ILogger<ModbusCommunicationOperator>>(),
            CreateResolver());
    }

    [Fact]
    public async Task ReadHolding_HR10_ShouldReturnCurrentValue()
    {
        if (!ShouldRunVirtualPlcTests()) return;

        await ExecuteAsync("WriteSingle", 10, writeValue: "1234");
        var response = await ExecuteAsync("ReadHolding", 10);

        ParseRegisters(response).Should().Equal(1234);
    }

    [Fact]
    public async Task WriteSingle_HR10_ShouldPersistValue()
    {
        if (!ShouldRunVirtualPlcTests()) return;

        var writeResponse = await ExecuteAsync("WriteSingle", 10, writeValue: "5678");
        writeResponse.Should().Be("Write succeeded: 5678");

        var readResponse = await ExecuteAsync("ReadHolding", 10);
        ParseRegisters(readResponse).Should().Equal(5678);
    }

    [Fact]
    public async Task WriteMultiple_HR20ToHR22_ShouldPersistValues()
    {
        if (!ShouldRunVirtualPlcTests()) return;

        var writeResponse = await ExecuteAsync("WriteMultiple", 20, registerCount: 3, writeValue: "101,202,303");
        writeResponse.Should().Be("Write succeeded: 3 registers");

        var readResponse = await ExecuteAsync("ReadHolding", 20, registerCount: 3);
        ParseRegisters(readResponse).Should().Equal(101, 202, 303);
    }

    [Fact]
    public async Task Handshake_ShouldAckEchoSequenceAndReset()
    {
        if (!ShouldRunVirtualPlcTests()) return;

        await ExecuteAsync("WriteSingle", 0, writeValue: "9");
        await WaitForRegisterAsync(1, 0);

        await ExecuteAsync("WriteSingle", 2, writeValue: "123");
        await ExecuteAsync("WriteSingle", 0, writeValue: "1");
        await WaitForRegisterAsync(1, 200);

        var echoResponse = await ExecuteAsync("ReadHolding", 3);
        ParseRegisters(echoResponse).Should().Equal(123);

        await ExecuteAsync("WriteSingle", 0, writeValue: "9");
        await WaitForRegisterAsync(1, 0);
    }

    [Fact]
    public async Task WriteSingle_WithWiredDataAndJudgmentPriority_ShouldPersistUpstreamValue()
    {
        if (!ShouldRunVirtualPlcTests()) return;

        var writeResponse = await ExecuteAsync(
            "WriteSingle",
            10,
            writeValue: "1",
            inputs: new Dictionary<string, object> { ["Data"] = "4321" });
        writeResponse.Should().Be("Write succeeded: 4321");
        ParseRegisters(await ExecuteAsync("ReadHolding", 10)).Should().Equal(4321);

        var prioritizedResponse = await ExecuteAsync(
            "WriteSingle",
            10,
            writeValue: "1",
            inputs: new Dictionary<string, object> { ["Data"] = "1111", ["JudgmentValue"] = "2222" });
        prioritizedResponse.Should().Be("Write succeeded: 2222");
        ParseRegisters(await ExecuteAsync("ReadHolding", 10)).Should().Equal(2222);
    }

    private async Task<string> ExecuteAsync(
        string functionCode,
        int registerAddress,
        int registerCount = 1,
        string writeValue = "",
        Dictionary<string, object>? inputs = null)
    {
        var op = new Operator("virtual-plc-modbus", OperatorType.ModbusCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", "virtual-modbus", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RegisterAddress", registerAddress, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RegisterCount", registerCount, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FunctionCode", functionCode, "string"));
        op.AddParameter(TestHelpers.CreateParameter("WriteValue", writeValue, "string"));
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", 5000, "int"));

        var result = await _operator.ExecuteAsync(op, inputs ?? new Dictionary<string, object>());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var outputData = result.OutputData ?? throw new InvalidOperationException("Modbus operator returned no output data.");
        outputData.Should().ContainKeys("Response", "Status", "Value");
        outputData["Status"].Should().Be(true);

        return Convert.ToString(outputData["Response"], CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static IExecutionResourceProfileResolver CreateResolver()
    {
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "virtual-modbus",
                        Enabled = true,
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = GetHost(),
                        Port = GetPort(),
                        UnitId = GetUnitId(),
                        ByteOrder = "Default",
                        Bindings = new[] { 0, 1, 2, 3, 4, 10, 20 }
                            .Select(address => new PlcExecutionResourceBinding
                            {
                                Address = address.ToString(CultureInfo.InvariantCulture),
                                DataType = "Word",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 125,
                                AllowedFunctionCodes =
                                [
                                    "ReadCoils",
                                    "ReadDiscreteInputs",
                                    "ReadHolding",
                                    "ReadInputRegisters",
                                    "WriteSingle",
                                    "WriteMultiple"
                                ]
                            })
                            .ToList()
                    }
                ]
            }
        });
        return new ServerExecutionResourceProfileResolver(configurationService);
    }

    private async Task WaitForRegisterAsync(int address, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!timeout.IsCancellationRequested)
        {
            var response = await ExecuteAsync("ReadHolding", address);
            var value = ParseRegisters(response).Single();
            if (value == expected) return;

            if (address == 1 && value == 500)
            {
                var errorCode = ParseRegisters(await ExecuteAsync("ReadHolding", 4)).Single();
                throw new InvalidOperationException($"Virtual PLC returned error status 500, error code {errorCode}.");
            }

            await Task.Delay(100, timeout.Token);
        }

        throw new TimeoutException($"Timed out waiting for HR{address}={expected}.");
    }

    private static ushort[] ParseRegisters(string response) =>
        response
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => ushort.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture))
            .ToArray();

    private static bool ShouldRunVirtualPlcTests() =>
        string.Equals(Environment.GetEnvironmentVariable("CLEARVISION_RUN_VIRTUAL_PLC_TESTS"), "1", StringComparison.OrdinalIgnoreCase);

    private static string GetHost() =>
        Environment.GetEnvironmentVariable("CLEARVISION_VIRTUAL_MODBUS_HOST") ?? "127.0.0.1";

    private static int GetPort() => TryGetIntEnvironmentVariable("CLEARVISION_VIRTUAL_MODBUS_PORT", 1502);
    private static int GetUnitId() => TryGetIntEnvironmentVariable("CLEARVISION_VIRTUAL_MODBUS_UNIT_ID", 1);

    private static int TryGetIntEnvironmentVariable(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
