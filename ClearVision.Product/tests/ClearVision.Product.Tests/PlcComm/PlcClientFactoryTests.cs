using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using FluentAssertions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public class PlcClientFactoryTests
{
    [Fact]
    public void CreateFromConnectionString_WithValidS7Uri_ShouldParseCpuRackAndSlot()
    {
        using var client = PlcClientFactory.CreateFromConnectionString(
            "S7://192.168.0.1:102?cpu=S7-1500&rack=1&slot=2");

        client.Should().BeOfType<SiemensS7Client>();
        var s7Client = (SiemensS7Client)client;
        s7Client.IpAddress.Should().Be("192.168.0.1");
        s7Client.Port.Should().Be(102);
        s7Client.CpuType.Should().Be(SiemensCpuType.S71500);
        s7Client.Rack.Should().Be(1);
        s7Client.Slot.Should().Be(2);
    }

    [Fact]
    public void CreateFromConnectionString_WithIpv6Literal_ShouldStripBracketsUsingDnsSafeHost()
    {
        using var s7 = PlcClientFactory.CreateFromConnectionString("S7://[::1]:102?cpu=S7-1200");
        using var mc = PlcClientFactory.CreateFromConnectionString("MC://[::1]:5002");
        using var fins = PlcClientFactory.CreateFromConnectionString("FINS://[fe80::1]:9600");

        s7.IpAddress.Should().Be("::1");
        mc.IpAddress.Should().Be("::1");
        fins.IpAddress.Should().Be("fe80::1");
    }

    [Fact]
    public void CreateS7_DefaultSlot_ShouldUseSlot2ForS7300AndSlot1ForS71200Or1500AndAllowUpTo31()
    {
        using var s7300FromUri = (SiemensS7Client)PlcClientFactory.CreateFromConnectionString("S7://192.168.0.10:102?cpu=S7-300");
        using var s71200FromUri = (SiemensS7Client)PlcClientFactory.CreateFromConnectionString("S7://192.168.0.10:102?cpu=S7-1200");
        using var s7300FromFactory = (SiemensS7Client)PlcClientFactory.CreateSiemensS7("192.168.0.10", SiemensCpuType.S7300);
        using var s7HighSlot = (SiemensS7Client)PlcClientFactory.CreateFromConnectionString("S7://192.168.0.10:102?cpu=S7-1500&rack=0&slot=31");

        s7300FromUri.Slot.Should().Be(2);
        s7300FromFactory.Slot.Should().Be(2);
        s71200FromUri.Slot.Should().Be(1);
        s7HighSlot.Slot.Should().Be(31);

        var outOfRangeSlot = () => PlcClientFactory.CreateFromConnectionString("S7://192.168.0.10:102?slot=32");
        outOfRangeSlot.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void CreateFromConnectionString_WithInvalidUri_ShouldThrowHelpfulArgumentException()
    {
        var act = () => PlcClientFactory.CreateFromConnectionString("not a plc uri");

        act.Should()
            .Throw<ArgumentException>()
            .WithMessage("*无效的 PLC 连接字符串*");
    }

    [Fact]
    public void CreateFromConnectionString_WithInvalidRack_ShouldThrowHelpfulArgumentException()
    {
        var act = () => PlcClientFactory.CreateFromConnectionString(
            "S7://192.168.0.1:102?cpu=S7-1200&rack=abc&slot=1");

        act.Should()
            .Throw<ArgumentException>()
            .WithMessage("*rack*无效*");
    }

    [Theory]
    [InlineData("MC://192.168.0.1:0")]
    [InlineData("S7://192.168.0.1:0?cpu=S7-1200")]
    [InlineData("FINS://192.168.0.1:0")]
    public void CreateFromConnectionString_WithZeroPort_ShouldReject(string uri)
    {
        var act = () => PlcClientFactory.CreateFromConnectionString(uri);
        act.Should().Throw<ArgumentException>().WithMessage("*端口*");
    }

    [Theory]
    [InlineData("S7://192.168.0.1:102?slott=2")]
    [InlineData("MC://192.168.0.1:5002?unknown=1")]
    [InlineData("FINS://192.168.0.1:9600?foo=bar")]
    public void CreateFromConnectionString_WithUnknownQueryParameter_ShouldReject(string uri)
    {
        var act = () => PlcClientFactory.CreateFromConnectionString(uri);
        act.Should().Throw<ArgumentException>().WithMessage("*不支持的查询参数*");
    }

    [Fact]
    public void CreateMethods_WithEmptyIpAddress_ShouldReject()
    {
        Assert.Throws<ArgumentException>(() => PlcClientFactory.CreateSiemensS7(" "));
        Assert.Throws<ArgumentException>(() => PlcClientFactory.CreateMitsubishiMc(""));
        Assert.Throws<ArgumentException>(() => PlcClientFactory.CreateOmronFins("  "));
    }

    [Fact]
    public void CreateFromConnectionString_WithCustomByteOrderAndHeartbeat_ShouldApplySettings()
    {
        using var mc = PlcClientFactory.CreateFromConnectionString(
            "MC://192.168.3.1:5002?byteOrder=ABCD&heartbeatAddress=D100");
        using var fins = PlcClientFactory.CreateFromConnectionString(
            "FINS://192.168.250.1:9600?byteOrder=BADC");

        mc.Should().BeOfType<MitsubishiMcClient>();
        mc.ByteTransform.Should().BeSameAs(BigEndianTransform.Instance);
        mc.HeartbeatAddress.Should().Be("D100");

        fins.Should().BeOfType<OmronFinsClient>();
        fins.ByteTransform.Should().BeSameAs(WordSwappedLittleEndianTransform.Instance);
        fins.HeartbeatAddress.Should().BeNull();
    }
}
