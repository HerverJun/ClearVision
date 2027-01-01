using ClearVision.PlcComm;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using FluentAssertions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Integration, TestLane.ReleaseManual, TestEvidenceType.IntegrationEvidence, TestOracleType.ExternalSystem, TestResourceRequirement.VirtualPlc, TestExpectedDuration.Long, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
[Trait("Category", "VirtualPLC")]
public class VirtualS7PlcConnectionTests
{
    [VirtualS7Theory]
    [InlineData("S7-200Smart", 0, 1)]
    [InlineData("S7-1200", 0, 1)]
    [InlineData("S7-300", 0, 2)]
    [InlineData("S7-400", 0, 3)]
    public async Task SiemensS7Client_ShouldConnectAndReadSeededDb1AcrossCpuSeries(
        string cpuQuery,
        int rack,
        int slot)
    {
        using var client = PlcClientFactory.CreateFromConnectionString(
            $"S7://{GetS7Host()}:{GetS7Port()}?cpu={cpuQuery}&rack={rack}&slot={slot}");
        client.ConnectTimeout = 3000;
        client.ReadTimeout = 3000;
        client.WriteTimeout = 3000;

        try
        {
            var connected = await client.ConnectAsync();
            connected.Should().BeTrue();

            var word = await client.ReadAsync<ushort>("DB1.DBW0");
            word.IsSuccess.Should().BeTrue(word.Message);
            word.Content.Should().Be(0x1234);
        }
        finally
        {
            await client.DisconnectAsync();
        }
    }

    [VirtualS7Fact]
    public async Task SiemensS7Client_ShouldReadAndWrite_V_DB_M_I_Q_And_String_OnVirtualPlc()
    {
        using var client = (SiemensS7Client)PlcClientFactory.CreateFromConnectionString(
            $"S7://{GetS7Host()}:{GetS7Port()}?cpu=S7-200Smart&rack=0&slot=1");
        client.ConnectTimeout = 3000;
        client.ReadTimeout = 3000;
        client.WriteTimeout = 3000;

        try
        {
            (await client.ConnectAsync()).Should().BeTrue();

            // 1. S7-200 Smart V 区读写（映射到 DB1）
            (await client.WriteAsync<bool>("V20.3", true)).IsSuccess.Should().BeTrue();
            var vBit = await client.ReadAsync<bool>("V20.3");
            vBit.IsSuccess.Should().BeTrue(vBit.Message);
            vBit.Content.Should().BeTrue();

            (await client.WriteAsync<byte>("VB21", 0xA5)).IsSuccess.Should().BeTrue();
            var vByte = await client.ReadAsync<byte>("VB21");
            vByte.IsSuccess.Should().BeTrue(vByte.Message);
            vByte.Content.Should().Be(0xA5);

            (await client.WriteAsync<ushort>("VW22", 0x4321)).IsSuccess.Should().BeTrue();
            var vWord = await client.ReadAsync<ushort>("VW22");
            vWord.IsSuccess.Should().BeTrue(vWord.Message);
            vWord.Content.Should().Be(0x4321);

            (await client.WriteAsync<uint>("VD24", 0x12345678u)).IsSuccess.Should().BeTrue();
            var vDWord = await client.ReadAsync<uint>("VD24");
            vDWord.IsSuccess.Should().BeTrue(vDWord.Message);
            vDWord.Content.Should().Be(0x12345678u);

            // 确认 V 区与 DB1 字节级映射一致
            var dbAlias = await client.ReadAsync<ushort>("DB1.DBW22");
            dbAlias.IsSuccess.Should().BeTrue(dbAlias.Message);
            dbAlias.Content.Should().Be(0x4321);

            // 2. DB2 / M / I / Q 读写
            (await client.WriteAsync<float>("DB2.DBD0", 12.5f)).IsSuccess.Should().BeTrue();
            var dbFloat = await client.ReadAsync<float>("DB2.DBD0");
            dbFloat.IsSuccess.Should().BeTrue(dbFloat.Message);
            dbFloat.Content.Should().BeApproximately(12.5f, 1e-4f);

            (await client.WriteAsync<ushort>("MW10", 7788)).IsSuccess.Should().BeTrue();
            var mw = await client.ReadAsync<ushort>("MW10");
            mw.IsSuccess.Should().BeTrue(mw.Message);
            mw.Content.Should().Be(7788);

            (await client.WriteAsync<bool>("Q0.1", true)).IsSuccess.Should().BeTrue();
            var qBit = await client.ReadAsync<bool>("Q0.1");
            qBit.IsSuccess.Should().BeTrue(qBit.Message);
            qBit.Content.Should().BeTrue();

            (await client.WriteAsync<byte>("IB4", 0x5A)).IsSuccess.Should().BeTrue();
            var iByte = await client.ReadAsync<byte>("IB4");
            iByte.IsSuccess.Should().BeTrue(iByte.Message);
            iByte.Content.Should().Be(0x5A);

            // 3. S7 STRING 读写
            var strWrite = await client.WriteS7StringAsync("DB2.DBB20", "CV_S7_OK", 32);
            strWrite.IsSuccess.Should().BeTrue(strWrite.Message);
            var strRead = await client.ReadStringAsync("DB2.DBB20", 32);
            strRead.IsSuccess.Should().BeTrue(strRead.Message);
            strRead.Content.Should().Be("CV_S7_OK");
        }
        finally
        {
            await client.DisconnectAsync();
        }
    }

    private sealed class VirtualS7FactAttribute : FactAttribute
    {
        public VirtualS7FactAttribute()
        {
            if (!ShouldRunVirtualS7Tests())
            {
                Skip = "Set CLEARVISION_RUN_VIRTUAL_S7_TESTS=1 with virtual_plc_s7.py running to execute virtual S7 tests.";
            }
        }
    }

    private sealed class VirtualS7TheoryAttribute : TheoryAttribute
    {
        public VirtualS7TheoryAttribute()
        {
            if (!ShouldRunVirtualS7Tests())
            {
                Skip = "Set CLEARVISION_RUN_VIRTUAL_S7_TESTS=1 with virtual_plc_s7.py running to execute virtual S7 tests.";
            }
        }
    }

    private static bool ShouldRunVirtualS7Tests() =>
        string.Equals(
            Environment.GetEnvironmentVariable("CLEARVISION_RUN_VIRTUAL_S7_TESTS"),
            "1",
            StringComparison.OrdinalIgnoreCase);

    private static string GetS7Host() =>
        Environment.GetEnvironmentVariable("CLEARVISION_VIRTUAL_S7_HOST") ?? "127.0.0.1";

    private static int GetS7Port()
    {
        var raw = Environment.GetEnvironmentVariable("CLEARVISION_VIRTUAL_S7_PORT");
        return int.TryParse(raw, out var port) ? port : 1102;
    }
}
