using System.Buffers;
using LZ4Managed.Reference;
using MessagePack;
using Xunit;
using Xunit.Abstractions;

namespace LZ4Managed.MessagePack.Tests;

/// <summary>
/// The managed LZ4 frame processor against MessagePack-CSharp v4's own (MessagePack.LZ4, native lz4) :
/// round trips, interoperability both ways, message boundaries in streams, decompression cap.
/// </summary>
public class FrameProcessorTests(ITestOutputHelper output)
{
    private static readonly MessagePackSerializerOptions s_plain = MessagePackSerializerOptions.Default;
    private static readonly MessagePackSerializerOptions s_managed = s_plain.WithLZ4ManagedFrame();
    private static readonly MessagePackSerializerOptions s_native = s_plain.WithLz4Frame();

    /// <summary>Messages from empty to several MB : compressible text, random bytes, numbers.</summary>
    public static IEnumerable<object[]> Payloads()
    {
        foreach (int size in new[] { 0, 10, 1000, 70_000, 300_000, 3 << 20 })
        {
            yield return [$"text-{size}", Text(size)];
        }

        yield return ["random-200KB", new[] { Convert.ToBase64String(TestData.Random(200_000, 1)) }];
        yield return ["one-string-1MB", new[] { System.Text.Encoding.UTF8.GetString(TestData.Text(1 << 20, 2)) }];
    }

    private static string[] Text(int size)
    {
        var words = new List<string>();
        int total = 0;
        var rng = new Random(size);
        while (total < size)
        {
            string word = $"item-{rng.Next(500)}-{(rng.Next(3) == 0 ? "lorem ipsum dolor" : "sit amet")}";
            words.Add(word);
            total += word.Length + 1;
        }

        return [.. words];
    }

