using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Mitsubishi;
using ClearVision.PlcComm.Omron;
using FluentAssertions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Integration, TestLane.ReleaseManual, TestEvidenceType.IntegrationEvidence, TestOracleType.ExternalSystem, TestResourceRequirement.VirtualPlc, TestExpectedDuration.Long, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
[Collection("PLC Operator Integration")]
public class HalfPacketIntegrationTests
{
    [Fact]
    public async Task MitsubishiMcClient_WriteAsync_WithFragmentedResponse_ShouldSucceed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var serverTask = ServeMcWriteAsync(listener, cts.Token);

        using var client = new MitsubishiMcClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ConnectTimeout = 15000,
            ReadTimeout = 15000,
            WriteTimeout = 15000
        };

        var connected = await client.ConnectAsync(cts.Token);
        connected.Should().BeTrue();

        var writeResult = await client.WriteAsync("D100", new byte[] { 0x12, 0x34 }, cts.Token);
        writeResult.IsSuccess.Should().BeTrue(writeResult.Message);

        await serverTask;
    }

    [Fact]
    public async Task MitsubishiMcClient_ReadAsync_WithFragmentedHeaderAndPayload_ShouldSucceed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var serverTask = ServeMcReadAsync(listener, cts.Token);

        using var client = new MitsubishiMcClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ConnectTimeout = 15000,
            ReadTimeout = 15000,
            WriteTimeout = 15000
        };

        var connected = await client.ConnectAsync(cts.Token);
        connected.Should().BeTrue();

        var readResult = await client.ReadAsync("D100", 1, cts.Token);
        readResult.IsSuccess.Should().BeTrue(readResult.Message);
        readResult.Content.Should().Equal(0x12, 0x34);

        await serverTask;
    }

    [Fact]
    public async Task OmronFinsClient_WriteAsync_WithFragmentedHandshakeAndResponse_ShouldSucceed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var serverTask = ServeFinsWriteAsync(listener, cts.Token);

        using var client = new OmronFinsClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ConnectTimeout = 15000,
            ReadTimeout = 15000,
            WriteTimeout = 15000
        };

        var connected = await client.ConnectAsync(cts.Token);
        connected.Should().BeTrue();

        var writeResult = await client.WriteAsync("DM100", new byte[] { 0x00, 0x01 }, cts.Token);
        writeResult.IsSuccess.Should().BeTrue(writeResult.Message);

        await serverTask;
    }

    [Fact]
    public async Task OmronFinsClient_ReadAsync_WithFragmentedPayload_ShouldSucceed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var serverTask = ServeFinsReadAsync(listener, cts.Token);

        using var client = new OmronFinsClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ConnectTimeout = 15000,
            ReadTimeout = 15000,
            WriteTimeout = 15000
        };

        var connected = await client.ConnectAsync(cts.Token);
        connected.Should().BeTrue();

        var readResult = await client.ReadAsync("DM100", 1, cts.Token);
        readResult.IsSuccess.Should().BeTrue(readResult.Message);
        readResult.Content.Should().NotBeNull();
        readResult.Content.Should().Equal(0x12, 0x34);

        await serverTask;
    }

    [Fact]
    public async Task OmronFinsClient_ConnectAsync_WhenServerReturns16ByteErrorRejection_ShouldFailImmediatelyWithRealCode()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = server.GetStream();
            var handshakeRequest = new byte[20];
            await ReadExactAsync(stream, handshakeRequest, cts.Token);

            // 16 字节 FINS/TCP 拒绝帧（ErrorCode = 0x20: 所有连接已满），绝不发送后 8 字节
            var rejection = new byte[16];
            rejection[0] = 0x46;
            rejection[1] = 0x49;
            rejection[2] = 0x4E;
            rejection[3] = 0x53;
            BinaryPrimitives.WriteUInt32BigEndian(rejection.AsSpan(4, 4), 8u);
            BinaryPrimitives.WriteUInt32BigEndian(rejection.AsSpan(8, 4), 1u);
            BinaryPrimitives.WriteUInt32BigEndian(rejection.AsSpan(12, 4), 0x20u);
            await stream.WriteAsync(rejection, cts.Token);
            await stream.FlushAsync(cts.Token);
            // 保持 TCP 不立即关闭，验证客户端不会死等 10s 超时
            await Task.Delay(500, cts.Token);
        }, cts.Token);

        using var client = new OmronFinsClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ConnectTimeout = 8000,
            ReadTimeout = 8000,
            WriteTimeout = 8000
        };

        PlcErrorEventArgs? capturedError = null;
        client.ErrorOccurred += (_, args) => capturedError = args;

        var sw = Stopwatch.StartNew();
        var connected = await client.ConnectAsync(cts.Token);
        sw.Stop();

        connected.Should().BeFalse();
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        capturedError.Should().NotBeNull();
        capturedError!.Message.Should().Contain("0x00000020");

        await serverTask;
    }

    [Fact]
    public async Task MitsubishiMcClient_ReadAsync_WithInvalidSubHeader_ShouldForceDisconnect()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = server.GetStream();
            _ = await ReadMcFrameAsync(stream, cts.Token);

            // 返回错误的副头 0xDEAD（不是 0x00D0）
            var corrupted = BuildMcReadResponse(0x12, 0x34);
            corrupted[0] = 0xAD;
            corrupted[1] = 0xDE;
            await stream.WriteAsync(corrupted, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        using var client = new MitsubishiMcClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ReconnectPolicy = new ReconnectPolicy { Enabled = false }
        };

        (await client.ConnectAsync(cts.Token)).Should().BeTrue();
        var readResult = await client.ReadAsync("D100", 1, cts.Token);

        readResult.IsSuccess.Should().BeFalse();
        client.IsConnected.Should().BeFalse();
        await serverTask;
    }

    [Fact]
    public async Task OmronFinsClient_ReadAsync_WithMismatchedSid_ShouldForceDisconnect()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = server.GetStream();

            var handshakeRequest = new byte[20];
            await ReadExactAsync(stream, handshakeRequest, cts.Token);
            await stream.WriteAsync(BuildFinsNodeAddressResponse(0x22, 0x11), cts.Token);
            await stream.FlushAsync(cts.Token);

            var request = await ReadFinsWrappedFrameAsync(stream, cts.Token);
            var response = BuildFinsReadResponse(request, new byte[] { 0x12, 0x34 });
            // 故意篡改响应 SID（位于 FINS 头 offset 16 + 9 = 25）
            response[25] = (byte)(response[25] ^ 0xFF);
            await stream.WriteAsync(response, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        using var client = new OmronFinsClient(IPAddress.Loopback.ToString())
        {
            Port = port,
            ReconnectPolicy = new ReconnectPolicy { Enabled = false }
        };

        (await client.ConnectAsync(cts.Token)).Should().BeTrue();
        var readResult = await client.ReadAsync("DM100", 1, cts.Token);

        readResult.IsSuccess.Should().BeFalse();
        readResult.Message.Should().Contain("SID");
        client.IsConnected.Should().BeFalse();
        await serverTask;
    }

    [Fact]
    public async Task MitsubishiMcClient_ShouldAutoChunkOver960Words_AndWriteOddString()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observedReadChunks = new List<(int Start, ushort Count)>();
        byte[]? capturedOddStringPayload = null;

        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = server.GetStream();

            // 接收两次分片读请求（960 + 40 = 1000 Words）
            for (var chunk = 0; chunk < 2; chunk++)
            {
                var req = await ReadMcFrameAsync(stream, cts.Token);
                var start = req[15] | (req[16] << 8) | (req[17] << 16);
                var count = BinaryPrimitives.ReadUInt16LittleEndian(req.AsSpan(19, 2));
                observedReadChunks.Add((start, count));

                var payload = new byte[count * 2];
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(i * 2, 2), (ushort)(start + i));
                }

                await stream.WriteAsync(BuildMcReadResponse(payload), cts.Token);
                await stream.FlushAsync(cts.Token);
            }

            // 接收奇数字符串 "OK1" 写入（应自动补 '\0' 为 4 字节 = 2 Words）
            var writeReq = await ReadMcFrameAsync(stream, cts.Token);
            capturedOddStringPayload = writeReq[21..];
            await stream.WriteAsync(BuildMcWriteResponse(), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        using var client = new MitsubishiMcClient(IPAddress.Loopback.ToString()) { Port = port };
        (await client.ConnectAsync(cts.Token)).Should().BeTrue();

        var readResult = await client.ReadAsync("D100", 1000, cts.Token);
        readResult.IsSuccess.Should().BeTrue(readResult.Message);
        readResult.Content!.Length.Should().Be(2000);
        observedReadChunks.Should().Equal((100, (ushort)960), (1060, (ushort)40));
        BinaryPrimitives.ReadUInt16LittleEndian(readResult.Content.AsSpan(0, 2)).Should().Be(100);
        BinaryPrimitives.ReadUInt16LittleEndian(readResult.Content.AsSpan(1998, 2)).Should().Be(1099);

        var writeStringResult = await client.WriteStringAsync("D200", "OK1", cts.Token);
        writeStringResult.IsSuccess.Should().BeTrue(writeStringResult.Message);
        capturedOddStringPayload.Should().Equal((byte)'O', (byte)'K', (byte)'1', 0x00);

        await serverTask;
    }

    [Fact]
    public async Task OmronFinsClient_ShouldAutoChunkOver960Words_AndWriteOddString()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observedReadChunks = new List<(ushort Start, ushort Count)>();
        byte[]? capturedOddStringPayload = null;

        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            using var stream = server.GetStream();

            var handshakeRequest = new byte[20];
            await ReadExactAsync(stream, handshakeRequest, cts.Token);
            await stream.WriteAsync(BuildFinsNodeAddressResponse(0x22, 0x11), cts.Token);
            await stream.FlushAsync(cts.Token);

            // 接收两次分片读请求（960 + 40 = 1000 Words）
            for (var chunk = 0; chunk < 2; chunk++)
            {
                var req = await ReadFinsWrappedFrameAsync(stream, cts.Token);
                var start = BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(16 + 13, 2));
                var count = BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(16 + 16, 2));
                observedReadChunks.Add((start, count));

                var payload = new byte[count * 2];
                for (var i = 0; i < count; i++)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(i * 2, 2), (ushort)(start + i));
                }

                await stream.WriteAsync(BuildFinsReadResponse(req, payload), cts.Token);
                await stream.FlushAsync(cts.Token);
            }

            // 接收奇数字符串 "OK1" 写入（自动补 '\0' 为 4 字节）
            var writeReq = await ReadFinsWrappedFrameAsync(stream, cts.Token);
            capturedOddStringPayload = writeReq[(16 + 18)..];
            await stream.WriteAsync(BuildFinsWriteResponse(writeReq), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        using var client = new OmronFinsClient(IPAddress.Loopback.ToString()) { Port = port };
        (await client.ConnectAsync(cts.Token)).Should().BeTrue();

        var readResult = await client.ReadAsync("DM100", 1000, cts.Token);
        readResult.IsSuccess.Should().BeTrue(readResult.Message);
        readResult.Content!.Length.Should().Be(2000);
        observedReadChunks.Should().Equal(((ushort)100, (ushort)960), ((ushort)1060, (ushort)40));
        BinaryPrimitives.ReadUInt16BigEndian(readResult.Content.AsSpan(0, 2)).Should().Be(100);
        BinaryPrimitives.ReadUInt16BigEndian(readResult.Content.AsSpan(1998, 2)).Should().Be(1099);

        var writeStringResult = await client.WriteStringAsync("DM200", "OK1", cts.Token);
        writeStringResult.IsSuccess.Should().BeTrue(writeStringResult.Message);
        capturedOddStringPayload.Should().Equal((byte)'O', (byte)'K', (byte)'1', 0x00);

        await serverTask;
    }

    private static async Task ServeMcWriteAsync(TcpListener listener, CancellationToken ct)
    {
        using var server = await listener.AcceptTcpClientAsync(ct);
        using var stream = server.GetStream();

        _ = await ReadMcFrameAsync(stream, ct);
        var response = BuildMcWriteResponse();
        await WriteInChunksAsync(stream, response, ct, 1, 2, 3);
    }

    private static async Task ServeMcReadAsync(TcpListener listener, CancellationToken ct)
    {
        using var server = await listener.AcceptTcpClientAsync(ct);
        using var stream = server.GetStream();

        _ = await ReadMcFrameAsync(stream, ct);
        var response = BuildMcReadResponse(0x12, 0x34);
        await WriteInChunksAsync(stream, response, ct, 2, 2, 3, 1);
    }

    private static async Task ServeFinsWriteAsync(TcpListener listener, CancellationToken ct)
    {
        using var server = await listener.AcceptTcpClientAsync(ct);
        using var stream = server.GetStream();

        var handshakeRequest = new byte[20];
        await ReadExactAsync(stream, handshakeRequest, ct);
        var handshakeResponse = BuildFinsNodeAddressResponse(clientNode: 0x22, serverNode: 0x11);
        await WriteInChunksAsync(stream, handshakeResponse, ct, 3, 5, 4);

        var request = await ReadFinsWrappedFrameAsync(stream, ct);
        var writeResponse = BuildFinsWriteResponse(request);
        await WriteInChunksAsync(stream, writeResponse, ct, 2, 6, 4, 3);
    }

    private static async Task ServeFinsReadAsync(TcpListener listener, CancellationToken ct)
    {
        using var server = await listener.AcceptTcpClientAsync(ct);
        using var stream = server.GetStream();

        var handshakeRequest = new byte[20];
        await ReadExactAsync(stream, handshakeRequest, ct);
        var handshakeResponse = BuildFinsNodeAddressResponse(clientNode: 0x22, serverNode: 0x11);
        await WriteInChunksAsync(stream, handshakeResponse, ct, 4, 4, 4);

        var request = await ReadFinsWrappedFrameAsync(stream, ct);
        var readResponse = BuildFinsReadResponse(request, new byte[] { 0x12, 0x34 });
        await WriteInChunksAsync(stream, readResponse, ct, 5, 5, 5, 5);
    }

    private static async Task<byte[]> ReadMcFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[9];
        await ReadExactAsync(stream, header, ct);
        var dataLength = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(7, 2));

        var trailingLength = dataLength;
        var frame = new byte[header.Length + trailingLength];
        Array.Copy(header, frame, header.Length);

        if (trailingLength > 0)
            await ReadExactAsync(stream, frame.AsMemory(header.Length, trailingLength), ct);

        return frame;
    }

    private static async Task<byte[]> ReadFinsWrappedFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[16];
        await ReadExactAsync(stream, header, ct);
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        length.Should().BeGreaterOrEqualTo(0);
        var payloadLength = Math.Max(0, length - 8);

        var frame = new byte[16 + payloadLength];
        Array.Copy(header, frame, header.Length);

        if (payloadLength > 0)
            await ReadExactAsync(stream, frame.AsMemory(16, payloadLength), ct);

        return frame;
    }

    private static async Task WriteInChunksAsync(NetworkStream stream, byte[] payload, CancellationToken ct, params int[] chunkSizes)
    {
        var offset = 0;

        foreach (var size in chunkSizes)
        {
            if (offset >= payload.Length)
                break;

            var toWrite = Math.Min(size, payload.Length - offset);
            await stream.WriteAsync(payload.AsMemory(offset, toWrite), ct);
            await stream.FlushAsync(ct);
            offset += toWrite;
            await Task.Delay(10, ct);
        }

        if (offset < payload.Length)
        {
            await stream.WriteAsync(payload.AsMemory(offset), ct);
            await stream.FlushAsync(ct);
        }
    }

    private static async Task ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.Slice(totalRead), ct);
            if (read == 0)
                throw new IOException("Connection closed before expected bytes were received.");

            totalRead += read;
        }
    }

    private static byte[] BuildMcWriteResponse()
    {
        var response = new byte[11];
        response[0] = 0xD0;
        response[1] = 0x00;
        response[2] = 0x00;
        response[3] = 0xFF;
        response[4] = 0xFF;
        response[5] = 0x03;
        response[6] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(7, 2), 2);
        response[9] = 0x00;
        response[10] = 0x00;
        return response;
    }

    private static byte[] BuildMcReadResponse(params byte[] data)
    {
        var response = new byte[11 + data.Length];
        response[0] = 0xD0;
        response[1] = 0x00;
        response[2] = 0x00;
        response[3] = 0xFF;
        response[4] = 0xFF;
        response[5] = 0x03;
        response[6] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(response.AsSpan(7, 2), (ushort)(2 + data.Length));
        response[9] = 0x00;
        response[10] = 0x00;
        if (data.Length > 0)
            data.CopyTo(response, 11);
        return response;
    }

    private static byte[] BuildFinsNodeAddressResponse(byte clientNode, byte serverNode)
    {
        var response = new byte[24];
        response[0] = 0x46;
        response[1] = 0x49;
        response[2] = 0x4E;
        response[3] = 0x53;
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(4, 4), 16u);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(8, 4), 1u);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(12, 4), 0u);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(16, 4), clientNode);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(20, 4), serverNode);
        return response;
    }

    private static byte[] BuildFinsWriteResponse(byte[] request)
    {
        var finsFrame = new byte[14];
        finsFrame[0] = 0xC0;
        finsFrame[1] = 0x00;
        finsFrame[2] = 0x02;
        finsFrame[3] = 0x00;
        finsFrame[4] = GetFinsRequestClientNode(request);
        finsFrame[5] = 0x00;
        finsFrame[6] = 0x00;
        finsFrame[7] = GetFinsRequestServerNode(request);
        finsFrame[8] = 0x00;
        finsFrame[9] = GetFinsRequestSid(request);
        finsFrame[10] = 0x01;
        finsFrame[11] = 0x02;
        finsFrame[12] = 0x00;
        finsFrame[13] = 0x00;
        return WrapFinsTcpFrame(finsFrame);
    }

    private static byte[] BuildFinsReadResponse(byte[] request, byte[] data)
    {
        var finsFrame = new byte[14 + data.Length];
        finsFrame[0] = 0xC0;
        finsFrame[1] = 0x00;
        finsFrame[2] = 0x02;
        finsFrame[3] = 0x00;
        finsFrame[4] = GetFinsRequestClientNode(request);
        finsFrame[5] = 0x00;
        finsFrame[6] = 0x00;
        finsFrame[7] = GetFinsRequestServerNode(request);
        finsFrame[8] = 0x00;
        finsFrame[9] = GetFinsRequestSid(request);
        finsFrame[10] = 0x01;
        finsFrame[11] = 0x01;
        finsFrame[12] = 0x00;
        finsFrame[13] = 0x00;
        data.CopyTo(finsFrame, 14);
        return WrapFinsTcpFrame(finsFrame);
    }

    private static byte GetFinsRequestClientNode(byte[] request) => request[23];

    private static byte GetFinsRequestServerNode(byte[] request) => request[20];

    private static byte GetFinsRequestSid(byte[] request) => request[25];

    private static byte[] WrapFinsTcpFrame(byte[] finsFrame)
    {
        var response = new byte[16 + finsFrame.Length];
        response[0] = 0x46;
        response[1] = 0x49;
        response[2] = 0x4E;
        response[3] = 0x53;
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(4, 4), (uint)(8 + finsFrame.Length));
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(8, 4), 2u);
        BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(12, 4), 0u);
        finsFrame.CopyTo(response, 16);
        return response;
    }
}
