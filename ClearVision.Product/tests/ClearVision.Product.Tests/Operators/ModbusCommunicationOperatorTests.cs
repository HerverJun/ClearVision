using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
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
[Collection("PLC Operator Integration")]
public class ModbusCommunicationOperatorTests
{
    private static readonly string[] AllFunctions =
        ["ReadCoils", "ReadDiscreteInputs", "ReadHolding", "ReadInputRegisters", "WriteSingle", "WriteMultiple"];

    [Fact]
    public void OperatorType_AndValidateParameters_ShouldEnforceProfileAndRejectRawTargets()
    {
        var sut = CreateSut(unitId: 255);
        sut.OperatorType.Should().Be(OperatorType.ModbusCommunication);
        sut.ValidateParameters(CreateOperator()).IsValid.Should().BeTrue();

        foreach (var rawParam in new[] { "IpAddress", "Port", "SlaveId" })
        {
            var op = CreateOperator();
            op.AddParameter(TestHelpers.CreateParameter(rawParam, rawParam == "IpAddress" ? "10.0.0.1" : 502, rawParam == "IpAddress" ? "string" : "int"));
            var res = sut.ValidateParameters(op);
            res.IsValid.Should().BeFalse();
            res.Errors.Should().ContainSingle().Which.Should().StartWith("PLC_RAW_TARGET_FORBIDDEN:");
        }
    }

    [Fact]
    public async Task ExecuteAsync_WithLegacyRtuOrRawTarget_ShouldRejectBeforeDispatch()
    {
        var dispatchCalls = 0;
        var sut = CreateSut(dispatchOverride: (_, _) => { dispatchCalls++; return Task.FromResult(new ModbusCommunicationOperator.ModbusExecutionResult("ok", 1)); });

        var rtuOp = CreateOperator();
        rtuOp.AddParameter(TestHelpers.CreateParameter("Protocol", "RTU", "string"));
        (await sut.ExecuteAsync(rtuOp)).ErrorMessage.Should().StartWith("MODBUS_RTU_UNSUPPORTED:");

        var rawOp = CreateOperator();
        rawOp.AddParameter(TestHelpers.CreateParameter("IpAddress", "203.0.113.77", "string"));
        var rawResult = await sut.ExecuteAsync(rawOp);
        rawResult.IsSuccess.Should().BeFalse();
        rawResult.ErrorMessage.Should().StartWith("PLC_RAW_TARGET_FORBIDDEN:");
        dispatchCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithServerProfile_ShouldDispatchResolvedEndpointAndStrictOutputPorts()
    {
        ModbusCommunicationOperator.ModbusDispatchRequest? captured = null;
        var sut = CreateSut(
            host: "192.0.2.45", port: 1502, unitId: 17, byteOrder: "CDAB",
            dispatchOverride: (req, _) => { captured = req; return Task.FromResult(new ModbusCommunicationOperator.ModbusExecutionResult("42", (ushort)42)); });

        var result = await sut.ExecuteAsync(CreateOperator(registerAddress: 10));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.Host.Should().Be("192.0.2.45");
        captured.Port.Should().Be(1502);
        captured.UnitId.Should().Be(17);
        captured.RegisterAddress.Should().Be(10);
        captured.FunctionCode.Should().Be("ReadHolding");
        captured.ByteOrder.Should().Be("CDAB");
        result.OutputData!.Keys.Should().BeEquivalentTo(new[] { "Response", "Status", "Value" });
        result.OutputData["Response"].Should().Be("42");
        result.OutputData["Status"].Should().Be(true);
        result.OutputData["Value"].Should().Be((ushort)42);
    }

    [Fact]
    public async Task ExecuteAsync_InputPortNormalization_AndDynamicWritePriority_ShouldWork()
    {
        ModbusCommunicationOperator.ModbusDispatchRequest? captured = null;
        var sut = CreateSut(dispatchOverride: (req, _) => { captured = req; return Task.FromResult(new ModbusCommunicationOperator.ModbusExecutionResult("ok", 1)); });
        var op = CreateOperator(functionCode: "WriteSingle", writeValue: "1");

        // Duplicate case-colliding declared port "Data" + "data" must be rejected.
        var conflict = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "10", ["data"] = "20" });
        conflict.IsSuccess.Should().BeFalse();
        conflict.ErrorMessage.Should().Contain("重复冲突");

