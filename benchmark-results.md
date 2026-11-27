# lz4 managed vs native : benchmark results

Managed implementation on `ref byte` (no pinned pointers) vs native built for AVX2. BenchmarkDotNet, short run : in-process,
1 warmup + 3 iterations of ~100 ms per case (`--inProcess --warmupCount 1 --iterationCount 3 --iterationTime 100`), 84 cases in 4.5 minutes.
Indicative figures : differences within a few percent are within noise (see Error / StdDev).

- Native baseline : lz4 v1.11.2 from the submodule, `lz4native.dll` built with MSVC x64 `/O2 /GL /arch:AVX2`
  (the same instruction set level as the JIT : x86-64-v3 ; this CPU has no AVX-512).
- **Ratio** : managed time relative to native (`-10%` = managed 10% faster, `+5%` = managed 5% slower).
- **MB/s** : throughput on uncompressed data (1 MB = 10^6 bytes). Each operation processes a whole data set, as independent blocks.
- Native HC reuses an initialized state (`LZ4_initStreamHC` + `LZ4_compress_HC_extStateHC_fastReset`), the same work as the managed code. Level 12 processes the first 2 MB of each data set.
- Decompression decodes blocks compressed by the fast compressor (acceleration 1).

```
BenchmarkDotNet v0.16.0-preview.1, Windows 11 (10.0.26300.9974)
12th Gen Intel Core i7-12700K 3.60GHz, 1 CPU, 20 logical and 12 physical cores
Memory: 127.75 GB Total, 112.91 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,321.7 μs | 4,828.66 μs | 264.68 μs | baseline |         |  1145.7 |         - |          NA |
| Managed | 1            | compressible-8MB     |  7,183.2 μs |   172.82 μs |   9.47 μs |      -2% |    3.1% |  1167.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib              | 21,421.3 μs | 1,935.28 μs | 106.08 μs | baseline |         |   851.2 |         - |          NA |
| Managed | 1            | corelib              | 21,419.4 μs | 1,518.10 μs |  83.21 μs |      -0% |    0.5% |   851.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,691.3 μs | 1,997.06 μs | 109.47 μs | baseline |         |   738.4 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,271.9 μs | 1,571.02 μs |  86.11 μs |      -2% |    0.5% |   751.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,299.6 μs |    54.42 μs |   2.98 μs | baseline |         |   686.3 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,310.0 μs |    82.60 μs |   4.53 μs |      +1% |    0.4% |   680.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,308.9 μs |   259.14 μs |  14.20 μs | baseline |         |   681.4 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,322.0 μs |   166.03 μs |   9.10 μs |      +1% |    1.1% |   674.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | random-4MB           |    184.3 μs |    16.78 μs |   0.92 μs | baseline |         | 22763.6 |         - |          NA |
| Managed | 1            | random-4MB           |    183.5 μs |    15.80 μs |   0.87 μs |      -0% |    0.6% | 22862.3 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,469.3 μs | 1,957.75 μs | 107.31 μs | baseline |         |   672.7 |         - |          NA |
| Managed | 1            | text-8MB             | 12,714.0 μs |   882.17 μs |  48.35 μs |      +2% |    0.8% |   659.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,438.3 μs |   792.55 μs |  43.44 μs | baseline |         |  1890.1 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,501.1 μs |   628.73 μs |  34.46 μs |      +1% |    1.1% |  1863.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib              | 13,754.8 μs |   891.31 μs |  48.86 μs | baseline |         |  1325.6 |         - |          NA |
| Managed | 8            | corelib              | 14,200.9 μs | 5,612.04 μs | 307.61 μs |      +3% |    1.9% |  1283.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 15,642.4 μs | 2,726.51 μs | 149.45 μs | baseline |         |  1165.6 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 15,954.7 μs | 1,833.74 μs | 100.51 μs |      +2% |    1.0% |  1142.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,081.4 μs |   120.98 μs |   6.63 μs | baseline |         |   824.8 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,110.9 μs |    97.26 μs |   5.33 μs |      +3% |    0.7% |   802.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    798.6 μs |   112.13 μs |   6.15 μs | baseline |         |  1116.9 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    823.7 μs |    58.93 μs |   3.23 μs |      +3% |    0.8% |  1082.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | random-4MB           |    185.8 μs |    14.80 μs |   0.81 μs | baseline |         | 22569.7 |         - |          NA |
| Managed | 8            | random-4MB           |    183.7 μs |    48.30 μs |   2.65 μs |      -1% |    1.3% | 22832.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,134.5 μs |   213.13 μs |  11.68 μs | baseline |         |  1031.2 |         - |          NA |
| Managed | 8            | text-8MB             |  8,318.4 μs |    85.39 μs |   4.68 μs |      +2% |    0.1% |  1008.4 |         - |          NA |

## CompressHC

| Method  | Level | DataSet              | Mean         | Error        | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------ |--------------------- |-------------:|-------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 2     | compressible-8MB     |  20,937.5 μs |  1,547.38 μs |    84.82 μs | baseline |         |   400.7 |         - |          NA |
| Managed | 2     | compressible-8MB     |  21,827.7 μs |  1,083.59 μs |    59.40 μs |      +4% |    0.4% |   384.3 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | corelib              |  54,290.8 μs |  6,566.51 μs |   359.93 μs | baseline |         |   335.8 |         - |          NA |
| Managed | 2     | corelib              |  56,745.8 μs |  7,380.96 μs |   404.58 μs |      +5% |    0.8% |   321.3 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | corelib-64KB-blocks  |  70,341.8 μs |  7,997.83 μs |   438.39 μs | baseline |         |   259.2 |         - |          NA |
| Managed | 2     | corelib-64KB-blocks  |  72,486.4 μs |  1,650.13 μs |    90.45 μs |      +3% |    0.5% |   251.5 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | lz4-sources          |   2,147.6 μs |    304.03 μs |    16.66 μs | baseline |         |   415.3 |         - |          NA |
| Managed | 2     | lz4-sources          |   2,302.4 μs |    158.63 μs |     8.69 μs |      +7% |    0.7% |   387.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | lz4-sources-4KB-blocks |   2,795.0 μs |    205.49 μs |    11.26 μs | baseline |         |   319.1 |         - |          NA |
| Managed | 2     | lz4-sources-4KB-blocks |   2,914.4 μs |    246.23 μs |    13.50 μs |      +4% |    0.5% |   306.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | random-4MB           |     157.6 μs |     44.92 μs |     2.46 μs | baseline |         | 26609.7 |         - |          NA |
| Managed | 2     | random-4MB           |     156.0 μs |     44.10 μs |     2.42 μs |      -1% |    1.9% | 26889.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 2     | text-8MB             |  24,615.4 μs |  3,679.01 μs |   201.66 μs | baseline |         |   340.8 |         - |          NA |
| Managed | 2     | text-8MB             |  26,376.8 μs |  5,579.11 μs |   305.81 μs |      +7% |    1.2% |   318.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | compressible-8MB     |  53,712.7 μs |  3,483.41 μs |   190.94 μs | baseline |         |   156.2 |         - |          NA |
| Managed | 9     | compressible-8MB     |  59,196.1 μs | 36,639.95 μs | 2,008.36 μs |     +10% |    3.0% |   141.7 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | corelib              | 359,128.1 μs | 67,214.50 μs | 3,684.25 μs | baseline |         |    50.8 |         - |          NA |
| Managed | 9     | corelib              | 359,381.6 μs | 14,648.79 μs |   802.95 μs |      +0% |    0.9% |    50.7 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | corelib-64KB-blocks  | 269,278.8 μs |  7,322.21 μs |   401.36 μs | baseline |         |    67.7 |         - |          NA |
| Managed | 9     | corelib-64KB-blocks  | 267,528.6 μs | 11,963.29 μs |   655.75 μs |      -1% |    0.2% |    68.2 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | lz4-sources          |  20,559.0 μs |    963.64 μs |    52.82 μs | baseline |         |    43.4 |         - |          NA |
| Managed | 9     | lz4-sources          |  21,338.5 μs |  2,180.42 μs |   119.52 μs |      +4% |    0.5% |    41.8 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | lz4-sources-4KB-blocks |   6,764.3 μs |    465.63 μs |    25.52 μs | baseline |         |   131.9 |         - |          NA |
| Managed | 9     | lz4-sources-4KB-blocks |   6,912.2 μs |    569.05 μs |    31.19 μs |      +2% |    0.5% |   129.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | random-4MB           |  66,060.3 μs |  7,571.50 μs |   415.02 μs | baseline |         |    63.5 |         - |          NA |
| Managed | 9     | random-4MB           |  58,711.2 μs |  6,233.17 μs |   341.66 μs |     -11% |    0.7% |    71.4 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 9     | text-8MB             | 134,735.0 μs | 10,480.45 μs |   574.47 μs | baseline |         |    62.3 |         - |          NA |
| Managed | 9     | text-8MB             | 137,329.3 μs | 17,947.66 μs |   983.77 μs |      +2% |    0.7% |    61.1 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | compressible-8MB     |  32,057.6 μs |  9,736.53 μs |   533.69 μs | baseline |         |    65.4 |         - |          NA |
| Managed | 12    | compressible-8MB     |  28,842.5 μs |  3,261.02 μs |   178.75 μs |     -10% |    1.5% |    72.7 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | corelib              |  81,877.8 μs |  5,997.99 μs |   328.77 μs | baseline |         |    25.6 |         - |          NA |
| Managed | 12    | corelib              |  74,657.5 μs |  5,204.04 μs |   285.25 μs |      -9% |    0.5% |    28.1 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | corelib-64KB-blocks  |  56,957.2 μs |  5,191.72 μs |   284.58 μs | baseline |         |    36.8 |         - |          NA |
| Managed | 12    | corelib-64KB-blocks  |  52,487.5 μs |  1,131.03 μs |    62.00 μs |      -8% |    0.4% |    40.0 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | lz4-sources          |  44,531.3 μs | 10,810.05 μs |   592.54 μs | baseline |         |    20.0 |         - |          NA |
| Managed | 12    | lz4-sources          |  43,927.9 μs |  4,508.64 μs |   247.13 μs |      -1% |    1.3% |    20.3 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | lz4-sources-4KB-blocks |  15,529.3 μs |  1,435.83 μs |    78.70 μs | baseline |         |    57.4 |         - |          NA |
| Managed | 12    | lz4-sources-4KB-blocks |  15,209.9 μs |    328.23 μs |    17.99 μs |      -2% |    0.4% |    58.6 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | random-4MB           |  38,175.2 μs |  2,350.57 μs |   128.84 μs | baseline |         |    54.9 |         - |          NA |
| Managed | 12    | random-4MB           |  32,533.3 μs |  2,966.95 μs |   162.63 μs |     -15% |    0.5% |    64.5 |         - |          NA |
|         |       |                      |              |              |             |          |         |         |           |             |
| Native  | 12    | text-8MB             |  61,057.8 μs |  5,793.15 μs |   317.54 μs | baseline |         |    34.3 |         - |          NA |
| Managed | 12    | text-8MB             |  60,111.5 μs |  1,737.59 μs |    95.24 μs |      -2% |    0.5% |    34.9 |         - |          NA |

## Decompress

| Method  | DataSet              | Mean       | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |--------------------- |-----------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | compressible-8MB     | 1,310.6 μs |    51.32 μs |   2.81 μs | baseline |         |  6400.8 |         - |          NA |
| Managed | compressible-8MB     | 1,218.1 μs |    92.53 μs |   5.07 μs |      -7% |    0.4% |  6886.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | corelib              | 3,770.2 μs |   746.06 μs |  40.89 μs | baseline |         |  4836.1 |         - |          NA |
| Managed | corelib              | 3,968.6 μs |   181.87 μs |   9.97 μs |      +5% |    1.0% |  4594.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | corelib-64KB-blocks  | 4,455.8 μs |   577.93 μs |  31.68 μs | baseline |         |  4092.0 |         - |          NA |
| Managed | corelib-64KB-blocks  | 4,255.7 μs | 2,807.70 μs | 153.90 μs |      -4% |    3.2% |  4284.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | lz4-sources          |   188.3 μs |    44.85 μs |   2.46 μs | baseline |         |  4736.7 |         - |          NA |
| Managed | lz4-sources          |   175.5 μs |    28.51 μs |   1.56 μs |      -7% |    1.4% |  5081.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | lz4-sources-4KB-blocks |   216.5 μs |    34.40 μs |   1.89 μs | baseline |         |  4119.9 |         - |          NA |
| Managed | lz4-sources-4KB-blocks |   200.8 μs |    49.49 μs |   2.71 μs |      -7% |    1.4% |  4441.8 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | random-4MB           |   141.1 μs |    26.80 μs |   1.47 μs | baseline |         | 29726.5 |         - |          NA |
| Managed | random-4MB           |   148.8 μs |    24.66 μs |   1.35 μs |      +5% |    1.2% | 28189.4 |         - |          NA |
|         |                      |            |             |           |          |         |         |           |             |
| Native  | text-8MB             | 1,501.9 μs |    55.75 μs |   3.06 μs | baseline |         |  5585.3 |         - |          NA |
| Managed | text-8MB             | 1,511.3 μs |    57.35 μs |   3.14 μs |      +1% |    0.3% |  5550.7 |         - |          NA |
