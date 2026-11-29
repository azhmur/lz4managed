# lz4managed

A fully managed C# port of the [LZ4](https://github.com/lz4/lz4) compression library (block and frame formats), ported
from the native reference implementation in the `lz4` git submodule (`lz4/lib/lz4.c`, `lz4hc.c`, `lz4frame.c`, v1.11.2).

The port keeps the reference algorithms unchanged: **its compressed output is byte-identical to native lz4** for every
level and parameter, for blocks and frames. Tests check this against the native library built from the same submodule.

## API

```csharp
using LZ4Managed;

int bound = LZ4Codec.CompressBound(src.Length);
byte[] dst = new byte[bound];

int size   = LZ4Codec.Compress(src, dst);                  // LZ4_compress_default()
int sizeA  = LZ4Codec.Compress(src, dst, acceleration: 8); // LZ4_compress_fast()
int sizeHC = LZ4Codec.CompressHC(src, dst, level: 9);      // LZ4_compress_HC(), levels 2..12
int sizeFD = LZ4Codec.CompressHC(src, dst, 12, favorDecompressionSpeed: true); // + LZ4_favorDecompressionSpeed()

int n = LZ4Codec.Decompress(compressed, output);           // LZ4_decompress_safe() : < 0 on malformed input
```

All methods take `ReadOnlySpan<byte>` / `Span<byte>`. They return 0 (compression) or a negative error code
(decompression: -1 malformed, -2 output too small, -3 offset out of range), the same values native lz4 returns.
`Decompress` is safe against malicious input: it never reads or writes outside the spans it was given.

### Frame format

The frame format is the format of `.lz4` files: a header, blocks, optional checksums and an end mark.
Use it to exchange data with other LZ4 tools and libraries.

```csharp
byte[] frame = LZ4Frame.Compress(src);                       // LZ4F_compressFrame(), default options
byte[] hc    = LZ4Frame.Compress(src, new LZ4FrameOptions
{
    CompressionLevel = 9,                                    // < 2 : fast (negative : acceleration), 2..12 : HC
    BlockSize = LZ4FrameBlockSize.Max256KB,                  // 64 KB (default), 256 KB, 1 MB, 4 MB
    IndependentBlocks = false,                               // linked blocks (default) : better ratio
    ContentChecksum = true, BlockChecksum = false, ContentSize = true,
});

int written = LZ4Frame.Compress(src, dst, options);          // 0 if dst is too small ; LZ4Frame.MaxCompressedSize() bounds it
byte[] data = LZ4Frame.Decompress(frame);                    // all frames (concatenated, skippable frames skipped)
byte[] limited = LZ4Frame.Decompress(frame, maxDecompressedSize: 1 << 20); // cap total output at 1 MiB
bool ok     = LZ4Frame.TryDecompress(frame, output, out int n);   // false if output is too small
LZ4FrameInfo info = LZ4Frame.GetFrameInfo(frame);            // header : content size, block size, flags...
```

Frame decompression throws `InvalidDataException` on invalid input: truncated or corrupted frames, checksum mismatches,
or a wrong content size. It checks everything the native `LZ4F_decompress()` checks.
The array overload checks declared sizes against the available input and decodes each frame once. For frames of
unknown size, a growing pooled buffer holds both the decoded data and its linked-block history. The optional
`maxDecompressedSize` limit applies across concatenated frames.

### Buffer writers

Every one-shot method also has an overload that appends to an `IBufferWriter<byte>` (`ArrayBufferWriter`, `PipeWriter`...):

```csharp
var writer = new ArrayBufferWriter<byte>();
int  size  = LZ4Frame.Compress(src, writer, options);       // same frame as the span overload
long n     = LZ4Frame.Decompress(frame, writer);            // all frames, appended
int  sizeB = LZ4Codec.Compress(src, writer);                // also CompressHC(src, writer, level)
int  m     = LZ4Codec.Decompress(block, writer, maxSize);   // < 0 on error, nothing appended
```

- **Frame compression:** written block by block. The writer is asked for at most a block size plus 8 bytes at a time, not
  for the whole frame.