    [Theory]
    [MemberData(nameof(Payloads))]
    public void RoundTrip_And_InteroperatesWithNative(string name, string[] payload)
    {
        byte[] managed = MessagePackSerializer.Serialize(payload, s_managed);
        byte[] native = MessagePackSerializer.Serialize(payload, s_native);

        Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(managed, s_managed));
        Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(managed, s_native));   // native reads managed
        Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(native, s_managed));   // managed reads native

        // a standard frame of the plain message, the same as the one-shot frame of the whole message
        byte[] plain = MessagePackSerializer.Serialize(payload, s_plain);
        Assert.True(plain.AsSpan().SequenceEqual(LZ4Frame.Decompress(managed)), $"{name} : frame content differs");
        byte[] expected = LZ4Frame.Compress(plain, new LZ4FrameOptions { ContentSize = true });
        Assert.True(expected.AsSpan().SequenceEqual(managed), $"{name} : frame differs from the one-shot frame");

        output.WriteLine($"{name} : plain {plain.Length:N0} B, managed {managed.Length:N0} B, native {native.Length:N0} B, " +
            $"identical to native : {managed.AsSpan().SequenceEqual(native)}");
    }

    [Fact]
    public async Task AllEntryPoints_WriteTheSameFrame()
    {
        string[] payload = Text(500_000);
        byte[] expected = LZ4Frame.Compress(MessagePackSerializer.Serialize(payload, s_plain), new LZ4FrameOptions { ContentSize = true });

        var writer = new ArrayBufferWriter<byte>();
        MessagePackSerializer.Serialize(writer, payload, s_managed);
        Assert.True(expected.AsSpan().SequenceEqual(writer.WrittenSpan), "IBufferWriter entry");

        using var stream = new MemoryStream();
        await MessagePackSerializer.SerializeAsync(stream, payload, s_managed);
        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()), "Stream entry");

        Assert.True(expected.AsSpan().SequenceEqual(MessagePackSerializer.Serialize(payload, s_managed)), "byte[] entry");
    }

    /// <summary>A stream giving at most a few bytes per read : messages arrive in many pieces.</summary>
    private sealed class TrickleStream(byte[] data, int maxRead) : Stream
    {
        private readonly MemoryStream _inner = new(data);
        private readonly Random _rng = new(maxRead);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, Math.Min(count, 1 + _rng.Next(maxRead)));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer[..Math.Min(buffer.Length, 1 + _rng.Next(maxRead))], cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task<List<string[]>> ReadMessages(byte[] data, MessagePackSerializerOptions options, int maxRead)
    {
        var messages = new List<string[]>();
        await foreach (string[] message in MessagePackSerializer.DeserializeMessagesAsync<string[]>(new TrickleStream(data, maxRead), options))
        {
            messages.Add(message);
        }

        return messages;
    }

    [Theory]
    [InlineData(7)]
    [InlineData(5000)]
    public async Task MessageStreams_InteroperateWithNative(int maxRead)
    {
        string[][] messages = [Text(100), Text(0), Text(200_000), Text(10), Text(1_000_000)];
        foreach (var (writerName, writerOptions) in new[] { ("managed", s_managed), ("native", s_native) })
        {
            using var stream = new MemoryStream();
            await MessagePackSerializer.SerializeMessagesAsync(stream, messages, writerOptions);
            byte[] data = stream.ToArray();
            foreach (var (readerName, readerOptions) in new[] { ("managed", s_managed), ("native", s_native) })
            {
                List<string[]> read = await ReadMessages(data, readerOptions, maxRead);
                Assert.True(read.Count == messages.Length, $"{writerName} -> {readerName} : {read.Count} messages");
                for (int i = 0; i < messages.Length; i++)
                {
                    Assert.Equal(messages[i], read[i]);
                }
            }
        }
    }

    [Fact]
    public void FindMessageEnd_ResumesAndMatchesFrameSize()
    {
        byte[] frame = MessagePackSerializer.Serialize(Text(300_000), s_plain.WithLZ4ManagedFrame(frameOptions: new LZ4FrameOptions { BlockChecksum = true, ContentChecksum = true }));
        var processor = new LZ4ManagedFrameProcessor();
        long position = 0;
        int steps = 0;
        for (int received = 0; ; received = Math.Min(frame.Length, received + 333))
        {
            bool complete = processor.TryFindMessageEnd(new ReadOnlySequence<byte>(frame, 0, received), ref position, out long length);
            steps++;
            if (complete)
            {
                Assert.Equal(frame.Length, length);
                break;
            }

            Assert.True(length > received && length <= frame.Length, $"received {received} : length {length}");
        }

        // trailing data after the frame (the next message) isn't part of it
        Assert.True(processor.TryFindMessageEnd(new ReadOnlySequence<byte>([.. frame, 1, 2, 3]), out long end));
        Assert.Equal(frame.Length, end);
        output.WriteLine($"{steps} steps");
    }

    [Fact]
    public void DecompressionCap_RefusesLargerContent()
    {
        string[] payload = Text(5000);
        var capped = s_plain.WithLZ4ManagedFrame(maxDecompressedSize: 1000);

        // with a content size (as written by both processors) : refused from the header
        byte[] managed = MessagePackSerializer.Serialize(payload, s_managed);
        byte[] native = MessagePackSerializer.Serialize(payload, s_native);
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(managed, capped));
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(native, capped));

        // without a content size (other LZ4 writers) : decoding stops at the cap
        byte[] unsized = LZ4Frame.Compress(MessagePackSerializer.Serialize(payload, s_plain));
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(unsized, capped));
        Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(unsized, s_managed));
    }

    [Fact]
    public void Dictionary_InteroperatesWithNative()
    {
        // the dictionary : typical content of the messages
        byte[] dictContent = MessagePackSerializer.Serialize(Text(30_000), s_plain);
        var dict = new LZ4Dictionary(dictContent);
        var managed = s_plain.WithLZ4ManagedFrame(dict, dictionaryId: 42);
        var native = s_plain.WithLz4Frame(dictContent, dictionaryId: 42);

        foreach (string[] payload in new[] { Text(30_000)[..20], Text(30_000)[..500], Text(200_000), Text(10) })
        {
            byte[] fromManaged = MessagePackSerializer.Serialize(payload, managed);
            byte[] fromNative = MessagePackSerializer.Serialize(payload, native);
            Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(fromManaged, managed));
            Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(fromManaged, native));   // native reads managed
            Assert.Equal(payload, MessagePackSerializer.Deserialize<string[]>(fromNative, managed));   // managed reads native
            int plain = MessagePackSerializer.Serialize(payload, s_managed).Length;
            output.WriteLine($"{payload.Length} strings : {plain} B without dictionary, managed {fromManaged.Length} B, native {fromNative.Length} B with");
        }

        // short messages similar to the dictionary : much smaller with it
        string[] small = Text(30_000)[..50];
        Assert.True(MessagePackSerializer.Serialize(small, managed).Length * 3 < MessagePackSerializer.Serialize(small, s_managed).Length);

        // another dictionary, or none : refused from the frame header (dictionary ID)
        byte[] frame = MessagePackSerializer.Serialize(small, managed);
        var other = s_plain.WithLZ4ManagedFrame(new LZ4Dictionary(dictContent), dictionaryId: 7);
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(frame, other));
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(frame, s_managed));
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(frame, s_plain.WithLz4Frame(dictContent, dictionaryId: 7)));
    }

    [Fact]
    public void InvalidInput_IsRefused()
    {
        byte[] plain = MessagePackSerializer.Serialize(Text(1000), s_plain);
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(plain, s_managed));   // no passthrough

        byte[] frame = MessagePackSerializer.Serialize(Text(10_000), s_managed);
        Assert.Throws<MessagePackSerializationException>(() => MessagePackSerializer.Deserialize<string[]>(frame[..^5], s_managed));
        frame[frame.Length / 2] ^= 0x40;
        Assert.ThrowsAny<Exception>(() => MessagePackSerializer.Deserialize<string[]>(frame, s_managed));   // corrupted block, or bad msgpack
    }
}
