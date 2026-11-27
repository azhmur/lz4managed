# lz4 managed vs native : benchmark results

BenchmarkDotNet, short run : in-process, 1 warmup + 3 iterations of ~100 ms per case (`--inProcess --warmupCount 1 --iterationCount 3 --iterationTime 100`),
84 cases in 4.6 minutes. Indicative figures : differences within a few percent are within noise (see Error / StdDev).

- Native baseline : lz4 v1.11.2 from the submodule, `lz4native.dll` built with MSVC x64 `/O2 /GL`.
- **Ratio** : managed time relative to native (`-10%` = managed 10% faster, `+5%` = managed 5% slower).
- **MB/s** : throughput on uncompressed data (1 MB = 10^6 bytes). Each operation processes a whole data set, as independent blocks.
- Native HC reuses an initialized state (`LZ4_initStreamHC` + `LZ4_compress_HC_extStateHC_fastReset`), the same work as the managed code. Level 12 processes the first 2 MB of each data set.
- Decompression decodes blocks compressed by the fast compressor (acceleration 1).

```
BenchmarkDotNet v0.16.0-preview.1, Windows 11 (10.0.26300.9974)
12th Gen Intel Core i7-12700K 3.60GHz, 1 CPU, 20 logical and 12 physical cores
Memory: 127.75 GB Total, 114.1 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,112.3 μs | 4,523.33 μs | 247.94 μs | baseline |         |  1179.4 |         - |          NA |
| Managed | 1            | compressible-8MB     |  7,181.9 μs |   509.66 μs |  27.94 μs |      +1% |    3.0% |  1168.0 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib              | 20,978.2 μs | 3,174.24 μs | 173.99 μs | baseline |         |   869.1 |         - |          NA |
| Managed | 1            | corelib              | 21,577.5 μs |   720.70 μs |  39.50 μs |      +3% |    0.7% |   845.0 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,180.7 μs |   867.90 μs |  47.57 μs | baseline |         |   754.0 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,684.8 μs | 1,094.69 μs |  60.00 μs |      +2% |    0.3% |   738.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,297.8 μs |   105.78 μs |   5.80 μs | baseline |         |   687.3 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,336.9 μs |    88.36 μs |   4.84 μs |      +3% |    0.5% |   667.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,348.8 μs |   184.56 μs |  10.12 μs | baseline |         |   661.3 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,337.8 μs |   227.33 μs |  12.46 μs |      -1% |    1.0% |   666.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | random-4MB           |    179.9 μs |    17.37 μs |   0.95 μs | baseline |         | 23311.4 |         - |          NA |
| Managed | 1            | random-4MB           |    187.0 μs |    63.18 μs |   3.46 μs |      +4% |    1.7% | 22428.1 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,550.3 μs | 1,067.22 μs |  58.50 μs | baseline |         |   668.4 |         - |          NA |
| Managed | 1            | text-8MB             | 13,179.9 μs | 2,841.61 μs | 155.76 μs |      +5% |    1.1% |   636.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,482.6 μs |   817.62 μs |  44.82 μs | baseline |         |  1871.4 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,642.9 μs |    94.68 μs |   5.19 μs |      +4% |    0.9% |  1806.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib              | 14,031.7 μs | 1,104.27 μs |  60.53 μs | baseline |         |  1299.4 |         - |          NA |
| Managed | 8            | corelib              | 14,516.2 μs | 2,766.65 μs | 151.65 μs |      +3% |    1.0% |  1256.1 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 15,608.7 μs | 1,326.84 μs |  72.73 μs | baseline |         |  1168.1 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 17,002.6 μs | 1,865.85 μs | 102.27 μs |      +9% |    0.7% |  1072.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,081.3 μs |    92.74 μs |   5.08 μs | baseline |         |   824.9 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,137.6 μs |   147.15 μs |   8.07 μs |      +5% |    0.7% |   784.0 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    788.5 μs |    11.58 μs |   0.63 μs | baseline |         |  1131.2 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    844.2 μs |     5.38 μs |   0.29 μs |      +7% |    0.1% |  1056.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | random-4MB           |    182.5 μs |    19.58 μs |   1.07 μs | baseline |         | 22985.3 |         - |          NA |
| Managed | 8            | random-4MB           |    182.7 μs |    16.76 μs |   0.92 μs |      +0% |    0.7% | 22962.0 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,132.9 μs | 1,230.00 μs |  67.42 μs | baseline |         |  1031.4 |         - |          NA |
| Managed | 8            | text-8MB             |  8,405.5 μs |   924.25 μs |  50.66 μs |      +3% |    0.9% |   998.0 |         - |          NA |

## CompressHC

| Method  | Level | DataSet              | Mean         | Error       | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------ |--------------------- |-------------:|------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 2     | compressible-8MB     |  25,076.9 μs | 12,357.7 μs |   677.37 μs | baseline |         |   334.5 |         - |          NA |
| Managed | 2     | compressible-8MB     |  23,651.2 μs | 23,699.9 μs | 1,299.07 μs |      -6% |    5.3% |   354.7 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | corelib              |  56,704.9 μs | 17,770.7 μs |   974.07 μs | baseline |         |   321.5 |         - |          NA |
| Managed | 2     | corelib              |  54,234.4 μs |  6,159.2 μs |   337.61 μs |      -4% |    1.6% |   336.2 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | corelib-64KB-blocks  |  70,962.1 μs |  5,061.4 μs |   277.44 μs | baseline |         |   256.9 |         - |          NA |
| Managed | 2     | corelib-64KB-blocks  |  71,100.7 μs |  3,517.6 μs |   192.81 μs |      +0% |    0.4% |   256.4 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | lz4-sources          |   2,167.0 μs |    264.1 μs |    14.48 μs | baseline |         |   411.6 |         - |          NA |
| Managed | 2     | lz4-sources          |   2,251.6 μs |    335.2 μs |    18.37 μs |      +4% |    0.9% |   396.1 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | lz4-sources-4KB-blocks |   2,822.6 μs |    144.5 μs |     7.92 μs | baseline |         |   316.0 |         - |          NA |
| Managed | 2     | lz4-sources-4KB-blocks |   2,922.3 μs |    838.4 μs |    45.95 μs |      +4% |    1.4% |   305.2 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | random-4MB           |     299.4 μs |    913.0 μs |    50.04 μs | baseline |         | 14009.3 |         - |          NA |
| Managed | 2     | random-4MB           |     265.6 μs |    571.0 μs |    31.30 μs |     -10% |   16.9% | 15793.8 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 2     | text-8MB             |  24,813.5 μs |  7,960.4 μs |   436.34 μs | baseline |         |   338.1 |         - |          NA |
| Managed | 2     | text-8MB             |  25,173.6 μs |  1,858.1 μs |   101.85 μs |      +1% |    1.6% |   333.2 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | compressible-8MB     |  55,809.1 μs | 27,873.9 μs | 1,527.86 μs | baseline |         |   150.3 |         - |          NA |
| Managed | 9     | compressible-8MB     |  53,396.7 μs |  4,111.8 μs |   225.38 μs |      -4% |    2.4% |   157.1 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | corelib              | 358,624.0 μs | 58,112.4 μs | 3,185.34 μs | baseline |         |    50.8 |         - |          NA |
| Managed | 9     | corelib              | 355,317.9 μs | 50,145.2 μs | 2,748.63 μs |      -1% |    1.0% |    51.3 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | corelib-64KB-blocks  | 265,374.2 μs |  6,433.0 μs |   352.62 μs | baseline |         |    68.7 |         - |          NA |
| Managed | 9     | corelib-64KB-blocks  | 266,872.1 μs | 26,580.3 μs | 1,456.95 μs |      +1% |    0.5% |    68.3 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | lz4-sources          |  20,474.1 μs |  1,881.0 μs |   103.11 μs | baseline |         |    43.6 |         - |          NA |
| Managed | 9     | lz4-sources          |  21,423.5 μs |  1,305.2 μs |    71.54 μs |      +5% |    0.5% |    41.6 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | lz4-sources-4KB-blocks |   6,755.1 μs |    426.9 μs |    23.40 μs | baseline |         |   132.0 |         - |          NA |
| Managed | 9     | lz4-sources-4KB-blocks |   7,013.1 μs |    402.8 μs |    22.08 μs |      +4% |    0.4% |   127.2 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | random-4MB           |  67,453.7 μs | 18,522.2 μs | 1,015.26 μs | baseline |         |    62.2 |         - |          NA |
| Managed | 9     | random-4MB           |  60,594.0 μs |  9,239.0 μs |   506.42 μs |     -10% |    1.5% |    69.2 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 9     | text-8MB             | 134,443.7 μs |  8,117.0 μs |   444.92 μs | baseline |         |    62.4 |         - |          NA |
| Managed | 9     | text-8MB             | 137,301.0 μs | 29,359.1 μs | 1,609.27 μs |      +2% |    1.1% |    61.1 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | compressible-8MB     |  32,224.6 μs |  3,401.2 μs |   186.43 μs | baseline |         |    65.1 |         - |          NA |
| Managed | 12    | compressible-8MB     |  28,934.8 μs |  1,248.8 μs |    68.45 μs |     -10% |    0.5% |    72.5 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | corelib              |  82,900.3 μs |  6,462.4 μs |   354.23 μs | baseline |         |    25.3 |         - |          NA |
| Managed | 12    | corelib              |  74,794.5 μs | 13,450.2 μs |   737.25 μs |     -10% |    0.9% |    28.0 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | corelib-64KB-blocks  |  56,681.9 μs |  6,305.0 μs |   345.60 μs | baseline |         |    37.0 |         - |          NA |
| Managed | 12    | corelib-64KB-blocks  |  52,380.1 μs |  9,733.7 μs |   533.54 μs |      -8% |    1.0% |    40.0 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | lz4-sources          |  45,023.1 μs |  3,975.8 μs |   217.93 μs | baseline |         |    19.8 |         - |          NA |
| Managed | 12    | lz4-sources          |  45,302.8 μs |  4,192.1 μs |   229.79 μs |      +1% |    0.6% |    19.7 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | lz4-sources-4KB-blocks |  15,731.1 μs |  1,663.4 μs |    91.18 μs | baseline |         |    56.7 |         - |          NA |
| Managed | 12    | lz4-sources-4KB-blocks |  15,915.4 μs |  3,185.4 μs |   174.60 μs |      +1% |    1.1% |    56.0 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | random-4MB           |  39,036.2 μs |  6,468.3 μs |   354.55 μs | baseline |         |    53.7 |         - |          NA |
| Managed | 12    | random-4MB           |  32,553.2 μs |  4,504.3 μs |   246.89 μs |     -17% |    1.0% |    64.4 |         - |          NA |
|         |       |                      |              |             |             |          |         |         |           |             |
| Native  | 12    | text-8MB             |  61,385.1 μs | 13,588.3 μs |   744.82 μs | baseline |         |    34.2 |         - |          NA |
| Managed | 12    | text-8MB             |  59,459.3 μs |  3,180.6 μs |   174.34 μs |      -3% |    1.1% |    35.3 |         - |          NA |

## Decompress

| Method  | DataSet              | Mean       | Error       | StdDev   | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |--------------------- |-----------:|------------:|---------:|---------:|--------:|--------:|----------:|------------:|
| Native  | compressible-8MB     | 1,264.4 μs |    23.25 μs |  1.27 μs | baseline |         |  6634.5 |         - |          NA |
| Managed | compressible-8MB     | 1,262.7 μs |     9.71 μs |  0.53 μs |      -0% |    0.1% |  6643.5 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | corelib              | 3,716.9 μs |   694.49 μs | 38.07 μs | baseline |         |  4905.5 |         - |          NA |
| Managed | corelib              | 3,702.6 μs | 1,073.77 μs | 58.86 μs |      -0% |    1.6% |  4924.5 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | corelib-64KB-blocks  | 4,214.2 μs |   684.49 μs | 37.52 μs | baseline |         |  4326.6 |         - |          NA |
| Managed | corelib-64KB-blocks  | 4,144.8 μs |   315.26 μs | 17.28 μs |      -2% |    0.8% |  4399.1 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | lz4-sources          |   189.7 μs |    58.81 μs |  3.22 μs | baseline |         |  4701.8 |         - |          NA |
| Managed | lz4-sources          |   172.3 μs |     5.03 μs |  0.28 μs |      -9% |    1.5% |  5177.0 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | lz4-sources-4KB-blocks |   213.6 μs |    40.75 μs |  2.23 μs | baseline |         |  4176.3 |         - |          NA |
| Managed | lz4-sources-4KB-blocks |   202.5 μs |    16.17 μs |  0.89 μs |      -5% |    1.0% |  4405.5 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | random-4MB           |   136.9 μs |    14.97 μs |  0.82 μs | baseline |         | 30640.2 |         - |          NA |
| Managed | random-4MB           |   138.6 μs |    14.20 μs |  0.78 μs |      +1% |    0.7% | 30252.8 |         - |          NA |
|         |                      |            |             |          |          |         |         |           |             |
| Native  | text-8MB             | 1,521.4 μs |   207.57 μs | 11.38 μs | baseline |         |  5513.8 |         - |          NA |
| Managed | text-8MB             | 1,601.1 μs |   793.86 μs | 43.51 μs |      +5% |    2.4% |  5239.1 |         - |          NA |