- **Frame decompression:**
  - With a content size in the header, a frame is decoded in place into one span of that size, and committed once it is
    checked. A size that the input can't produce (over 255 bytes per input byte) is never requested.
  - Frames of independent blocks without a content size are decoded in place, block by block.
  - Linked blocks without a content size are decoded into a pooled buffer holding their 64 KB history, then copied to the
    writer. This copy costs about 13% on compressible data.
  - On an error, data from the frames before it (and blocks of a frame without content size) stays in the writer.
  - `maxDecompressedSize` caps the content appended, to guard against decompression bombs. A frame whose header declares
    more is refused before anything is decoded or requested. Other frames stop decoding at the cap.
- **Block methods:** ask for the whole bound (`CompressBound`, or `maxSize` to decompress).
- **Sequences:** `LZ4Frame.Compress(in ReadOnlySequence<byte>, writer)` gives the same frame as for contiguous content.
  `LZ4Frame.Decompress(in ReadOnlySequence<byte>, writer)` decodes a sequence of several segments with an
  `LZ4FrameDecompressor`, without copying it first.

### Dictionaries

A dictionary is content typical of the data, for example a sample message. The first 64 KB of each frame can reference
it, which helps most with small messages: in the tests, a 1,500-byte message similar to the dictionary compresses to
47 bytes, against 1,334 without it.

```csharp
var dictionary = new LZ4Dictionary(sample);                       // keeps the last 64 KB ; thread-safe, reusable
byte[] frame = LZ4Frame.Compress(src, new LZ4FrameOptions { Dictionary = dictionary, DictionaryId = 42 });
byte[] data  = LZ4Frame.Decompress(frame, dictionary);            // also TryDecompress, writers, sequences, streams

int size = LZ4Codec.Compress(src, dst, dictionary);               // blocks : LZ4_loadDictSlow + LZ4_compress_fast_continue
int n    = LZ4Codec.Decompress(block, output, dictionary.Content.Span);   // LZ4_decompress_safe_usingDict
```

- **Native equivalents:** `LZ4Dictionary` is `LZ4F_createCDict()`. Frames are byte-identical to
  `LZ4F_compressFrame_usingCDict()`, and blocks to `LZ4_loadDictSlow()` then `LZ4_compress_fast_continue()`.
- **Every entry point:** the encoder stream, `LZ4FrameCompressor`, the decoder stream and `LZ4FrameDecompressor` all take
  the dictionary.
- **Dictionary ID:** frames only carry `DictionaryId` if you set it. The decoders don't check it, as native doesn't.
- **HC levels (2 and more):** compression with a dictionary isn't ported yet and throws `NotSupportedException`.
  Decompression works for frames and blocks from any level.

### Building blocks for framing protocols

For serializers, RPC and message queues, which wrap each message in a frame:

```csharp
// content in any number of pieces, into spans the caller provides (as BrotliEncoder) : identical frames
using var compressor = new LZ4FrameCompressor(options, contentSize);   // reusable : compressor.Reset(...)
OperationStatus status = compressor.Compress(piece, destination, out int consumed, out int written, isFinalBlock);
compressor.Compress(piece, bufferWriter, isFinalBlock);                // or appended to an IBufferWriter<byte>

// frames in any number of pieces, into spans the caller provides (as BrotliDecoder)
using var decompressor = new LZ4FrameDecompressor(dictionary, maxDecompressedSize);
status = decompressor.Decompress(piece, destination, out consumed, out written);   // Done at the end of each frame
decompressor.Decompress(piece, bufferWriter);                          // or appended ; FrameInProgress : truncated?

bool ok = LZ4Frame.TryGetFrameInfo(header, out LZ4FrameInfo? info);    // no exception
long position = 0;                                                     // kept between calls while the buffer grows
bool whole = LZ4Frame.TryFindFrameEnd(received, ref position, out long length);
```

- **`LZ4FrameCompressor`:** builds `LZ4FrameEncoderStream`'s frames, which is now a thin wrapper over it.
  - A call needs room for one block, at most `OutputBound` bytes (a block size plus 35). Otherwise it returns
    `DestinationTooSmall` after consuming what it could.
  - The output is byte-identical to `LZ4Frame.Compress` of the whole content, however the content and the destinations
    are split.