        // Single lowercase "data" normalizes cleanly; priority is JudgmentValue > Value > Data.
        (await sut.ExecuteAsync(op, new Dictionary<string, object> { ["data"] = "77" })).IsSuccess.Should().BeTrue();
        captured!.WriteInput.Should().Be("77");

        await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "10", ["Value"] = "20", ["JudgmentValue"] = "30" });
        captured.WriteInput.Should().Be("30");

        await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "10", ["Value"] = "20" });
        captured.WriteInput.Should().Be("20");
    }

    [Theory]
    [InlineData(-1, 1, 5000, "ReadHolding", "MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE:")]
    [InlineData(65536, 1, 5000, "ReadHolding", "MODBUS_REGISTER_ADDRESS_OUT_OF_RANGE:")]
    [InlineData(0, 0, 5000, "ReadHolding", "MODBUS_REGISTER_COUNT_OUT_OF_RANGE:")]
    [InlineData(0, 65536, 5000, "ReadHolding", "MODBUS_REGISTER_COUNT_OUT_OF_RANGE:")]
    [InlineData(0, 1, 99, "ReadHolding", "MODBUS_TIMEOUT_OUT_OF_RANGE:")]
    [InlineData(0, 1, 60001, "ReadHolding", "MODBUS_TIMEOUT_OUT_OF_RANGE:")]
    [InlineData(0, 1, 5000, "InvalidFc", "MODBUS_FUNCTION_CODE_INVALID:")]
    public async Task ValidateAndExecute_OutOfRangeParameters_ShouldRejectWithoutClamping(
        int registerAddress, int registerCount, int timeoutMs, string functionCode, string expectedPrefix)
    {
        var sut = CreateSut(maxElementCount: 2000);
        var op = CreateOperator(registerAddress, registerCount, functionCode, timeoutMs: timeoutMs);

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(expectedPrefix);

        var execution = await sut.ExecuteAsync(op);
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith(expectedPrefix);
    }

    [Fact]
    public async Task ExecuteAsync_NumericWriteWithNaNInfinityOrBool_ShouldRejectStrictly()
    {
        var floatSut = CreateSut(dataType: "Float", maxElementCount: 10);
        var wordSut = CreateSut(dataType: "Word", maxElementCount: 10);

        object[] invalidFloats = [double.NaN, float.PositiveInfinity, JsonValue.Create(double.NaN)!, JsonValue.Create(true)!, true, "NaN", "Infinity"];
        for (var i = 0; i < invalidFloats.Length; i++)
        {
            var bad = invalidFloats[i];
            var res = await floatSut.ExecuteAsync(CreateOperator(functionCode: "WriteMultiple"), new Dictionary<string, object> { ["Data"] = bad });
            res.IsSuccess.Should().BeFalse($"input #{i} ({bad.GetType().Name}) must be rejected for Float");
            res.ErrorMessage.Should().StartWith("MODBUS_INVALID_WRITE_DATA:");
        }

        using var boolDoc = JsonDocument.Parse("true");
        object[] invalidWords = [true, JsonValue.Create(false)!, boolDoc.RootElement.Clone(), double.NaN, "1,000", "12.5"];
        for (var i = 0; i < invalidWords.Length; i++)
        {
            var bad = invalidWords[i];
            var res = await wordSut.ExecuteAsync(CreateOperator(functionCode: "WriteSingle"), new Dictionary<string, object> { ["Data"] = bad });
            res.IsSuccess.Should().BeFalse($"input #{i} ({bad.GetType().Name}) must be rejected for Word");
            res.ErrorMessage.Should().StartWith("MODBUS_INVALID_WRITE_DATA:");
        }
    }

    [Fact]
    public async Task ValidateAndExecute_ExceedingBindingMaxOrSingleMultiRegister_ShouldReject()
    {
        var sutFloat = CreateSut(dataType: "Float", maxElementCount: 200);

        // Exceeds profile MaxElementCount
        var sutBounded = CreateSut(dataType: "Word", maxElementCount: 2);
        (await sutBounded.ExecuteAsync(CreateOperator(functionCode: "WriteMultiple", writeValue: "1,2,3")))
            .ErrorMessage.Should().StartWith("RESOURCE_PLC_COUNT_NOT_AUTHORIZED:");

        // WriteSingle rejects multi-register DataType
        (await sutFloat.ExecuteAsync(CreateOperator(functionCode: "WriteSingle", writeValue: "1.5")))
            .ErrorMessage.Should().StartWith("MODBUS_INVALID_WRITE_DATA:");
    }

    [Fact]
    public void Metadata_ShouldExposeClarifiedWriteFunctionDescriptions()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.ModbusCommunication)!;
        var fcParam = metadata.Parameters.Single(p => p.Name == "FunctionCode");
        fcParam.Options!.Single(o => o.Value == "WriteSingle").Label.Should().Be("写单个值(线圈05/寄存器06)");
        fcParam.Options!.Single(o => o.Value == "WriteMultiple").Label.Should().Be("写多个值(线圈15/寄存器16)");
    }

    [Fact]
    public async Task ExecuteAsync_LargeBatchReadAndWrite_ShouldChunkAutomaticallyAcrossProtocolFrames()
    {
        await using var server = new InMemoryModbusTcpServer(capacity: 4096);
        await using var pool = CreateIsolatedPool();

        // 1. 150 个 Float = 300 寄存器（> 123 写上限，> 125 读上限，且单帧 125 会跨 Float 边界）
        var sutFloat = CreateSut(
            host: "127.0.0.1",
            port: server.Port,
            dataType: "Float",
            byteOrder: "ABCD",
            maxElementCount: 1000,
            addresses: [0],
            connectionPoolOverride: pool);
        var floatValues = Enumerable.Range(1, 150).Select(i => i + 0.25f).ToArray();
        var writeFloats = await sutFloat.ExecuteAsync(
            CreateOperator(0, 1, "WriteMultiple", string.Join(",", floatValues.Select(v => v.ToString(CultureInfo.InvariantCulture)))));
        writeFloats.IsSuccess.Should().BeTrue(writeFloats.ErrorMessage);
        server.RecordedWriteMultipleRegisterQuantities.Should().Equal(123, 123, 54);

        var readFloats = await sutFloat.ExecuteAsync(CreateOperator(0, 150, "ReadHolding"));
        readFloats.IsSuccess.Should().BeTrue(readFloats.ErrorMessage);
        server.RecordedReadHoldingQuantities.Should().Equal(125, 125, 50);
        var decodedFloats = readFloats.OutputData!["Value"].Should().BeOfType<float[]>().Subject;
        decodedFloats.Should().HaveCount(150);
        for (var i = 0; i < 150; i++)
        {
            decodedFloats[i].Should().BeApproximately(floatValues[i], 1e-4f);
        }

        // 2. 2100 个线圈（> 1968 写上限，> 2000 读上限）
        var sutCoils = CreateSut(
            host: "127.0.0.1",
            port: server.Port,
            dataType: "Bool",
            maxElementCount: 4000,
            addresses: [0],
            connectionPoolOverride: pool);
        var coilValues = Enumerable.Range(0, 2100).Select(i => i % 3 == 0).ToArray();
        var writeCoils = await sutCoils.ExecuteAsync(
            CreateOperator(0, 1, "WriteMultiple", string.Join(",", coilValues.Select(v => v ? "1" : "0"))));
        writeCoils.IsSuccess.Should().BeTrue(writeCoils.ErrorMessage);
        server.RecordedWriteMultipleCoilQuantities.Should().Equal(1968, 132);

        var readCoils = await sutCoils.ExecuteAsync(CreateOperator(0, 2100, "ReadCoils"));
        readCoils.IsSuccess.Should().BeTrue(readCoils.ErrorMessage);
        server.RecordedReadCoilQuantities.Should().Equal(2000, 100);
        readCoils.OutputData!["Value"].Should().BeOfType<bool[]>().Which.Should().Equal(coilValues);
    }

    [Fact]
    public async Task ExecuteAsync_MixedCaseHostnamesConcurrently_ShouldShareSingleConnectionAndSerializeIo()
    {
        await using var server = new InMemoryModbusTcpServer { PerRequestDelayMs = 5 };
        for (ushort i = 0; i < 20; i++) server.HoldingRegisters[i] = (ushort)(1000 + i);

        ModbusCommunicationOperator.ClearConnectionPool();
        try
        {
            var upperSut = CreateSut(host: "LOCALHOST", port: server.Port, addresses: Enumerable.Range(0, 20).ToArray());
            var lowerSut = CreateSut(host: "localhost", port: server.Port, addresses: Enumerable.Range(0, 20).ToArray());

            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
                (i % 2 == 0 ? upperSut : lowerSut).ExecuteAsync(CreateOperator(registerAddress: i))));

            for (var i = 0; i < 20; i++)
            {
                results[i].IsSuccess.Should().BeTrue(results[i].ErrorMessage);
                results[i].OutputData!["Value"].Should().Be((ushort)(1000 + i));
            }

            server.AcceptedConnectionCount.Should().Be(1);
            server.MaxInFlightRequests.Should().Be(1);
            ModbusCommunicationOperator.GetConnectionStateSnapshot()
                .Should().ContainKey($"MODBUS:localhost:{server.Port}").WhoseValue.Should().BeTrue();
        }
        finally
        {
            ModbusCommunicationOperator.ClearConnectionPool();
            ModbusCommunicationOperator.GetConnectionStateSnapshot().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task ExecuteAsync_ExternalCancellation_ShouldRethrowOperationCanceledException()
    {
        await using var server = new InMemoryModbusTcpServer { SlowAddress = 10, SlowDelayMs = 3000 };
        await using var pool = CreateIsolatedPool();
        var sut = CreateSut(host: "127.0.0.1", port: server.Port, connectionPoolOverride: pool);

        using var cts = new CancellationTokenSource(100);
        var sw = Stopwatch.StartNew();
        Func<Task> act = () => sut.ExecuteAsync(CreateOperator(registerAddress: 10, timeoutMs: 5000), cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        sw.ElapsedMilliseconds.Should().BeLessThan(1500);
    }

    [Fact]
    public async Task ExecuteAsync_SingleOperationTimeout_ShouldNotMultiplyAndShouldRetireConnection()
    {
        await using var server = new InMemoryModbusTcpServer { SlowAddress = 10, SlowDelayMs = 3000 };
        await using var pool = CreateIsolatedPool();
        var sut = CreateSut(host: "127.0.0.1", port: server.Port, connectionPoolOverride: pool);

        var sw = Stopwatch.StartNew();
        var result = await sut.ExecuteAsync(CreateOperator(registerAddress: 10, timeoutMs: 150));
        sw.Stop();

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("MODBUS_TIMEOUT:");
        sw.ElapsedMilliseconds.Should().BeLessThan(1200);
        pool.ActiveCount.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_SlaveException_ShouldPreserveHealthyConnection_WhileTransportFaultRetiresIt()
    {
        await using var server = new InMemoryModbusTcpServer { ExceptionAddress = 20, ExceptionCode = 0x02, DisconnectAddress = 30 };
        server.HoldingRegisters[10] = 4321;
        await using var pool = CreateIsolatedPool();
        var sut = CreateSut(host: "127.0.0.1", port: server.Port, addresses: [10, 20, 30], connectionPoolOverride: pool);

        // 1. Initial read establishes 1 TCP connection.
        var ok1 = await sut.ExecuteAsync(CreateOperator(registerAddress: 10));
        ok1.IsSuccess.Should().BeTrue(ok1.ErrorMessage);
        ok1.OutputData!["Value"].Should().Be((ushort)4321);
        server.AcceptedConnectionCount.Should().Be(1);

        // 2. SlaveException (0x02 IllegalDataAddress) must NOT retire healthy TCP connection.
        var slaveErr = await sut.ExecuteAsync(CreateOperator(registerAddress: 20));
        slaveErr.IsSuccess.Should().BeFalse();
        slaveErr.ErrorMessage.Should().StartWith("MODBUS_SLAVE_EXCEPTION:").And.Contain("0x02");

        // 3. Subsequent read reuses the exact same TCP connection (count stays 1).
        (await sut.ExecuteAsync(CreateOperator(registerAddress: 10))).IsSuccess.Should().BeTrue();
        server.AcceptedConnectionCount.Should().Be(1);

        // 4. Transport drop retires connection; next call reconnects (count becomes 2).
        var dropErr = await sut.ExecuteAsync(CreateOperator(registerAddress: 30));
        dropErr.IsSuccess.Should().BeFalse();
        dropErr.ErrorMessage.Should().StartWith("MODBUS_COMMUNICATION_FAILED:");

        (await sut.ExecuteAsync(CreateOperator(registerAddress: 10))).IsSuccess.Should().BeTrue();
        server.AcceptedConnectionCount.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_AllSixFunctionCodes_ShouldWorkEndToEnd()
    {
        await using var server = new InMemoryModbusTcpServer();
        server.Coils[0] = true; server.Coils[1] = false; server.Coils[2] = true;
        server.DiscreteInputs[0] = false; server.DiscreteInputs[1] = true;
        server.InputRegisters[0] = 777; server.InputRegisters[1] = 888;
        await using var pool = CreateIsolatedPool();

        var sutWord = CreateSut(host: "127.0.0.1", port: server.Port, dataType: "Word", addresses: [0, 10], connectionPoolOverride: pool);
        var sutBool = CreateSut(host: "127.0.0.1", port: server.Port, dataType: "Bool", addresses: [0, 5], connectionPoolOverride: pool);

        var rCoils = await sutWord.ExecuteAsync(CreateOperator(0, 3, "ReadCoils"));
        rCoils.IsSuccess.Should().BeTrue(rCoils.ErrorMessage);
        rCoils.OutputData!["Response"].Should().Be("True, False, True");
        rCoils.OutputData["Value"].Should().BeOfType<bool[]>().Which.Should().Equal(new[] { true, false, true });

        var rDiscrete = await sutWord.ExecuteAsync(CreateOperator(0, 2, "ReadDiscreteInputs"));
        rDiscrete.IsSuccess.Should().BeTrue(rDiscrete.ErrorMessage);
        rDiscrete.OutputData!["Response"].Should().Be("False, True");

        var rInput = await sutWord.ExecuteAsync(CreateOperator(0, 2, "ReadInputRegisters"));
        rInput.IsSuccess.Should().BeTrue(rInput.ErrorMessage);
        rInput.OutputData!["Response"].Should().Be("777, 888");
        rInput.OutputData["Value"].Should().BeOfType<ushort[]>().Which.Should().Equal(new ushort[] { 777, 888 });

        var wSingle = await sutWord.ExecuteAsync(CreateOperator(10, 1, "WriteSingle", "2468"));
        wSingle.IsSuccess.Should().BeTrue(wSingle.ErrorMessage);
        wSingle.OutputData!["Response"].Should().Be("Write succeeded: 2468");
        server.HoldingRegisters[10].Should().Be(2468);

        (await sutBool.ExecuteAsync(CreateOperator(5, 1, "WriteSingle", "true"))).IsSuccess.Should().BeTrue();
        server.Coils[5].Should().BeTrue();

        var wMulti = await sutWord.ExecuteAsync(CreateOperator(10, 1, "WriteMultiple", "100, 200, 300"));
        wMulti.IsSuccess.Should().BeTrue(wMulti.ErrorMessage);
        wMulti.OutputData!["Response"].Should().Be("Write succeeded: 3 registers");

        var rHolding = await sutWord.ExecuteAsync(CreateOperator(10, 3, "ReadHolding"));
        rHolding.IsSuccess.Should().BeTrue(rHolding.ErrorMessage);
        rHolding.OutputData!["Response"].Should().Be("100, 200, 300");
        rHolding.OutputData["Value"].Should().BeOfType<ushort[]>().Which.Should().Equal(new ushort[] { 100, 200, 300 });
    }

    [Theory]
    [InlineData("ABCD", 0x1234, 0x5678, 0x42F6, 0xE666)]
    [InlineData("CDAB", 0x5678, 0x1234, 0xE666, 0x42F6)]
    [InlineData("BADC", 0x3412, 0x7856, 0xF642, 0x66E6)]
    [InlineData("DCBA", 0x7856, 0x3412, 0x66E6, 0xF642)]
    public async Task ExecuteAsync_TypedRegistersWithByteOrders_ShouldEncodeAndDecodeAccurately(
        string byteOrder, int expectedIntHi, int expectedIntLo, int expectedFloatHi, int expectedFloatLo)
    {
        await using var server = new InMemoryModbusTcpServer();
        await using var pool = CreateIsolatedPool();

        // Int16 round-trip
        var sutInt16 = CreateSut(host: "127.0.0.1", port: server.Port, dataType: "Int16", byteOrder: byteOrder, addresses: [0], connectionPoolOverride: pool);
        (await sutInt16.ExecuteAsync(CreateOperator(0, 1, "WriteSingle", "-1234"))).IsSuccess.Should().BeTrue();
        var readInt16 = await sutInt16.ExecuteAsync(CreateOperator(0, 1, "ReadHolding"));
        readInt16.IsSuccess.Should().BeTrue(readInt16.ErrorMessage);
        readInt16.OutputData!["Value"].Should().Be((short)-1234);
        readInt16.OutputData["Response"].Should().Be("-1234");

        // Int32 wire layout + round-trip (0x12345678 = 305419896)
        var sutInt32 = CreateSut(host: "127.0.0.1", port: server.Port, dataType: "Int32", byteOrder: byteOrder, addresses: [10], connectionPoolOverride: pool);
        (await sutInt32.ExecuteAsync(CreateOperator(10, 1, "WriteMultiple", "305419896"))).IsSuccess.Should().BeTrue();
        server.HoldingRegisters[10].Should().Be((ushort)expectedIntHi);
        server.HoldingRegisters[11].Should().Be((ushort)expectedIntLo);
        var readInt32 = await sutInt32.ExecuteAsync(CreateOperator(10, 1, "ReadHolding"));
        readInt32.IsSuccess.Should().BeTrue(readInt32.ErrorMessage);
        readInt32.OutputData!["Value"].Should().Be(0x12345678);

        // Float wire layout + round-trip (123.45f = 0x42F6E666 BE)
        var sutFloat = CreateSut(host: "127.0.0.1", port: server.Port, dataType: "Float", byteOrder: byteOrder, addresses: [20], connectionPoolOverride: pool);
        (await sutFloat.ExecuteAsync(CreateOperator(20, 1, "WriteMultiple", "123.45"))).IsSuccess.Should().BeTrue();
        server.HoldingRegisters[20].Should().Be((ushort)expectedFloatHi);
        server.HoldingRegisters[21].Should().Be((ushort)expectedFloatLo);
        var readFloat = await sutFloat.ExecuteAsync(CreateOperator(20, 1, "ReadHolding"));
        readFloat.IsSuccess.Should().BeTrue(readFloat.ErrorMessage);
        ((float)readFloat.OutputData!["Value"]).Should().BeApproximately(123.45f, 1e-5f);
    }

    [Fact]
    public async Task ExecuteAsync_FailedConnect_ShouldNotLeakPooledEntry()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var unusedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        await using var pool = CreateIsolatedPool();
        var sut = CreateSut(host: "127.0.0.1", port: unusedPort, connectionPoolOverride: pool);

        var result = await sut.ExecuteAsync(CreateOperator(timeoutMs: 200));

        result.IsSuccess.Should().BeFalse();
        pool.ActiveCount.Should().Be(0);
    }

    private static KeyedConnectionPool<ModbusTcpConnection> CreateIsolatedPool() =>
        new(static c => c.IsConnected, static c => { c.Dispose(); return ValueTask.CompletedTask; }, maxConnections: 8, maxIdleAge: TimeSpan.FromMinutes(5));

    private static Operator CreateOperator(
        int registerAddress = 0, int registerCount = 1, string functionCode = "ReadHolding", string writeValue = "", int timeoutMs = 5000)
    {
        var op = new Operator("test", OperatorType.ModbusCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", "modbus-main", "string"));
        op.AddParameter(TestHelpers.CreateParameter("RegisterAddress", registerAddress, "int"));
        op.AddParameter(TestHelpers.CreateParameter("RegisterCount", registerCount, "int"));
        op.AddParameter(TestHelpers.CreateParameter("FunctionCode", functionCode, "string"));
        op.AddParameter(TestHelpers.CreateParameter("WriteValue", writeValue, "string"));
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", timeoutMs, "int"));
        return op;
    }

    private static ModbusCommunicationOperator CreateSut(
        string host = "127.0.0.1", int port = 502, int unitId = 1, string dataType = "Word", string byteOrder = "Default",
        int maxElementCount = 125, int[]? addresses = null,
        Func<ModbusCommunicationOperator.ModbusDispatchRequest, CancellationToken, Task<ModbusCommunicationOperator.ModbusExecutionResult>>? dispatchOverride = null,
        KeyedConnectionPool<ModbusTcpConnection>? connectionPoolOverride = null)
    {
        var addrList = addresses ?? [0, 10, 20];
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "modbus-main", Enabled = true, Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = host, Port = port, UnitId = unitId, ByteOrder = byteOrder,
                        Bindings = addrList.Select(a => new PlcExecutionResourceBinding
                        {
                            Address = a.ToString(CultureInfo.InvariantCulture), DataType = dataType,
                            CanRead = true, CanWrite = true, MaxElementCount = maxElementCount,
                            AllowedFunctionCodes = AllFunctions.ToList()
                        }).ToList()
                    }
                ]
            }
        });
        return new ModbusCommunicationOperator(
            Substitute.For<ILogger<ModbusCommunicationOperator>>(),
            new ServerExecutionResourceProfileResolver(configService),
            dispatchOverride,
            connectionPoolOverride);
    }

    private sealed class InMemoryModbusTcpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = TcpListener.Create(0);
        private readonly CancellationTokenSource _cts = new();
        private readonly object _storeSync = new();
        private readonly List<TcpClient> _clients = new();
        private readonly Task _acceptLoop;
        private int _acceptedConnections, _inFlight, _maxInFlight;

        public InMemoryModbusTcpServer(int capacity = 256)
        {
            Coils = new bool[capacity];
            DiscreteInputs = new bool[capacity];
            HoldingRegisters = new ushort[capacity];
            InputRegisters = new ushort[capacity];
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public bool[] Coils { get; }
        public bool[] DiscreteInputs { get; }
        public ushort[] HoldingRegisters { get; }
        public ushort[] InputRegisters { get; }
        public List<ushort> RecordedReadHoldingQuantities { get; } = new();
        public List<ushort> RecordedReadCoilQuantities { get; } = new();
        public List<ushort> RecordedWriteMultipleRegisterQuantities { get; } = new();
        public List<ushort> RecordedWriteMultipleCoilQuantities { get; } = new();
        public int PerRequestDelayMs { get; set; }
        public ushort? SlowAddress { get; set; }
        public int SlowDelayMs { get; set; } = 3000;
        public ushort? ExceptionAddress { get; set; }
        public byte ExceptionCode { get; set; } = 0x02;
        public ushort? DisconnectAddress { get; set; }
        public int AcceptedConnectionCount => Volatile.Read(ref _acceptedConnections);
        public int MaxInFlightRequests => Volatile.Read(ref _maxInFlight);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    Interlocked.Increment(ref _acceptedConnections);
                    lock (_clients) _clients.Add(client);
                    _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
                }
                catch { break; }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var header = new byte[6];
                while (!ct.IsCancellationRequested)
                {
                    try { await stream.ReadExactlyAsync(header, ct); }
                    catch { break; }

                    var txId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
                    var len = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
                    if (len < 2) break;

                    var body = new byte[len];
                    try { await stream.ReadExactlyAsync(body, ct); }
                    catch { break; }

                    var (unitId, func) = (body[0], body[1]);
                    var startAddr = len >= 4 ? BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(2, 2)) : (ushort)0;

                    var active = Interlocked.Increment(ref _inFlight);
                    int prev;
                    while (active > (prev = Volatile.Read(ref _maxInFlight)))
                        Interlocked.CompareExchange(ref _maxInFlight, active, prev);

                    try
                    {
                        if (DisconnectAddress.HasValue && startAddr == DisconnectAddress.Value) return;
                        if (SlowAddress.HasValue && startAddr == SlowAddress.Value) await Task.Delay(SlowDelayMs, ct);
                        else if (PerRequestDelayMs > 0) await Task.Delay(PerRequestDelayMs, ct);

                        var pdu = ExceptionAddress.HasValue && startAddr == ExceptionAddress.Value
                            ? new byte[] { (byte)(func | 0x80), ExceptionCode }
                            : ProcessPdu(func, body.AsSpan(2));

                        var frame = new byte[7 + pdu.Length];
                        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), txId);
                        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(1 + pdu.Length));
                        frame[6] = unitId;
                        pdu.CopyTo(frame.AsSpan(7));
                        await stream.WriteAsync(frame, ct);
                    }
                    catch { break; }
                    finally { Interlocked.Decrement(ref _inFlight); }
                }
            }
        }

        private byte[] ProcessPdu(byte func, ReadOnlySpan<byte> args)
        {
            var start = BinaryPrimitives.ReadUInt16BigEndian(args[..2]);
            var valOrQty = BinaryPrimitives.ReadUInt16BigEndian(args.Slice(2, 2));
            lock (_storeSync)
            {
                switch (func)
                {
                    case 0x01 or 0x02:
                    {
                        if (func == 0x01) RecordedReadCoilQuantities.Add(valOrQty);
                        var src = func == 0x01 ? Coils : DiscreteInputs;
                        if (start + valOrQty > src.Length) return [(byte)(func | 0x80), 0x02];
                        var pdu = new byte[2 + (valOrQty + 7) / 8];
                        pdu[0] = func; pdu[1] = (byte)(pdu.Length - 2);
                        for (var i = 0; i < valOrQty; i++)
                            if (src[start + i]) pdu[2 + (i / 8)] |= (byte)(1 << (i % 8));
                        return pdu;
                    }
                    case 0x03 or 0x04:
                    {
                        if (func == 0x03) RecordedReadHoldingQuantities.Add(valOrQty);
                        var src = func == 0x03 ? HoldingRegisters : InputRegisters;
                        if (start + valOrQty > src.Length) return [(byte)(func | 0x80), 0x02];
                        var pdu = new byte[2 + valOrQty * 2];
                        pdu[0] = func; pdu[1] = (byte)(valOrQty * 2);
                        for (var i = 0; i < valOrQty; i++)
                            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(2 + i * 2, 2), src[start + i]);
                        return pdu;
                    }
                    case 0x05:
                        if (start >= Coils.Length) return [(byte)(func | 0x80), 0x02];
                        Coils[start] = valOrQty == 0xFF00;
                        return [0x05, args[0], args[1], args[2], args[3]];
                    case 0x06:
                        if (start >= HoldingRegisters.Length) return [(byte)(func | 0x80), 0x02];
                        HoldingRegisters[start] = valOrQty;
                        return [0x06, args[0], args[1], args[2], args[3]];
                    case 0x0F:
                        RecordedWriteMultipleCoilQuantities.Add(valOrQty);
                        if (start + valOrQty > Coils.Length) return [(byte)(func | 0x80), 0x02];
                        for (var i = 0; i < valOrQty; i++) Coils[start + i] = ((args[5 + (i / 8)] >> (i % 8)) & 1) != 0;
                        return [0x0F, args[0], args[1], args[2], args[3]];
                    case 0x10:
                        RecordedWriteMultipleRegisterQuantities.Add(valOrQty);
                        if (start + valOrQty > HoldingRegisters.Length) return [(byte)(func | 0x80), 0x02];
                        for (var i = 0; i < valOrQty; i++) HoldingRegisters[start + i] = BinaryPrimitives.ReadUInt16BigEndian(args.Slice(5 + i * 2, 2));
                        return [0x10, args[0], args[1], args[2], args[3]];
                    default:
                        return [(byte)(func | 0x80), 0x01];
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            lock (_clients)
            {
                foreach (var c in _clients) { try { c.Close(); c.Dispose(); } catch { } }
                _clients.Clear();
            }
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }
}
