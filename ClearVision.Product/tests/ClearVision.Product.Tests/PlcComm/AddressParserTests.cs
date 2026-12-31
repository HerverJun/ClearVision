using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using FluentAssertions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public class AddressParserTests
{
    [Fact]
    public void S7AddressParser_ShouldParse_DbBitAddress()
    {
        var parser = new S7AddressParser();

        var result = parser.Parse("DB1.DBX10.3");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("DB");
        result.Content.DbNumber.Should().Be(1);
        result.Content.StartAddress.Should().Be(10);
        result.Content.BitOffset.Should().Be(3);
        result.Content.DataType.Should().Be(PlcDataType.Bit);
    }

    [Fact]
    public void S7AddressParser_ShouldParse_MWAddress()
    {
        var parser = new S7AddressParser();

        var result = parser.Parse("MW0");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("M");
        result.Content.StartAddress.Should().Be(0);
        result.Content.BitOffset.Should().Be(-1);
        result.Content.DataType.Should().Be(PlcDataType.Word);
    }

    [Theory]
    [InlineData("D100", 100, PlcDataType.Word, 0xA8)]
    [InlineData("X10", 16, PlcDataType.Bit, 0x9C)]
    [InlineData("B1F", 31, PlcDataType.Bit, 0xA0)]
    [InlineData("CS10", 10, PlcDataType.Bit, 0xC4)]
    [InlineData("CC10", 10, PlcDataType.Bit, 0xC3)]
    [InlineData("CN10", 10, PlcDataType.Word, 0xC5)]
    public void McAddressParser_ShouldParse_ExpectedFormats(
        string address,
        int expectedStartAddress,
        PlcDataType expectedDataType,
        byte expectedDeviceCode)
    {
        var parser = new McAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.StartAddress.Should().Be(expectedStartAddress);
        result.Content.DataType.Should().Be(expectedDataType);
        result.Content.DeviceCode.Should().Be(expectedDeviceCode);
    }

    [Theory]
    [InlineData("DB1.DBX10")]
    [InlineData("DB1.DBW10.3")]
    [InlineData("M0.8")]
    public void S7AddressParser_ShouldReject_InvalidBitFormats(string address)
    {
        var parser = new S7AddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void FinsAddressParser_ShouldParse_DmWordAddress()
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse("DM100");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("DM");
        result.Content.StartAddress.Should().Be(100);
        result.Content.BitOffset.Should().Be(-1);
        result.Content.DataType.Should().Be(PlcDataType.Word);
        result.Content.DeviceCode.Should().Be(0x82);
    }

    [Fact]
    public void FinsAddressParser_ShouldParse_CioBitAddress()
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse("CIO10.3");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("CIO");
        result.Content.StartAddress.Should().Be(10);
        result.Content.BitOffset.Should().Be(3);
        result.Content.DataType.Should().Be(PlcDataType.Bit);
        result.Content.DeviceCode.Should().Be(0x30);
    }

    [Fact]
    public void FinsAddressParser_ShouldParse_EmBankAddress()
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse("EM1 100");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("EM");
        result.Content.DbNumber.Should().Be(1);
        result.Content.StartAddress.Should().Be(100);
        result.Content.BitOffset.Should().Be(-1);
        result.Content.DataType.Should().Be(PlcDataType.Word);
        result.Content.DeviceCode.Should().Be(0xA1);
    }

    [Theory]
    [InlineData("EM1.100")]
    [InlineData("E1.100")]
    [InlineData("EM1 100")]
    public void FinsAddressParser_ShouldParse_EmBankAddressAliases(string address)
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("EM");
        result.Content.DbNumber.Should().Be(1);
        result.Content.StartAddress.Should().Be(100);
        result.Content.DeviceCode.Should().Be(0xA1);
    }

    [Fact]
    public void FinsAddressParser_ShouldParse_DAliasAsDm()
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse("D100");

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content.Should().NotBeNull();
        result.Content!.AreaType.Should().Be("DM");
        result.Content.DeviceCode.Should().Be(0x82);
    }

    [Theory]
    [InlineData("XAB", 0xAB, PlcDataType.Bit, 0x9C)]
    [InlineData("WFF", 0xFF, PlcDataType.Word, 0xB4)]
    [InlineData("BA0", 0xA0, PlcDataType.Bit, 0xA0)]
    [InlineData("YFF", 0xFF, PlcDataType.Bit, 0x9D)]
    [InlineData("SWAB", 0xAB, PlcDataType.Word, 0xB5)]
    [InlineData("DXFF", 0xFF, PlcDataType.Bit, 0xA2)]
    public void McAddressParser_ShouldParse_HexAddressesStartingWithAF(
        string address,
        int expectedStartAddress,
        PlcDataType expectedDataType,
        byte expectedDeviceCode)
    {
        var parser = new McAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.StartAddress.Should().Be(expectedStartAddress);
        result.Content.DataType.Should().Be(expectedDataType);
        result.Content.DeviceCode.Should().Be(expectedDeviceCode);
    }

    [Theory]
    [InlineData("W80000000")]
    [InlineData("D16777216")]
    public void McAddressParser_ShouldReject_OutOfRangeOrNegativeHexAddress(string address)
    {
        var parser = new McAddressParser();

        parser.Parse(address).IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("EM10.100", 10, 0xAA)]
    [InlineData("EMA.100", 10, 0xAA)]
    [InlineData("EMF.100", 15, 0xAF)]
    [InlineData("EM15.100", 15, 0xAF)]
    public void FinsAddressParser_ShouldParse_DecimalAndHexEmBanks(string address, int expectedBank, byte expectedCode)
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.AreaType.Should().Be("EM");
        result.Content.DbNumber.Should().Be(expectedBank);
        result.Content.DeviceCode.Should().Be(expectedCode);
    }

    [Fact]
    public void FinsAddressParser_ShouldApplyCounterOffsetAndRejectOverflowWithoutThrowing()
    {
        var parser = new FinsAddressParser();

        var cnt = parser.Parse("CNT10");
        cnt.IsSuccess.Should().BeTrue(cnt.Message);
        FinsAddressParser.GetProtocolStartAddress(cnt.Content!).Should().Be((ushort)(0x8000 + 10));

        var tim = parser.Parse("TIM10");
        tim.IsSuccess.Should().BeTrue(tim.Message);
        FinsAddressParser.GetProtocolStartAddress(tim.Content!).Should().Be(10);

        parser.TryParse("DM100.99999999999999", out _).Should().BeFalse();
        parser.TryParse("EM99999999999999.100", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("A0.1", "A", 0, 1, PlcDataType.Bit, 0x82)]
    [InlineData("E2.5", "E", 2, 5, PlcDataType.Bit, 0x81)]
    [InlineData("DB1.DBR4", "DB", 4, -1, PlcDataType.Float, 0x84)]
    public void S7AddressParser_ShouldParse_GermanAliasesAndFloatDb(
        string address,
        string expectedArea,
        int expectedStart,
        int expectedBit,
        PlcDataType expectedType,
        byte expectedCode)
    {
        var parser = new S7AddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.AreaType.Should().Be(expectedArea);
        result.Content.StartAddress.Should().Be(expectedStart);
        result.Content.BitOffset.Should().Be(expectedBit);
        result.Content.DataType.Should().Be(expectedType);
        result.Content.DeviceCode.Should().Be(expectedCode);
    }

    [Theory]
    [InlineData("DB0.DBW0")]
    [InlineData("DB65536.DBW0")]
    [InlineData("T0.1")]
    [InlineData("C10.2")]
    public void S7AddressParser_ShouldReject_InvalidDbNumberOrTimerCounterBit(string address)
    {
        var parser = new S7AddressParser();

        parser.Parse(address).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void S7AddressParser_ShouldUseStandardTimerAndCounterAreaCodes()
    {
        var parser = new S7AddressParser();

        var timer = parser.Parse("T10");
        timer.IsSuccess.Should().BeTrue(timer.Message);
        timer.Content!.AreaType.Should().Be("T");
        timer.Content.DeviceCode.Should().Be(0x1D);

        var counter = parser.Parse("C20");
        counter.IsSuccess.Should().BeTrue(counter.Message);
        counter.Content!.AreaType.Should().Be("C");
        counter.Content.DeviceCode.Should().Be(0x1C);
    }

    [Theory]
    [InlineData("MB10", "MB10", PlcDataType.Byte)]
    [InlineData("MW10", "MW10", PlcDataType.Word)]
    [InlineData("MD10", "MD10", PlcDataType.DWord)]
    [InlineData("IB4", "IB4", PlcDataType.Byte)]
    [InlineData("QW8", "QW8", PlcDataType.Word)]
    [InlineData("DB1.DBB0", "DB1.DBB0", PlcDataType.Byte)]
    [InlineData("DB1.DBR4", "DB1.DBR4", PlcDataType.Float)]
    [InlineData("DB1.DBX10.3", "DB1.DBX10.3", PlcDataType.Bit)]
    public void S7AddressParser_ToAddressString_ShouldPreserveTypedPrefixOnRoundTrip(
        string input,
        string expectedFormatted,
        PlcDataType expectedDataType)
    {
        var parser = new S7AddressParser();

        var first = parser.Parse(input);
        first.IsSuccess.Should().BeTrue(first.Message);

        var formatted = parser.ToAddressString(first.Content!);
        formatted.Should().Be(expectedFormatted);

        var second = parser.Parse(formatted);
        second.IsSuccess.Should().BeTrue(second.Message);
        second.Content!.DataType.Should().Be(expectedDataType);
        second.Content!.StartAddress.Should().Be(first.Content!.StartAddress);
        second.Content!.BitOffset.Should().Be(first.Content!.BitOffset);
    }

    [Theory]
    [InlineData("V0.0", PlcDataType.Bit, 0, 0)]
    [InlineData("V12.7", PlcDataType.Bit, 12, 7)]
    [InlineData("VB10", PlcDataType.Byte, 10, -1)]
    [InlineData("VW100", PlcDataType.Word, 100, -1)]
    [InlineData("VD200", PlcDataType.DWord, 200, -1)]
    public void S7AddressParser_ShouldParse_VMemoryAsDb1AndRoundTrip(
        string address,
        PlcDataType expectedDataType,
        int expectedStart,
        int expectedBit)
    {
        var parser = new S7AddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.AreaType.Should().Be("V");
        result.Content.DbNumber.Should().Be(1);
        result.Content.DeviceCode.Should().Be(0x84);
        result.Content.DataType.Should().Be(expectedDataType);
        result.Content.StartAddress.Should().Be(expectedStart);
        result.Content.BitOffset.Should().Be(expectedBit);

        var formatted = parser.ToAddressString(result.Content);
        formatted.Should().Be(address.ToUpperInvariant());
        var roundTrip = parser.Parse(formatted);
        roundTrip.IsSuccess.Should().BeTrue(roundTrip.Message);
        roundTrip.Content!.DbNumber.Should().Be(1);
        roundTrip.Content.StartAddress.Should().Be(expectedStart);
        roundTrip.Content.BitOffset.Should().Be(expectedBit);
    }

    [Theory]
    [InlineData("V10")]
    [InlineData("V0.8")]
    [InlineData("V-1.0")]
    public void S7AddressParser_ShouldReject_AmbiguousOrInvalidVAddresses(string address)
    {
        var parser = new S7AddressParser();

        parser.Parse(address).IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("X0", 0)]
    [InlineData("X7", 7)]
    [InlineData("X10", 8)]
    [InlineData("Y17", 15)]
    [InlineData("Y20", 16)]
    public void McAddressParser_IqFOctalMode_ShouldParseOctalXYAndRoundTrip(string address, int expectedAddress)
    {
        var parser = new McAddressParser(McAddressMode.IqF_Octal);

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.StartAddress.Should().Be(expectedAddress);
        result.Content.DataType.Should().Be(PlcDataType.Bit);
        parser.ToAddressString(result.Content).Should().Be(address);
    }

    [Theory]
    [InlineData("X8")]
    [InlineData("X9")]
    [InlineData("Y8")]
    [InlineData("Y9")]
    [InlineData("XAB")]
    public void McAddressParser_IqFOctalMode_ShouldRejectNonOctalXY(string address)
    {
        var parser = new McAddressParser(McAddressMode.IqF_Octal);

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Contain("IqF_Octal");
    }

    [Theory]
    [InlineData("TIM0", PlcDataType.Word, -1)]
    [InlineData("TIM10.0", PlcDataType.Bit, 0)]
    [InlineData("CNT5", PlcDataType.Word, -1)]
    [InlineData("CNT5.0", PlcDataType.Bit, 0)]
    public void FinsAddressParser_ShouldAllow_TimAndCntWithoutBitOrBitZero(
        string address,
        PlcDataType expectedDataType,
        int expectedBit)
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeTrue(result.Message);
        result.Content!.DataType.Should().Be(expectedDataType);
        result.Content.BitOffset.Should().Be(expectedBit);
    }

    [Theory]
    [InlineData("TIM10.1")]
    [InlineData("TIM10.15")]
    [InlineData("CNT5.1")]
    [InlineData("CNT5.15")]
    public void FinsAddressParser_ShouldReject_TimAndCntBitOffsetsOtherThanZero(string address)
    {
        var parser = new FinsAddressParser();

        var result = parser.Parse(address);

        result.IsSuccess.Should().BeFalse();
    }
}