- **`LZ4FrameDecompressor`:** checks everything the one-shot decoder checks, with the same result however the input
  and the destinations are split.
  - It returns `Done` at the end of each frame, `NeedMoreData` once the input is consumed, or `DestinationTooSmall`.
  - Blocks that arrive whole in one piece are decoded in place, others are gathered first.
  - Independent blocks go straight into a destination that has room for a block. Linked blocks go through a 64 KB
    history buffer.
  - Invalid input throws `InvalidDataException`; call `Reset()` to use the decompressor again.
- **`TryFindFrameEnd`:** finds the end of a frame from its headers, without decoding. It's for protocols that must know
  when a whole message has arrived. With the resumed `position`, the walk costs one pass over the block headers in
  total, even when the frame arrives in many small reads. If the frame is incomplete, `length` is the smallest size it
  can still have.

### MessagePack-CSharp v4 (prototype)

`lz4managed.MessagePack/` is a prototype `MessagePackMessageProcessor` for MessagePack-CSharp v4, built on the release
candidate `4.0.0-rc.1`. It follows v4's own `Lz4FrameProcessor` (package `MessagePack.LZ4`, native lz4 through
`NativeCompressions`): every message is a standard LZ4 frame with its content size, there is a 64 MB cap by default,
and the processor marks the message boundaries itself.

```csharp
var options = MessagePackSerializerOptions.Default.WithLZ4ManagedFrame();   // instead of .WithLz4Frame()
var withDict = MessagePackSerializerOptions.Default.WithLZ4ManagedFrame(dictionary, dictionaryId: 42);   // .WithLz4Frame(dict, 42)
```

- **Encoding:** a message of one segment is compressed in one pass. Other messages, and the serializer's own write
  buffers (`TryEncode<TWriteBuffer>`), go through `LZ4FrameCompressor`, one per thread.
- **Decoding:** messages are decoded into one pooled buffer, sized from the content size in the frame header.
  Messages of several segments go through `LZ4FrameDecompressor`.
- **Dictionaries:** a frame whose dictionary ID differs from the processor's is refused, as v4 does.
- **Message boundaries:** `TryFindMessageEnd` uses `TryFindFrameEnd`.

The tests in `lz4managed.MessagePack.Tests/` check it against v4's native processor:
- each reads the other's messages, single messages as well as message streams read 7 bytes at a time;
- with a dictionary, too: each reads the other's messages, the sizes are the same, and a wrong dictionary ID is
  refused;
- every serializer entry point writes the one-shot frame of the message;
- the cap holds, and invalid input is refused.

The frames are valid but not always byte-identical to the native processor's. v4 compresses with native lz4's
incremental API, which flags a single-block frame as linked and finds slightly different matches in larger messages.

Throughput against the native processor (indicative: best of 7 short runs, i7-12700K, text-like string arrays):

| Message | Serialize | Deserialize |
|---|---|---|
| 1 KB | +16% | +64% |
| 14 KB | +1% | +7% |
| 223 KB | 0% | −6% |
| 3.5 MB | −3% | −2% |

Small messages gain most, probably because the managed code skips the cost of calling into native code.

### Streams

```csharp
using (var file = File.Create("data.lz4"))
using (var lz4 = new LZ4FrameEncoderStream(file, new LZ4FrameOptions { CompressionLevel = 9 }))
{
    input.CopyTo(lz4);                                       // frame completed on dispose
}

using (var lz4 = new LZ4FrameDecoderStream(File.OpenRead("data.lz4")))
{
    lz4.CopyTo(output);                                      // all frames of the file
}
```

`LZ4FrameEncoderStream` writes the same frame as `LZ4Frame.Compress` (and native `LZ4F_compressFrame()`) would for the
whole content, whatever the sizes of the writes:
- **Memory:** about twice the block size. Blocks are compressed as they fill, with a sliding window as history.
- **Holding back:** a full block is compressed once more data follows, or when the stream is closed. A frame of a
  single block is compressed differently, so the stream can't commit earlier.
