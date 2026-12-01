namespace WinUpkeep.Tests.Ipc;

using System.IO;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using WinUpkeep.Core.Models;
using WinUpkeep.Ipc;
using Xunit;

public sealed class NdjsonPipeChannelTests
{
    private const string TestToken = "test-auth-token-0000000000000001";

    [Fact]
    public async Task Roundtrip_AllSixIpcMessageTypes_PreservesFieldsAndCamelCaseEnums()
    {
        var timestamp = new DateTime(2026, 12, 1, 6, 30, 0, DateTimeKind.Utc);
        IpcMessage[] messages =
        [
            new AuthMessage(1, TestToken),
            new RunBatchMessage([
                new BatchPackageTarget("Git.Git", "Git", "2.40.0", "2.42.0", "winget"),
                new BatchPackageTarget("Microsoft.PowerToys", "PowerToys", "0.80.0", "0.81.0")
            ]),
            new CancelRequestMessage(),
            new LogEventMessage(timestamp, "Git.Git", "Downloading installer...", IsError: false),
            new LogEventMessage(timestamp, "Git.Git", "Warning line", IsError: true),
            new StatusUpdateMessage("Git.Git", PackageStatus.ManualUpgradeRequired, unchecked((int)0x8A150114), "Interactive prompt required"),
            new BatchResultMessage(
                new Dictionary<string, UpgradeResult>
                {
                    ["Git.Git"] = new UpgradeResult(PackageStatus.Success, 0),
                    ["Bad.Pkg"] = new UpgradeResult(PackageStatus.Failed, 1, "Exit code 1")
                },
                WasCancelled: true,
                FatalError: "None")
        ];

        await using var buffer = new MemoryStream();
        await using (var writerChannel = new NdjsonPipeChannel(buffer, leaveOpen: true))
        {
            foreach (var msg in messages)
            {
                await writerChannel.WriteAsync(msg);
            }
        }

        var wireText = Encoding.UTF8.GetString(buffer.ToArray());
        Assert.Contains("\"type\":\"auth\"", wireText);
        Assert.Contains("\"type\":\"runBatch\"", wireText);
        Assert.Contains("\"type\":\"cancelRequest\"", wireText);
        Assert.Contains("\"type\":\"logEvent\"", wireText);
        Assert.Contains("\"type\":\"statusUpdate\"", wireText);
        Assert.Contains("\"type\":\"batchResult\"", wireText);
        Assert.Contains("\"status\":\"manualUpgradeRequired\"", wireText);

        buffer.Position = 0;
        await using var readerChannel = new NdjsonPipeChannel(buffer, leaveOpen: true);
        var roundtripped = new List<IpcMessage>();
        while (await readerChannel.ReadAsync() is { } item)
        {
            roundtripped.Add(item);
        }

        Assert.Equal(messages.Length, roundtripped.Count);
        Assert.Equal(messages[0], roundtripped[0]);

        var batch = Assert.IsType<RunBatchMessage>(roundtripped[1]);
        Assert.Equal(2, batch.Targets.Count);
        Assert.Equal("Git.Git", batch.Targets[0].Id);
        Assert.Equal("winget", batch.Targets[0].SourceName);
        Assert.Null(batch.Targets[1].SourceName);

        Assert.Equal(messages[2], roundtripped[2]);
        Assert.Equal(messages[3], roundtripped[3]);
        Assert.Equal(messages[4], roundtripped[4]);
        Assert.Equal(messages[5], roundtripped[5]);

        var result = Assert.IsType<BatchResultMessage>(roundtripped[6]);
        Assert.True(result.WasCancelled);
        Assert.Equal("None", result.FatalError);
        Assert.Equal(PackageStatus.Success, result.Results["Git.Git"].Status);
        Assert.Equal(PackageStatus.Failed, result.Results["Bad.Pkg"].Status);
    }

    [Fact]
    public async Task ReadAsync_CoalescedFramesInSingleRead_ReadsAllFramesAndPreservesLeftover()
    {
        var f1 = Encoding.UTF8.GetBytes("{\"type\":\"auth\",\"protocolVersion\":1,\"token\":\"" + TestToken + "\"}\n");
        var f2 = Encoding.UTF8.GetBytes("{\"type\":\"cancelRequest\"}\n");
        var f3 = Encoding.UTF8.GetBytes("{\"type\":\"logEvent\",\"timestampUtc\":\"2026-12-01T00:00:00Z\",\"packageId\":\"Git.Git\",\"message\":\"ok\",\"isError\":false}\n");

        int splitPoint = f3.Length / 2;
        byte[] chunk1 = [.. f1, .. f2, .. f3[..splitPoint]];
        byte[] chunk2 = f3[splitPoint..];

        await using var stream = new ScriptedReadStream(chunk1, chunk2);
        await using var channel = new NdjsonPipeChannel(stream, leaveOpen: true);

        var m1 = Assert.IsType<AuthMessage>(await channel.ReadAsync());
        Assert.Equal(TestToken, m1.Token);

        Assert.IsType<CancelRequestMessage>(await channel.ReadAsync());
        Assert.Equal(1, stream.ReadCallCount);

        var m3 = Assert.IsType<LogEventMessage>(await channel.ReadAsync());
        Assert.Equal("Git.Git", m3.PackageId);
        Assert.Equal(2, stream.ReadCallCount);

        Assert.Null(await channel.ReadAsync());
    }

