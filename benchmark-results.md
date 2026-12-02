# lz4 managed vs NativeCompressions.LZ4 : benchmark results

Managed implementation vs native lz4 from the [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
NuGet package. BenchmarkDotNet, short run : in-process, pinned to one performance core, 1 warmup + 3 iterations of ~100 ms
per case (`--inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100`), 208 cases in 10 minutes.
Indicative figures : differences within a few percent are within noise (see Error / StdDev). One outlier in this run :
native `Decompress` of random-4MB (278 μs, Error 323 μs ; 138 μs in the previous run) makes both managed rows read about −45%.

- Pinning matters on this CPU (8 performance + 4 efficiency cores) : unpinned, a run moved to an efficiency core is ~1.5x slower.
- Native baseline : NativeCompressions.LZ4 1.3.2 (lz4 v1.11.1, `win-x64` library as shipped in the package).
  Block operations use `LZ4.Block.Compress` / `LZ4.Block.Decompress`, or the package's raw C bindings
  (`LZ4NativeMethods`) where the public API has no parameter for it : acceleration 8 and HC levels.
- **Ratio** : time relative to native (`-10%` = 10% faster, `+5%` = 5% slower).
- **MB/s** : throughput on uncompressed data (1 MB = 10^6 bytes). Each operation processes a whole data set, as independent blocks.
- Native HC reuses a state allocated once (`LZ4_compress_HC_extStateHC`, which initializes it per call), the same work as the managed code. Level 12 processes the first 2 MB of each data set.
- Decompression decodes blocks compressed by the fast compressor (acceleration 1).
- **ManagedCompressions** : the fully managed [ManagedCompressions.Lz4](https://www.nuget.org/packages/ManagedCompressions.Lz4) 0.4.1
  (a port of lz4 1.10.0), only where it does the same work as native lz4 1.11.1 : HC level 9 (blocks byte-identical on
  every data set) and decompression (every data set decoded correctly). Its fast compressor (accelerations 1 and 8) and
  its HC levels 2 and 12 write different blocks (up to 3.7% larger at the fast levels), so they are not benchmarked.

```
BenchmarkDotNet v0.16.0-preview.1, Windows 11 (10.0.26300.9974)
12th Gen Intel Core i7-12700K 3.60GHz, 1 CPU, 20 logical and 12 physical cores
Memory: 127.75 GB Total, 113.48 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,015.5 μs |   301.48 μs |  16.53 μs | baseline |         |  1195.7 |         - |          NA |
| Managed | 1            | compressible-8MB     |  6,929.3 μs |   942.43 μs |  51.66 μs |      -1% |    0.7% |  1210.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib              | 21,599.8 μs | 1,623.08 μs |  88.97 μs | baseline |         |   844.1 |         - |          NA |
| Managed | 1            | corelib              | 20,824.9 μs | 2,049.35 μs | 112.33 μs |      -4% |    0.6% |   875.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,210.9 μs |   322.16 μs |  17.66 μs | baseline |         |   753.1 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,436.4 μs |   412.31 μs |  22.60 μs |      +1% |    0.1% |   746.1 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,320.9 μs |    18.30 μs |   1.00 μs | baseline |         |   675.3 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,299.4 μs |    93.89 μs |   5.15 μs |      -2% |    0.3% |   686.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,308.6 μs |    60.69 μs |   3.33 μs | baseline |         |   681.6 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,320.4 μs |    19.43 μs |   1.06 μs |      +1% |    0.2% |   675.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | random-4MB           |    174.6 μs |   142.00 μs |   7.78 μs | baseline |         | 24028.0 |         - |          NA |
| Managed | 1            | random-4MB           |    181.2 μs |    23.45 μs |   1.29 μs |      +4% |    3.8% | 23153.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,719.5 μs | 1,709.98 μs |  93.73 μs | baseline |         |   659.5 |         - |          NA |
| Managed | 1            | text-8MB             | 12,398.9 μs |   746.54 μs |  40.92 μs |      -3% |    0.7% |   676.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  4,566.0 μs |   521.03 μs |  28.56 μs | baseline |         |  1837.2 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,471.8 μs |    72.18 μs |   3.96 μs |      -2% |    0.5% |  1875.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib              | 14,330.6 μs | 1,596.01 μs |  87.48 μs | baseline |         |  1272.3 |         - |          NA |
| Managed | 8            | corelib              | 13,962.9 μs | 1,003.02 μs |  54.98 μs |      -3% |    0.6% |  1305.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 16,441.0 μs |    79.93 μs |   4.38 μs | baseline |         |  1109.0 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 16,025.5 μs |   189.06 μs |  10.36 μs |      -3% |    0.1% |  1137.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,114.0 μs |    62.46 μs |   3.42 μs | baseline |         |   800.7 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,099.0 μs |    96.89 μs |   5.31 μs |      -1% |    0.5% |   811.6 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    850.8 μs |    25.80 μs |   1.41 μs | baseline |         |  1048.3 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    830.7 μs |    30.75 μs |   1.69 μs |      -2% |    0.2% |  1073.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | random-4MB           |    172.6 μs |    69.53 μs |   3.81 μs | baseline |         | 24299.1 |         - |          NA |
| Managed | 8            | random-4MB           |    175.0 μs |    45.66 μs |   2.50 μs |      +1% |    2.3% | 23968.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,324.7 μs | 1,462.20 μs |  80.15 μs | baseline |         |  1007.7 |         - |          NA |
| Managed | 8            | text-8MB             |  8,163.7 μs |   510.10 μs |  27.96 μs |      -2% |    0.9% |  1027.6 |         - |          NA |

## CompressHC

| Method              | Level | DataSet              | Mean         | Error        | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------------- |------ |--------------------- |-------------:|-------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native              | 2     | compressible-8MB     |  20,422.7 μs |    718.56 μs |    39.39 μs | baseline |         |   410.7 |         - |          NA |
| Managed             | 2     | compressible-8MB     |  22,240.4 μs |    294.99 μs |    16.17 μs |      +9% |    0.2% |   377.2 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | corelib              |  52,859.4 μs |  4,565.34 μs |   250.24 μs | baseline |         |   344.9 |         - |          NA |
| Managed             | 2     | corelib              |  58,426.5 μs |  1,143.50 μs |    62.68 μs |     +11% |    0.4% |   312.1 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | corelib-64KB-blocks  |  68,454.8 μs |  1,014.79 μs |    55.62 μs | baseline |         |   266.4 |         - |          NA |
| Managed             | 2     | corelib-64KB-blocks  |  75,966.7 μs |  1,536.17 μs |    84.20 μs |     +11% |    0.1% |   240.0 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | lz4-sources          |   2,093.5 μs |     49.02 μs |     2.69 μs | baseline |         |   426.1 |         - |          NA |
| Managed             | 2     | lz4-sources          |   2,314.6 μs |     27.41 μs |     1.50 μs |     +11% |    0.1% |   385.4 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | lz4-sources-4KB-blocks |   2,708.3 μs |     13.54 μs |     0.74 μs | baseline |         |   329.3 |         - |          NA |
| Managed             | 2     | lz4-sources-4KB-blocks |   2,950.4 μs |    376.83 μs |    20.66 μs |      +9% |    0.6% |   302.3 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | random-4MB           |     158.7 μs |     25.70 μs |     1.41 μs | baseline |         | 26435.9 |         - |          NA |
| Managed             | 2     | random-4MB           |     157.2 μs |     29.07 μs |     1.59 μs |      -1% |    1.2% | 26684.6 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 2     | text-8MB             |  23,793.0 μs |    592.63 μs |    32.48 μs | baseline |         |   352.6 |         - |          NA |
| Managed             | 2     | text-8MB             |  27,314.9 μs |     88.36 μs |     4.84 μs |     +15% |    0.1% |   307.1 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | compressible-8MB     |  51,720.8 μs |  1,164.63 μs |    63.84 μs | baseline |         |   162.2 |         - |          NA |
| Managed             | 9     | compressible-8MB     |  52,793.0 μs |  5,803.25 μs |   318.10 μs |      +2% |    0.5% |   158.9 |         - |          NA |
| ManagedCompressions | 9     | compressible-8MB     |  54,227.6 μs |    935.41 μs |    51.27 μs |      +5% |    0.1% |   154.7 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | corelib              | 336,547.0 μs | 42,352.76 μs | 2,321.50 μs | baseline |         |    54.2 |         - |          NA |
| Managed             | 9     | corelib              | 351,409.0 μs |  2,974.29 μs |   163.03 μs |      +4% |    0.6% |    51.9 |         - |          NA |
| ManagedCompressions | 9     | corelib              | 352,364.4 μs |  9,847.13 μs |   539.75 μs |      +5% |    0.6% |    51.7 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | corelib-64KB-blocks  | 253,940.4 μs |  4,436.85 μs |   243.20 μs | baseline |         |    71.8 |         - |          NA |
| Managed             | 9     | corelib-64KB-blocks  | 266,447.7 μs |  5,558.22 μs |   304.67 μs |      +5% |    0.1% |    68.4 |         - |          NA |
| ManagedCompressions | 9     | corelib-64KB-blocks  | 265,859.2 μs |  7,703.01 μs |   422.23 μs |      +5% |    0.2% |    68.6 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | lz4-sources          |  19,520.3 μs |    643.53 μs |    35.27 μs | baseline |         |    45.7 |         - |          NA |
| Managed             | 9     | lz4-sources          |  20,911.8 μs |    906.97 μs |    49.71 μs |      +7% |    0.3% |    42.7 |         - |          NA |
| ManagedCompressions | 9     | lz4-sources          |  21,019.3 μs |    501.26 μs |    27.48 μs |      +8% |    0.2% |    42.4 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | lz4-sources-4KB-blocks |   6,670.4 μs |    146.28 μs |     8.02 μs | baseline |         |   133.7 |         - |          NA |
| Managed             | 9     | lz4-sources-4KB-blocks |   6,426.0 μs |    169.32 μs |     9.28 μs |      -4% |    0.2% |   138.8 |         - |          NA |
| ManagedCompressions | 9     | lz4-sources-4KB-blocks |   6,313.2 μs |     98.98 μs |     5.43 μs |      -5% |    0.1% |   141.3 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | random-4MB           |  64,441.6 μs | 10,682.99 μs |   585.57 μs | baseline |         |    65.1 |         - |          NA |
| Managed             | 9     | random-4MB           |  61,269.6 μs |  2,684.58 μs |   147.15 μs |      -5% |    0.8% |    68.5 |         - |          NA |
| ManagedCompressions | 9     | random-4MB           |  58,693.3 μs |  4,669.04 μs |   255.93 μs |      -9% |    0.9% |    71.5 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 9     | text-8MB             | 129,843.9 μs |  3,102.42 μs |   170.05 μs | baseline |         |    64.6 |         - |          NA |
| Managed             | 9     | text-8MB             | 134,509.6 μs |  1,137.25 μs |    62.34 μs |      +4% |    0.1% |    62.4 |         - |          NA |
| ManagedCompressions | 9     | text-8MB             | 135,420.0 μs |  1,541.29 μs |    84.48 μs |      +4% |    0.1% |    61.9 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | compressible-8MB     |  28,492.0 μs |  1,044.94 μs |    57.28 μs | baseline |         |    73.6 |         - |          NA |
| Managed             | 12    | compressible-8MB     |  29,358.7 μs |    966.37 μs |    52.97 μs |      +3% |    0.2% |    71.4 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | corelib              |  75,824.9 μs |  1,158.41 μs |    63.50 μs | baseline |         |    27.7 |         - |          NA |
| Managed             | 12    | corelib              |  76,415.3 μs |    885.22 μs |    48.52 μs |      +1% |    0.1% |    27.4 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | corelib-64KB-blocks  |  53,080.9 μs |  2,664.20 μs |   146.03 μs | baseline |         |    39.5 |         - |          NA |
| Managed             | 12    | corelib-64KB-blocks  |  53,881.2 μs | 10,470.88 μs |   573.94 μs |      +2% |    1.0% |    38.9 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | lz4-sources          |  45,019.0 μs | 31,628.96 μs | 1,733.69 μs | baseline |         |    19.8 |         - |          NA |
| Managed             | 12    | lz4-sources          |  45,757.4 μs |  3,671.43 μs |   201.24 μs |      +2% |    3.3% |    19.5 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | lz4-sources-4KB-blocks |  15,021.2 μs |    135.51 μs |     7.43 μs | baseline |         |    59.4 |         - |          NA |
| Managed             | 12    | lz4-sources-4KB-blocks |  15,184.7 μs |  3,008.12 μs |   164.89 μs |      +1% |    0.9% |    58.7 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | random-4MB           |  35,016.6 μs |    874.46 μs |    47.93 μs | baseline |         |    59.9 |         - |          NA |
| Managed             | 12    | random-4MB           |  33,958.6 μs |  1,826.70 μs |   100.13 μs |      -3% |    0.3% |    61.8 |         - |          NA |
|                     |       |                      |              |              |             |          |         |         |           |             |
| Native              | 12    | text-8MB             |  58,664.3 μs |  1,679.63 μs |    92.07 μs | baseline |         |    35.7 |         - |          NA |
| Managed             | 12    | text-8MB             |  61,029.4 μs |  2,014.97 μs |   110.45 μs |      +4% |    0.2% |    34.4 |         - |          NA |

## Decompress

| Method              | DataSet              | Mean       | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------------- |--------------------- |-----------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native              | compressible-8MB     | 1,239.9 μs |    87.28 μs |   4.78 μs | baseline |         |  6765.7 |         - |          NA |
| Managed             | compressible-8MB     | 1,251.0 μs |    42.02 μs |   2.30 μs |      +1% |    0.4% |  6705.4 |         - |          NA |
| ManagedCompressions | compressible-8MB     | 1,378.5 μs |   346.41 μs |  18.99 μs |     +11% |    1.2% |  6085.5 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | corelib              | 3,585.0 μs |   409.85 μs |  22.47 μs | baseline |         |  5085.9 |         - |          NA |
| Managed             | corelib              | 3,814.9 μs | 3,444.01 μs | 188.78 μs |      +6% |    4.3% |  4779.5 |         - |          NA |
| ManagedCompressions | corelib              | 3,698.7 μs |   244.75 μs |  13.42 μs |      +3% |    0.6% |  4929.6 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | corelib-64KB-blocks  | 4,118.9 μs | 1,101.38 μs |  60.37 μs | baseline |         |  4426.7 |         - |          NA |
| Managed             | corelib-64KB-blocks  | 4,236.5 μs |    66.72 μs |   3.66 μs |      +3% |    1.3% |  4303.8 |         - |          NA |
| ManagedCompressions | corelib-64KB-blocks  | 4,211.4 μs |    73.46 μs |   4.03 μs |      +2% |    1.3% |  4329.4 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | lz4-sources          |   171.9 μs |     1.85 μs |   0.10 μs | baseline |         |  5188.9 |         - |          NA |
| Managed             | lz4-sources          |   176.3 μs |     2.25 μs |   0.12 μs |      +3% |    0.1% |  5059.3 |         - |          NA |
| ManagedCompressions | lz4-sources          |   168.5 μs |     1.29 μs |   0.07 μs |      -2% |    0.1% |  5292.4 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | lz4-sources-4KB-blocks |   202.4 μs |     2.39 μs |   0.13 μs | baseline |         |  4407.4 |         - |          NA |
| Managed             | lz4-sources-4KB-blocks |   205.8 μs |    15.22 μs |   0.83 μs |      +2% |    0.4% |  4333.5 |         - |          NA |
| ManagedCompressions | lz4-sources-4KB-blocks |   204.0 μs |    14.08 μs |   0.77 μs |      +1% |    0.3% |  4373.1 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | random-4MB           |   278.4 μs |   323.24 μs |  17.72 μs | baseline |         | 15067.0 |         - |          NA |
| Managed             | random-4MB           |   156.5 μs |    46.50 μs |   2.55 μs |     -44% |    5.9% | 26797.1 |         - |          NA |
| ManagedCompressions | random-4MB           |   151.0 μs |    25.87 μs |   1.42 μs |     -46% |    5.7% | 27785.0 |         - |          NA |
|                     |                      |            |             |           |          |         |         |           |             |
| Native              | text-8MB             | 1,488.4 μs |    12.43 μs |   0.68 μs | baseline |         |  5636.1 |         - |          NA |
| Managed             | text-8MB             | 1,541.7 μs |    16.80 μs |   0.92 μs |      +4% |    0.1% |  5441.3 |         - |          NA |
| ManagedCompressions | text-8MB             | 1,483.0 μs |    74.10 μs |   4.06 μs |      -0% |    0.2% |  5656.5 |         - |          NA |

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