- **`Flush()`:** flushes the underlying stream, but doesn't end the current block.
- **Content size:** to store it in the header (`ContentSize = true`), declare it to the constructor. The stream
  checks it.

`LZ4FrameDecoderStream` decodes block by block, with the same checks as `LZ4Frame.Decompress`, and keeps 64 KB of history
for linked blocks. An independent uncompressed block can be read straight into the caller's buffer when it fits.
Both streams support async I/O (`WriteAsync`, `ReadAsync`, `DisposeAsync`).
An already-canceled read or write leaves the stream usable. If an underlying read or write is interrupted, dispose
the LZ4 stream because the underlying stream may have transferred part of the frame.

Both streams reuse memory: their buffers come from `ArrayPool<byte>.Shared`, and the encoder's LZ4 state (pinned hash
tables, 16 KB fast or 336 KB HC) comes from an internal pool. Everything goes back to its pool on dispose, so dispose
streams to benefit. Pooled buffers aren't cleared when returned, as usual with `ArrayPool`.

What is ported:

| Native | Managed | Notes |
|---|---|---|
| `LZ4_compress_fast` / `_default` | `LZ4Codec.Compress` | acceleration 1..65537, limited output when `dst` < bound |
| `LZ4_compress_HC` | `LZ4Codec.CompressHC` | lz4mid (2), hash chain (3-9, pattern analysis at 9), optimal parser (10-12) |
| `LZ4_favorDecompressionSpeed` | `favorDecompressionSpeed:` | levels 10-12 |
| `LZ4_decompress_safe` | `LZ4Codec.Decompress` | fast loop (wild copies, 64-byte copies) + safe loop, as the x64 build |
| `LZ4_compressBound` | `LZ4Codec.CompressBound` | |
| `LZ4F_compressFrame` | `LZ4Frame.Compress` | all preferences except `nbWorkers` (multi-threading) : block size, linked / independent blocks, checksums, content size, dictionary ID, levels, favorDecSpeed |
| `LZ4F_compressFrameBound` | `LZ4Frame.MaxCompressedSize` | |
| `LZ4F_decompress` | `LZ4Frame.Decompress` / `TryDecompress` | one-shot : all frames of the input into one buffer |
| `LZ4F_getFrameInfo` | `LZ4Frame.GetFrameInfo` | |
| frame streaming | `LZ4FrameEncoderStream` | output of `LZ4F_compressFrame()` on the whole content, any write sizes, any length |
| `LZ4F_decompress` by segments | `LZ4FrameDecoderStream`, `LZ4FrameDecompressor` | any length, any pieces |
| `LZ4F_createCDict` + `LZ4F_compressFrame_usingCDict` | `LZ4Dictionary`, `LZ4FrameOptions.Dictionary` | fast levels |
| `LZ4F_decompress_usingDict` | `Decompress(..., dictionary)` | all decoders |
| `LZ4_loadDictSlow` + `LZ4_compress_fast_continue` | `LZ4Codec.Compress(src, dst, dictionary)` | |
| `LZ4_decompress_safe_usingDict` | `LZ4Codec.Decompress(src, dst, dictionary)` | external dictionary mode, or prefix when it precedes dst |

Not ported (yet):
- the incremental `LZ4F_compressUpdate()` API, whose output depends on how the input is split, and its raw
  dictionary mode (`LZ4F_compressBegin_usingDict()`);
- compression with a dictionary at HC levels (2 and more);
- multi-threaded frame compression;
- `destSize` / fill-output modes, and partial decompression.

One-shot APIs are limited to `LZ4Codec.MaxInputSize` (about 2 GB); the streams aren't.

## Layout