    [Fact]
    public async Task ReadAsync_FragmentedOneToThreeByteChunks_ReassemblesCrlfAndLfFrames()
    {
        var payload =
            "{\"type\":\"cancelRequest\"}\r\n" +
            "{\"type\":\"logEvent\",\"timestampUtc\":\"2026-12-01T00:00:00Z\",\"packageId\":\"A.B\",\"message\":\"hi\",\"isError\":true}\n";
        var bytes = Encoding.UTF8.GetBytes(payload);

        var chunks = new List<byte[]>();
        for (int i = 0, step = 1; i < bytes.Length; i += step, step = (step % 3) + 1)
        {
            int len = Math.Min(step, bytes.Length - i);
            chunks.Add(bytes[i..(i + len)]);
        }

        await using var stream = new ScriptedReadStream(chunks.ToArray());
        await using var channel = new NdjsonPipeChannel(stream, leaveOpen: true);

        Assert.IsType<CancelRequestMessage>(await channel.ReadAsync());
        var log = Assert.IsType<LogEventMessage>(await channel.ReadAsync());
        Assert.Equal("A.B", log.PackageId);
        Assert.True(log.IsError);
        Assert.Null(await channel.ReadAsync());
    }

    [Fact]
    public async Task WriteAsync_FrameExceedingMaxFrameBytes_ThrowsInvalidDataException()
    {
        var oversized = new LogEventMessage(
            DateTime.UtcNow,
            "Git.Git",
            new string('x', IpcProtocolDefaults.MaxFrameBytes));

        await using var ms = new MemoryStream();
        await using var channel = new NdjsonPipeChannel(ms, leaveOpen: true);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await channel.WriteAsync(oversized));
    }

    [Fact]
    public async Task ReadAsync_FrameExceedingMaxFrameBytesBeforeNewline_ThrowsInvalidDataException()
    {
        var chunk = new byte[65_536];
        Array.Fill(chunk, (byte)'a');
        var chunks = Enumerable.Repeat(chunk, 17).ToArray(); // 1,114,112 bytes > 1 MiB without '\n'

        await using var stream = new ScriptedReadStream(chunks);
        await using var channel = new NdjsonPipeChannel(stream, leaveOpen: true);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await channel.ReadAsync());
    }

    [Theory]
    [InlineData("{not valid json\n", typeof(JsonException))]
    [InlineData("{\"type\":\"cancelRequest\",\"type\":\"cancelRequest\"}\n", typeof(JsonException))]
    [InlineData("{\"type\":\"cancelRequest\",\"extra\":1}\n", typeof(JsonException))]
    [InlineData("{\"type\":\"runBatch\",\"targets\":[{\"id\":\"Git.Git\",\"extraField\":true}]}\n", typeof(JsonException))]
    [InlineData("{\"type\":\"statusUpdate\",\"packageId\":\"Git.Git\",\"status\":3}\n", typeof(JsonException))]
    [InlineData("{\"type\":\"unknownMessage\"}\n", typeof(JsonException))]
    [InlineData("{\"protocolVersion\":1,\"token\":\"" + TestToken + "\"}\n", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"runBatch\",\"targets\":[]}\n", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"runBatch\",\"targets\":[null]}\n", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"batchResult\",\"results\":{\"Git.Git\":null}}\n", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"auth\",\"protocolVersion\":2,\"token\":\"" + TestToken + "\"}\n", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"auth\",\"protocolVersion\":1,\"token\":\"short\"}\n", typeof(InvalidDataException))]
    [InlineData("\n", typeof(InvalidDataException))]
    [InlineData("\r\n", typeof(InvalidDataException))]
    [InlineData("   \n", typeof(InvalidDataException))]
    [InlineData("null\n", typeof(InvalidDataException))]
    public async Task ReadAsync_MalformedOrInvalidFrames_FailLoud(string rawFrame, Type expectedExceptionType)
    {
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(rawFrame));
        await using var channel = new NdjsonPipeChannel(ms, leaveOpen: true);

        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => await channel.ReadAsync());
        Assert.IsAssignableFrom(expectedExceptionType, ex);
    }

    [Fact]
    public async Task ReadAsync_OutOfOrderTypeDiscriminator_DeserializesWhenValid()
    {
        var raw = $"{{\"protocolVersion\":1,\"token\":\"{TestToken}\",\"type\":\"auth\"}}\n";
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(raw));
        await using var channel = new NdjsonPipeChannel(ms, leaveOpen: true);

        var msg = Assert.IsType<AuthMessage>(await channel.ReadAsync());
        Assert.Equal(1, msg.ProtocolVersion);
        Assert.Equal(TestToken, msg.Token);
    }

    [Fact]
    public async Task ReadAsync_TruncatedEofWithoutNewline_ThrowsEndOfStreamException()
    {
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("{\"type\":\"cancelRequest\"}"));
        await using var channel = new NdjsonPipeChannel(ms, leaveOpen: true);

        await Assert.ThrowsAsync<EndOfStreamException>(async () => await channel.ReadAsync());
    }

    [Fact]
    public async Task ReadAsync_CleanEofAtFrameBoundary_ReturnsNull()
    {
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("{\"type\":\"cancelRequest\"}\n"));
        await using var channel = new NdjsonPipeChannel(ms, leaveOpen: true);

        Assert.IsType<CancelRequestMessage>(await channel.ReadAsync());
        Assert.Null(await channel.ReadAsync());
    }

    [Fact]
    public async Task WriteAsync_SixteenConcurrentWriters_ProducesSixteenIntactLines()
    {
        var pipe = new Pipe();
        await using var writerChannel = new NdjsonPipeChannel(Stream.Null, pipe.Writer.AsStream(), leaveOpen: false);
        await using var readerChannel = new NdjsonPipeChannel(pipe.Reader.AsStream(), Stream.Null, leaveOpen: false);

        var tasks = Enumerable.Range(0, 16).Select(i =>
            writerChannel.WriteAsync(new LogEventMessage(
                DateTime.UtcNow,
                $"Pkg.{i}",
                $"Concurrent message payload #{i} with enough text to exercise buffer writes.")).AsTask());

        await Task.WhenAll(tasks);
        await pipe.Writer.CompleteAsync();

        var receivedIds = new HashSet<string>();
        while (await readerChannel.ReadAsync() is { } msg)
        {
            var log = Assert.IsType<LogEventMessage>(msg);
            receivedIds.Add(log.PackageId);
        }

        Assert.Equal(16, receivedIds.Count);
    }

    [Fact]
    public async Task ReadAsync_ExactMaxLineLength_SucceedsAndExceedingThrowsInvalidDataException()
    {
        const int maxBytes = 1_048_576;
        string prefix = "{\"type\":\"logEvent\",\"timestampUtc\":\"2026-12-01T00:00:00Z\",\"packageId\":\"Git.Git\",\"message\":\"";
        string suffix = "\",\"isError\":false}";
        int overhead = Encoding.UTF8.GetByteCount(prefix) + Encoding.UTF8.GetByteCount(suffix);
        string exactPayload = prefix + new string('a', maxBytes - overhead) + suffix + "\n";

        await using (var exactMs = new MemoryStream(Encoding.UTF8.GetBytes(exactPayload)))
        await using (var exactChannel = new NdjsonPipeChannel(exactMs, leaveOpen: true))
        {
            var msg = Assert.IsType<LogEventMessage>(await exactChannel.ReadAsync());
            Assert.Equal(maxBytes - overhead, msg.Message.Length);
        }

        string oversizedPayload = prefix + new string('a', maxBytes - overhead + 1) + suffix + "\n";
        await using var oversizedMs = new MemoryStream(Encoding.UTF8.GetBytes(oversizedPayload));
        await using var oversizedChannel = new NdjsonPipeChannel(oversizedMs, leaveOpen: true);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await oversizedChannel.ReadAsync());
    }

    [Fact]
    public async Task DisposeAsync_LeaveOpenFalseAndTrue_DisposesOrPreservesStreamAccordingly()
    {
        var preservedStream = new MemoryStream();
        var leaveOpenChannel = new NdjsonPipeChannel(preservedStream, leaveOpen: true);
        await leaveOpenChannel.DisposeAsync();
        Assert.True(preservedStream.CanRead);
        await preservedStream.DisposeAsync();

        var ownedStream = new MemoryStream();
        var closingChannel = new NdjsonPipeChannel(ownedStream, leaveOpen: false);
        await closingChannel.DisposeAsync();
        Assert.False(ownedStream.CanRead);
    }

    private sealed class ScriptedReadStream(params byte[][] chunks) : Stream
    {
        private int _index;

        public int ReadCallCount { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCallCount++;
            if (_index >= chunks.Length)
            {
                return ValueTask.FromResult(0);
            }

            var chunk = chunks[_index++];
            if (chunk.Length > buffer.Length)
            {
                chunk.AsSpan(0, buffer.Length).CopyTo(buffer.Span);
                chunks[--_index] = chunk[buffer.Length..];
                return ValueTask.FromResult(buffer.Length);
            }

            chunk.CopyTo(buffer.Span);
            return ValueTask.FromResult(chunk.Length);
        }
    }
}
