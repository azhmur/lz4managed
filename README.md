# lz4managed

A fully managed C# port of the [LZ4](https://github.com/lz4/lz4) block compression library, ported from the native
reference implementation in the `lz4` git submodule (`lz4/lib/lz4.c`, `lz4/lib/lz4hc.c`, v1.11.2).

The port keeps the reference algorithms unchanged: **its compressed output is byte-identical to native lz4** for every
level and parameter. Tests check this against the native library built from the same submodule.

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

What is ported:

| Native | Managed | Notes |
|---|---|---|
| `LZ4_compress_fast` / `_default` | `LZ4Codec.Compress` | acceleration 1..65537, limited output when `dst` < bound |
| `LZ4_compress_HC` | `LZ4Codec.CompressHC` | lz4mid (2), hash chain (3-9, pattern analysis at 9), optimal parser (10-12) |
| `LZ4_favorDecompressionSpeed` | `favorDecompressionSpeed:` | levels 10-12 |
| `LZ4_decompress_safe` | `LZ4Codec.Decompress` | fast loop (wild copies, 64-byte copies) + safe loop, as the x64 build |
| `LZ4_compressBound` | `LZ4Codec.CompressBound` | |

Not ported (yet): frame format (`lz4frame.c`), streaming / dictionary compression (`_continue`, `loadDict`),
`destSize` / fill-output modes, partial decompression.

## Layout

| Path | Content |
|---|---|
| `lz4/` | git submodule : reference C implementation |
| `lz4managed/` | the managed library (`LZ4Managed.dll`) |
| `lz4managed/Internal/LZ4Fast.cs` | port of `LZ4_compress_generic_validated()` (byU16 / byU32 tables, JIT-specialized by generic value-type directives) |
| `lz4managed/Internal/LZ4HC.cs` | port of `lz4hc.c` (single-shot) |
| `lz4managed/Internal/LZ4Decoder.cs` | port of `LZ4_decompress_generic()` |
| `native/build-native.cmd` | builds `native/bin/lz4native.dll` (MSVC x64, `/O2 /GL /arch:AVX2`; override with `LZ4_ARCH`, e.g. `AVX512`) from the submodule |
| `shared/` | P/Invoke bindings to the native library, test data generators |
| `lz4managed.Tests/` | validation of the managed port against the native implementation (xunit) |
| `lz4managed.Benchmarks/` | throughput comparison managed vs native |

## Build, test, benchmark

Requirements: .NET 11 SDK, and Visual Studio with C++ tools (for the native reference DLL, which the test and benchmark
projects build automatically on first build).

```
git submodule update --init
dotnet test  lz4managed.Tests -c Release
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *                 # all BenchmarkDotNet benchmarks
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter *CompressHC*      # one class : CompressFast, CompressHC, Decompress
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter * --job short     # quicker, less precise
dotnet run   --project lz4managed.Benchmarks -c Release -- --filter * --inProcess --warmupCount 1 --iterationCount 3 --iterationTime 100   # ~5 min run used for benchmark-results.md
```

The benchmarks use [BenchmarkDotNet](https://benchmarkdotnet.org). Each class (`CompressFast`, `CompressHC`, `Decompress`)
runs over 7 data sets, with native as the baseline. The `Ratio` column is managed time relative to native, and `MB/s`
is throughput on uncompressed data. The benchmarks don't validate output; the test project does that.
Reports are written to `BenchmarkDotNet.Artifacts/results/` (GitHub markdown included).

### Validation tests

Each test compares managed and native results:

- **Fast compression**: 8 data sets (random, synthetic compressible / low compressible / repetitive / text, zeros,
  the lz4 sources, `System.Private.CoreLib.dll`) Ã— 32 sizes around the internal limits (0..13 bytes, 64 KB + 11 table switch,
  up to the whole 15 MB CoreLib) Ã— accelerations 1..65537 and out of range values: output must be byte-identical.
- **Limited output**: destination buffers smaller than the bound (0, 1, compressed size Â± 1, ...): same return value,
  same output, nothing written beyond the destination (guard bytes).
- **HC compression**: levels -1..13 on all data sets, favor-decompression-speed at 10-12, limited output.
- **Decompression**: valid blocks with any destination capacity; corrupted blocks (bit flips, overwrites, truncation,
  trailing garbage); 20,000 random garbage inputs; hand-crafted edge cases (offset 0, offset beyond start,
  unterminated lengths...). Return codes and decoded bytes must match native, with no write beyond the destination.
- **Randomized differential test**: 3,000 random (data, size, level / acceleration, capacity) combinations.

All 62 tests pass.

## Benchmark results

Full tables: [benchmark-results.md](benchmark-results.md). These come from a short BenchmarkDotNet run (in-process,
3 iterations of about 100 ms per case), so treat them as indicative. Test machine: i7-12700K, .NET 11, native built with MSVC x64 `/O2 /GL /arch:AVX2`.

| Operation | Managed time vs native (lower is better) | Typical throughput (MB/s) |
|---|---|---|
| compress fast, acceleration 1 | âˆ’2% to +2% | 660â€“1,170 (22,900 on random data) |
| compress fast, acceleration 8 | âˆ’1% to +3% | 800â€“1,860 |
| compress HC 2 | âˆ’1% to +7% | 250â€“390 |
| compress HC 9 | âˆ’11% to +10% | 42â€“142 |
| compress HC 12 | âˆ’15% to âˆ’1% (always faster) | 20â€“73 |
| decompress | âˆ’7% to +5% | 4,280â€“6,890 (28,200 on random data) |

These results are for the `ref byte` implementation (managed references, no pinning), against native built with
`/arch:AVX2`. That is the same instruction set level the JIT uses on this CPU (x86-64-v3; no AVX-512 on Alder Lake).
Native gained little from AVX2 over the default SSE2 build: LZ4 is mostly scalar code. The largest change is HC
level 2, where native got about 5% faster.

The native HC baseline reuses an initialized state (`LZ4_initStreamHC` + `LZ4_compress_HC_extStateHC_fastReset`).
Plain `LZ4_compress_HC()` allocates its state on every call (`LZ4HC_HEAPMODE=1` by default), which makes it up to
40% slower on 4 KB blocks. The managed code keeps its tables in reused per-thread buffers.