| Path | Content |
|---|---|
| `lz4/` | git submodule : reference C implementation |
| `lz4managed/` | the managed library (`LZ4Managed.dll`) |
| `lz4managed/Internal/LZ4Fast.cs` | port of `LZ4_compress_generic_validated()` (byU16 / byU32 tables, JIT-specialized by generic value-type directives) |
| `lz4managed/Internal/LZ4HC.cs` | port of `lz4hc.c` (single-shot) |
| `lz4managed/Internal/LZ4Decoder.cs` | port of `LZ4_decompress_generic()` |
| `lz4managed/Internal/LZ4FrameEncoder.cs` | port of `LZ4F_compressFrame()` (frame header, blocks, footer) ; block encoder shared with the encoder stream |
| `lz4managed/LZ4FrameEncoderStream.cs`, `LZ4FrameDecoderStream.cs` | frame streams |
| `lz4managed/Internal/LZ4FrameDecoder.cs` | frame decoder, with the checks of `LZ4F_decompress()` |
| `System.IO.Hashing.XxHash32` | standard XXH32 implementation for frame checksums |
| `native/lz4native.proj` | builds the reference DLL from the submodule using MSVC x64 and `native/build-native.cmd` |
| `shared/` | P/Invoke bindings to the native library, test data generators |
| `lz4managed.Tests/` | validation of the managed port against the native implementation (xunit) |
| `lz4managed.Benchmarks/` | throughput comparison managed vs native |
| `lz4managed.Demo/` | GitHub JSON vs. MessagePack with a trained LZ4 dictionary |
| `lz4managed.MessagePack/` | prototype LZ4 frame processor for MessagePack-CSharp v4 (RC) |
| `lz4managed.MessagePack.Tests/` | the prototype against v4's native processor (xunit) |

## GitHub dictionary demo

```sh
dotnet run --project lz4managed.Demo -c Release -- 42
dotnet run --project lz4managed.Demo -c Release -- 42 10000 100000
```

