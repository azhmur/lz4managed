# LZ4.Managed

A fully managed C# port of the [LZ4](https://github.com/lz4/lz4) compression library (block and frame formats), ported
from the native reference implementation in the `lz4` git submodule (`lz4/lib/lz4.c`, `lz4hc.c`, `lz4frame.c`, v1.11.2).

The port keeps the reference algorithms unchanged: **its compressed output is byte-identical to native lz4** for every
level and parameter, for blocks and frames. Tests check this against native lz4 from the
[NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4) NuGet package (lz4 v1.11.1).

```
dotnet add package LZ4.Managed
```

The package targets .NET 10, and runs on later versions too. It has no native code. Its only dependency is `System.IO.Hashing` (XXH32 frame checksums).

## API

```csharp
using LZ4.Managed;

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

var trained = LZ4Dictionary.Train(samples);                       // FastCover, from many typical messages
```

- **Training:** `LZ4Dictionary.Train` builds the content from samples with FastCover, as zstd's
  `ZDICT_trainFromBuffer_fastCover()`: the segments made of the strings most frequent in all the samples, rather than
  the last samples concatenated. The more samples the better, about 100 times the dictionary size. `matchLength` and
  `segmentLength` are zstd's `d` and `k`.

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
| zstd's `ZDICT_trainFromBuffer_fastCover` | `LZ4Dictionary.Train` | raw content only, without the zstd header and entropy tables |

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
| `lz4/` | git submodule : reference C implementation (source of the port, and test data) |
| `LZ4.Managed/` | the managed library (`LZ4.Managed.dll`) |
| `LZ4.Managed/Internal/LZ4Fast.cs` | port of `LZ4_compress_generic_validated()` (byU16 / byU32 tables, JIT-specialized by generic value-type directives) |
| `LZ4.Managed/Internal/LZ4HC.cs` | port of `lz4hc.c` (single-shot) |
| `LZ4.Managed/Internal/LZ4Decoder.cs` | port of `LZ4_decompress_generic()` |
| `LZ4.Managed/Internal/LZ4FrameEncoder.cs` | port of `LZ4F_compressFrame()` (frame header, blocks, footer) ; block encoder shared with the encoder stream |
| `LZ4.Managed/LZ4FrameEncoderStream.cs`, `LZ4FrameDecoderStream.cs` | frame streams |
| `LZ4.Managed/Internal/LZ4FrameDecoder.cs` | frame decoder, with the checks of `LZ4F_decompress()` |
| `System.IO.Hashing.XxHash32` | standard XXH32 implementation for frame checksums |
| `shared/` | test data generators |
| `LZ4.Managed.Tests/` | validation of the managed port against native lz4 from NativeCompressions.LZ4 (xunit) |
| `LZ4.Managed.Benchmarks/` | throughput comparison managed vs native (NativeCompressions.LZ4 package) |

## Build, test, benchmark

The tests run on .NET 10, the lowest version the package supports, and the benchmarks on .NET 11: they need the
.NET 11 SDK and the .NET 10 runtime (x64). Both compare against native lz4 from the
[NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4) NuGet package (lz4 v1.11.1), the
native lz4 that .NET applications use. The tests use its public `LZ4` class for frames (`LZ4.Managed.Tests/NativeFrames.cs`
converts the options) and block decoding. Its raw bindings (`LZ4NativeMethods`) cover what the public API lacks: block
compression at an acceleration other than 1, at HC levels and with a dictionary, and native return codes where the
public API throws. A few lz4 functions are not exported by the package's library (`LZ4_favorDecompressionSpeed`,
`LZ4_setCompressionLevel`, `LZ4_compress_HC_extStateHC_fastReset`); the tests reach the same results through exported
functions and the package's state structs. The `lz4` submodule provides the lz4 sources used as test and benchmark
data.

