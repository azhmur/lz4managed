# lz4 managed vs NativeCompressions.LZ4 : benchmark results

Managed implementation vs native lz4 from the [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
NuGet package. BenchmarkDotNet, short run : in-process, pinned to one performance core, 1 warmup + 3 iterations of ~100 ms
per case (`--inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100`), 194 cases in 9 minutes.
Indicative figures : differences within a few percent are within noise (see Error / StdDev).

- Pinning matters on this CPU (8 performance + 4 efficiency cores) : unpinned, a run moved to an efficiency core is ~1.5x slower.
- Native baseline : NativeCompressions.LZ4 1.3.2 (lz4 v1.11.1, `win-x64` library as shipped in the package).
  Block operations use `LZ4.Block.Compress` / `LZ4.Block.Decompress`, or the package's raw C bindings
  (`LZ4NativeMethods`) where the public API has no parameter for it : acceleration 8 and HC levels.
- **Ratio** : time relative to native (`-10%` = 10% faster, `+5%` = 5% slower).
- **MB/s** : throughput on uncompressed data (1 MB = 10^6 bytes). Each operation processes a whole data set, as independent blocks.
- Native HC reuses a state allocated once (`LZ4_compress_HC_extStateHC`, which initializes it per call), the same work as the managed code. Level 12 processes the first 2 MB of each data set.
- Decompression decodes blocks compressed by the fast compressor (acceleration 1).

```
BenchmarkDotNet v0.16.0-preview.1, Windows 11 (10.0.26300.9974)
12th Gen Intel Core i7-12700K 3.60GHz, 1 CPU, 20 logical and 12 physical cores
Memory: 127.75 GB Total, 111.41 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error     | StdDev   | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|----------:|---------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,021.0 μs | 453.04 μs | 24.83 μs | baseline |         |  1194.8 |         - |          NA |
| Managed | 1            | compressible-8MB     |  6,873.9 μs | 333.31 μs | 18.27 μs |      -2% |    0.4% |  1220.4 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | corelib              | 21,478.3 μs | 353.41 μs | 19.37 μs | baseline |         |   848.9 |         - |          NA |
| Managed | 1            | corelib              | 20,741.0 μs | 414.16 μs | 22.70 μs |      -3% |    0.1% |   879.1 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,198.5 μs | 327.19 μs | 17.93 μs | baseline |         |   753.5 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,497.8 μs | 447.63 μs | 24.54 μs |      +1% |    0.1% |   744.3 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,323.3 μs |  26.96 μs |  1.48 μs | baseline |         |   674.0 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,294.7 μs |  47.87 μs |  2.62 μs |      -2% |    0.2% |   688.9 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,313.0 μs |  65.79 μs |  3.61 μs | baseline |         |   679.3 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,321.8 μs | 323.53 μs | 17.73 μs |      +1% |    1.2% |   674.8 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | random-4MB           |    182.2 μs |  35.34 μs |  1.94 μs | baseline |         | 23016.3 |         - |          NA |
| Managed | 1            | random-4MB           |    178.9 μs |  63.62 μs |  3.49 μs |      -2% |    1.9% | 23444.3 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,688.7 μs | 239.94 μs | 13.15 μs | baseline |         |   661.1 |         - |          NA |
| Managed | 1            | text-8MB             | 12,466.8 μs | 841.75 μs | 46.14 μs |      -2% |    0.3% |   672.9 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,552.8 μs | 252.45 μs | 13.84 μs | baseline |         |  1842.5 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,460.7 μs | 164.79 μs |  9.03 μs |      -2% |    0.3% |  1880.6 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | corelib              | 14,293.2 μs | 260.92 μs | 14.30 μs | baseline |         |  1275.7 |         - |          NA |
| Managed | 8            | corelib              | 14,006.2 μs | 350.37 μs | 19.20 μs |      -2% |    0.1% |  1301.8 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 16,412.1 μs | 103.90 μs |  5.69 μs | baseline |         |  1111.0 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 16,218.5 μs | 760.16 μs | 41.67 μs |      -1% |    0.2% |  1124.2 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,115.8 μs |  79.86 μs |  4.38 μs | baseline |         |   799.4 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,099.2 μs | 113.93 μs |  6.25 μs |      -1% |    0.6% |   811.4 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    857.1 μs |  50.44 μs |  2.76 μs | baseline |         |  1040.6 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    838.9 μs |  50.60 μs |  2.77 μs |      -2% |    0.4% |  1063.2 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | random-4MB           |    184.6 μs |  12.83 μs |  0.70 μs | baseline |         | 22724.2 |         - |          NA |
| Managed | 8            | random-4MB           |    180.5 μs |  39.62 μs |  2.17 μs |      -2% |    1.1% | 23233.0 |         - |          NA |
|         |              |                      |             |           |          |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,307.5 μs | 222.49 μs | 12.20 μs | baseline |         |  1009.8 |         - |          NA |
| Managed | 8            | text-8MB             |  8,118.9 μs | 343.11 μs | 18.81 μs |      -2% |    0.2% |  1033.2 |         - |          NA |

## CompressHC

| Method  | Level | DataSet              | Mean         | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------ |--------------------- |-------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 2     | compressible-8MB     |  20,551.5 μs | 2,562.37 μs | 140.45 μs | baseline |         |   408.2 |         - |          NA |
| Managed | 2     | compressible-8MB     |  22,071.0 μs |   232.06 μs |  12.72 μs |      +7% |    0.6% |   380.1 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | corelib              |  52,522.0 μs |   517.74 μs |  28.38 μs | baseline |         |   347.2 |         - |          NA |
| Managed | 2     | corelib              |  58,152.5 μs |   436.66 μs |  23.93 μs |     +11% |    0.1% |   313.5 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | corelib-64KB-blocks  |  68,481.2 μs | 1,937.02 μs | 106.17 μs | baseline |         |   266.3 |         - |          NA |
| Managed | 2     | corelib-64KB-blocks  |  75,832.5 μs |   680.94 μs |  37.32 μs |     +11% |    0.1% |   240.4 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | lz4-sources          |   2,094.4 μs |   123.56 μs |   6.77 μs | baseline |         |   425.9 |         - |          NA |
| Managed | 2     | lz4-sources          |   2,280.5 μs |     5.38 μs |   0.29 μs |      +9% |    0.3% |   391.1 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | lz4-sources-4KB-blocks |   2,710.4 μs |    25.00 μs |   1.37 μs | baseline |         |   329.1 |         - |          NA |
| Managed | 2     | lz4-sources-4KB-blocks |   2,973.9 μs |     6.04 μs |   0.33 μs |     +10% |    0.0% |   299.9 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | random-4MB           |     161.9 μs |    40.74 μs |   2.23 μs | baseline |         | 25903.4 |         - |          NA |
| Managed | 2     | random-4MB           |     163.6 μs |   170.75 μs |   9.36 μs |      +1% |    5.1% | 25643.3 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 2     | text-8MB             |  23,793.2 μs |   696.48 μs |  38.18 μs | baseline |         |   352.6 |         - |          NA |
| Managed | 2     | text-8MB             |  27,117.8 μs |   705.60 μs |  38.68 μs |     +14% |    0.2% |   309.3 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | compressible-8MB     |  51,657.8 μs |   871.78 μs |  47.79 μs | baseline |         |   162.4 |         - |          NA |
| Managed | 9     | compressible-8MB     |  53,868.9 μs | 1,340.18 μs |  73.46 μs |      +4% |    0.1% |   155.7 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | corelib              | 335,399.6 μs |   888.85 μs |  48.72 μs | baseline |         |    54.4 |         - |          NA |
| Managed | 9     | corelib              | 360,800.4 μs | 5,513.78 μs | 302.23 μs |      +8% |    0.1% |    50.5 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | corelib-64KB-blocks  | 254,268.6 μs | 1,396.75 μs |  76.56 μs | baseline |         |    71.7 |         - |          NA |
| Managed | 9     | corelib-64KB-blocks  | 272,424.5 μs |   947.13 μs |  51.92 μs |      +7% |    0.0% |    66.9 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | lz4-sources          |  19,544.5 μs |   608.40 μs |  33.35 μs | baseline |         |    45.6 |         - |          NA |
| Managed | 9     | lz4-sources          |  21,935.2 μs |   152.01 μs |   8.33 μs |     +12% |    0.2% |    40.7 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | lz4-sources-4KB-blocks |   6,660.8 μs |    57.01 μs |   3.12 μs | baseline |         |   133.9 |         - |          NA |
| Managed | 9     | lz4-sources-4KB-blocks |   7,115.0 μs |   504.40 μs |  27.65 μs |      +7% |    0.3% |   125.4 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | random-4MB           |  63,950.6 μs |   446.02 μs |  24.45 μs | baseline |         |    65.6 |         - |          NA |
| Managed | 9     | random-4MB           |  60,288.9 μs | 1,694.55 μs |  92.88 μs |      -6% |    0.1% |    69.6 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 9     | text-8MB             | 129,582.2 μs | 1,988.31 μs | 108.99 μs | baseline |         |    64.7 |         - |          NA |
| Managed | 9     | text-8MB             | 140,593.4 μs | 7,535.37 μs | 413.04 μs |      +8% |    0.3% |    59.7 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | compressible-8MB     |  28,429.7 μs |   508.42 μs |  27.87 μs | baseline |         |    73.8 |         - |          NA |
| Managed | 12    | compressible-8MB     |  29,554.8 μs |   353.69 μs |  19.39 μs |      +4% |    0.1% |    71.0 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | corelib              |  76,002.4 μs | 2,931.60 μs | 160.69 μs | baseline |         |    27.6 |         - |          NA |
| Managed | 12    | corelib              |  76,657.1 μs | 1,696.32 μs |  92.98 μs |      +1% |    0.2% |    27.4 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | corelib-64KB-blocks  |  52,981.8 μs |    73.66 μs |   4.04 μs | baseline |         |    39.6 |         - |          NA |
| Managed | 12    | corelib-64KB-blocks  |  53,764.8 μs | 3,462.98 μs | 189.82 μs |      +1% |    0.3% |    39.0 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | lz4-sources          |  42,901.5 μs |   603.57 μs |  33.08 μs | baseline |         |    20.8 |         - |          NA |
| Managed | 12    | lz4-sources          |  45,355.6 μs | 1,579.72 μs |  86.59 μs |      +6% |    0.2% |    19.7 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | lz4-sources-4KB-blocks |  15,033.6 μs |   404.77 μs |  22.19 μs | baseline |         |    59.3 |         - |          NA |
| Managed | 12    | lz4-sources-4KB-blocks |  15,972.3 μs |   652.40 μs |  35.76 μs |      +6% |    0.2% |    55.8 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | random-4MB           |  34,971.4 μs |   337.55 μs |  18.50 μs | baseline |         |    60.0 |         - |          NA |
| Managed | 12    | random-4MB           |  33,416.2 μs | 4,201.78 μs | 230.31 μs |      -4% |    0.6% |    62.8 |         - |          NA |
|         |       |                      |              |             |           |          |         |         |           |             |
| Native  | 12    | text-8MB             |  58,740.6 μs |    88.30 μs |   4.84 μs | baseline |         |    35.7 |         - |          NA |
| Managed | 12    | text-8MB             |  62,936.2 μs | 4,343.91 μs | 238.10 μs |      +7% |    0.3% |    33.3 |         - |          NA |

## Decompress

| Method  | DataSet              | Mean       | Error     | StdDev   | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |--------------------- |-----------:|----------:|---------:|---------:|--------:|--------:|----------:|------------:|
| Native  | compressible-8MB     | 1,244.7 μs |  50.41 μs |  2.76 μs | baseline |         |  6739.5 |         - |          NA |
| Managed | compressible-8MB     | 1,249.4 μs | 101.09 μs |  5.54 μs |      +0% |    0.4% |  6714.3 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | corelib              | 3,589.0 μs | 148.04 μs |  8.11 μs | baseline |         |  5080.3 |         - |          NA |
| Managed | corelib              | 3,679.9 μs | 114.29 μs |  6.26 μs |      +3% |    0.2% |  4954.9 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | corelib-64KB-blocks  | 4,142.6 μs | 682.13 μs | 37.39 μs | baseline |         |  4401.3 |         - |          NA |
| Managed | corelib-64KB-blocks  | 4,186.3 μs |  74.11 μs |  4.06 μs |      +1% |    0.8% |  4355.4 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | lz4-sources          |   172.1 μs |   4.99 μs |  0.27 μs | baseline |         |  5181.7 |         - |          NA |
| Managed | lz4-sources          |   175.9 μs |   0.73 μs |  0.04 μs |      +2% |    0.1% |  5071.8 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | lz4-sources-4KB-blocks |   202.6 μs |   2.11 μs |  0.12 μs | baseline |         |  4403.3 |         - |          NA |
| Managed | lz4-sources-4KB-blocks |   203.7 μs |  12.40 μs |  0.68 μs |      +1% |    0.3% |  4379.0 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | random-4MB           |   145.1 μs |  15.42 μs |  0.84 μs | baseline |         | 28899.8 |         - |          NA |
| Managed | random-4MB           |   141.2 μs |   7.83 μs |  0.43 μs |      -3% |    0.6% | 29708.7 |         - |          NA |
|         |                      |            |           |          |          |         |         |           |             |
| Native  | text-8MB             | 1,492.3 μs |  51.64 μs |  2.83 μs | baseline |         |  5621.4 |         - |          NA |
| Managed | text-8MB             | 1,508.5 μs |  18.66 μs |  1.02 μs |      +1% |    0.2% |  5560.7 |         - |          NA |

## Streams

Same short run configuration. Data processed in 64 KB chunks:
- `StreamCompress` : `LZ4FrameEncoderStream` (64 KB writes) vs the package's `LZ4Encoder` (64 KB chunks, then `Close`) and `LZ4Stream` (64 KB writes).
- `StreamDecompress` : `LZ4FrameDecoderStream` and `LZ4FrameDecompressor` vs the package's `LZ4Decoder` and `LZ4Stream`, each into a 64 KB buffer per call.
  All decode the same frames, made by `LZ4.Compress` of the package (content size declared, level 0 or 9, linked or independent blocks).

`LZ4Encoder` and `LZ4Decoder` are created once and reused; each stream (`NativeStream`, `Managed`) is created per frame,
the managed ones with their buffers and LZ4 state from pools (`Allocated` : the stream objects only).
The native streaming output differs slightly from the managed stream's one-shot frames : same work, not the exact same bytes.

## StreamCompress

| Method       | Level | DataSet          | Mean         | Error       | StdDev    | Ratio    | RatioSD | MB/s   | Allocated | Alloc Ratio |
|------------- |------ |----------------- |-------------:|------------:|----------:|---------:|--------:|-------:|----------:|------------:|
| Native       | 0     | compressible-8MB |   8,690.4 μs |   250.11 μs |  13.71 μs | baseline |         |  965.3 |         - |          NA |
| NativeStream | 0     | compressible-8MB |   8,787.7 μs | 1,204.10 μs |  66.00 μs |      +1% |    0.7% |  954.6 |     264 B |          NA |
| Managed      | 0     | compressible-8MB |   8,103.1 μs |   290.38 μs |  15.92 μs |      -7% |    0.2% | 1035.2 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 0     | corelib          |  25,933.5 μs |   325.95 μs |  17.87 μs | baseline |         |  703.1 |         - |          NA |
| NativeStream | 0     | corelib          |  26,458.8 μs |   262.96 μs |  14.41 μs |      +2% |    0.1% |  689.1 |     264 B |          NA |
| Managed      | 0     | corelib          |  24,713.3 μs | 1,457.05 μs |  79.87 μs |      -5% |    0.3% |  737.8 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 0     | lz4-sources      |   1,548.4 μs |    20.11 μs |   1.10 μs | baseline |         |  576.0 |         - |          NA |
| NativeStream | 0     | lz4-sources      |   1,557.5 μs |    28.02 μs |   1.54 μs |      +1% |    0.1% |  572.7 |     264 B |          NA |
| Managed      | 0     | lz4-sources      |   1,446.9 μs |   245.86 μs |  13.48 μs |      -7% |    0.8% |  616.4 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 0     | random-4MB       |     958.6 μs |    83.53 μs |   4.58 μs | baseline |         | 4375.2 |         - |          NA |
| NativeStream | 0     | random-4MB       |   1,016.7 μs |    94.72 μs |   5.19 μs |      +6% |    0.6% | 4125.3 |     264 B |          NA |
| Managed      | 0     | random-4MB       |   1,007.2 μs |    23.82 μs |   1.31 μs |      +5% |    0.4% | 4164.5 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 0     | text-8MB         |  15,029.5 μs |   237.37 μs |  13.01 μs | baseline |         |  558.1 |         - |          NA |
| NativeStream | 0     | text-8MB         |  15,244.1 μs |   252.80 μs |  13.86 μs |      +1% |    0.1% |  550.3 |     264 B |          NA |
| Managed      | 0     | text-8MB         |  14,072.8 μs | 1,073.03 μs |  58.82 μs |      -6% |    0.4% |  596.1 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 9     | compressible-8MB |  56,292.3 μs |   814.83 μs |  44.66 μs | baseline |         |  149.0 |         - |          NA |
| NativeStream | 9     | compressible-8MB |  56,573.6 μs |   375.77 μs |  20.60 μs |      +0% |    0.1% |  148.3 |     264 B |          NA |
| Managed      | 9     | compressible-8MB |  54,749.4 μs |   891.27 μs |  48.85 μs |      -3% |    0.1% |  153.2 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 9     | corelib          | 365,457.2 μs | 2,350.78 μs | 128.85 μs | baseline |         |   49.9 |         - |          NA |
| NativeStream | 9     | corelib          | 366,484.6 μs | 2,614.69 μs | 143.32 μs |      +0% |    0.0% |   49.8 |     264 B |          NA |
| Managed      | 9     | corelib          | 364,941.9 μs | 2,988.98 μs | 163.84 μs |      -0% |    0.0% |   50.0 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 9     | lz4-sources      |  21,217.4 μs |   531.88 μs |  29.15 μs | baseline |         |   42.0 |         - |          NA |
| NativeStream | 9     | lz4-sources      |  21,302.1 μs |   560.27 μs |  30.71 μs |      +0% |    0.2% |   41.9 |     264 B |          NA |
| Managed      | 9     | lz4-sources      |  22,459.6 μs | 4,967.15 μs | 272.27 μs |      +6% |    1.1% |   39.7 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 9     | random-4MB       |  72,922.6 μs | 2,494.63 μs | 136.74 μs | baseline |         |   57.5 |         - |          NA |
| NativeStream | 9     | random-4MB       |  72,978.6 μs | 1,764.95 μs |  96.74 μs |      +0% |    0.2% |   57.5 |     264 B |          NA |
| Managed      | 9     | random-4MB       |  60,814.1 μs | 2,346.47 μs | 128.62 μs |     -17% |    0.2% |   69.0 |     424 B |          NA |
|              |       |                  |              |             |           |          |         |        |           |             |
| Native       | 9     | text-8MB         | 146,622.3 μs | 2,235.86 μs | 122.56 μs | baseline |         |   57.2 |         - |          NA |
| NativeStream | 9     | text-8MB         | 147,243.2 μs | 1,460.09 μs |  80.03 μs |      +0% |    0.1% |   57.0 |     264 B |          NA |
| Managed      | 9     | text-8MB         | 143,160.0 μs | 7,631.49 μs | 418.31 μs |      -2% |    0.3% |   58.6 |     424 B |          NA |

## StreamDecompress

| Method        | IndependentBlocks | Level | DataSet          | Mean        | Error      | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------- |------------------ |------ |----------------- |------------:|-----------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native        | False             | 0     | compressible-8MB | 1,456.50 μs | 104.570 μs |  5.732 μs | baseline |         |  5759.4 |         - |          NA |
| NativeStream  | False             | 0     | compressible-8MB | 1,540.22 μs | 197.509 μs | 10.826 μs |      +6% |    0.7% |  5446.4 |     248 B |          NA |
| ManagedBuffer | False             | 0     | compressible-8MB | 1,400.53 μs | 103.432 μs |  5.669 μs |      -4% |    0.5% |  5989.6 |         - |          NA |
| Managed       | False             | 0     | compressible-8MB | 1,475.12 μs | 244.879 μs | 13.423 μs |      +1% |    0.9% |  5686.7 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 0     | corelib          | 3,837.69 μs |  70.161 μs |  3.846 μs | baseline |         |  4751.1 |         - |          NA |
| NativeStream  | False             | 0     | corelib          | 4,161.31 μs |  63.144 μs |  3.461 μs |      +8% |    0.1% |  4381.6 |     248 B |          NA |
| ManagedBuffer | False             | 0     | corelib          | 3,883.73 μs | 359.376 μs | 19.699 μs |      +1% |    0.4% |  4694.8 |         - |          NA |
| Managed       | False             | 0     | corelib          | 4,036.12 μs | 120.520 μs |  6.606 μs |      +5% |    0.2% |  4517.5 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 0     | lz4-sources      |   187.76 μs |   1.020 μs |  0.056 μs | baseline |         |  4750.5 |         - |          NA |
| NativeStream  | False             | 0     | lz4-sources      |   202.26 μs |  53.442 μs |  2.929 μs |      +8% |    1.3% |  4409.9 |     248 B |          NA |
| ManagedBuffer | False             | 0     | lz4-sources      |   190.55 μs |   3.031 μs |  0.166 μs |      +1% |    0.1% |  4680.9 |         - |          NA |
| Managed       | False             | 0     | lz4-sources      |   199.02 μs |   2.041 μs |  0.112 μs |      +6% |    0.1% |  4481.8 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 0     | random-4MB       |   147.28 μs |   4.939 μs |  0.271 μs | baseline |         | 28477.8 |         - |          NA |
| NativeStream  | False             | 0     | random-4MB       |   220.91 μs |  11.262 μs |  0.617 μs |     +50% |    0.3% | 18986.4 |     248 B |          NA |
| ManagedBuffer | False             | 0     | random-4MB       |   196.81 μs |   2.561 μs |  0.140 μs |     +34% |    0.2% | 21311.5 |         - |          NA |
| Managed       | False             | 0     | random-4MB       |   200.83 μs |   2.179 μs |  0.119 μs |     +36% |    0.2% | 20884.6 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 0     | text-8MB         | 1,717.79 μs |   5.226 μs |  0.286 μs | baseline |         |  4883.4 |         - |          NA |
| NativeStream  | False             | 0     | text-8MB         | 1,849.94 μs |  20.461 μs |  1.122 μs |      +8% |    0.1% |  4534.5 |     248 B |          NA |
| ManagedBuffer | False             | 0     | text-8MB         | 1,647.95 μs |  12.634 μs |  0.693 μs |      -4% |    0.0% |  5090.3 |         - |          NA |
| Managed       | False             | 0     | text-8MB         | 1,763.52 μs |  86.360 μs |  4.734 μs |      +3% |    0.2% |  4756.7 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 9     | compressible-8MB | 1,464.34 μs |  37.049 μs |  2.031 μs | baseline |         |  5728.6 |         - |          NA |
| NativeStream  | False             | 9     | compressible-8MB | 1,526.36 μs |  31.712 μs |  1.738 μs |      +4% |    0.2% |  5495.8 |     248 B |          NA |
| ManagedBuffer | False             | 9     | compressible-8MB | 1,430.87 μs |  26.087 μs |  1.430 μs |      -2% |    0.1% |  5862.6 |         - |          NA |
| Managed       | False             | 9     | compressible-8MB | 1,483.82 μs |  63.757 μs |  3.495 μs |      +1% |    0.2% |  5653.4 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 9     | corelib          | 4,012.87 μs |  39.452 μs |  2.162 μs | baseline |         |  4543.7 |         - |          NA |
| NativeStream  | False             | 9     | corelib          | 4,316.97 μs | 674.092 μs | 36.949 μs |      +8% |    0.7% |  4223.6 |     248 B |          NA |
| ManagedBuffer | False             | 9     | corelib          | 3,978.50 μs |  69.556 μs |  3.813 μs |      -1% |    0.1% |  4582.9 |         - |          NA |
| Managed       | False             | 9     | corelib          | 4,200.26 μs |  71.376 μs |  3.912 μs |      +5% |    0.1% |  4341.0 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 9     | lz4-sources      |   184.68 μs |   5.393 μs |  0.296 μs | baseline |         |  4829.6 |         - |          NA |
| NativeStream  | False             | 9     | lz4-sources      |   190.43 μs |   0.893 μs |  0.049 μs |      +3% |    0.1% |  4683.8 |     248 B |          NA |
| ManagedBuffer | False             | 9     | lz4-sources      |   185.07 μs |   6.355 μs |  0.348 μs |      +0% |    0.2% |  4819.6 |         - |          NA |
| Managed       | False             | 9     | lz4-sources      |   189.54 μs |  12.659 μs |  0.694 μs |      +3% |    0.3% |  4705.9 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 9     | random-4MB       |   147.28 μs |   1.800 μs |  0.099 μs | baseline |         | 28478.6 |         - |          NA |
| NativeStream  | False             | 9     | random-4MB       |   220.05 μs |   8.155 μs |  0.447 μs |     +49% |    0.2% | 19060.9 |     248 B |          NA |
| ManagedBuffer | False             | 9     | random-4MB       |   197.02 μs |   8.728 μs |  0.478 μs |     +34% |    0.2% | 21288.3 |         - |          NA |
| Managed       | False             | 9     | random-4MB       |   198.44 μs |   0.894 μs |  0.049 μs |     +35% |    0.1% | 21136.5 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | False             | 9     | text-8MB         | 1,958.43 μs |  17.228 μs |  0.944 μs | baseline |         |  4283.3 |         - |          NA |
| NativeStream  | False             | 9     | text-8MB         | 2,037.11 μs |  17.415 μs |  0.955 μs |      +4% |    0.1% |  4117.9 |     248 B |          NA |
| ManagedBuffer | False             | 9     | text-8MB         | 1,940.16 μs |  31.090 μs |  1.704 μs |      -1% |    0.1% |  4323.7 |         - |          NA |
| Managed       | False             | 9     | text-8MB         | 2,016.07 μs |  47.151 μs |  2.585 μs |      +3% |    0.1% |  4160.9 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 0     | compressible-8MB | 1,301.76 μs |  53.744 μs |  2.946 μs | baseline |         |  6444.1 |         - |          NA |
| NativeStream  | True              | 0     | compressible-8MB | 1,392.61 μs |   2.807 μs |  0.154 μs |      +7% |    0.2% |  6023.7 |     248 B |          NA |
| ManagedBuffer | True              | 0     | compressible-8MB | 1,295.14 μs |  39.015 μs |  2.139 μs |      -1% |    0.2% |  6477.0 |         - |          NA |
| Managed       | True              | 0     | compressible-8MB | 1,496.76 μs | 115.394 μs |  6.325 μs |     +15% |    0.4% |  5604.5 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 0     | corelib          | 4,087.60 μs |  67.309 μs |  3.689 μs | baseline |         |  4460.6 |         - |          NA |
| NativeStream  | True              | 0     | corelib          | 4,412.64 μs | 107.032 μs |  5.867 μs |      +8% |    0.1% |  4132.0 |     248 B |          NA |
| ManagedBuffer | True              | 0     | corelib          | 4,190.35 μs |  63.043 μs |  3.456 μs |      +3% |    0.1% |  4351.2 |         - |          NA |
| Managed       | True              | 0     | corelib          | 4,681.36 μs |  20.388 μs |  1.118 μs |     +15% |    0.1% |  3894.8 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 0     | lz4-sources      |   211.18 μs |   3.296 μs |  0.181 μs | baseline |         |  4223.7 |         - |          NA |
| NativeStream  | True              | 0     | lz4-sources      |   220.46 μs |   6.213 μs |  0.341 μs |      +4% |    0.2% |  4045.9 |     248 B |          NA |
| ManagedBuffer | True              | 0     | lz4-sources      |   214.26 μs |   0.945 μs |  0.052 μs |      +1% |    0.1% |  4163.0 |         - |          NA |
| Managed       | True              | 0     | lz4-sources      |   235.64 μs |   0.557 μs |  0.031 μs |     +12% |    0.1% |  3785.2 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 0     | random-4MB       |    84.65 μs |   4.280 μs |  0.235 μs | baseline |         | 49546.0 |         - |          NA |
| NativeStream  | True              | 0     | random-4MB       |   146.64 μs |   2.718 μs |  0.149 μs |     +73% |    0.3% | 28603.3 |     248 B |          NA |
| ManagedBuffer | True              | 0     | random-4MB       |    81.52 μs |   1.411 μs |  0.077 μs |      -4% |    0.3% | 51450.1 |         - |          NA |
| Managed       | True              | 0     | random-4MB       |    83.38 μs |   0.438 μs |  0.024 μs |      -2% |    0.2% | 50305.2 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 0     | text-8MB         | 1,688.69 μs |  38.415 μs |  2.106 μs | baseline |         |  4967.5 |         - |          NA |
| NativeStream  | True              | 0     | text-8MB         | 1,817.87 μs |  23.391 μs |  1.282 μs |      +8% |    0.1% |  4614.5 |     248 B |          NA |
| ManagedBuffer | True              | 0     | text-8MB         | 1,735.57 μs |  15.351 μs |  0.841 μs |      +3% |    0.1% |  4833.3 |         - |          NA |
| Managed       | True              | 0     | text-8MB         | 1,959.31 μs |  36.181 μs |  1.983 μs |     +16% |    0.1% |  4281.4 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 9     | compressible-8MB | 1,279.28 μs |   2.678 μs |  0.147 μs | baseline |         |  6557.3 |         - |          NA |
| NativeStream  | True              | 9     | compressible-8MB | 1,359.72 μs |  26.872 μs |  1.473 μs |      +6% |    0.1% |  6169.4 |     248 B |          NA |
| ManagedBuffer | True              | 9     | compressible-8MB | 1,296.90 μs |  96.798 μs |  5.306 μs |      +1% |    0.4% |  6468.2 |         - |          NA |
| Managed       | True              | 9     | compressible-8MB | 1,491.36 μs | 115.303 μs |  6.320 μs |     +17% |    0.4% |  5624.8 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 9     | corelib          | 3,611.88 μs |  66.709 μs |  3.657 μs | baseline |         |  5048.1 |         - |          NA |
| NativeStream  | True              | 9     | corelib          | 3,894.21 μs |  74.537 μs |  4.086 μs |      +8% |    0.1% |  4682.1 |     248 B |          NA |
| ManagedBuffer | True              | 9     | corelib          | 3,696.40 μs |  74.122 μs |  4.063 μs |      +2% |    0.1% |  4932.7 |         - |          NA |
| Managed       | True              | 9     | corelib          | 4,168.62 μs |  83.369 μs |  4.570 μs |     +15% |    0.1% |  4373.9 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 9     | lz4-sources      |   170.86 μs |   0.318 μs |  0.017 μs | baseline |         |  5220.3 |         - |          NA |
| NativeStream  | True              | 9     | lz4-sources      |   177.14 μs |   3.502 μs |  0.192 μs |      +4% |    0.1% |  5035.3 |     248 B |          NA |
| ManagedBuffer | True              | 9     | lz4-sources      |   173.16 μs |   9.571 μs |  0.525 μs |      +1% |    0.3% |  5151.1 |         - |          NA |
| Managed       | True              | 9     | lz4-sources      |   192.60 μs |   4.007 μs |  0.220 μs |     +13% |    0.1% |  4631.1 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 9     | random-4MB       |    85.15 μs |   7.641 μs |  0.419 μs | baseline |         | 49256.0 |         - |          NA |
| NativeStream  | True              | 9     | random-4MB       |   147.26 μs |  12.239 μs |  0.671 μs |     +73% |    0.6% | 28482.8 |     248 B |          NA |
| ManagedBuffer | True              | 9     | random-4MB       |    81.38 μs |   1.674 μs |  0.092 μs |      -4% |    0.4% | 51538.7 |         - |          NA |
| Managed       | True              | 9     | random-4MB       |    84.46 μs |  10.814 μs |  0.593 μs |      -1% |    0.7% | 49657.4 |     248 B |          NA |
|               |                   |       |                  |             |            |           |          |         |         |           |             |
| Native        | True              | 9     | text-8MB         | 1,650.40 μs |  24.201 μs |  1.327 μs | baseline |         |  5082.8 |         - |          NA |
| NativeStream  | True              | 9     | text-8MB         | 1,768.04 μs |   7.800 μs |  0.428 μs |      +7% |    0.1% |  4744.6 |     248 B |          NA |
| ManagedBuffer | True              | 9     | text-8MB         | 1,702.19 μs |   2.534 μs |  0.139 μs |      +3% |    0.1% |  4928.1 |         - |          NA |
| Managed       | True              | 9     | text-8MB         | 1,909.89 μs |  33.481 μs |  1.835 μs |     +16% |    0.1% |  4392.2 |     248 B |          NA |
