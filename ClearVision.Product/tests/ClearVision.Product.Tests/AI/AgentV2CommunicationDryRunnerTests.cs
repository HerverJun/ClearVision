using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using NSubstitute;

namespace ClearVision.Product.Tests.AI;

[TestClassification(
    TestDomain.Ai,
    TestPurpose.Regression,
    TestLane.Pr,
    TestEvidenceType.Contract,
    TestOracleType.Contract,
    TestResourceRequirement.None,
    TestExpectedDuration.Fast,
    TestFlakyPolicy.Blocking,
    "vision-agent")]
public sealed class AgentV2CommunicationDryRunnerTests
{
    // ─── 1. 静态支持与读写方向判别 ─────────────────────────────

    [Theory]
    [InlineData(OperatorType.ModbusCommunication, true)]
    [InlineData(OperatorType.SiemensS7Communication, true)]
    [InlineData(OperatorType.MitsubishiMcCommunication, true)]
    [InlineData(OperatorType.OmronFinsCommunication, true)]
    [InlineData(OperatorType.TcpCommunication, true)]
    [InlineData(OperatorType.TriggerModule, true)]
    [InlineData(OperatorType.Thresholding, false)]
    [InlineData(OperatorType.GaussianBlur, false)]
    [InlineData(OperatorType.ImageAcquisition, false)]
    public void IsSupportedCommunicationOrTrigger_ShouldMatchExpectedTypes(OperatorType opType, bool expected)
    {
        AgentV2CommunicationDryRunner.IsSupportedCommunicationOrTrigger(opType).Should().Be(expected);
    }

