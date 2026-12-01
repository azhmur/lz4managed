# lz4 managed vs NativeCompressions.LZ4 : benchmark results

Managed implementation vs native lz4 from the [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
NuGet package. BenchmarkDotNet, short run : in-process, 1 warmup + 3 iterations of ~100 ms per case
(`--inProcess --warmupCount 1 --iterationCount 3 --iterationTime 100`), 194 cases in 9.5 minutes.
Indicative figures : differences within a few percent are within noise (see Error / StdDev), and a few cases are outliers
(a large Error, or a native time far from `NativeStream` on the same input).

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
Memory: 127.75 GB Total, 109.07 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error        | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|-------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,054.3 μs |  2,309.28 μs |   126.58 μs | baseline |         |  1189.2 |         - |          NA |
| Managed | 1            | compressible-8MB     |  8,222.8 μs |    481.29 μs |    26.38 μs |     +17% |    1.6% |  1020.2 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | corelib              | 21,463.9 μs |  1,567.39 μs |    85.91 μs | baseline |         |   849.5 |         - |          NA |
| Managed | 1            | corelib              | 24,913.9 μs | 12,696.77 μs |   695.95 μs |     +16% |    2.4% |   731.8 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 25,026.4 μs | 26,266.43 μs | 1,439.75 μs | baseline |         |   728.6 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 25,783.0 μs |  1,313.83 μs |    72.02 μs |      +3% |    4.9% |   707.2 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,297.3 μs |     75.34 μs |     4.13 μs | baseline |         |   687.5 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,425.6 μs |    115.43 μs |     6.33 μs |     +10% |    0.5% |   625.7 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,281.2 μs |     35.93 μs |     1.97 μs | baseline |         |   696.2 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,378.0 μs |    163.61 μs |     8.97 μs |      +8% |    0.6% |   647.3 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | random-4MB           |    175.3 μs |     38.49 μs |     2.11 μs | baseline |         | 23923.0 |         - |          NA |
| Managed | 1            | random-4MB           |    182.9 μs |     40.75 μs |     2.23 μs |      +4% |    1.5% | 22929.3 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,415.6 μs |    216.60 μs |    11.87 μs | baseline |         |   675.6 |         - |          NA |
| Managed | 1            | text-8MB             | 14,021.9 μs |    517.26 μs |    28.35 μs |     +13% |    0.2% |   598.3 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,462.3 μs |    145.02 μs |     7.95 μs | baseline |         |  1879.9 |         - |          NA |
| Managed | 8            | compressible-8MB     |  5,614.2 μs |    229.09 μs |    12.56 μs |     +26% |    0.2% |  1494.2 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | corelib              | 13,947.9 μs |    437.35 μs |    23.97 μs | baseline |         |  1307.2 |         - |          NA |
| Managed | 8            | corelib              | 16,339.6 μs |  1,658.07 μs |    90.88 μs |     +17% |    0.5% |  1115.9 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 16,026.8 μs |    484.14 μs |    26.54 μs | baseline |         |  1137.7 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 16,710.8 μs |  1,388.79 μs |    76.12 μs |      +4% |    0.4% |  1091.1 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,091.8 μs |     42.03 μs |     2.30 μs | baseline |         |   817.0 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,197.3 μs |    115.43 μs |     6.33 μs |     +10% |    0.5% |   744.9 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    839.2 μs |     53.60 μs |     2.94 μs | baseline |         |  1062.9 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    859.1 μs |     47.46 μs |     2.60 μs |      +2% |    0.4% |  1038.3 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | random-4MB           |    176.2 μs |     34.82 μs |     1.91 μs | baseline |         | 23808.7 |         - |          NA |
| Managed | 8            | random-4MB           |    179.8 μs |     38.46 μs |     2.11 μs |      +2% |    1.4% | 23333.1 |         - |          NA |
|         |              |                      |             |              |             |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,123.5 μs |     73.44 μs |     4.03 μs | baseline |         |  1032.6 |         - |          NA |
| Managed | 8            | text-8MB             |  9,109.5 μs |    293.80 μs |    16.10 μs |     +12% |    0.2% |   920.9 |         - |          NA |

## CompressHC

| Method  | Level | DataSet              | Mean         | Error         | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------ |--------------------- |-------------:|--------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 2     | compressible-8MB     |  20,102.9 μs |     955.04 μs |    52.35 μs | baseline |         |   417.3 |         - |          NA |
| Managed | 2     | compressible-8MB     |  21,860.9 μs |     876.77 μs |    48.06 μs |      +9% |    0.3% |   383.7 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | corelib              |  51,434.7 μs |   1,070.00 μs |    58.65 μs | baseline |         |   354.5 |         - |          NA |
| Managed | 2     | corelib              |  56,871.0 μs |   1,039.65 μs |    56.99 μs |     +11% |    0.1% |   320.6 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | corelib-64KB-blocks  |  67,037.0 μs |   1,108.07 μs |    60.74 μs | baseline |         |   272.0 |         - |          NA |
| Managed | 2     | corelib-64KB-blocks  |  74,345.6 μs |   6,550.88 μs |   359.08 μs |     +11% |    0.4% |   245.2 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | lz4-sources          |   2,067.3 μs |     408.63 μs |    22.40 μs | baseline |         |   431.5 |         - |          NA |
| Managed | 2     | lz4-sources          |   2,257.6 μs |     183.77 μs |    10.07 μs |      +9% |    1.0% |   395.1 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | lz4-sources-4KB-blocks |   2,660.8 μs |      25.62 μs |     1.40 μs | baseline |         |   335.2 |         - |          NA |
| Managed | 2     | lz4-sources-4KB-blocks |   2,846.5 μs |      98.78 μs |     5.41 μs |      +7% |    0.2% |   313.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | random-4MB           |     156.4 μs |      14.21 μs |     0.78 μs | baseline |         | 26810.3 |         - |          NA |
| Managed | 2     | random-4MB           |     157.3 μs |     117.81 μs |     6.46 μs |      +1% |    3.6% | 26664.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 2     | text-8MB             |  23,409.5 μs |     538.54 μs |    29.52 μs | baseline |         |   358.3 |         - |          NA |
| Managed | 2     | text-8MB             |  26,525.6 μs |   1,060.69 μs |    58.14 μs |     +13% |    0.2% |   316.2 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | compressible-8MB     |  50,759.2 μs |   2,035.98 μs |   111.60 μs | baseline |         |   165.3 |         - |          NA |
| Managed | 9     | compressible-8MB     |  52,716.6 μs |   1,783.07 μs |    97.74 μs |      +4% |    0.2% |   159.1 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | corelib              | 328,796.8 μs |   5,227.02 μs |   286.51 μs | baseline |         |    55.5 |         - |          NA |
| Managed | 9     | corelib              | 355,588.4 μs |  15,110.07 μs |   828.23 μs |      +8% |    0.2% |    51.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | corelib-64KB-blocks  | 248,896.8 μs |   3,295.79 μs |   180.65 μs | baseline |         |    73.3 |         - |          NA |
| Managed | 9     | corelib-64KB-blocks  | 268,022.9 μs |  12,937.26 μs |   709.13 μs |      +8% |    0.2% |    68.0 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | lz4-sources          |  19,103.6 μs |     334.98 μs |    18.36 μs | baseline |         |    46.7 |         - |          NA |
| Managed | 9     | lz4-sources          |  21,644.5 μs |     378.01 μs |    20.72 μs |     +13% |    0.1% |    41.2 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | lz4-sources-4KB-blocks |   6,529.6 μs |     147.63 μs |     8.09 μs | baseline |         |   136.6 |         - |          NA |
| Managed | 9     | lz4-sources-4KB-blocks |   7,118.6 μs |   1,134.05 μs |    62.16 μs |      +9% |    0.8% |   125.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | random-4MB           | 124,873.7 μs | 144,322.13 μs | 7,910.78 μs | baseline |         |    33.6 |         - |          NA |
| Managed | 9     | random-4MB           | 118,462.1 μs |  13,138.30 μs |   720.15 μs |      -5% |    5.7% |    35.4 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 9     | text-8MB             | 262,461.7 μs |  17,476.10 μs |   957.92 μs | baseline |         |    32.0 |         - |          NA |
| Managed | 9     | text-8MB             | 249,108.2 μs |  11,010.23 μs |   603.51 μs |      -5% |    0.4% |    33.7 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | compressible-8MB     |  49,350.7 μs |   2,680.20 μs |   146.91 μs | baseline |         |    42.5 |         - |          NA |
| Managed | 12    | compressible-8MB     |  50,832.6 μs |   9,287.31 μs |   509.07 μs |      +3% |    0.9% |    41.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | corelib              | 125,942.6 μs |  14,519.96 μs |   795.89 μs | baseline |         |    16.7 |         - |          NA |
| Managed | 12    | corelib              | 124,606.6 μs |   9,398.30 μs |   515.15 μs |      -1% |    0.7% |    16.8 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | corelib-64KB-blocks  |  86,359.4 μs |   3,154.41 μs |   172.90 μs | baseline |         |    24.3 |         - |          NA |
| Managed | 12    | corelib-64KB-blocks  |  86,392.6 μs |  14,525.12 μs |   796.17 μs |      +0% |    0.8% |    24.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | lz4-sources          |  70,401.3 μs |   8,519.13 μs |   466.96 μs | baseline |         |    12.7 |         - |          NA |
| Managed | 12    | lz4-sources          |  58,168.3 μs | 180,086.30 μs | 9,871.14 μs |     -17% |   14.7% |    15.3 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | lz4-sources-4KB-blocks |  24,219.5 μs |   2,338.05 μs |   128.16 μs | baseline |         |    36.8 |         - |          NA |
| Managed | 12    | lz4-sources-4KB-blocks |  25,344.1 μs |   1,638.10 μs |    89.79 μs |      +5% |    0.6% |    35.2 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | random-4MB           |  64,642.6 μs |  11,519.46 μs |   631.42 μs | baseline |         |    32.4 |         - |          NA |
| Managed | 12    | random-4MB           |  61,010.0 μs |   2,941.27 μs |   161.22 μs |      -6% |    0.9% |    34.4 |         - |          NA |
|         |       |                      |              |               |             |          |         |         |           |             |
| Native  | 12    | text-8MB             |  99,602.2 μs |   2,424.58 μs |   132.90 μs | baseline |         |    21.1 |         - |          NA |
| Managed | 12    | text-8MB             | 103,481.7 μs |  14,113.37 μs |   773.60 μs |      +4% |    0.7% |    20.3 |         - |          NA |

## Decompress

| Method  | DataSet              | Mean       | Error       | StdDev   | Ratio    | RatioSD | MB/s   | Allocated | Alloc Ratio |
|-------- |--------------------- |-----------:|------------:|---------:|---------:|--------:|-------:|----------:|------------:|
| Native  | compressible-8MB     | 2,165.8 μs |    32.73 μs |  1.79 μs | baseline |         | 3873.3 |         - |          NA |
| Managed | compressible-8MB     | 2,252.8 μs |    73.71 μs |  4.04 μs |      +4% |    0.2% | 3723.6 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | corelib              | 6,139.9 μs |   921.29 μs | 50.50 μs | baseline |         | 2969.6 |         - |          NA |
| Managed | corelib              | 6,467.4 μs | 1,080.78 μs | 59.24 μs |      +5% |    1.1% | 2819.3 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | corelib-64KB-blocks  | 6,744.5 μs |   444.73 μs | 24.38 μs | baseline |         | 2703.4 |         - |          NA |
| Managed | corelib-64KB-blocks  | 7,292.3 μs |   622.27 μs | 34.11 μs |      +8% |    0.5% | 2500.3 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | lz4-sources          |   285.6 μs |    23.58 μs |  1.29 μs | baseline |         | 3123.1 |         - |          NA |
| Managed | lz4-sources          |   310.2 μs |    36.75 μs |  2.01 μs |      +9% |    0.7% | 2875.9 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | lz4-sources-4KB-blocks |   336.3 μs |    17.61 μs |  0.97 μs | baseline |         | 2652.4 |         - |          NA |
| Managed | lz4-sources-4KB-blocks |   361.1 μs |    33.00 μs |  1.81 μs |      +7% |    0.5% | 2470.3 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | random-4MB           |   503.9 μs |     4.16 μs |  0.23 μs | baseline |         | 8322.9 |         - |          NA |
| Managed | random-4MB           |   465.9 μs |    11.52 μs |  0.63 μs |      -8% |    0.1% | 9002.7 |         - |          NA |
|         |                      |            |             |          |          |         |        |           |             |
| Native  | text-8MB             | 2,401.6 μs |    97.23 μs |  5.33 μs | baseline |         | 3493.0 |         - |          NA |
| Managed | text-8MB             | 2,638.2 μs |    52.42 μs |  2.87 μs |     +10% |    0.2% | 3179.7 |         - |          NA |

## Streams

Same short run configuration. Data processed in 64 KB chunks:
- `StreamCompress` : `LZ4FrameEncoderStream` (64 KB writes) vs the package's `LZ4Encoder` (64 KB chunks, then `Close`) and `LZ4Stream` (64 KB writes).
- `StreamDecompress` : `LZ4FrameDecoderStream` and `LZ4FrameDecompressor` vs the package's `LZ4Decoder` and `LZ4Stream`, each into a 64 KB buffer per call.
  All decode the same frames, made by `LZ4.Compress` of the package (content size declared, level 0 or 9, linked or independent blocks).

`LZ4Encoder` and `LZ4Decoder` are created once and reused; each stream (`NativeStream`, `Managed`) is created per frame,
the managed ones with their buffers and LZ4 state from pools (`Allocated` : the stream objects only).
The native streaming output differs slightly from the managed stream's one-shot frames : same work, not the exact same bytes.

## StreamCompress

| Method       | Level | DataSet          | Mean       | Error       | StdDev    | Ratio    | RatioSD | MB/s   | Allocated | Alloc Ratio |
|------------- |------ |----------------- |-----------:|------------:|----------:|---------:|--------:|-------:|----------:|------------:|
| Native       | 0     | compressible-8MB |  15.637 ms |   0.1188 ms | 0.0065 ms | baseline |         |  536.5 |         - |          NA |
| NativeStream | 0     | compressible-8MB |  15.763 ms |   0.1531 ms | 0.0084 ms |      +1% |    0.1% |  532.2 |     264 B |          NA |
| Managed      | 0     | compressible-8MB |  16.286 ms |   1.0982 ms | 0.0602 ms |      +4% |    0.3% |  515.1 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 0     | corelib          |  46.026 ms |   1.6884 ms | 0.0925 ms | baseline |         |  396.1 |         - |          NA |
| NativeStream | 0     | corelib          |  46.883 ms |   0.9177 ms | 0.0503 ms |      +2% |    0.2% |  388.9 |     264 B |          NA |
| Managed      | 0     | corelib          |  46.605 ms |   1.4670 ms | 0.0804 ms |      +1% |    0.2% |  391.2 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 0     | lz4-sources      |   2.475 ms |   0.1055 ms | 0.0058 ms | baseline |         |  360.3 |         - |          NA |
| NativeStream | 0     | lz4-sources      |   2.496 ms |   0.0589 ms | 0.0032 ms |      +1% |    0.2% |  357.3 |     264 B |          NA |
| Managed      | 0     | lz4-sources      |   2.426 ms |   0.2458 ms | 0.0135 ms |      -2% |    0.5% |  367.6 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 0     | random-4MB       |   1.542 ms |   2.0115 ms | 0.1103 ms | baseline |         | 2720.3 |         - |          NA |
| NativeStream | 0     | random-4MB       |   1.703 ms |   0.2154 ms | 0.0118 ms |     +11% |    6.3% | 2462.7 |     264 B |          NA |
| Managed      | 0     | random-4MB       |   1.854 ms |   0.0601 ms | 0.0033 ms |     +21% |    6.3% | 2262.2 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 0     | text-8MB         |  26.429 ms |   0.3456 ms | 0.0189 ms | baseline |         |  317.4 |         - |          NA |
| NativeStream | 0     | text-8MB         |  26.670 ms |   0.9807 ms | 0.0538 ms |      +1% |    0.2% |  314.5 |     264 B |          NA |
| Managed      | 0     | text-8MB         |  26.271 ms |   1.7609 ms | 0.0965 ms |      -1% |    0.3% |  319.3 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 9     | compressible-8MB | 103.328 ms |   4.4032 ms | 0.2414 ms | baseline |         |   81.2 |         - |          NA |
| NativeStream | 9     | compressible-8MB | 104.031 ms |   4.7529 ms | 0.2605 ms |      +1% |    0.3% |   80.6 |     264 B |          NA |
| Managed      | 9     | compressible-8MB | 100.284 ms |   3.7656 ms | 0.2064 ms |      -3% |    0.3% |   83.6 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 9     | corelib          | 711.942 ms |  40.1954 ms | 2.2032 ms | baseline |         |   25.6 |         - |          NA |
| NativeStream | 9     | corelib          | 367.254 ms | 116.4162 ms | 6.3812 ms |     -48% |    1.5% |   49.6 |     264 B |          NA |
| Managed      | 9     | corelib          | 360.357 ms |  19.0387 ms | 1.0436 ms |     -49% |    0.4% |   50.6 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 9     | lz4-sources      |  21.053 ms |   2.6660 ms | 0.1461 ms | baseline |         |   42.4 |         - |          NA |
| NativeStream | 9     | lz4-sources      |  22.074 ms |   3.9232 ms | 0.2150 ms |      +5% |    1.0% |   40.4 |     264 B |          NA |
| Managed      | 9     | lz4-sources      |  22.499 ms |   4.7042 ms | 0.2579 ms |      +7% |    1.2% |   39.6 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 9     | random-4MB       |  71.425 ms |   1.1944 ms | 0.0655 ms | baseline |         |   58.7 |         - |          NA |
| NativeStream | 9     | random-4MB       |  72.523 ms |  16.9934 ms | 0.9315 ms |      +2% |    1.1% |   57.8 |     264 B |          NA |
| Managed      | 9     | random-4MB       |  59.523 ms |   2.7187 ms | 0.1490 ms |     -17% |    0.2% |   70.5 |     424 B |          NA |
|              |       |                  |            |             |           |          |         |        |           |             |
| Native       | 9     | text-8MB         | 144.315 ms |  12.3776 ms | 0.6785 ms | baseline |         |   58.1 |         - |          NA |
| NativeStream | 9     | text-8MB         | 144.133 ms |   5.8034 ms | 0.3181 ms |      -0% |    0.4% |   58.2 |     264 B |          NA |
| Managed      | 9     | text-8MB         | 140.237 ms |   1.7363 ms | 0.0952 ms |      -3% |    0.4% |   59.8 |     424 B |          NA |

## StreamDecompress

| Method        | IndependentBlocks | Level | DataSet          | Mean        | Error        | StdDev     | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------- |------------------ |------ |----------------- |------------:|-------------:|-----------:|---------:|--------:|--------:|----------:|------------:|
| Native        | False             | 0     | compressible-8MB | 1,432.48 μs |   186.535 μs |  10.225 μs | baseline |         |  5856.0 |         - |          NA |
| NativeStream  | False             | 0     | compressible-8MB | 1,504.05 μs |    47.563 μs |   2.607 μs |      +5% |    0.6% |  5577.3 |     248 B |          NA |
| ManagedBuffer | False             | 0     | compressible-8MB | 1,386.83 μs |   168.479 μs |   9.235 μs |      -3% |    0.8% |  6048.8 |         - |          NA |
| Managed       | False             | 0     | compressible-8MB | 1,481.01 μs |   651.608 μs |  35.717 μs |      +3% |    2.2% |  5664.1 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | corelib          | 3,783.74 μs |    42.064 μs |   2.306 μs | baseline |         |  4818.8 |         - |          NA |
| NativeStream  | False             | 0     | corelib          | 4,086.51 μs |   149.577 μs |   8.199 μs |      +8% |    0.2% |  4461.8 |     248 B |          NA |
| ManagedBuffer | False             | 0     | corelib          | 3,735.63 μs |    46.647 μs |   2.557 μs |      -1% |    0.1% |  4880.9 |         - |          NA |
| Managed       | False             | 0     | corelib          | 4,006.03 μs |   643.123 μs |  35.252 μs |      +6% |    0.8% |  4551.4 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | lz4-sources      |   185.35 μs |     6.260 μs |   0.343 μs | baseline |         |  4812.1 |         - |          NA |
| NativeStream  | False             | 0     | lz4-sources      |   198.78 μs |    27.444 μs |   1.504 μs |      +7% |    0.7% |  4487.2 |     248 B |          NA |
| ManagedBuffer | False             | 0     | lz4-sources      |   186.64 μs |    22.763 μs |   1.248 μs |      +1% |    0.6% |  4778.9 |         - |          NA |
| Managed       | False             | 0     | lz4-sources      |   194.44 μs |    11.766 μs |   0.645 μs |      +5% |    0.3% |  4587.2 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | random-4MB       |   148.54 μs |    15.929 μs |   0.873 μs | baseline |         | 28236.7 |         - |          NA |
| NativeStream  | False             | 0     | random-4MB       |   216.07 μs |     6.397 μs |   0.351 μs |     +45% |    0.5% | 19412.0 |     248 B |          NA |
| ManagedBuffer | False             | 0     | random-4MB       |   198.18 μs |    10.327 μs |   0.566 μs |     +33% |    0.6% | 21164.5 |         - |          NA |
| Managed       | False             | 0     | random-4MB       |   199.90 μs |    20.346 μs |   1.115 μs |     +35% |    0.7% | 20982.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | text-8MB         | 1,733.81 μs |   456.563 μs |  25.026 μs | baseline |         |  4838.2 |         - |          NA |
| NativeStream  | False             | 0     | text-8MB         | 3,501.57 μs |   868.021 μs |  47.579 μs |    +102% |    1.7% |  2395.7 |     248 B |          NA |
| ManagedBuffer | False             | 0     | text-8MB         | 2,939.95 μs |   165.459 μs |   9.069 μs |     +70% |    1.3% |  2853.3 |         - |          NA |
| Managed       | False             | 0     | text-8MB         | 3,190.74 μs |   380.931 μs |  20.880 μs |     +84% |    1.4% |  2629.1 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | compressible-8MB | 2,748.29 μs |   169.706 μs |   9.302 μs | baseline |         |  3052.3 |         - |          NA |
| NativeStream  | False             | 9     | compressible-8MB | 2,874.77 μs |   177.068 μs |   9.706 μs |      +5% |    0.4% |  2918.0 |     248 B |          NA |
| ManagedBuffer | False             | 9     | compressible-8MB | 2,682.27 μs |   116.035 μs |   6.360 μs |      -2% |    0.4% |  3127.4 |         - |          NA |
| Managed       | False             | 9     | compressible-8MB | 2,798.20 μs |   183.265 μs |  10.045 μs |      +2% |    0.4% |  2997.9 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | corelib          | 8,452.07 μs |   336.441 μs |  18.441 μs | baseline |         |  2157.2 |         - |          NA |
| NativeStream  | False             | 9     | corelib          | 7,787.26 μs |   809.986 μs |  44.398 μs |      -8% |    0.5% |  2341.4 |     248 B |          NA |
| ManagedBuffer | False             | 9     | corelib          | 7,223.98 μs | 1,181.630 μs |  64.769 μs |     -15% |    0.8% |  2524.0 |         - |          NA |
| Managed       | False             | 9     | corelib          | 7,737.79 μs | 1,240.634 μs |  68.003 μs |      -8% |    0.8% |  2356.4 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | lz4-sources      |   333.26 μs |    16.584 μs |   0.909 μs | baseline |         |  2676.4 |         - |          NA |
| NativeStream  | False             | 9     | lz4-sources      |   346.68 μs |    29.637 μs |   1.624 μs |      +4% |    0.5% |  2572.9 |     248 B |          NA |
| ManagedBuffer | False             | 9     | lz4-sources      |   336.77 μs |    54.385 μs |   2.981 μs |      +1% |    0.8% |  2648.6 |         - |          NA |
| Managed       | False             | 9     | lz4-sources      |   350.71 μs |    70.870 μs |   3.885 μs |      +5% |    1.0% |  2543.3 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | random-4MB       |   271.49 μs |    18.464 μs |   1.012 μs | baseline |         | 15449.3 |         - |          NA |
| NativeStream  | False             | 9     | random-4MB       |   431.37 μs |    17.749 μs |   0.973 μs |     +59% |    0.4% |  9723.2 |     248 B |          NA |
| ManagedBuffer | False             | 9     | random-4MB       |   313.95 μs |    42.979 μs |   2.356 μs |     +16% |    0.7% | 13359.9 |         - |          NA |
| Managed       | False             | 9     | random-4MB       |   322.24 μs |    61.532 μs |   3.373 μs |     +19% |    1.0% | 13016.1 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | text-8MB         | 3,409.22 μs |    20.843 μs |   1.142 μs | baseline |         |  2460.6 |         - |          NA |
| NativeStream  | False             | 9     | text-8MB         | 3,610.99 μs |    31.356 μs |   1.719 μs |      +6% |    0.1% |  2323.1 |     248 B |          NA |
| ManagedBuffer | False             | 9     | text-8MB         | 3,364.45 μs |    68.176 μs |   3.737 μs |      -1% |    0.1% |  2493.3 |         - |          NA |
| Managed       | False             | 9     | text-8MB         | 3,741.55 μs |    52.394 μs |   2.872 μs |     +10% |    0.1% |  2242.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | compressible-8MB | 2,235.44 μs |   436.961 μs |  23.951 μs | baseline |         |  3752.5 |         - |          NA |
| NativeStream  | True              | 0     | compressible-8MB | 2,394.06 μs |     2.550 μs |   0.140 μs |      +7% |    0.9% |  3503.9 |     248 B |          NA |
| ManagedBuffer | True              | 0     | compressible-8MB | 2,306.01 μs |     9.995 μs |   0.548 μs |      +3% |    0.9% |  3637.7 |         - |          NA |
| Managed       | True              | 0     | compressible-8MB | 2,760.11 μs |    20.230 μs |   1.109 μs |     +23% |    0.9% |  3039.2 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | corelib          | 6,748.45 μs |   301.463 μs |  16.524 μs | baseline |         |  2701.8 |         - |          NA |
| NativeStream  | True              | 0     | corelib          | 7,478.90 μs |   328.207 μs |  17.990 μs |     +11% |    0.3% |  2437.9 |     248 B |          NA |
| ManagedBuffer | True              | 0     | corelib          | 7,326.00 μs |   870.189 μs |  47.698 μs |      +9% |    0.6% |  2488.8 |         - |          NA |
| Managed       | True              | 0     | corelib          | 8,481.43 μs |   263.535 μs |  14.445 μs |     +26% |    0.3% |  2149.8 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | lz4-sources      |   344.17 μs |    28.250 μs |   1.548 μs | baseline |         |  2591.6 |         - |          NA |
| NativeStream  | True              | 0     | lz4-sources      |   374.80 μs |   207.850 μs |  11.393 μs |      +9% |    2.7% |  2379.8 |     248 B |          NA |
| ManagedBuffer | True              | 0     | lz4-sources      |   377.99 μs |     2.616 μs |   0.143 μs |     +10% |    0.4% |  2359.7 |         - |          NA |
| Managed       | True              | 0     | lz4-sources      |   423.95 μs |    16.314 μs |   0.894 μs |     +23% |    0.4% |  2103.9 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | random-4MB       |   161.46 μs |    33.780 μs |   1.852 μs | baseline |         | 25977.9 |         - |          NA |
| NativeStream  | True              | 0     | random-4MB       |   326.39 μs |    69.138 μs |   3.790 μs |    +102% |    1.4% | 12850.6 |     248 B |          NA |
| ManagedBuffer | True              | 0     | random-4MB       |   165.78 μs |    46.425 μs |   2.545 μs |      +3% |    1.7% | 25301.0 |         - |          NA |
| Managed       | True              | 0     | random-4MB       |   164.99 μs |    16.374 μs |   0.898 μs |      +2% |    1.1% | 25422.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | text-8MB         | 2,627.33 μs |   132.099 μs |   7.241 μs | baseline |         |  3192.8 |         - |          NA |
| NativeStream  | True              | 0     | text-8MB         | 2,708.79 μs | 7,226.721 μs | 396.121 μs |      +3% |   12.7% |  3096.8 |     248 B |          NA |
| ManagedBuffer | True              | 0     | text-8MB         | 3,072.18 μs | 2,065.203 μs | 113.201 μs |     +17% |    3.2% |  2730.5 |         - |          NA |
| Managed       | True              | 0     | text-8MB         | 3,492.55 μs |   391.291 μs |  21.448 μs |     +33% |    0.6% |  2401.9 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | compressible-8MB | 2,003.32 μs | 3,493.090 μs | 191.468 μs | baseline |         |  4187.4 |         - |          NA |
| NativeStream  | True              | 9     | compressible-8MB | 2,392.03 μs |   170.040 μs |   9.320 μs |     +20% |    8.1% |  3506.9 |     248 B |          NA |
| ManagedBuffer | True              | 9     | compressible-8MB | 2,310.78 μs |    72.101 μs |   3.952 μs |     +16% |    8.1% |  3630.2 |         - |          NA |
| Managed       | True              | 9     | compressible-8MB | 2,742.01 μs |    64.102 μs |   3.514 μs |     +38% |    8.1% |  3059.3 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | corelib          | 6,018.16 μs |   169.719 μs |   9.303 μs | baseline |         |  3029.7 |         - |          NA |
| NativeStream  | True              | 9     | corelib          | 6,638.21 μs |   963.827 μs |  52.831 μs |     +10% |    0.7% |  2746.7 |     248 B |          NA |
| ManagedBuffer | True              | 9     | corelib          | 6,476.08 μs |   821.240 μs |  45.015 μs |      +8% |    0.6% |  2815.5 |         - |          NA |
| Managed       | True              | 9     | corelib          | 7,617.80 μs |   882.150 μs |  48.354 μs |     +27% |    0.6% |  2393.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | lz4-sources      |   283.71 μs |    48.295 μs |   2.647 μs | baseline |         |  3143.8 |         - |          NA |
| NativeStream  | True              | 9     | lz4-sources      |   296.02 μs |    11.672 μs |   0.640 μs |      +4% |    0.8% |  3013.2 |     248 B |          NA |
| ManagedBuffer | True              | 9     | lz4-sources      |   305.13 μs |    36.499 μs |   2.001 μs |      +8% |    1.0% |  2923.1 |         - |          NA |
| Managed       | True              | 9     | lz4-sources      |   350.28 μs |    47.408 μs |   2.599 μs |     +23% |    1.0% |  2546.4 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | random-4MB       |   265.94 μs |    21.081 μs |   1.156 μs | baseline |         | 15771.9 |         - |          NA |
| NativeStream  | True              | 9     | random-4MB       |   248.13 μs | 1,282.776 μs |  70.313 μs |      -7% |   24.5% | 16903.4 |     248 B |          NA |
| ManagedBuffer | True              | 9     | random-4MB       |    85.45 μs |    31.529 μs |   1.728 μs |     -68% |    1.8% | 49084.5 |         - |          NA |
| Managed       | True              | 9     | random-4MB       |   170.15 μs |    88.184 μs |   4.834 μs |     -36% |    2.5% | 24650.8 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | text-8MB         | 2,588.65 μs |    61.592 μs |   3.376 μs | baseline |         |  3240.5 |         - |          NA |
| NativeStream  | True              | 9     | text-8MB         | 2,803.63 μs |   236.020 μs |  12.937 μs |      +8% |    0.4% |  2992.1 |     248 B |          NA |
| ManagedBuffer | True              | 9     | text-8MB         | 2,884.25 μs |    47.182 μs |   2.586 μs |     +11% |    0.1% |  2908.4 |         - |          NA |
| Managed       | True              | 9     | text-8MB         | 3,345.02 μs |   185.282 μs |  10.156 μs |     +29% |    0.3% |  2507.8 |     248 B |          NA |
