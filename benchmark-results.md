# lz4 managed vs NativeCompressions.LZ4 : benchmark results

Managed implementation vs native lz4 from the [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
NuGet package. BenchmarkDotNet, short run : in-process, pinned to one performance core, 1 warmup + 3 iterations of ~100 ms
per case (`--inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100`).
Indicative figures : differences within a few percent are within noise (see Error / StdDev).

- **Block tables** (CompressFast, CompressHC, Decompress) : native vs lz4managed only, 84 cases in 4.5 minutes, after the
  HC search improvements. **Stream tables** : the previous full run (208 cases in 10 minutes, same configuration).
- Native decompression of random-4MB (stored blocks, pure copying) varies from run to run : 138 μs, 278 μs, then 241 μs
  in the last three runs, while lz4managed stays at about 150 μs. Its −39% here is not a real difference.
- Pinning matters on this CPU (8 performance + 4 efficiency cores) : unpinned, a run moved to an efficiency core is ~1.5x slower.
- Native baseline : NativeCompressions.LZ4 1.3.2 (lz4 v1.11.1, `win-x64` library as shipped in the package).
  Block operations use `LZ4.Block.Compress` / `LZ4.Block.Decompress`, or the package's raw C bindings
  (`LZ4NativeMethods`) where the public API has no parameter for it : acceleration 8 and HC levels.
- **Ratio** : time relative to native (`-10%` = 10% faster, `+5%` = 5% slower).
- **MB/s** : throughput on uncompressed data (1 MB = 10^6 bytes). Each operation processes a whole data set, as independent blocks.
- Native HC reuses a state allocated once (`LZ4_compress_HC_extStateHC`, which initializes it per call), the same work as the managed code. Level 12 processes the first 2 MB of each data set.
- Decompression decodes blocks compressed by the fast compressor (acceleration 1).
- **ManagedCompressions** : the fully managed [ManagedCompressions.Lz4](https://www.nuget.org/packages/ManagedCompressions.Lz4) 0.4.1
  (a port of lz4 1.10.0) is benchmarked only where it does the same work as native lz4 1.11.1 : HC level 9 (blocks
  byte-identical on every data set) and decompression (every data set decoded correctly). These tables leave it out ;
  in the previous full run it was −9% to +8% vs native at HC level 9 (lz4managed −5% to +7%) and −2% to +11% for
  decompression (lz4managed +1% to +6%). Run it with `--filter *.CompressHC* *.Decompress*`.

```
BenchmarkDotNet v0.16.0-preview.1, Windows 11 (10.0.26300.9974)
12th Gen Intel Core i7-12700K 3.60GHz, 1 CPU, 20 logical and 12 physical cores
Memory: 127.75 GB Total, 114.7 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,020.4 μs |   387.19 μs |  21.22 μs | baseline |         |  1194.9 |         - |          NA |
| Managed | 1            | compressible-8MB     |  7,253.9 μs | 1,901.91 μs | 104.25 μs |      +3% |    1.3% |  1156.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib              | 21,706.7 μs | 3,136.46 μs | 171.92 μs | baseline |         |   840.0 |         - |          NA |
| Managed | 1            | corelib              | 21,041.6 μs | 2,795.04 μs | 153.21 μs |      -3% |    0.9% |   866.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,231.0 μs |   119.80 μs |   6.57 μs | baseline |         |   752.5 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,402.3 μs |   403.93 μs |  22.14 μs |      +1% |    0.1% |   747.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,322.0 μs |    23.81 μs |   1.31 μs | baseline |         |   674.7 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,289.2 μs |    46.86 μs |   2.57 μs |      -2% |    0.2% |   691.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,324.6 μs |   123.77 μs |   6.78 μs | baseline |         |   673.4 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,345.6 μs |   477.89 μs |  26.19 μs |      +2% |    1.7% |   662.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | random-4MB           |    173.4 μs |    29.93 μs |   1.64 μs | baseline |         | 24192.6 |         - |          NA |
| Managed | 1            | random-4MB           |    193.9 μs |    87.26 μs |   4.78 μs |     +12% |    2.3% | 21636.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,661.3 μs |   471.15 μs |  25.83 μs | baseline |         |   662.5 |         - |          NA |
| Managed | 1            | text-8MB             | 12,227.8 μs |   326.80 μs |  17.91 μs |      -3% |    0.2% |   686.0 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,533.5 μs |    68.35 μs |   3.75 μs | baseline |         |  1850.4 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,463.3 μs |   245.00 μs |  13.43 μs |      -2% |    0.3% |  1879.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib              | 14,341.7 μs |   830.97 μs |  45.55 μs | baseline |         |  1271.3 |         - |          NA |
| Managed | 8            | corelib              | 13,997.1 μs |   605.87 μs |  33.21 μs |      -2% |    0.3% |  1302.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 16,430.3 μs |   558.78 μs |  30.63 μs | baseline |         |  1109.7 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 16,691.9 μs | 3,789.19 μs | 207.70 μs |      +2% |    1.1% |  1092.3 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,130.7 μs |   117.98 μs |   6.47 μs | baseline |         |   788.9 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,103.3 μs |   198.78 μs |  10.90 μs |      -2% |    1.0% |   808.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    852.7 μs |    30.66 μs |   1.68 μs | baseline |         |  1046.0 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    832.5 μs |    77.35 μs |   4.24 μs |      -2% |    0.5% |  1071.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | random-4MB           |    173.2 μs |    46.37 μs |   2.54 μs | baseline |         | 24220.8 |         - |          NA |
| Managed | 8            | random-4MB           |    173.7 μs |    16.12 μs |   0.88 μs |      +0% |    1.3% | 24149.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,278.4 μs |   734.89 μs |  40.28 μs | baseline |         |  1013.3 |         - |          NA |
| Managed | 8            | text-8MB             |  7,966.6 μs |   331.51 μs |  18.17 μs |      -4% |    0.5% |  1053.0 |         - |          NA |

## CompressHC

| Method  | Level | DataSet              | Mean         | Error        | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------ |--------------------- |-------------:|-------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 2     | compressible-8MB     |  20,419.1 μs |    238.95 μs |    13.10 μs | baseline |         |   410.8 |         - |          NA |
| Managed | 2     | compressible-8MB     |  22,649.2 μs |    435.72 μs |    23.88 μs |     +11% |    0.1% |   370.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | corelib              |  53,812.9 μs | 20,587.53 μs | 1,128.47 μs | baseline |         |   338.8 |         - |          NA |
| Managed | 2     | corelib              |  58,929.8 μs |    654.14 μs |    35.86 μs |     +10% |    1.8% |   309.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | corelib-64KB-blocks  |  68,499.8 μs |  3,344.50 μs |   183.32 μs | baseline |         |   266.2 |         - |          NA |
| Managed | 2     | corelib-64KB-blocks  |  76,753.0 μs |  5,508.57 μs |   301.94 μs |     +12% |    0.4% |   237.6 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | lz4-sources          |   2,097.5 μs |     50.84 μs |     2.79 μs | baseline |         |   425.3 |         - |          NA |
| Managed | 2     | lz4-sources          |   2,311.2 μs |     23.07 μs |     1.26 μs |     +10% |    0.1% |   385.9 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | lz4-sources-4KB-blocks |   2,706.9 μs |     45.78 μs |     2.51 μs | baseline |         |   329.5 |         - |          NA |
| Managed | 2     | lz4-sources-4KB-blocks |   2,935.7 μs |     28.42 μs |     1.56 μs |      +8% |    0.1% |   303.8 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | random-4MB           |     155.5 μs |     19.47 μs |     1.07 μs | baseline |         | 26969.8 |         - |          NA |
| Managed | 2     | random-4MB           |     178.2 μs |     90.65 μs |     4.97 μs |     +15% |    2.5% | 23532.7 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | text-8MB             |  23,762.9 μs |    317.07 μs |    17.38 μs | baseline |         |   353.0 |         - |          NA |
| Managed | 2     | text-8MB             |  27,443.1 μs |  1,912.50 μs |   104.83 μs |     +15% |    0.3% |   305.7 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | compressible-8MB     |  51,687.9 μs |    173.82 μs |     9.53 μs | baseline |         |   162.3 |         - |          NA |
| Managed | 9     | compressible-8MB     |  54,030.2 μs |  1,963.53 μs |   107.63 μs |      +5% |    0.2% |   155.3 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | corelib              | 336,300.6 μs | 28,348.83 μs | 1,553.90 μs | baseline |         |    54.2 |         - |          NA |
| Managed | 9     | corelib              | 356,726.1 μs |  5,335.66 μs |   292.47 μs |      +6% |    0.4% |    51.1 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | corelib-64KB-blocks  | 254,090.4 μs |  2,198.30 μs |   120.50 μs | baseline |         |    71.8 |         - |          NA |
| Managed | 9     | corelib-64KB-blocks  | 268,542.7 μs | 15,967.19 μs |   875.22 μs |      +6% |    0.3% |    67.9 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | lz4-sources          |  19,495.0 μs |     32.90 μs |     1.80 μs | baseline |         |    45.8 |         - |          NA |
| Managed | 9     | lz4-sources          |  21,661.3 μs |  5,311.52 μs |   291.14 μs |     +11% |    1.2% |    41.2 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | lz4-sources-4KB-blocks |   6,654.0 μs |     63.12 μs |     3.46 μs | baseline |         |   134.0 |         - |          NA |
| Managed | 9     | lz4-sources-4KB-blocks |   6,504.7 μs |    157.07 μs |     8.61 μs |      -2% |    0.1% |   137.1 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | random-4MB           |  64,046.7 μs |  1,522.23 μs |    83.44 μs | baseline |         |    65.5 |         - |          NA |
| Managed | 9     | random-4MB           |  62,570.6 μs | 14,682.65 μs |   804.81 μs |      -2% |    1.1% |    67.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | text-8MB             | 129,682.6 μs |    631.15 μs |    34.60 μs | baseline |         |    64.7 |         - |          NA |
| Managed | 9     | text-8MB             | 135,294.8 μs | 13,584.09 μs |   744.59 μs |      +4% |    0.5% |    62.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | compressible-8MB     |  28,428.1 μs |    208.93 μs |    11.45 μs | baseline |         |    73.8 |         - |          NA |
| Managed | 12    | compressible-8MB     |  29,563.0 μs |  1,784.73 μs |    97.83 μs |      +4% |    0.3% |    70.9 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | corelib              |  76,011.6 μs |  3,994.34 μs |   218.94 μs | baseline |         |    27.6 |         - |          NA |
| Managed | 12    | corelib              |  76,589.9 μs |    965.37 μs |    52.92 μs |      +1% |    0.3% |    27.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | corelib-64KB-blocks  |  53,073.3 μs |    743.74 μs |    40.77 μs | baseline |         |    39.5 |         - |          NA |
| Managed | 12    | corelib-64KB-blocks  |  54,655.3 μs | 12,645.22 μs |   693.13 μs |      +3% |    1.1% |    38.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | lz4-sources          |  43,040.3 μs |    862.16 μs |    47.26 μs | baseline |         |    20.7 |         - |          NA |
| Managed | 12    | lz4-sources          |  44,440.5 μs |    496.65 μs |    27.22 μs |      +3% |    0.1% |    20.1 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | lz4-sources-4KB-blocks |  15,481.5 μs |  3,132.60 μs |   171.71 μs | baseline |         |    57.6 |         - |          NA |
| Managed | 12    | lz4-sources-4KB-blocks |  15,133.0 μs |    157.34 μs |     8.62 μs |      -2% |    1.0% |    58.9 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | random-4MB           |  35,036.0 μs |    963.75 μs |    52.83 μs | baseline |         |    59.9 |         - |          NA |
| Managed | 12    | random-4MB           |  33,828.7 μs |  1,288.00 μs |    70.60 μs |      -3% |    0.2% |    62.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | text-8MB             |  59,227.8 μs |  4,451.82 μs |   244.02 μs | baseline |         |    35.4 |         - |          NA |
| Managed | 12    | text-8MB             |  61,685.2 μs |  1,862.20 μs |   102.07 μs |      +4% |    0.4% |    34.0 |         - |          NA |

## Decompress

| Method  | DataSet              | Mean       | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |--------------------- |-----------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | compressible-8MB     | 1,253.6 μs |   151.71 μs |   8.32 μs | baseline |         |  6691.6 |         - |          NA |
| Managed | compressible-8MB     | 1,261.9 μs |   315.50 μs |  17.29 μs |      +1% |    1.3% |  6647.5 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | corelib              | 3,683.6 μs | 1,156.51 μs |  63.39 μs | baseline |         |  4949.9 |         - |          NA |
| Managed | corelib              | 3,856.5 μs | 2,197.11 μs | 120.43 μs |      +5% |    3.1% |  4727.9 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | corelib-64KB-blocks  | 4,096.7 μs |    42.20 μs |   2.31 μs | baseline |         |  4450.7 |         - |          NA |
| Managed | corelib-64KB-blocks  | 4,197.3 μs |   111.38 μs |   6.11 μs |      +2% |    0.1% |  4344.0 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | lz4-sources          |   172.3 μs |     4.41 μs |   0.24 μs | baseline |         |  5176.4 |         - |          NA |
| Managed | lz4-sources          |   175.3 μs |     8.39 μs |   0.46 μs |      +2% |    0.3% |  5087.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | lz4-sources-4KB-blocks |   206.1 μs |    34.24 μs |   1.88 μs | baseline |         |  4327.3 |         - |          NA |
| Managed | lz4-sources-4KB-blocks |   203.1 μs |     5.85 μs |   0.32 μs |      -1% |    0.8% |  4392.6 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | random-4MB           |   241.6 μs |     6.16 μs |   0.34 μs | baseline |         | 17360.6 |         - |          NA |
| Managed | random-4MB           |   147.6 μs |     3.61 μs |   0.20 μs |     -39% |    0.2% | 28421.6 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | text-8MB             | 1,506.9 μs |   239.14 μs |  13.11 μs | baseline |         |  5566.9 |         - |          NA |
| Managed | text-8MB             | 1,535.2 μs |    20.07 μs |   1.10 μs |      +2% |    0.8% |  5464.0 |         - |          NA |

## Streams

Same short run configuration. Data processed in 64 KB chunks:
- `StreamCompress` : `LZ4FrameEncoderStream` (64 KB writes) vs the package's `LZ4Encoder` (64 KB chunks, then `Close`) and `LZ4Stream` (64 KB writes).
- `StreamDecompress` : `LZ4FrameDecoderStream` and `LZ4FrameDecompressor` vs the package's `LZ4Decoder` and `LZ4Stream`, each into a 64 KB buffer per call.
  All decode the same frames, made by `LZ4.Compress` of the package (content size declared, level 0 or 9, linked or independent blocks).

`LZ4Encoder` and `LZ4Decoder` are created once and reused; each stream (`NativeStream`, `Managed`) is created per frame,
the managed ones with their buffers and LZ4 state from pools (`Allocated` : the stream objects only).
The native streaming output differs slightly from the managed stream's one-shot frames : same work, not the exact same bytes.

## StreamCompress

| Method       | Level | DataSet          | Mean         | Error        | StdDev      | Ratio    | RatioSD | MB/s   | Allocated | Alloc Ratio |
|------------- |------ |----------------- |-------------:|-------------:|------------:|---------:|--------:|-------:|----------:|------------:|
| Native       | 0     | compressible-8MB |   8,705.7 μs |    122.34 μs |     6.71 μs | baseline |         |  963.6 |         - |          NA |
| NativeStream | 0     | compressible-8MB |   8,721.6 μs |    586.39 μs |    32.14 μs |      +0% |    0.3% |  961.8 |     264 B |          NA |
| Managed      | 0     | compressible-8MB |   8,042.9 μs |    279.77 μs |    15.34 μs |      -8% |    0.2% | 1043.0 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | corelib          |  26,041.6 μs |  2,157.21 μs |   118.24 μs | baseline |         |  700.2 |         - |          NA |
| NativeStream | 0     | corelib          |  26,440.4 μs |    854.27 μs |    46.83 μs |      +2% |    0.4% |  689.6 |     264 B |          NA |
| Managed      | 0     | corelib          |  24,316.5 μs |  2,602.29 μs |   142.64 μs |      -7% |    0.6% |  749.8 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | lz4-sources      |   1,548.1 μs |     29.86 μs |     1.64 μs | baseline |         |  576.2 |         - |          NA |
| NativeStream | 0     | lz4-sources      |   1,555.6 μs |     38.77 μs |     2.13 μs |      +0% |    0.1% |  573.4 |     264 B |          NA |
| Managed      | 0     | lz4-sources      |   1,436.8 μs |     48.13 μs |     2.64 μs |      -7% |    0.2% |  620.8 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | random-4MB       |     958.1 μs |      8.14 μs |     0.45 μs | baseline |         | 4377.9 |         - |          NA |
| NativeStream | 0     | random-4MB       |   1,010.7 μs |      3.80 μs |     0.21 μs |      +5% |    0.0% | 4149.7 |     264 B |          NA |
| Managed      | 0     | random-4MB       |     997.4 μs |     45.85 μs |     2.51 μs |      +4% |    0.2% | 4205.1 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | text-8MB         |  15,007.4 μs |     80.56 μs |     4.42 μs | baseline |         |  559.0 |         - |          NA |
| NativeStream | 0     | text-8MB         |  15,197.6 μs |    256.10 μs |    14.04 μs |      +1% |    0.1% |  552.0 |     264 B |          NA |
| Managed      | 0     | text-8MB         |  14,027.5 μs |    979.55 μs |    53.69 μs |      -7% |    0.3% |  598.0 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | compressible-8MB |  56,367.1 μs |  3,463.85 μs |   189.87 μs | baseline |         |  148.8 |         - |          NA |
| NativeStream | 9     | compressible-8MB |  56,343.1 μs |  1,143.09 μs |    62.66 μs |      -0% |    0.3% |  148.9 |     264 B |          NA |
| Managed      | 9     | compressible-8MB |  53,587.2 μs |  1,720.63 μs |    94.31 μs |      -5% |    0.3% |  156.5 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | corelib          | 367,287.3 μs | 59,971.43 μs | 3,287.24 μs | baseline |         |   49.6 |         - |          NA |
| NativeStream | 9     | corelib          | 366,399.4 μs |  1,162.07 μs |    63.70 μs |      -0% |    0.8% |   49.8 |     264 B |          NA |
| Managed      | 9     | corelib          | 355,328.1 μs | 10,451.32 μs |   572.87 μs |      -3% |    0.8% |   51.3 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | lz4-sources      |  21,259.7 μs |    664.24 μs |    36.41 μs | baseline |         |   42.0 |         - |          NA |
| NativeStream | 9     | lz4-sources      |  21,336.2 μs |  1,541.41 μs |    84.49 μs |      +0% |    0.4% |   41.8 |     264 B |          NA |
| Managed      | 9     | lz4-sources      |  21,154.7 μs |    173.74 μs |     9.52 μs |      -0% |    0.2% |   42.2 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | random-4MB       |  73,085.2 μs |  2,619.76 μs |   143.60 μs | baseline |         |   57.4 |         - |          NA |
| NativeStream | 9     | random-4MB       |  73,074.1 μs |    583.85 μs |    32.00 μs |      -0% |    0.2% |   57.4 |     264 B |          NA |
| Managed      | 9     | random-4MB       |  61,969.2 μs |    837.12 μs |    45.89 μs |     -15% |    0.2% |   67.7 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | text-8MB         | 146,419.6 μs |  4,556.79 μs |   249.77 μs | baseline |         |   57.3 |         - |          NA |
| NativeStream | 9     | text-8MB         | 147,295.3 μs |  3,542.67 μs |   194.19 μs |      +1% |    0.2% |   57.0 |     264 B |          NA |
| Managed      | 9     | text-8MB         | 137,592.4 μs | 11,174.30 μs |   612.50 μs |      -6% |    0.4% |   61.0 |     424 B |          NA |

## StreamDecompress

| Method        | IndependentBlocks | Level | DataSet          | Mean        | Error        | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------- |------------------ |------ |----------------- |------------:|-------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native        | False             | 0     | compressible-8MB | 1,449.17 μs |    19.377 μs |  1.062 μs | baseline |         |  5788.6 |         - |          NA |
| NativeStream  | False             | 0     | compressible-8MB | 1,534.10 μs |    24.016 μs |  1.316 μs |      +6% |    0.1% |  5468.1 |     248 B |          NA |
| ManagedBuffer | False             | 0     | compressible-8MB | 1,403.08 μs |    29.048 μs |  1.592 μs |      -3% |    0.1% |  5978.7 |         - |          NA |
| Managed       | False             | 0     | compressible-8MB | 1,475.94 μs |    92.608 μs |  5.076 μs |      +2% |    0.3% |  5683.6 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 0     | corelib          | 3,859.63 μs |   204.225 μs | 11.194 μs | baseline |         |  4724.1 |         - |          NA |
| NativeStream  | False             | 0     | corelib          | 4,180.18 μs |   246.636 μs | 13.519 μs |      +8% |    0.4% |  4361.8 |     248 B |          NA |
| ManagedBuffer | False             | 0     | corelib          | 3,855.53 μs |   900.823 μs | 49.377 μs |      -0% |    1.1% |  4729.1 |         - |          NA |
| Managed       | False             | 0     | corelib          | 4,054.01 μs |    68.739 μs |  3.768 μs |      +5% |    0.3% |  4497.6 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 0     | lz4-sources      |   188.58 μs |     6.695 μs |  0.367 μs | baseline |         |  4729.9 |         - |          NA |
| NativeStream  | False             | 0     | lz4-sources      |   198.33 μs |    24.040 μs |  1.318 μs |      +5% |    0.6% |  4497.3 |     248 B |          NA |
| ManagedBuffer | False             | 0     | lz4-sources      |   191.05 μs |     9.441 μs |  0.517 μs |      +1% |    0.3% |  4668.6 |         - |          NA |
| Managed       | False             | 0     | lz4-sources      |   198.68 μs |    13.952 μs |  0.765 μs |      +5% |    0.4% |  4489.4 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 0     | random-4MB       |   147.84 μs |     3.611 μs |  0.198 μs | baseline |         | 28371.0 |         - |          NA |
| NativeStream  | False             | 0     | random-4MB       |   223.98 μs |     8.375 μs |  0.459 μs |     +52% |    0.2% | 18726.2 |     248 B |          NA |
| ManagedBuffer | False             | 0     | random-4MB       |   210.23 μs |    29.470 μs |  1.615 μs |     +42% |    0.7% | 19951.0 |         - |          NA |
| Managed       | False             | 0     | random-4MB       |   199.35 μs |     2.495 μs |  0.137 μs |     +35% |    0.1% | 21039.6 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 0     | text-8MB         | 1,741.30 μs |   311.269 μs | 17.062 μs | baseline |         |  4817.4 |         - |          NA |
| NativeStream  | False             | 0     | text-8MB         | 1,877.82 μs |   346.327 μs | 18.983 μs |      +8% |    1.2% |  4467.2 |     248 B |          NA |
| ManagedBuffer | False             | 0     | text-8MB         | 1,683.63 μs |    24.771 μs |  1.358 μs |      -3% |    0.8% |  4982.5 |         - |          NA |
| Managed       | False             | 0     | text-8MB         | 1,795.26 μs |    18.882 μs |  1.035 μs |      +3% |    0.8% |  4672.6 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 9     | compressible-8MB | 1,469.70 μs |   108.416 μs |  5.943 μs | baseline |         |  5707.7 |         - |          NA |
| NativeStream  | False             | 9     | compressible-8MB | 1,545.87 μs |   479.146 μs | 26.264 μs |      +5% |    1.5% |  5426.5 |     248 B |          NA |
| ManagedBuffer | False             | 9     | compressible-8MB | 1,464.84 μs |   596.233 μs | 32.682 μs |      -0% |    2.0% |  5726.6 |         - |          NA |
| Managed       | False             | 9     | compressible-8MB | 1,496.50 μs |    90.296 μs |  4.949 μs |      +2% |    0.5% |  5605.5 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 9     | corelib          | 4,035.68 μs |   123.596 μs |  6.775 μs | baseline |         |  4518.0 |         - |          NA |
| NativeStream  | False             | 9     | corelib          | 4,337.38 μs |   704.063 μs | 38.592 μs |      +7% |    0.8% |  4203.7 |     248 B |          NA |
| ManagedBuffer | False             | 9     | corelib          | 4,033.55 μs |   125.711 μs |  6.891 μs |      -0% |    0.2% |  4520.4 |         - |          NA |
| Managed       | False             | 9     | corelib          | 4,261.27 μs |   176.041 μs |  9.649 μs |      +6% |    0.2% |  4278.8 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 9     | lz4-sources      |   185.33 μs |     4.011 μs |  0.220 μs | baseline |         |  4812.9 |         - |          NA |
| NativeStream  | False             | 9     | lz4-sources      |   191.05 μs |     5.529 μs |  0.303 μs |      +3% |    0.2% |  4668.7 |     248 B |          NA |
| ManagedBuffer | False             | 9     | lz4-sources      |   185.28 μs |     9.683 μs |  0.531 μs |      -0% |    0.3% |  4814.0 |         - |          NA |
| Managed       | False             | 9     | lz4-sources      |   192.58 μs |    42.628 μs |  2.337 μs |      +4% |    1.1% |  4631.7 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 9     | random-4MB       |   150.70 μs |    29.661 μs |  1.626 μs | baseline |         | 27831.9 |         - |          NA |
| NativeStream  | False             | 9     | random-4MB       |   223.12 μs |     1.984 μs |  0.109 μs |     +48% |    0.9% | 18798.5 |     248 B |          NA |
| ManagedBuffer | False             | 9     | random-4MB       |   195.21 μs |     2.683 μs |  0.147 μs |     +30% |    0.9% | 21486.3 |         - |          NA |
| Managed       | False             | 9     | random-4MB       |   199.17 μs |    25.908 μs |  1.420 μs |     +32% |    1.1% | 21059.2 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | False             | 9     | text-8MB         | 1,967.02 μs |    79.810 μs |  4.375 μs | baseline |         |  4264.6 |         - |          NA |
| NativeStream  | False             | 9     | text-8MB         | 2,156.23 μs | 1,035.002 μs | 56.732 μs |     +10% |    2.3% |  3890.4 |     248 B |          NA |
| ManagedBuffer | False             | 9     | text-8MB         | 1,968.18 μs |   135.630 μs |  7.434 μs |      +0% |    0.4% |  4262.1 |         - |          NA |
| Managed       | False             | 9     | text-8MB         | 2,054.50 μs |   159.493 μs |  8.742 μs |      +4% |    0.4% |  4083.0 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 0     | compressible-8MB | 1,300.87 μs |    41.564 μs |  2.278 μs | baseline |         |  6448.5 |         - |          NA |
| NativeStream  | True              | 0     | compressible-8MB | 1,398.87 μs |    52.330 μs |  2.868 μs |      +8% |    0.2% |  5996.7 |     248 B |          NA |
| ManagedBuffer | True              | 0     | compressible-8MB | 1,305.80 μs |    55.044 μs |  3.017 μs |      +0% |    0.3% |  6424.1 |         - |          NA |
| Managed       | True              | 0     | compressible-8MB | 1,509.44 μs |    51.261 μs |  2.810 μs |     +16% |    0.2% |  5557.4 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 0     | corelib          | 4,113.80 μs |   489.454 μs | 26.829 μs | baseline |         |  4432.2 |         - |          NA |
| NativeStream  | True              | 0     | corelib          | 4,447.52 μs |   432.789 μs | 23.723 μs |      +8% |    0.7% |  4099.6 |     248 B |          NA |
| ManagedBuffer | True              | 0     | corelib          | 4,262.19 μs |    90.434 μs |  4.957 μs |      +4% |    0.6% |  4277.9 |         - |          NA |
| Managed       | True              | 0     | corelib          | 4,841.86 μs |   996.830 μs | 54.640 μs |     +18% |    1.1% |  3765.7 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 0     | lz4-sources      |   211.43 μs |     4.894 μs |  0.268 μs | baseline |         |  4218.7 |         - |          NA |
| NativeStream  | True              | 0     | lz4-sources      |   220.04 μs |     3.515 μs |  0.193 μs |      +4% |    0.1% |  4053.7 |     248 B |          NA |
| ManagedBuffer | True              | 0     | lz4-sources      |   216.04 μs |     1.784 μs |  0.098 μs |      +2% |    0.1% |  4128.6 |         - |          NA |
| Managed       | True              | 0     | lz4-sources      |   237.87 μs |     4.486 μs |  0.246 μs |     +13% |    0.1% |  3749.7 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 0     | random-4MB       |    87.68 μs |    20.948 μs |  1.148 μs | baseline |         | 47834.3 |         - |          NA |
| NativeStream  | True              | 0     | random-4MB       |   161.66 μs |   155.178 μs |  8.506 μs |     +84% |    4.7% | 25945.0 |     248 B |          NA |
| ManagedBuffer | True              | 0     | random-4MB       |    81.48 μs |     3.203 μs |  0.176 μs |      -7% |    1.1% | 51479.1 |         - |          NA |
| Managed       | True              | 0     | random-4MB       |    83.58 μs |     3.443 μs |  0.189 μs |      -5% |    1.2% | 50181.1 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 0     | text-8MB         | 1,689.56 μs |    39.776 μs |  2.180 μs | baseline |         |  4965.0 |         - |          NA |
| NativeStream  | True              | 0     | text-8MB         | 1,825.89 μs |    75.977 μs |  4.165 μs |      +8% |    0.2% |  4594.3 |     248 B |          NA |
| ManagedBuffer | True              | 0     | text-8MB         | 1,783.91 μs |   120.996 μs |  6.632 μs |      +6% |    0.3% |  4702.4 |         - |          NA |
| Managed       | True              | 0     | text-8MB         | 2,000.10 μs |    29.276 μs |  1.605 μs |     +18% |    0.1% |  4194.1 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 9     | compressible-8MB | 1,276.48 μs |    23.016 μs |  1.262 μs | baseline |         |  6571.7 |         - |          NA |
| NativeStream  | True              | 9     | compressible-8MB | 1,364.77 μs |    13.485 μs |  0.739 μs |      +7% |    0.1% |  6146.5 |     248 B |          NA |
| ManagedBuffer | True              | 9     | compressible-8MB | 1,299.26 μs |    80.144 μs |  4.393 μs |      +2% |    0.3% |  6456.4 |         - |          NA |
| Managed       | True              | 9     | compressible-8MB | 1,500.04 μs |    94.197 μs |  5.163 μs |     +18% |    0.3% |  5592.3 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 9     | corelib          | 3,614.97 μs |    42.851 μs |  2.349 μs | baseline |         |  5043.8 |         - |          NA |
| NativeStream  | True              | 9     | corelib          | 3,952.00 μs |   296.791 μs | 16.268 μs |      +9% |    0.4% |  4613.7 |     248 B |          NA |
| ManagedBuffer | True              | 9     | corelib          | 3,746.99 μs |   285.184 μs | 15.632 μs |      +4% |    0.4% |  4866.1 |         - |          NA |
| Managed       | True              | 9     | corelib          | 4,242.46 μs |   253.086 μs | 13.873 μs |     +17% |    0.3% |  4297.8 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 9     | lz4-sources      |   170.90 μs |     0.842 μs |  0.046 μs | baseline |         |  5219.3 |         - |          NA |
| NativeStream  | True              | 9     | lz4-sources      |   176.66 μs |     3.202 μs |  0.176 μs |      +3% |    0.1% |  5049.0 |     248 B |          NA |
| ManagedBuffer | True              | 9     | lz4-sources      |   173.01 μs |     7.249 μs |  0.397 μs |      +1% |    0.2% |  5155.5 |         - |          NA |
| Managed       | True              | 9     | lz4-sources      |   193.77 μs |    29.415 μs |  1.612 μs |     +13% |    0.7% |  4603.1 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 9     | random-4MB       |    85.69 μs |     2.424 μs |  0.133 μs | baseline |         | 48948.0 |         - |          NA |
| NativeStream  | True              | 9     | random-4MB       |   150.28 μs |    45.400 μs |  2.489 μs |     +75% |    1.4% | 27910.0 |     248 B |          NA |
| ManagedBuffer | True              | 9     | random-4MB       |    82.44 μs |    10.789 μs |  0.591 μs |      -4% |    0.6% | 50877.7 |         - |          NA |
| Managed       | True              | 9     | random-4MB       |    84.41 μs |    13.955 μs |  0.765 μs |      -1% |    0.8% | 49689.3 |     248 B |          NA |
|               |                   |       |                  |             |              |           |          |         |         |           |             |
| Native        | True              | 9     | text-8MB         | 1,676.45 μs |   378.966 μs | 20.772 μs | baseline |         |  5003.8 |         - |          NA |
| NativeStream  | True              | 9     | text-8MB         | 1,775.68 μs |    64.941 μs |  3.560 μs |      +6% |    1.1% |  4724.2 |     248 B |          NA |
| ManagedBuffer | True              | 9     | text-8MB         | 1,737.41 μs |    27.446 μs |  1.504 μs |      +4% |    1.1% |  4828.2 |         - |          NA |
| Managed       | True              | 9     | text-8MB         | 1,960.20 μs |    36.653 μs |  2.009 μs |     +17% |    1.1% |  4279.5 |     248 B |          NA |