The demo uses the seed to choose a starting repository ID and shuffle distinct records from
[GitHub's public repositories endpoint](https://docs.github.com/en/rest/repos/repos#list-public-repositories).
Omit the seed for a new sample. The default split is 100 training records and 1,000 held-out records.
The second command downloads 1,100 pages. Set `GH_TOKEN` or `GITHUB_TOKEN` for an authenticated run with
sufficient [GitHub API quota](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api).

It converts each complete repository object to MessagePack, trains a FastCover dictionary on the training split,
and verifies that every held-out record round-trips through a dictionary-compressed LZ4 frame.
The table compares the original UTF-8 JSON object bytes, plain MessagePack, and one LZ4 frame per item
with and without the dictionary. JSON object totals exclude the surrounding page arrays.
The demo also measures the gzip-encoded HTTP response bodies and estimates the held-out share using its fraction
of the decoded body bytes. All totals exclude HTTP headers and transport overhead. The final row adds the one-time
cost of sending the dictionary.

## Build, test, benchmark

The tests and benchmarks require the .NET 11 SDK and Visual Studio with C++ tools. They share the native reference DLL
in `native/bin/<Configuration>/<LZ4_ARCH>/`, which MSBuild rebuilds when the native sources or build script change. The
default architecture is `AVX2`. Set `LZ4_ARCH` to change it.

```
git submodule update --init
dotnet test  lz4managed.Tests -c Release
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *                 # all BenchmarkDotNet benchmarks
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *CompressHC*      # one class (see below)
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *Stream*          # stream benchmarks only
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter * --job short     # quicker, less precise
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *.CompressFast* *.CompressHC* *.Decompress* --inProcess --warmupCount 1 --iterationCount 3 --iterationTime 100   # ~5 min block run used for benchmark-results.md
```

The benchmarks use [BenchmarkDotNet](https://benchmarkdotnet.org), with native as the baseline. The `Ratio` column is
managed time relative to native, and `MB/s` is throughput on uncompressed data. The benchmarks don't validate output;
the test project does that. Reports are written to `BenchmarkDotNet.Artifacts/results/` (GitHub markdown included).

| Class | Managed | Native baseline | Inputs |
|---|---|---|---|
| `CompressFast` | `LZ4Codec.Compress` | `LZ4_compress_fast` | 7 data sets × acceleration 1, 8 |
| `CompressHC` | `LZ4Codec.CompressHC` | `LZ4_compress_HC` (reused state) | 7 data sets × levels 2, 9, 12 |
| `Decompress` | `LZ4Codec.Decompress` | `LZ4_decompress_safe` | 7 data sets |
| `StreamCompress` | `LZ4FrameEncoderStream`, 64 KB writes | `LZ4F_compressBegin` / `LZ4F_compressUpdate` (64 KB chunks) / `LZ4F_compressEnd` | 5 whole data sets × levels 0, 9 |
| `StreamDecompress` | `LZ4FrameDecoderStream` and `LZ4FrameDecompressor`, 64 KB output buffers | `LZ4F_decompress` into a 64 KB buffer per call | 5 data sets × levels 0, 9 × linked and independent blocks |
| `FrameArrayDecompress` | new array and caller-owned span | | CoreLib and 8 MiB text with and without a declared content size |
| `SmallFrameDecompress` | stream and reusable incremental decompressor | | 1 and 4 KiB text, with and without checksums |

In the stream benchmarks, the native compression and decompression contexts are created once and reused. Each managed
stream is created per frame, as in typical use. Its buffers and LZ4 state come from pools, so a warm stream allocates
only a few hundred bytes per frame. Native
streaming output differs slightly from the managed stream's one-shot frames, so both sides do the same work, not the
exact same bytes.

### Validation tests

Each test compares managed and native results:

- **Fast compression**: 8 data sets (random, synthetic compressible / low compressible / repetitive / text, zeros,
  the lz4 sources, `System.Private.CoreLib.dll`) × 32 sizes around the internal limits (0..13 bytes, 64 KB + 11 table switch,
  up to the whole 15 MB CoreLib) × accelerations 1..65537 and out of range values: output must be byte-identical.
- **Limited output**: destination buffers smaller than the bound (0, 1, compressed size ± 1, ...): same return value,
  same output, nothing written beyond the destination (guard bytes).
- **HC compression**: levels -1..13 on all data sets, favor-decompression-speed at 10-12, limited output.
- **Decompression**: valid blocks with any destination capacity; corrupted blocks (bit flips, overwrites, truncation,
  trailing garbage); 20,000 random garbage inputs; hand-crafted edge cases (offset 0, offset beyond start,
  unterminated lengths...). Return codes and decoded bytes must match native, with no write beyond the destination.
- **Randomized differential test**: 3,000 random (data, size, level / acceleration, capacity) combinations.
- **Frame compression**: 18 option profiles cover:
  - every block size, linked and independent blocks;
  - content and block checksums, content size, dictionary ID;
  - fast, accelerated, HC and optimal levels, and favor-decompression-speed.

  Each profile runs over 7 data sets and 19 sizes around the block boundaries, up to 4 MB + 3000 bytes, plus the whole
  15 MB CoreLib. Frames must be byte-identical, with the same bound (`LZ4F_compressFrameBound`). Destinations too small
  for the frame must give the same result as native.
- **Frame decompression**:
  - concatenated, empty and skippable frames;
  - 3,200 corrupted frames (bit flips, header bytes, truncation, trailing garbage);
  - hand-crafted blocks (empty, uncompressed, oversized, invalid offsets, missing end mark);
  - 3,000 random garbage inputs.

  Success or failure must match native, and so must the decoded data.
- **Encoder stream**: for every frame option profile, data written in one call, in random sizes, in 64 KB writes or
  byte by byte. The frame must be byte-identical to native `LZ4F_compressFrame()` of the whole content. Longer inputs
  (the whole 15 MB CoreLib, 10 MB of synthetic data) slide the window over many blocks, at fast, accelerated and HC
  levels. Also covered: async writes, declared content size checks, `leaveOpen`.
- **Decoder stream**: native frames of every profile read in random sizes, concatenated, skippable and empty frames
  (async), and 640 corrupted frames, which must fail exactly when native fails.
- **XXH32**: the incremental state against one-shot hashing, over random splits.
- **Buffer writers**: a strict writer gives exactly the requested size and wipes memory once it is committed. Through it:
  - frames of every profile must be byte-identical to native, with no request above a block size plus 8 bytes;
  - native frames of every decoding mode (known size, independent, linked) must decode as native, also concatenated with
    skippable frames, and so must 1,200 corrupted frames. A 3 MB input slides the linked-block window;
  - wrong content sizes (up to 2^64 - 1) must fail without large requests;
  - the block overloads must match the span overloads.

- **Frame compressor**: every frame option profile, with content in random pieces into random destinations (some too
  small), and appended to a buffer writer. Frames must be byte-identical to native. Also covered: reuse through `Reset`,
  misuse.
- **Sequences, cap, frame end**: segmented sequences compress and decompress as contiguous content. The cap holds in
  every decoding mode, also across concatenated frames. `TryFindFrameEnd` gives the exact frame size over growing
  buffers, with the resumed position, and rejects invalid headers and block sizes.

- **Frame decompressor**: native frames of 6 profiles, concatenated with skippable frames, fed in pieces of random sizes
  (down to 1 byte) into destinations of random sizes. The output must equal the one-shot result, with one `Done` per
  frame. 960 corrupted frames must fail exactly when native fails. Also covered: the cap, `FrameInfo`, `Reset` after
  an error.
- **Dictionaries**: 7 dictionaries (1 byte to 100 KB, so tiny, partial, exactly 64 KB and truncated).
  - Blocks must be byte-identical to native at 3 accelerations, also with limited output.
  - Frames must be byte-identical to `LZ4F_compressFrame_usingCDict()` for 6 fast profiles (linked, independent, every
    block size, checksums), also through `LZ4FrameCompressor` in random pieces. Inputs go up to 4 MB.
  - Native dictionary blocks (fast and HC) and frames (levels −4 to 12) must decode identically through every managed
    decoder.
  - Corrupted blocks, garbage and corrupted frames must fail exactly as native, with the same return codes for blocks.

All 189 library tests pass, and the 15 tests of the MessagePack prototype.

## Benchmark results

Full tables: [benchmark-results.md](benchmark-results.md). These come from a short BenchmarkDotNet run (in-process,
3 iterations of about 100 ms per case), so treat them as indicative. Test machine: i7-12700K, .NET 11, native built with MSVC x64 `/O2 /GL /arch:AVX2`.

| Operation | Managed time vs native (lower is better) | Typical throughput (MB/s) |
|---|---|---|
| compress fast, acceleration 1 | −2% to +2% | 660–1,170 (22,900 on random data) |
| compress fast, acceleration 8 | −1% to +3% | 800–1,860 |
| compress HC 2 | −1% to +7% | 250–390 |
| compress HC 9 | −11% to +10% | 42–142 |
| compress HC 12 | −15% to −1% (always faster) | 20–73 |
| decompress | −7% to +5% | 4,280–6,890 (28,200 on random data) |
| stream compress, level 0 | 0% to +5% (+11% on random data) | 560–930 (4,040 on random data) |
| stream compress, level 9 | −19% to 0% | 40–158 |
| stream decompress | −5% to +8% (+39 to +51% on random data) | 4,200–5,660 (19,200–20,400 on random data) |

Stream rows compare the managed streams (64 KB writes and reads) with the native streaming API (`LZ4F_compressUpdate`,
`LZ4F_decompress`). The decoder stream is slowest on incompressible data. Such frames are stored as uncompressed blocks, so decoding is
pure copying, at about 29 GB/s for native. Native copies each block once, straight to the output. A stream needs two
copies: from the input stream into its buffer, then into the caller's buffer.

These results are for the `ref byte` implementation (managed references, no pinning), against native built with
`/arch:AVX2`. That is the same instruction set level the JIT uses on this CPU (x86-64-v3; no AVX-512 on Alder Lake).
Native gained little from AVX2 over the default SSE2 build: LZ4 is mostly scalar code. The largest change is HC
level 2, where native got about 5% faster.

The native HC baseline reuses an initialized state (`LZ4_initStreamHC` + `LZ4_compress_HC_extStateHC_fastReset`).
Plain `LZ4_compress_HC()` allocates its state on every call (`LZ4HC_HEAPMODE=1` by default), which makes it up to
40% slower on 4 KB blocks. The managed code keeps its tables in reused per-thread buffers.