```
git submodule update --init
dotnet test  LZ4.Managed.Tests -c Release
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter *                 # all BenchmarkDotNet benchmarks
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter *CompressHC*      # one class (see below)
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter *Stream*          # stream benchmarks only
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter * --job short     # quicker, less precise
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter *.CompressFast* *.CompressHC* *.Decompress* --inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100   # ~5 min block run
dotnet run   --project LZ4.Managed.Benchmarks -c Release -- --filter *.CompressFast* *.CompressHC* *.Decompress* *.StreamCompress* *.StreamDecompress* --inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100   # ~10 min run used for benchmark-results.md
```

The benchmarks use [BenchmarkDotNet](https://benchmarkdotnet.org), with NativeCompressions as the baseline. The `Ratio` column is
managed time relative to native, and `MB/s` is throughput on uncompressed data. The benchmarks don't validate output;
the test project does that. Reports are written to `BenchmarkDotNet.Artifacts/results/` (GitHub markdown included).

| Class | Managed | NativeCompressions baseline | Inputs |
|---|---|---|---|
| `CompressFast` | `LZ4Codec.Compress` | `LZ4.Block.Compress` (acceleration 1), raw `LZ4_compress_fast` (8) | 7 data sets × acceleration 1, 8 |
| `CompressHC` | `LZ4Codec.CompressHC` | raw `LZ4_compress_HC_extStateHC` (reused state) | 7 data sets × levels 2, 9, 12 |
| `Decompress` | `LZ4Codec.Decompress` | `LZ4.Block.Decompress` | 7 data sets |
| `StreamCompress` | `LZ4FrameEncoderStream`, 64 KB writes | `LZ4Encoder` (64 KB chunks, then `Close`) and `LZ4Stream`, 64 KB writes | 5 whole data sets × levels 0, 9 |
| `StreamDecompress` | `LZ4FrameDecoderStream` and `LZ4FrameDecompressor`, 64 KB output buffers | `LZ4Decoder` and `LZ4Stream`, 64 KB output buffers | 5 data sets × levels 0, 9 × linked and independent blocks |
| `FrameArrayDecompress` | new array and caller-owned span | | CoreLib and 8 MiB text with and without a declared content size |
| `SmallFrameDecompress` | stream and reusable incremental decompressor | | 1 and 4 KiB text, with and without checksums |

The package's public block API has no acceleration or HC level parameter, so those cases call its raw C bindings
(`NativeCompressions.Interop.LZ4NativeMethods`). In the stream benchmarks, `LZ4Encoder` and `LZ4Decoder` are created
once and reused. Each stream, the package's `LZ4Stream` and the managed ones, is created per frame, as in typical use.
The managed streams' buffers and LZ4 state come from pools, so a warm stream allocates only a few hundred bytes per
frame. Native streaming output differs slightly from the managed stream's one-shot frames, so both sides do the same
work, not the exact same bytes.

### Releases

Package versions are `<lz4 version>.<N>`: the version of the `lz4` submodule the port follows (from `lz4/lib/lz4.h`,
currently 1.11.2), then the release number for it, 1.11.2.1, 1.11.2.2... N starts again at 1 when the submodule moves to
a new lz4 version. Local builds are `<lz4 version>-dev` (1.11.2-dev, below every release).

A release is a manual run of the **Publish to NuGet** workflow (`.github/workflows/publish.yml`, Actions > Run workflow,
on `master`). It reads the lz4 version, takes the next N after the highest tag `v<lz4 version>.N`, builds, tests and packs
`LZ4.Managed` with that version, pushes it (with its symbols package) to nuget.org, then creates the tag and a GitHub
release with both packages. A failed run can simply be run again.

The workflow signs in to nuget.org with trusted publishing (GitHub OIDC, no stored API key). One-time setup: a trusted
publishing policy on nuget.org for this repository and `publish.yml`, and the repository secret `NUGET_USER` set to the
nuget.org user name. The build workflow packs the package on every push, so packaging problems show before a release.

Every published package has a GitHub build provenance attestation (Sigstore, keyless): signed proof that it was built
by `publish.yml` from this repository. To check a package downloaded from nuget.org:

```
gh attestation verify LZ4.Managed.1.11.2.2.nupkg --repo azhmur/lz4managed
```

Packages published before the attestation step was added (1.11.2.1) have none.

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

All 219 tests pass.

## Benchmark results

Full tables: [benchmark-results.md](benchmark-results.md). These come from short BenchmarkDotNet runs (in-process,
pinned to one performance core, 3 iterations of about 100 ms per case), so treat them as indicative. The block rows are
from the latest run, the stream rows from the previous full run. Test machine:
i7-12700K, .NET 11. The native baseline is [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
1.3.2 (lz4 v1.11.1).

| Operation | Managed time vs native (lower is better) | Typical throughput (MB/s) |
|---|---|---|
| compress fast, acceleration 1 | −3% to +3% (+12% on random data) | 660–1,160 (21,600 on random data) |
| compress fast, acceleration 8 | −4% to +2% | 810–1,880 (24,150 on random data) |
| compress HC 2 | +8% to +15% | 240–385 |
| compress HC 9 | −2% to +11% | 41–155 |
| compress HC 12 | −3% to +4% | 20–71 |
| decompress | −1% to +5% | 4,340–6,650 (28,400 on random data) |
| stream compress, level 0 | −8% to −7% (+4% on random data) | 600–1,040 (4,210 on random data) |
| stream compress, level 9 | −15% to 0% | 42–157 |
| stream decompress, linked blocks | `LZ4FrameDecompressor` −3% to +1% ; stream +2% to +6% (both +30% to +42% on random data) | 4,080–5,980 (19,950–21,500 on random data) |
| stream decompress, independent blocks | `LZ4FrameDecompressor` 0% to +6% ; stream +13% to +18% (both −7% to −1% on random data) | 3,750–6,460 (49,700–51,500 on random data) |

HC levels 3 to 12 skip clearing their 256 KB of tables between single-shot calls (see below), where native
clears them on each call : this is why they beat native on small blocks (HC 9 and 12 on 4 KB blocks : −2%).

[ManagedCompressions.Lz4](https://www.nuget.org/packages/ManagedCompressions.Lz4), another fully managed port (of lz4
1.10.0), is benchmarked where its blocks match native lz4 1.11.1 : in the last full run, at HC level 9 it was −9% to +8%
vs native (lz4managed −5% to +7%), and it decompressed within −2% to +11% (lz4managed +1% to +6%).

Stream rows compare with the package's `LZ4Encoder` / `LZ4Decoder` (reused). The package's own `LZ4Stream`, created
per frame as the managed streams are, is within 0% to 6% of `LZ4Encoder` for compression and 3% to 8% slower than
`LZ4Decoder` for decompression (49% to 73% slower on random data). The managed decoder stream is faster than
`LZ4Stream` on linked blocks, slower on independent blocks except for random data.

On this CPU (8 performance and 4 efficiency cores), pin benchmark runs to one performance core (`--affinity 16`):
unpinned, a run that lands on an efficiency core is about 1.5 times slower, and short runs become unreliable.

The native HC baseline reuses a state allocated once (`LZ4_compress_HC_extStateHC`, which initializes it per call).
Plain `LZ4_compress_HC()` allocates its state on every call (`LZ4HC_HEAPMODE=1` by default), which makes it up to
40% slower on 4 KB blocks. The managed code keeps its tables in reused per-thread buffers, and at levels 3 to 12 does
not clear them between calls: each call numbers its positions past every index the tables hold, so the search rejects
leftover entries as it would zeroed ones, and the output stays byte-identical.

## License

BSD 2-Clause (`LICENSE.txt`), the license of the LZ4 Library this is a port of: its copyright notice (Yann Collet) is
kept alongside the port's. The dictionary trainer (`LZ4.Managed/Internal/FastCover.cs`) is adapted from Zstandard, under
its BSD 3-Clause license (`LICENSE-Zstandard.txt`). The NuGet package carries both files; its license is
`BSD-2-Clause AND BSD-3-Clause`. Nothing is taken from lz4's GPL-licensed command-line tool or tests (the tests only read
lz4's sources as data).