    [Fact]
    public void IsReadLikeCommunicationOrTrigger_ShouldDistinguishReadAndWriteNodes()
    {
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("trig", OperatorType.TriggerModule)).Should().BeTrue();

        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("s7_r", OperatorType.SiemensS7Communication, ("Operation", "Read|读取"))).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("s7_w", OperatorType.SiemensS7Communication, ("Operation", "Write|写入"))).Should().BeFalse();

        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("mb_r1", OperatorType.ModbusCommunication, ("FunctionCode", "ReadHolding|读取保持寄存器(03)"))).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("mb_r2", OperatorType.ModbusCommunication, ("FunctionCode", "ReadCoils"))).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("mb_w", OperatorType.ModbusCommunication, ("FunctionCode", "WriteSingle|写单个寄存器(06)"))).Should().BeFalse();

        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("tcp_r", OperatorType.TcpCommunication, ("Operation", "ReceiveOnly|仅接收"))).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("tcp_rw", OperatorType.TcpCommunication, ("Operation", "SendAndReceive"))).Should().BeFalse();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(
            CreateOperator("tcp_w", OperatorType.TcpCommunication, ("Operation", "SendOnly"))).Should().BeFalse();
    }

    // ─── 2. 虚拟回环准入双保险 ─────────────────────────────────

    [Theory]
    [InlineData("127.0.0.1", true, true, true)]
    [InlineData("localhost", true, true, true)]
    [InlineData("::1", true, true, true)]
    [InlineData("127.0.0.1", false, true, false)]
    [InlineData("127.0.0.1", true, false, false)]
    [InlineData("192.168.1.50", true, true, false)]
    [InlineData("0.0.0.0", true, true, false)]
    [InlineData("::", true, true, false)]
    [InlineData("plc.factory.local", true, true, false)]
    public void CanRunVirtualLive_Plc_ShouldEnforceBothFlagAndLoopbackGuard(
        string host, bool allowSandboxLiveTest, bool liveTestRequested, bool expected)
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "mb-sim",
                Name = "Modbus 虚拟仿真",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = host,
                Port = 5020,
                UnitId = 1,
                AllowSandboxLiveTest = allowSandboxLiveTest,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "10",
                        Name = "检测总结果",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 4,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle"]
                    }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);
        var op = CreateOperator("mb_write", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-sim"), ("RegisterAddress", 10), ("FunctionCode", "WriteSingle"), ("WriteValue", "1"));

        var allowed = runner.CanRunVirtualLive(op, liveTestRequested, out var denyReason);

        allowed.Should().Be(expected);
        if (!expected && liveTestRequested)
        {
            denyReason.Should().NotBeNullOrWhiteSpace();
            if (!allowSandboxLiveTest) denyReason.Should().Contain("未勾选");
            else denyReason.Should().Contain("非本机回环");
        }
    }

    [Fact]
    public void CanRunVirtualLive_SiemensS7AndTrigger_ShouldFollowPolicy()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "s7-loop",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.SiemensS7,
                Host = "127.0.0.1",
                Port = 10200,
                CpuType = "S71200",
                AllowSandboxLiveTest = true,
                Bindings =
                [
                    new PlcExecutionResourceBinding { Address = "DB1.DBW100", DataType = "Word", CanRead = true, CanWrite = true, MaxElementCount = 2 }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        var s7Op = CreateOperator("s7_node", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-loop"), ("Address", "DB1.DBW100"), ("Operation", "Write"));
        runner.CanRunVirtualLive(s7Op, liveTestRequested: true, out var s7Reason).Should().BeTrue();
        s7Reason.Should().BeNull();

        // 携带裸参数或未授权地址时即使指向回环也必须拦截
        var s7RawOp = CreateOperator("s7_raw", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-loop"), ("Address", "DB1.DBW100"), ("Operation", "Write"), ("IpAddress", "127.0.0.1"));
        runner.CanRunVirtualLive(s7RawOp, liveTestRequested: true, out var rawReason).Should().BeFalse();
        rawReason.Should().Contain("IpAddress");

        var s7UnauthOp = CreateOperator("s7_unauth", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-loop"), ("Address", "DB99.DBW0"), ("Operation", "Write"));
        runner.CanRunVirtualLive(s7UnauthOp, liveTestRequested: true, out var unauthReason).Should().BeFalse();
        unauthReason.Should().Contain("RESOURCE_PLC_ADDRESS_NOT_AUTHORIZED");

        var triggerOp = CreateOperator("trig", OperatorType.TriggerModule);
        runner.CanRunVirtualLive(triggerOp, liveTestRequested: true, out var trigReason).Should().BeFalse();
        trigReason.Should().Contain("TriggerModule");
    }

    [Theory]
    [InlineData(TcpCommunicationProfile.ModeClient, "127.0.0.1", "", true, true)]
    [InlineData(TcpCommunicationProfile.ModeServer, "", "127.0.0.1", true, true)]
    [InlineData(TcpCommunicationProfile.ModeServer, "", "0.0.0.0", true, false)]
    [InlineData(TcpCommunicationProfile.ModeClient, "10.0.0.20", "", true, false)]
    [InlineData(TcpCommunicationProfile.ModeClient, "127.0.0.1", "", false, false)]
    public void CanRunVirtualLive_Tcp_ShouldCheckEffectiveHostAndAllowFlag(
        string mode, string remoteHost, string localHost, bool allowLive, bool expected)
    {
        var profile = new TcpCommunicationProfile
        {
            Id = "tcp-sim",
            Name = "TCP 虚拟设备",
            Enabled = true,
            Mode = mode,
            RemoteHost = remoteHost,
            RemotePort = 9000,
            LocalHost = localHost,
            LocalPort = 9001,
            AllowSandboxLiveTest = allowLive,
            AllowedOperations = ["SendAndReceive"]
        };
        // 直接使用测试 Stub 绕过保存态校验，确保即使配置中误填 0.0.0.0+AllowSandboxLiveTest=true 仍会被双保险拦截
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("tcp-sim", "SendAndReceive")
            .Returns(ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Allow(
                new ResolvedTcpExecutionResource("tcp-sim", profile)));

        var runner = new AgentV2CommunicationDryRunner(resolver);
        var op = CreateOperator("tcp_op", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-sim"), ("Operation", "SendAndReceive"));

        var allowed = runner.CanRunVirtualLive(op, liveTestRequested: true, out var denyReason);
        allowed.Should().Be(expected);
        if (!expected) denyReason.Should().NotBeNullOrWhiteSpace();
    }

    // ─── 3. S7 / MC / FINS Dry-Run ────────────────────────────

    [Fact]
    public void Simulate_S7Write_ShouldRespectPriorityFormatTargetAndEncodeBigEndianHex()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "s7-line1",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.SiemensS7,
                Host = "192.168.10.10",
                Port = 102,
                CpuType = "S71200",
                ByteOrder = "Default",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "DB1.DBW100",
                        Name = "检测总结果",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 2
                    }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);
        var op = CreateOperator("s7_w", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-line1"), ("Address", "DB1.DBW100"), ("Operation", "Write"), ("WriteValue", "99"));

        // JudgmentValue > Value > Data > WriteValue
        var inputs = new Dictionary<string, object> { ["Data"] = 3, ["Value"] = 2, ["JudgmentValue"] = 1 };
        var outcome = runner.Simulate(op, "n_s7", inputs);

        outcome.Record.IsSuccess.Should().BeTrue();
        outcome.Record.Mode.Should().Be("DryRun");
        outcome.Record.Direction.Should().Be("Write");
        outcome.Record.Protocol.Should().Be(ExecutionPlcProtocols.SiemensS7);
        outcome.Record.Target.Should().Be("DB1.DBW100 (检测总结果)");
        outcome.Record.ResolvedValue.Should().Be("1");
        outcome.Record.EncodedPreview.Should().Be("HEX: 00 01 (Word/BigEndian)");
        outcome.Outputs.Should().NotBeNull();
        outcome.Outputs!["Response"].Should().Be("1");
        outcome.Outputs["Value"].Should().Be("1");
        outcome.Outputs["Status"].Should().Be(true);
        outcome.Outputs["DryRun"].Should().Be(true);
    }

    [Fact]
    public void Simulate_McAndFinsWrite_ShouldUseProtocolDefaultByteOrder()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "mc-1",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.MitsubishiMc,
                Host = "192.168.1.20",
                Port = 5002,
                ByteOrder = "Default",
                Bindings = [new PlcExecutionResourceBinding { Address = "D100", DataType = "Word", CanWrite = true, MaxElementCount = 2 }]
            },
            new PlcExecutionResourceProfile
            {
                Id = "fins-1",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.OmronFins,
                Host = "192.168.1.30",
                Port = 9600,
                ByteOrder = "Default",
                Bindings = [new PlcExecutionResourceBinding { Address = "DM100", DataType = "Int32", CanWrite = true, MaxElementCount = 4 }]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        var mcOp = CreateOperator("mc_w", OperatorType.MitsubishiMcCommunication,
            ("ProfileId", "mc-1"), ("Address", "D100"), ("Operation", "Write"), ("WriteValue", "1"));
        var mcOut = runner.Simulate(mcOp, "n_mc", null);
        mcOut.Record.IsSuccess.Should().BeTrue();
        mcOut.Record.EncodedPreview.Should().Be("HEX: 01 00 (Word/LittleEndian)");

        var finsOp = CreateOperator("fins_w", OperatorType.OmronFinsCommunication,
            ("ProfileId", "fins-1"), ("Address", "DM100"), ("Operation", "Write"), ("WriteValue", "1"));
        var finsOut = runner.Simulate(finsOp, "n_fins", null);
        finsOut.Record.IsSuccess.Should().BeTrue();
        finsOut.Record.EncodedPreview.Should().Be("HEX: 00 01 00 00 (Int32/CDAB)");
    }

    [Fact]
    public void Simulate_PlcWrite_ShouldRejectForbiddenParamsBoolOverflowAndNaN()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "s7-strict",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.SiemensS7,
                Host = "192.168.1.10",
                Port = 102,
                CpuType = "S71200",
                Bindings =
                [
                    new PlcExecutionResourceBinding { Address = "DB1.DBW10", DataType = "Word", CanWrite = true, MaxElementCount = 2 },
                    new PlcExecutionResourceBinding { Address = "DB1.DBD20", DataType = "Float", CanWrite = true, MaxElementCount = 2 }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        // 1. 裸参数拦截
        var rawOp = CreateOperator("s7_raw", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-strict"), ("Address", "DB1.DBW10"), ("Operation", "Write"), ("CpuType", "S71200"));
        var rawRes = runner.Simulate(rawOp, "n_raw", null);
        rawRes.Record.IsSuccess.Should().BeFalse();
        rawRes.Record.Mode.Should().Be("Blocked");
        rawRes.Record.ErrorMessage.Should().Contain("PLC_RAW_TARGET_FORBIDDEN");

        // 2. bool 写 Word 报错
        var wordOp = CreateOperator("s7_word", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-strict"), ("Address", "DB1.DBW10"), ("Operation", "Write"));
        var boolRes = runner.Simulate(wordOp, "n_bool", new Dictionary<string, object> { ["Value"] = true });
        boolRes.Record.IsSuccess.Should().BeFalse();
        boolRes.Record.ErrorMessage.Should().Contain("布尔");

        // 3. 越界报错
        var overflowRes = runner.Simulate(wordOp, "n_ovf", new Dictionary<string, object> { ["Value"] = 70000 });
        overflowRes.Record.IsSuccess.Should().BeFalse();
        overflowRes.Record.ErrorMessage.Should().Contain("超出");

        // 4. NaN 写 Float 报错
        var floatOp = CreateOperator("s7_flt", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-strict"), ("Address", "DB1.DBD20"), ("Operation", "Write"));
        var nanRes = runner.Simulate(floatOp, "n_nan", new Dictionary<string, object> { ["Value"] = double.NaN });
        nanRes.Record.IsSuccess.Should().BeFalse();
        nanRes.Record.ErrorMessage.Should().Contain("NaN");
    }

    [Fact]
    public void Simulate_PlcRead_ShouldConsumeMockIoInputsOrReturnSafeTypedDefaults()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "s7-read",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.SiemensS7,
                Host = "192.168.1.10",
                Port = 102,
                CpuType = "S71200",
                Bindings =
                [
                    new PlcExecutionResourceBinding { Address = "DB1.DBW10", DataType = "Int16", CanRead = true, MaxElementCount = 4 },
                    new PlcExecutionResourceBinding { Address = "DB1.DBX0.0", DataType = "Bool", CanRead = true, MaxElementCount = 1 }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        var opWord = CreateOperator("读配方号", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-read"), ("Address", "DB1.DBW10"), ("Operation", "Read"));

        // Mock 按 nodeAlias 注入
        var mockByAlias = ParseMockMap("""{ "n_read": 42 }""");
        var resAlias = runner.Simulate(opWord, "n_read", null, mockByAlias);
        resAlias.Record.IsSuccess.Should().BeTrue();
        resAlias.Outputs!["Value"].Should().Be((short)42);
        resAlias.Outputs["Response"].Should().Be("42");
        resAlias.Outputs["DryRun"].Should().Be(true);

        // Mock 按 op.Name 注入
        var mockByName = ParseMockMap("""{ "读配方号": -7 }""");
        var resName = runner.Simulate(opWord, "other_alias", null, mockByName);
        resName.Record.IsSuccess.Should().BeTrue();
        resName.Outputs!["Value"].Should().Be((short)-7);

        // Mock 按 op.Id 注入
        var mockById = ParseMockMap($$"""{ "{{opWord.Id}}": 99 }""");
        var resId = runner.Simulate(opWord, "other_alias", null, mockById);
        resId.Record.IsSuccess.Should().BeTrue();
        resId.Outputs!["Value"].Should().Be((short)99);

        // 无 Mock 回退安全默认值
        var opBit = CreateOperator("读触发位", OperatorType.SiemensS7Communication,
            ("ProfileId", "s7-read"), ("Address", "DB1.DBX0.0"), ("Operation", "Read"));
        var resDefault = runner.Simulate(opBit, "n_bit", null);
        resDefault.Record.IsSuccess.Should().BeTrue();
        resDefault.Outputs!["Value"].Should().Be(true);
        resDefault.Outputs["Status"].Should().Be(true);
    }

    // ─── 4. Modbus TCP Dry-Run ────────────────────────────────

    [Fact]
    public void Simulate_ModbusWriteAndRead_ShouldValidateFunctionCodeByteOrderAndTypes()
    {
        var resolver = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "mb-main",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = "192.168.1.88",
                Port = 502,
                UnitId = 1,
                ByteOrder = "ABCD",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "10",
                        Name = "检测总结果",
                        DataType = "Word",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 4,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle", "WriteMultiple"]
                    },
                    new PlcExecutionResourceBinding
                    {
                        Address = "20",
                        Name = "尺寸测量值",
                        DataType = "Float",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 4,
                        AllowedFunctionCodes = ["ReadHolding", "WriteSingle", "WriteMultiple"]
                    }
                ]
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        // 1. WriteSingle Word 正常
        var wsOp = CreateOperator("写总结果", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("RegisterAddress", 10), ("FunctionCode", "WriteSingle"));
        var wsOut = runner.Simulate(wsOp, "n_mb_w", new Dictionary<string, object> { ["JudgmentValue"] = 1 });
        wsOut.Record.IsSuccess.Should().BeTrue();
        wsOut.Record.Target.Should().Be("10 (检测总结果)");
        wsOut.Record.EncodedPreview.Should().Be("Regs[10]: 0x0001 (Word/ABCD)");
        wsOut.Outputs!["Value"].Should().Be((ushort)1);
        wsOut.Outputs["DryRun"].Should().Be(true);

        // 2. WriteSingle 拒绝 32 位 Float
        var wsFloatOp = CreateOperator("错用单写浮点", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("RegisterAddress", 20), ("FunctionCode", "WriteSingle"), ("WriteValue", "1.5"));
        var wsFloatOut = runner.Simulate(wsFloatOp, "n_mb_flt_bad", null);
        wsFloatOut.Record.IsSuccess.Should().BeFalse();
        wsFloatOut.Record.ErrorMessage.Should().Contain("WriteSingle");

        // 3. WriteMultiple Float (IEEE754 1.5 -> 0x3FC0 0x0000)
        var wmFloatOp = CreateOperator("多写浮点", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("RegisterAddress", 20), ("FunctionCode", "WriteMultiple"), ("WriteValue", "1.5"));
        var wmFloatOut = runner.Simulate(wmFloatOp, "n_mb_flt_ok", null);
        wmFloatOut.Record.IsSuccess.Should().BeTrue();
        wmFloatOut.Record.EncodedPreview.Should().Be("Regs[20]: 0x3FC0 0x0000 (Float/ABCD)");

        // 4. bool 拒绝写数值寄存器
        var boolErr = runner.Simulate(wsOp, "n_mb_bool_bad", new Dictionary<string, object> { ["Value"] = true });
        boolErr.Record.IsSuccess.Should().BeFalse();
        boolErr.Record.ErrorMessage.Should().Contain("布尔");

        // 5. 拦截 RTU 与裸 IpAddress
        var rtuOp = CreateOperator("rtu", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("Protocol", "RTU"), ("RegisterAddress", 10), ("FunctionCode", "ReadHolding"));
        runner.Simulate(rtuOp, "n_rtu", null).Record.ErrorMessage.Should().Contain("MODBUS_RTU_UNSUPPORTED");

        var rawMbOp = CreateOperator("raw_mb", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("IpAddress", "127.0.0.1"), ("RegisterAddress", 10), ("FunctionCode", "ReadHolding"));
        var rawMbOut = runner.Simulate(rawMbOp, "n_raw_mb", null);
        rawMbOut.Record.Mode.Should().Be("Blocked");
        rawMbOut.Record.ErrorMessage.Should().Contain("PLC_RAW_TARGET_FORBIDDEN");

        // 6. ReadHolding 消费 mockIoInputs
        var readOp = CreateOperator("读寄存器", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-main"), ("RegisterAddress", 10), ("FunctionCode", "ReadHolding"), ("RegisterCount", 1));
        var readOut = runner.Simulate(readOp, "n_mb_r", null, ParseMockMap("""{ "n_mb_r": 256 }"""));
        readOut.Record.IsSuccess.Should().BeTrue();
        readOut.Outputs!["Value"].Should().Be((ushort)256);
        readOut.Outputs["Response"].Should().Be("256");

        // 7. WriteMultiple CDAB 字节序 + Bool 线圈写入 + ReadCoils 默认强类型值
        var resolverCdab = CreateResolver(plcProfiles:
        [
            new PlcExecutionResourceProfile
            {
                Id = "mb-cdab",
                Enabled = true,
                Protocol = ExecutionPlcProtocols.ModbusTcp,
                Host = "127.0.0.1",
                Port = 5020,
                UnitId = 1,
                ByteOrder = "CDAB",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "30",
                        DataType = "Float",
                        CanWrite = true,
                        MaxElementCount = 4,
                        AllowedFunctionCodes = ["WriteMultiple"]
                    },
                    new PlcExecutionResourceBinding
                    {
                        Address = "40",
                        DataType = "Bool",
                        CanRead = true,
                        CanWrite = true,
                        MaxElementCount = 8,
                        AllowedFunctionCodes = ["ReadCoils", "WriteMultiple"]
                    }
                ]
            }
        ]);
        var cdabRunner = new AgentV2CommunicationDryRunner(resolverCdab);

        var cdabOp = CreateOperator("CDAB浮点写", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-cdab"), ("RegisterAddress", 30), ("FunctionCode", "WriteMultiple"), ("WriteValue", "1.5"));
        var cdabOut = cdabRunner.Simulate(cdabOp, "n_cdab", null);
        cdabOut.Record.IsSuccess.Should().BeTrue();
        cdabOut.Record.EncodedPreview.Should().Be("Regs[30]: 0x0000 0x3FC0 (Float/CDAB)");

        var coilsWriteOp = CreateOperator("多写线圈", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-cdab"), ("RegisterAddress", 40), ("FunctionCode", "WriteMultiple"), ("WriteValue", "true, false, 1"));
        var coilsWriteOut = cdabRunner.Simulate(coilsWriteOp, "n_coils_w", null);
        coilsWriteOut.Record.IsSuccess.Should().BeTrue();
        coilsWriteOut.Record.EncodedPreview.Should().Be("Coils[40]: 1 0 1 (Bool)");

        var coilsReadOp = CreateOperator("读线圈", OperatorType.ModbusCommunication,
            ("ProfileId", "mb-cdab"), ("RegisterAddress", 40), ("FunctionCode", "ReadCoils"), ("RegisterCount", 1));
        var coilsReadOut = cdabRunner.Simulate(coilsReadOp, "n_coils_r", null);
        coilsReadOut.Record.IsSuccess.Should().BeTrue();
        coilsReadOut.Outputs!["Value"].Should().Be(true);
    }

    // ─── 5. TCP Dry-Run ───────────────────────────────────────

    [Fact]
    public void Simulate_Tcp_ShouldHandleRawBlockTextHexFramingAndResponsePriority()
    {
        var resolver = CreateResolver(tcpProfiles:
        [
            new TcpCommunicationProfile
            {
                Id = "tcp-robot",
                Name = "机械手通信",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "192.168.1.90",
                RemotePort = 8080,
                Encoding = TcpCommunicationProfile.EncodingUtf8,
                FrameMode = TcpCommunicationProfile.FrameModeLine,
                LineEnding = TcpCommunicationProfile.LineEndingCrlf,
                AllowedOperations = ["SendAndReceive", "SendOnly"],
                SampleResponse = "ROBOT_OK"
            },
            new TcpCommunicationProfile
            {
                Id = "tcp-scanner",
                Name = "扫码枪",
                Enabled = true,
                Mode = TcpCommunicationProfile.ModeClient,
                RemoteHost = "192.168.1.91",
                RemotePort = 9000,
                AllowedOperations = ["ReceiveOnly"],
                SampleResponse = ""
            }
        ]);
        var runner = new AgentV2CommunicationDryRunner(resolver);

        // 1. 裸 IpAddress 拦截
        var rawOp = CreateOperator("tcp_raw", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-robot"), ("IpAddress", "192.168.1.90"), ("Operation", "SendOnly"));
        var rawOut = runner.Simulate(rawOp, "n_tcp_raw", null);
        rawOut.Record.Mode.Should().Be("Blocked");
        rawOut.Record.ErrorMessage.Should().Contain("TCP_RAW_ENDPOINT_FORBIDDEN");

        // 2. 未授权 Operation 拦截
        var unauthOp = CreateOperator("tcp_unauth", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-robot"), ("Operation", "ReceiveOnly"));
        var unauthOut = runner.Simulate(unauthOp, "n_tcp_unauth", null);
        unauthOut.Record.Mode.Should().Be("Blocked");
        unauthOut.Record.ErrorMessage.Should().Contain("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED");

        // 3. SendAndReceive 文本模式：自动附加 CRLF，SampleResponse 优先于默认 ACK，Mock 优先于 SampleResponse
        var sendRecvOp = CreateOperator("发指令", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-robot"), ("Operation", "SendAndReceive"), ("SendData", "CMD\\t1"), ("DataFormat", "Text"));
        var sampleOut = runner.Simulate(sendRecvOp, "n_tcp_sr", null);
        sampleOut.Record.IsSuccess.Should().BeTrue();
        sampleOut.Record.Direction.Should().Be("ReadWrite");
        sampleOut.Record.Target.Should().Be("Client");
        sampleOut.Record.EncodedPreview.Should().Contain("\\r\\n").And.Contain("+CRLF");
        sampleOut.Record.ResponsePreview.Should().Be("ROBOT_OK");
        sampleOut.Outputs!["Response"].Should().Be("ROBOT_OK");
        sampleOut.Outputs["BytesReceived"].Should().Be(Encoding.UTF8.GetByteCount("ROBOT_OK"));
        sampleOut.Outputs["IsSuccess"].Should().Be(true);
        sampleOut.Outputs["DryRun"].Should().Be(true);

        // 上游非 string Data JSON 序列化 + mockIoInputs 覆盖响应
        var dynOut = runner.Simulate(sendRecvOp, "n_tcp_sr",
            new Dictionary<string, object> { ["Data"] = new { ok = true, x = 12 } },
            ParseMockMap("""{ "n_tcp_sr": "MOCK_ACK_99" }"""));
        dynOut.Record.IsSuccess.Should().BeTrue();
        dynOut.Record.ResolvedValue.Should().Contain("\"ok\":true");
        dynOut.Record.ResponsePreview.Should().Be("MOCK_ACK_99");

        // 4. Hex 合法与奇数位拦截
        var hexOkOp = CreateOperator("发HEX", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-robot"), ("Operation", "SendOnly"), ("SendData", "01 0A FF"), ("DataFormat", "Hex"));
        var hexOkOut = runner.Simulate(hexOkOp, "n_hex_ok", null);
        hexOkOut.Record.IsSuccess.Should().BeTrue();
        hexOkOut.Record.Direction.Should().Be("Write");
        hexOkOut.Record.EncodedPreview.Should().Be("HEX: 01 0A FF (3B)");
        hexOkOut.Outputs!["BytesReceived"].Should().Be(0);

        var hexBadOp = CreateOperator("错HEX", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-robot"), ("Operation", "SendOnly"), ("SendData", "0A F"), ("DataFormat", "Hex"));
        var hexBadOut = runner.Simulate(hexBadOp, "n_hex_bad", null);
        hexBadOut.Record.IsSuccess.Should().BeFalse();
        hexBadOut.Record.ErrorMessage.Should().Contain("偶数");

        // 5. ReceiveOnly 无 SampleResponse 回退 DRY_RUN_MSG
        var recvOp = CreateOperator("收条码", OperatorType.TcpCommunication,
            ("ProfileId", "tcp-scanner"), ("Operation", "ReceiveOnly"));
        var recvOut = runner.Simulate(recvOp, "n_tcp_r", null);
        recvOut.Record.IsSuccess.Should().BeTrue();
        recvOut.Record.Direction.Should().Be("Read");
        recvOut.Record.ResponsePreview.Should().Be("DRY_RUN_MSG");
        recvOut.Outputs!["Response"].Should().Be("DRY_RUN_MSG");
    }

    // ─── 6. TriggerModule Dry-Run ─────────────────────────────

    [Fact]
    public void Simulate_TriggerModule_ShouldSupportDefaultMockOverrideAndNoteOverride()
    {
        var runner = new AgentV2CommunicationDryRunner();
        var op = CreateOperator("触发节点", OperatorType.TriggerModule, ("TriggerMode", "Software|软件触发"));

        var defOut = runner.Simulate(op, "n_trig", null, noteOverride: "本地 Dry-Run 降级");
        defOut.Record.IsSuccess.Should().BeTrue();
        defOut.Record.Mode.Should().Be("DryRun");
        defOut.Record.Direction.Should().Be("Trigger");
        defOut.Record.Note.Should().Be("本地 Dry-Run 降级");
        defOut.Outputs!["Triggered"].Should().Be(true);
        defOut.Outputs["TriggerCount"].Should().Be(1);
        defOut.Outputs["DryRun"].Should().Be(true);
        defOut.Outputs["Timestamp"].Should().BeOfType<string>().Which.Should().NotBeNullOrWhiteSpace();

        var mockFalseOut = runner.Simulate(op, "n_trig", null, ParseMockMap("""{ "n_trig": false }"""));
        mockFalseOut.Record.IsSuccess.Should().BeTrue();
        mockFalseOut.Outputs!["Triggered"].Should().Be(false);
        mockFalseOut.Outputs["TriggerCount"].Should().Be(0);
    }

    [Fact]
    public void Simulate_TriggerModuleExternalSignal_WithInvalidSuppliedSignal_ShouldFail()
    {
        var runner = new AgentV2CommunicationDryRunner();
        var op = CreateOperator("外部触发", OperatorType.TriggerModule, ("TriggerMode", "ExternalSignal"));

        var invalidOut = runner.Simulate(
            op,
            "n_ext_trig",
            new Dictionary<string, object> { ["Signal"] = "NOT_A_BOOL" });
        invalidOut.Record.IsSuccess.Should().BeFalse();
        invalidOut.Record.ErrorMessage.Should().Contain("TRIGGER_INVALID_SIGNAL");
        invalidOut.Outputs.Should().BeNull();

        var validFalseOut = runner.Simulate(
            op,
            "n_ext_trig",
            new Dictionary<string, object> { ["Signal"] = "0" });
        validFalseOut.Record.IsSuccess.Should().BeTrue();
        validFalseOut.Outputs!["Triggered"].Should().Be(false);
        validFalseOut.Outputs["TriggerCount"].Should().Be(0);

        var validTrueOut = runner.Simulate(
            op,
            "n_ext_trig",
            new Dictionary<string, object> { ["Signal"] = "OK" });
        validTrueOut.Record.IsSuccess.Should().BeTrue();
        validTrueOut.Outputs!["Triggered"].Should().Be(true);
        validTrueOut.Outputs["TriggerCount"].Should().Be(1);
    }

    // ─── 测试辅助构造器 ───────────────────────────────────────

    private static IExecutionResourceProfileResolver CreateResolver(
        List<PlcExecutionResourceProfile>? plcProfiles = null,
        List<TcpCommunicationProfile>? tcpProfiles = null)
    {
        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles = plcProfiles ?? [],
                TcpProfiles = tcpProfiles ?? []
            }
        };
        config.Normalize();
        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(config);
        return new ServerExecutionResourceProfileResolver(configService);
    }

    private static Operator CreateOperator(string name, OperatorType type, params (string Key, object Value)[] parameters)
    {
        var op = new Operator(name, type, 0, 0);
        foreach (var (key, value) in parameters)
        {
            var dataType = value switch
            {
                bool => "bool",
                int or long => "int",
                double or float => "double",
                _ => "string"
            };
            op.Parameters.Add(new Parameter(Guid.NewGuid(), key, key, string.Empty, dataType, value));
        }
        return op;
    }

    private static IReadOnlyDictionary<string, JsonElement> ParseMockMap(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }
}
