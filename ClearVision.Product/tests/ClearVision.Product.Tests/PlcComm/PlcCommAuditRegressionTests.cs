using System.Text;
using ClearVision.PlcComm;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public sealed class PlcCommAuditRegressionTests
{
    [Fact]
    public async Task ReadAsyncBool_OnMultiByteWordBuffer_ShouldCheckAllBytes()
    {
        using var client = new StubPlcClient
        {
            ReadHandler = (_, _) => Task.FromResult(OperateResult<byte[]>.Success([0x00, 0x01]))
        };
        await client.ConnectAsync();

        var result = await client.ReadAsync<bool>("DB1.DBW0");

        result.IsSuccess.Should().BeTrue();
        result.Content.Should().BeTrue();
    }

    [Fact]
    public async Task WriteStringAsync_ByteOrientedProtocol_ShouldNotPadOddAsciiLength()
    {
        byte[]? captured = null;
        using var client = new StubPlcClient
        {
            WriteHandler = (_, data) =>
            {
                captured = data;
                return Task.FromResult(OperateResult.Success());
            }
        };
        await client.ConnectAsync();

        var emptyResult = await client.WriteStringAsync("DB1.DBB0", string.Empty);
        emptyResult.IsSuccess.Should().BeFalse();

        var oddResult = await client.WriteStringAsync("DB1.DBB0", "ABC");
        oddResult.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Length.Should().Be(3);
        Encoding.ASCII.GetString(captured).Should().Be("ABC");
    }

    [Fact]
    public async Task WriteStringAsync_WordOrientedProtocol_ShouldPadOddAsciiLength()
    {
        byte[]? captured = null;
        using var client = new StubPlcClient
        {
            WordAlignedStringWrite = true,
            WriteHandler = (_, data) =>
            {
                captured = data;
                return Task.FromResult(OperateResult.Success());
            }
        };
        await client.ConnectAsync();

        var oddResult = await client.WriteStringAsync("D100", "ABC");
        oddResult.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Length.Should().Be(4);
        Encoding.ASCII.GetString(captured, 0, 3).Should().Be("ABC");
        captured[3].Should().Be(0);
    }

    [Fact]
    public async Task SiemensS7Client_WriteStringAsync_ShouldPreserveExistingS7StringMaxLenHeader()
    {
        using var client = new RecordingS7Client(existingHeader: [16, 2]);
        await client.ConnectAsync();

        var result = await client.WriteStringAsync("DB1.DBB0", "ABC");

        result.IsSuccess.Should().BeTrue(result.Message);
        client.LastWrittenBytes.Should().NotBeNull();
        client.LastWrittenBytes.Should().Equal(16, 3, (byte)'A', (byte)'B', (byte)'C');
    }

    [Fact]
    public async Task SiemensS7Client_MultiBitWritePastMaxAddress_ShouldFailBeforeWritingAnyBit()
    {
        using var client = new RecordingS7Client();
        await client.ConnectAsync();

        var result = await client.WriteAsync("DB1.DBX65535.6", new byte[] { 1, 1, 1, 1 });

        result.IsSuccess.Should().BeFalse();
        client.WrittenBitAddresses.Should().BeEmpty();
    }

    [Fact]
    public async Task McAndFinsClients_TypedAccess_ShouldRejectWordBoolByteWritesAndBitMultiByteAccess()
    {
        using var mc = new MitsubishiMcClient("127.0.0.1");
        using var fins = new OmronFinsClient("127.0.0.1");

        (await mc.WriteAsync<bool>("D100", true)).IsSuccess.Should().BeFalse();
        (await mc.WriteAsync<byte>("D100", 1)).IsSuccess.Should().BeFalse();
        (await mc.WriteAsync<short>("M10", 1)).IsSuccess.Should().BeFalse();
        (await mc.ReadAsync<int>("M10")).IsSuccess.Should().BeFalse();

        (await fins.WriteAsync<bool>("DM100", true)).IsSuccess.Should().BeFalse();
        (await fins.WriteAsync<byte>("DM100", 1)).IsSuccess.Should().BeFalse();
        (await fins.WriteAsync<short>("CIO10.0", 1)).IsSuccess.Should().BeFalse();
        (await fins.ReadAsync<int>("CIO10.0")).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ConnectAsync_WhenDisposedConcurrently_ShouldDisconnectInsteadOfLeaking()
    {
        var enteredConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubPlcClient
        {
            ConnectGate = async () =>
            {
                enteredConnect.TrySetResult();
                await releaseConnect.Task;
            }
        };

        var connectTask = Task.Run(() => client.ConnectAsync());
        await enteredConnect.Task;

        client.Dispose();
        releaseConnect.TrySetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => connectTask);
        client.DisconnectCount.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public void PlcClientFactory_ShouldApplyS7DefaultSlots_McAddressMode_AndFinsNodeNumbers()
    {
        PlcClientFactory.GetDefaultSlot(SiemensCpuType.S71200).Should().Be(1);
        PlcClientFactory.GetDefaultSlot(SiemensCpuType.S71500).Should().Be(1);
        PlcClientFactory.GetDefaultSlot(SiemensCpuType.S7300).Should().Be(2);
        PlcClientFactory.GetDefaultSlot(SiemensCpuType.S7400).Should().Be(3);

        using var mc = (MitsubishiMcClient)PlcClientFactory.CreateFromConnectionString("MC://127.0.0.1:5002?mcAddressMode=IqF_Octal");
        mc.AddressMode.Should().Be(McAddressMode.IqF_Octal);

        using var fins = (OmronFinsClient)PlcClientFactory.CreateFromConnectionString("FINS://127.0.0.1:9600?localNode=12&remoteNode=3");
        fins.LocalNode.Should().Be(12);
        fins.RemoteNode.Should().Be(3);

        var badFins = () => PlcClientFactory.CreateFromConnectionString("FINS://127.0.0.1:9600?localNode=255");
        badFins.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CommunicationProfileValidator_ShouldEnforceModbusBitDataTypes_AndMcOctalAddresses()
    {
        var profiles = new List<PlcExecutionResourceProfile>
        {
            new()
            {
                Id = "mb-bit-mismatch",
                Enabled = true,
                Protocol = "MODBUS_TCP",
                Host = "127.0.0.1",
                Port = 502,
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "0",
                        DataType = "Word",
                        CanRead = true,
                        AllowedFunctionCodes = ["ReadCoils"],
                        MaxElementCount = 1
                    }
                ]
            },
            new()
            {
                Id = "mc-octal-bad",
                Enabled = true,
                Protocol = "MC",
                Host = "127.0.0.1",
                Port = 5002,
                McAddressMode = "IqF_Octal",
                Bindings =
                [
                    new PlcExecutionResourceBinding
                    {
                        Address = "X8",
                        DataType = "Bool",
                        CanRead = true,
                        MaxElementCount = 1
                    }
                ]
            }
        };

        var errors = CommunicationProfileValidator.ValidateAll(profiles, [], []);

        errors.Should().Contain(e => e.Field == "plcProfiles[0].bindings[0].dataType");
        errors.Should().Contain(e => e.Field == "plcProfiles[1].bindings[0].address");
    }

    [Fact]
    public async Task CommunicationProfileService_TestDraft_ShouldWarnUnverifiedProtocolWhenNoProbeAddress_WithoutPersistingOrClearingPools()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = Task.Run(async () =>
        {
            try
            {
                using var c1 = await listener.AcceptTcpClientAsync();
                using var c2 = await listener.AcceptTcpClientAsync();
            }
            catch { }
        });

        var tempPath = Path.Combine(Path.GetTempPath(), $"cv_m2_draft_{Guid.NewGuid():N}.json");
        try
        {
            var cfg = new JsonConfigurationService(NullLogger<JsonConfigurationService>.Instance, tempPath);
            var coordinator = Substitute.For<ICommunicationLifecycleCoordinator>();
            var svc = new CommunicationProfileService(cfg, coordinator, NullLogger<CommunicationProfileService>.Instance);

            var modbusRes = await svc.TestPlcDraftAsync(new PlcExecutionResourceProfile
            {
                Protocol = "MODBUS_TCP",
                Host = "127.0.0.1",
                Port = port,
                UnitId = 1
            });

            modbusRes.Success.Should().BeTrue(modbusRes.Message);
            modbusRes.VerifiedProtocol.Should().BeFalse();
            modbusRes.Warning.Should().Be(CommunicationProfileService.UnverifiedProtocolWarning);

            var mcRes = await svc.TestPlcDraftAsync(new PlcExecutionResourceProfile
            {
                Protocol = "MC",
                Host = "127.0.0.1",
                Port = port
            });

            mcRes.Success.Should().BeTrue(mcRes.Message);
            mcRes.VerifiedProtocol.Should().BeFalse();
            mcRes.Warning.Should().Be(CommunicationProfileService.UnverifiedProtocolWarning);

            await coordinator.DidNotReceive().OnProfilesUpdatedAsync(Arg.Any<ExecutionResourceProfilesConfig>(), Arg.Any<CancellationToken>());
            File.Exists(tempPath).Should().BeFalse();
        }
        finally
        {
            listener.Stop();
            await acceptTask;
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private sealed class StubPlcClient : PlcBaseClient
    {
        public StubPlcClient() : base(NullLogger.Instance)
        {
            ByteTransform = BigEndianTransform.Instance;
        }

        public override int DefaultPort => 502;
        protected override bool UsesManagedTcpTransport => false;
        public bool WordAlignedStringWrite { get; init; }
        protected override bool RequiresWordAlignedStringWrite(string address) => WordAlignedStringWrite;
        private bool _connected;
        public override bool IsConnected => _connected;
        public int DisconnectCount { get; private set; }
        public Func<Task>? ConnectGate { get; init; }
        public Func<string, ushort, Task<OperateResult<byte[]>>>? ReadHandler { get; init; }
        public Func<string, byte[], Task<OperateResult>>? WriteHandler { get; init; }

        protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
        {
            if (ConnectGate != null)
            {
                await ConnectGate();
            }

            _connected = true;
            return true;
        }

        protected override Task DisconnectCoreAsync()
        {
            _connected = false;
            DisconnectCount++;
            return Task.CompletedTask;
        }

        protected override Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct) =>
            ReadHandler != null
                ? ReadHandler(address, length)
                : Task.FromResult(OperateResult<byte[]>.Success(Array.Empty<byte>()));

        protected override Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct) =>
            WriteHandler != null
                ? WriteHandler(address, value)
                : Task.FromResult(OperateResult.Success());
    }

    private sealed class RecordingS7Client : SiemensS7Client
    {
        private readonly byte[] _existingHeader;

        public RecordingS7Client(byte[]? existingHeader = null)
            : base("127.0.0.1", SiemensCpuType.S71200, 0, 1, NullLogger.Instance)
        {
            _existingHeader = existingHeader ?? [0, 0];
        }

        public List<string> WrittenBitAddresses { get; } = [];
        public byte[]? LastWrittenBytes { get; private set; }

        protected override Task<bool> ConnectCoreAsync(CancellationToken ct) => Task.FromResult(true);

        protected override Task DisconnectCoreAsync() => Task.CompletedTask;

        public override bool IsConnected => true;

        protected override Task<OperateResult<byte[]>> ReadBytesProtocolAsync(string address, ushort byteCount, CancellationToken ct)
        {
            var result = new byte[byteCount];
            Array.Copy(_existingHeader, 0, result, 0, Math.Min(_existingHeader.Length, byteCount));
            return Task.FromResult(OperateResult<byte[]>.Success(result));
        }

        protected override Task<OperateResult> WriteBoolProtocolAsync(string address, bool value, CancellationToken ct)
        {
            WrittenBitAddresses.Add(address);
            return Task.FromResult(OperateResult.Success());
        }

        protected override Task<OperateResult> WriteBytesProtocolAsync(string address, byte[] value, CancellationToken ct)
        {
            LastWrittenBytes = value;
            return Task.FromResult(OperateResult.Success());
        }
    }
}
