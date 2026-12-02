# lz4 managed vs NativeCompressions.LZ4 : benchmark results

Managed implementation vs native lz4 from the [NativeCompressions.LZ4](https://www.nuget.org/packages/NativeCompressions.LZ4)
NuGet package. BenchmarkDotNet, short run : in-process, pinned to one performance core, 1 warmup + 3 iterations of ~100 ms
per case (`--inProcess --affinity 16 --warmupCount 1 --iterationCount 3 --iterationTime 100`), 208 cases in 10 minutes.
Indicative figures : differences within a few percent are within noise (see Error / StdDev).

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
Memory: 127.75 GB Total, 113.06 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
```

## CompressFast

| Method  | Acceleration | DataSet              | Mean        | Error       | StdDev    | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------- |------------- |--------------------- |------------:|------------:|----------:|---------:|--------:|--------:|----------:|------------:|
| Native  | 1            | compressible-8MB     |  7,192.7 μs | 2,517.99 μs | 138.02 μs | baseline |         |  1166.3 |         - |          NA |
| Managed | 1            | compressible-8MB     |  6,866.5 μs |    37.18 μs |   2.04 μs |      -5% |    1.7% |  1221.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib              | 21,503.8 μs |    47.60 μs |   2.61 μs | baseline |         |   847.9 |         - |          NA |
| Managed | 1            | corelib              | 20,714.0 μs |   377.87 μs |  20.71 μs |      -4% |    0.1% |   880.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | corelib-64KB-blocks  | 24,166.9 μs |   779.69 μs |  42.74 μs | baseline |         |   754.5 |         - |          NA |
| Managed | 1            | corelib-64KB-blocks  | 24,490.7 μs |   760.62 μs |  41.69 μs |      +1% |    0.2% |   744.5 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources          |  1,324.2 μs |    47.09 μs |   2.58 μs | baseline |         |   673.6 |         - |          NA |
| Managed | 1            | lz4-sources          |  1,293.9 μs |    46.72 μs |   2.56 μs |      -2% |    0.2% |   689.4 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | lz4-sources-4KB-blocks |  1,308.4 μs |    51.98 μs |   2.85 μs | baseline |         |   681.7 |         - |          NA |
| Managed | 1            | lz4-sources-4KB-blocks |  1,309.9 μs |    38.62 μs |   2.12 μs |      +0% |    0.2% |   680.9 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | random-4MB           |    174.5 μs |    26.07 μs |   1.43 μs | baseline |         | 24031.7 |         - |          NA |
| Managed | 1            | random-4MB           |    198.1 μs |   531.09 μs |  29.11 μs |     +14% |   12.7% | 21172.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 1            | text-8MB             | 12,747.4 μs | 1,984.79 μs | 108.79 μs | baseline |         |   658.1 |         - |          NA |
| Managed | 1            | text-8MB             | 12,803.8 μs | 3,048.64 μs | 167.11 μs |      +0% |    1.3% |   655.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | compressible-8MB     |  5,250.0 μs | 8,409.22 μs | 460.94 μs | baseline |         |  1597.8 |         - |          NA |
| Managed | 8            | compressible-8MB     |  4,699.9 μs | 1,201.10 μs |  65.84 μs |     -10% |    7.3% |  1784.8 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib              | 15,100.0 μs | 2,067.16 μs | 113.31 μs | baseline |         |  1207.5 |         - |          NA |
| Managed | 8            | corelib              | 13,936.2 μs | 1,455.18 μs |  79.76 μs |      -8% |    0.8% |  1308.3 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | corelib-64KB-blocks  | 16,471.5 μs | 1,450.49 μs |  79.51 μs | baseline |         |  1107.0 |         - |          NA |
| Managed | 8            | corelib-64KB-blocks  | 16,204.0 μs |   779.68 μs |  42.74 μs |      -2% |    0.5% |  1125.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources          |  1,114.7 μs |    25.04 μs |   1.37 μs | baseline |         |   800.2 |         - |          NA |
| Managed | 8            | lz4-sources          |  1,093.5 μs |    37.91 μs |   2.08 μs |      -2% |    0.2% |   815.7 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | lz4-sources-4KB-blocks |    853.0 μs |    42.07 μs |   2.31 μs | baseline |         |  1045.7 |         - |          NA |
| Managed | 8            | lz4-sources-4KB-blocks |    835.1 μs |    95.14 μs |   5.21 μs |      -2% |    0.6% |  1068.1 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | random-4MB           |    170.4 μs |     8.49 μs |   0.47 μs | baseline |         | 24616.0 |         - |          NA |
| Managed | 8            | random-4MB           |    172.9 μs |    22.41 μs |   1.23 μs |      +1% |    0.7% | 24262.2 |         - |          NA |
|         |              |                      |             |             |           |          |         |         |           |             |
| Native  | 8            | text-8MB             |  8,266.1 μs |   114.76 μs |   6.29 μs | baseline |         |  1014.8 |         - |          NA |
| Managed | 8            | text-8MB             |  8,269.8 μs | 5,500.30 μs | 301.49 μs |      +0% |    3.2% |  1014.4 |         - |          NA |

## CompressHC

| Method              | Level | DataSet              | Mean         | Error         | StdDev      | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------------- |------ |--------------------- |-------------:|--------------:|------------:|---------:|--------:|--------:|----------:|------------:|
| Native              | 2     | compressible-8MB     |  20,581.8 μs |   4,422.07 μs |   242.39 μs | baseline |         |   407.6 |         - |          NA |
| Managed             | 2     | compressible-8MB     |  22,310.5 μs |   2,893.46 μs |   158.60 μs |      +8% |    1.2% |   376.0 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | corelib              |  52,983.2 μs |  13,485.15 μs |   739.17 μs | baseline |         |   344.1 |         - |          NA |
| Managed             | 2     | corelib              |  58,423.8 μs |   3,281.36 μs |   179.86 μs |     +10% |    1.2% |   312.1 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | corelib-64KB-blocks  |  68,562.9 μs |   5,748.21 μs |   315.08 μs | baseline |         |   265.9 |         - |          NA |
| Managed             | 2     | corelib-64KB-blocks  |  76,299.0 μs |   5,169.58 μs |   283.36 μs |     +11% |    0.5% |   239.0 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | lz4-sources          |   2,132.2 μs |     603.25 μs |    33.07 μs | baseline |         |   418.3 |         - |          NA |
| Managed             | 2     | lz4-sources          |   2,318.8 μs |     940.94 μs |    51.58 μs |      +9% |    2.4% |   384.7 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | lz4-sources-4KB-blocks |   2,727.5 μs |     174.27 μs |     9.55 μs | baseline |         |   327.0 |         - |          NA |
| Managed             | 2     | lz4-sources-4KB-blocks |   2,985.1 μs |     186.88 μs |    10.24 μs |      +9% |    0.4% |   298.8 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | random-4MB           |     158.7 μs |      42.76 μs |     2.34 μs | baseline |         | 26428.9 |         - |          NA |
| Managed             | 2     | random-4MB           |     154.1 μs |      20.23 μs |     1.11 μs |      -3% |    1.4% | 27225.8 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 2     | text-8MB             |  23,839.1 μs |     742.94 μs |    40.72 μs | baseline |         |   351.9 |         - |          NA |
| Managed             | 2     | text-8MB             |  27,224.3 μs |   5,624.66 μs |   308.31 μs |     +14% |    1.0% |   308.1 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | compressible-8MB     |  51,949.8 μs |   1,167.66 μs |    64.00 μs | baseline |         |   161.5 |         - |          NA |
| Managed             | 9     | compressible-8MB     |  54,004.9 μs |   9,395.48 μs |   515.00 μs |      +4% |    0.8% |   155.3 |         - |          NA |
| ManagedCompressions | 9     | compressible-8MB     |  53,449.9 μs |     508.91 μs |    27.89 μs |      +3% |    0.1% |   156.9 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | corelib              | 335,285.6 μs |   2,631.56 μs |   144.24 μs | baseline |         |    54.4 |         - |          NA |
| Managed             | 9     | corelib              | 364,828.9 μs |   6,659.14 μs |   365.01 μs |      +9% |    0.1% |    50.0 |         - |          NA |
| ManagedCompressions | 9     | corelib              | 368,598.3 μs | 181,752.33 μs | 9,962.46 μs |     +10% |    2.3% |    49.5 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | corelib-64KB-blocks  | 255,005.9 μs |  25,172.71 μs | 1,379.80 μs | baseline |         |    71.5 |         - |          NA |
| Managed             | 9     | corelib-64KB-blocks  | 276,674.4 μs |  33,545.36 μs | 1,838.73 μs |      +8% |    0.7% |    65.9 |         - |          NA |
| ManagedCompressions | 9     | corelib-64KB-blocks  | 266,718.4 μs |  24,598.78 μs | 1,348.34 μs |      +5% |    0.6% |    68.4 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | lz4-sources          |  19,489.0 μs |     162.69 μs |     8.92 μs | baseline |         |    45.8 |         - |          NA |
| Managed             | 9     | lz4-sources          |  22,193.0 μs |   1,387.34 μs |    76.04 μs |     +14% |    0.3% |    40.2 |         - |          NA |
| ManagedCompressions | 9     | lz4-sources          |  20,973.2 μs |      56.40 μs |     3.09 μs |      +8% |    0.0% |    42.5 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | lz4-sources-4KB-blocks |   6,669.6 μs |     521.08 μs |    28.56 μs | baseline |         |   133.7 |         - |          NA |
| Managed             | 9     | lz4-sources-4KB-blocks |   7,119.0 μs |     154.79 μs |     8.48 μs |      +7% |    0.4% |   125.3 |         - |          NA |
| ManagedCompressions | 9     | lz4-sources-4KB-blocks |   6,255.4 μs |     509.09 μs |    27.90 μs |      -6% |    0.5% |   142.6 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | random-4MB           |  63,893.9 μs |   1,168.50 μs |    64.05 μs | baseline |         |    65.6 |         - |          NA |
| Managed             | 9     | random-4MB           |  59,713.8 μs |     841.57 μs |    46.13 μs |      -7% |    0.1% |    70.2 |         - |          NA |
| ManagedCompressions | 9     | random-4MB           |  57,886.7 μs |     379.92 μs |    20.82 μs |      -9% |    0.1% |    72.5 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 9     | text-8MB             | 129,615.1 μs |   1,533.68 μs |    84.07 μs | baseline |         |    64.7 |         - |          NA |
| Managed             | 9     | text-8MB             | 147,099.4 μs |  18,645.94 μs | 1,022.05 μs |     +13% |    0.6% |    57.0 |         - |          NA |
| ManagedCompressions | 9     | text-8MB             | 138,047.3 μs |  62,139.64 μs | 3,406.08 μs |      +7% |    2.1% |    60.8 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | compressible-8MB     |  28,494.1 μs |   2,185.52 μs |   119.80 μs | baseline |         |    73.6 |         - |          NA |
| Managed             | 12    | compressible-8MB     |  29,605.3 μs |     919.23 μs |    50.39 μs |      +4% |    0.4% |    70.8 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | corelib              |  75,790.6 μs |     922.22 μs |    50.55 μs | baseline |         |    27.7 |         - |          NA |
| Managed             | 12    | corelib              |  77,147.7 μs |   2,502.97 μs |   137.20 μs |      +2% |    0.2% |    27.2 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | corelib-64KB-blocks  |  53,050.9 μs |   3,587.60 μs |   196.65 μs | baseline |         |    39.5 |         - |          NA |
| Managed             | 12    | corelib-64KB-blocks  |  54,320.3 μs |   1,997.26 μs |   109.48 μs |      +2% |    0.4% |    38.6 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | lz4-sources          |  44,355.7 μs |   8,715.52 μs |   477.73 μs | baseline |         |    20.1 |         - |          NA |
| Managed             | 12    | lz4-sources          |  45,586.1 μs |     644.00 μs |    35.30 μs |      +3% |    0.9% |    19.6 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | lz4-sources-4KB-blocks |  15,021.5 μs |     229.56 μs |    12.58 μs | baseline |         |    59.4 |         - |          NA |
| Managed             | 12    | lz4-sources-4KB-blocks |  16,084.9 μs |     523.14 μs |    28.68 μs |      +7% |    0.2% |    55.5 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | random-4MB           |  35,100.3 μs |   1,155.68 μs |    63.35 μs | baseline |         |    59.7 |         - |          NA |
| Managed             | 12    | random-4MB           |  33,301.1 μs |   2,219.53 μs |   121.66 μs |      -5% |    0.4% |    63.0 |         - |          NA |
|                     |       |                      |              |               |             |          |         |         |           |             |
| Native              | 12    | text-8MB             |  58,571.3 μs |     501.70 μs |    27.50 μs | baseline |         |    35.8 |         - |          NA |
| Managed             | 12    | text-8MB             |  63,293.8 μs |   3,814.92 μs |   209.11 μs |      +8% |    0.3% |    33.1 |         - |          NA |

## Decompress

| Method              | DataSet              | Mean       | Error       | StdDev   | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------------- |--------------------- |-----------:|------------:|---------:|---------:|--------:|--------:|----------:|------------:|
| Native              | compressible-8MB     | 1,245.5 μs |    14.76 μs |  0.81 μs | baseline |         |  6735.2 |         - |          NA |
| Managed             | compressible-8MB     | 1,261.4 μs |   218.76 μs | 11.99 μs |      +1% |    0.8% |  6650.5 |         - |          NA |
| ManagedCompressions | compressible-8MB     | 1,361.5 μs |    68.96 μs |  3.78 μs |      +9% |    0.2% |  6161.4 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | corelib              | 3,583.6 μs |   170.88 μs |  9.37 μs | baseline |         |  5087.9 |         - |          NA |
| Managed             | corelib              | 3,788.5 μs | 1,268.15 μs | 69.51 μs |      +6% |    1.6% |  4812.7 |         - |          NA |
| ManagedCompressions | corelib              | 3,767.1 μs |   712.35 μs | 39.05 μs |      +5% |    0.9% |  4840.1 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | corelib-64KB-blocks  | 4,083.4 μs |    35.01 μs |  1.92 μs | baseline |         |  4465.1 |         - |          NA |
| Managed             | corelib-64KB-blocks  | 4,238.8 μs |    58.05 μs |  3.18 μs |      +4% |    0.1% |  4301.5 |         - |          NA |
| ManagedCompressions | corelib-64KB-blocks  | 4,217.8 μs |    82.05 μs |  4.50 μs |      +3% |    0.1% |  4322.9 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | lz4-sources          |   171.9 μs |     8.13 μs |  0.45 μs | baseline |         |  5187.5 |         - |          NA |
| Managed             | lz4-sources          |   176.0 μs |    12.05 μs |  0.66 μs |      +2% |    0.4% |  5068.1 |         - |          NA |
| ManagedCompressions | lz4-sources          |   168.3 μs |     0.41 μs |  0.02 μs |      -2% |    0.2% |  5298.9 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | lz4-sources-4KB-blocks |   202.4 μs |     6.41 μs |  0.35 μs | baseline |         |  4406.9 |         - |          NA |
| Managed             | lz4-sources-4KB-blocks |   205.3 μs |     1.26 μs |  0.07 μs |      +1% |    0.2% |  4344.6 |         - |          NA |
| ManagedCompressions | lz4-sources-4KB-blocks |   203.9 μs |    19.39 μs |  1.06 μs |      +1% |    0.5% |  4375.1 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | random-4MB           |   138.0 μs |    77.33 μs |  4.24 μs | baseline |         | 30383.6 |         - |          NA |
| Managed             | random-4MB           |   149.8 μs |     4.45 μs |  0.24 μs |      +9% |    2.6% | 27995.5 |         - |          NA |
| ManagedCompressions | random-4MB           |   137.4 μs |     7.86 μs |  0.43 μs |      -0% |    2.7% | 30523.8 |         - |          NA |
|                     |                      |            |             |          |          |         |         |           |             |
| Native              | text-8MB             | 1,491.5 μs |    30.73 μs |  1.68 μs | baseline |         |  5624.3 |         - |          NA |
| Managed             | text-8MB             | 1,566.4 μs |   271.20 μs | 14.87 μs |      +5% |    0.8% |  5355.2 |         - |          NA |
| ManagedCompressions | text-8MB             | 1,471.3 μs |    25.72 μs |  1.41 μs |      -1% |    0.1% |  5701.4 |         - |          NA |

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
| Native       | 0     | compressible-8MB |   8,683.2 μs |    373.78 μs |    20.49 μs | baseline |         |  966.1 |         - |          NA |
| NativeStream | 0     | compressible-8MB |   8,736.7 μs |    525.19 μs |    28.79 μs |      +1% |    0.4% |  960.2 |     264 B |          NA |
| Managed      | 0     | compressible-8MB |   8,259.0 μs |  1,438.25 μs |    78.84 μs |      -5% |    0.9% | 1015.7 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | corelib          |  25,985.1 μs |    342.67 μs |    18.78 μs | baseline |         |  701.7 |         - |          NA |
| NativeStream | 0     | corelib          |  26,382.6 μs |    897.96 μs |    49.22 μs |      +2% |    0.2% |  691.1 |     264 B |          NA |
| Managed      | 0     | corelib          |  24,375.9 μs |  1,727.03 μs |    94.66 μs |      -6% |    0.3% |  748.0 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | lz4-sources      |   1,551.8 μs |     37.22 μs |     2.04 μs | baseline |         |  574.8 |         - |          NA |
| NativeStream | 0     | lz4-sources      |   1,559.6 μs |     60.52 μs |     3.32 μs |      +1% |    0.2% |  571.9 |     264 B |          NA |
| Managed      | 0     | lz4-sources      |   1,439.7 μs |     25.65 μs |     1.41 μs |      -7% |    0.1% |  619.5 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | random-4MB       |     957.7 μs |     56.57 μs |     3.10 μs | baseline |         | 4379.5 |         - |          NA |
| NativeStream | 0     | random-4MB       |   1,019.0 μs |     31.27 μs |     1.71 μs |      +6% |    0.3% | 4116.0 |     264 B |          NA |
| Managed      | 0     | random-4MB       |   1,001.1 μs |     14.23 μs |     0.78 μs |      +5% |    0.3% | 4189.7 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 0     | text-8MB         |  15,016.1 μs |     70.70 μs |     3.88 μs | baseline |         |  558.6 |         - |          NA |
| NativeStream | 0     | text-8MB         |  15,154.4 μs |     93.11 μs |     5.10 μs |      +1% |    0.0% |  553.5 |     264 B |          NA |
| Managed      | 0     | text-8MB         |  14,126.6 μs |    145.89 μs |     8.00 μs |      -6% |    0.1% |  593.8 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | compressible-8MB |  57,554.3 μs | 19,122.83 μs | 1,048.19 μs | baseline |         |  145.8 |         - |          NA |
| NativeStream | 9     | compressible-8MB |  56,639.8 μs |    629.85 μs |    34.52 μs |      -2% |    1.6% |  148.1 |     264 B |          NA |
| Managed      | 9     | compressible-8MB |  54,754.8 μs |  4,689.47 μs |   257.05 μs |      -5% |    1.6% |  153.2 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | corelib          | 365,580.9 μs |  3,303.74 μs |   181.09 μs | baseline |         |   49.9 |         - |          NA |
| NativeStream | 9     | corelib          | 366,527.5 μs |  6,005.83 μs |   329.20 μs |      +0% |    0.1% |   49.7 |     264 B |          NA |
| Managed      | 9     | corelib          | 367,996.9 μs |  5,104.67 μs |   279.80 μs |      +1% |    0.1% |   49.5 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | lz4-sources      |  21,217.0 μs |    269.62 μs |    14.78 μs | baseline |         |   42.0 |         - |          NA |
| NativeStream | 9     | lz4-sources      |  21,357.8 μs |    800.69 μs |    43.89 μs |      +1% |    0.2% |   41.8 |     264 B |          NA |
| Managed      | 9     | lz4-sources      |  22,352.7 μs |  2,336.09 μs |   128.05 μs |      +5% |    0.5% |   39.9 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | random-4MB       |  72,857.4 μs |  1,840.68 μs |   100.89 μs | baseline |         |   57.6 |         - |          NA |
| NativeStream | 9     | random-4MB       |  73,265.6 μs |  1,196.79 μs |    65.60 μs |      +1% |    0.1% |   57.2 |     264 B |          NA |
| Managed      | 9     | random-4MB       |  60,410.0 μs |  1,880.64 μs |   103.08 μs |     -17% |    0.2% |   69.4 |     424 B |          NA |
|              |       |                  |              |              |             |          |         |        |           |             |
| Native       | 9     | text-8MB         | 146,406.1 μs |  4,190.10 μs |   229.67 μs | baseline |         |   57.3 |         - |          NA |
| NativeStream | 9     | text-8MB         | 146,556.1 μs |  2,466.72 μs |   135.21 μs |      +0% |    0.2% |   57.2 |     264 B |          NA |
| Managed      | 9     | text-8MB         | 144,514.0 μs |  6,811.45 μs |   373.36 μs |      -1% |    0.3% |   58.0 |     424 B |          NA |

## StreamDecompress

| Method        | IndependentBlocks | Level | DataSet          | Mean        | Error        | StdDev     | Ratio    | RatioSD | MB/s    | Allocated | Alloc Ratio |
|-------------- |------------------ |------ |----------------- |------------:|-------------:|-----------:|---------:|--------:|--------:|----------:|------------:|
| Native        | False             | 0     | compressible-8MB | 1,453.12 μs |    34.469 μs |   1.889 μs | baseline |         |  5772.8 |         - |          NA |
| NativeStream  | False             | 0     | compressible-8MB | 1,531.38 μs |    31.220 μs |   1.711 μs |      +5% |    0.1% |  5477.8 |     248 B |          NA |
| ManagedBuffer | False             | 0     | compressible-8MB | 1,410.33 μs |    16.649 μs |   0.913 μs |      -3% |    0.1% |  5948.0 |         - |          NA |
| Managed       | False             | 0     | compressible-8MB | 1,481.17 μs |   112.462 μs |   6.164 μs |      +2% |    0.4% |  5663.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | corelib          | 3,848.76 μs |    27.787 μs |   1.523 μs | baseline |         |  4737.4 |         - |          NA |
| NativeStream  | False             | 0     | corelib          | 4,227.71 μs |   407.449 μs |  22.334 μs |     +10% |    0.5% |  4312.8 |     248 B |          NA |
| ManagedBuffer | False             | 0     | corelib          | 3,860.46 μs |    50.714 μs |   2.780 μs |      +0% |    0.1% |  4723.1 |         - |          NA |
| Managed       | False             | 0     | corelib          | 4,091.20 μs |   304.242 μs |  16.677 μs |      +6% |    0.4% |  4456.7 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | lz4-sources      |   189.20 μs |    15.322 μs |   0.840 μs | baseline |         |  4714.4 |         - |          NA |
| NativeStream  | False             | 0     | lz4-sources      |   207.24 μs |    37.126 μs |   2.035 μs |     +10% |    0.9% |  4304.0 |     248 B |          NA |
| ManagedBuffer | False             | 0     | lz4-sources      |   191.73 μs |     7.937 μs |   0.435 μs |      +1% |    0.4% |  4652.0 |         - |          NA |
| Managed       | False             | 0     | lz4-sources      |   198.21 μs |     6.236 μs |   0.342 μs |      +5% |    0.4% |  4500.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | random-4MB       |   157.72 μs |   228.007 μs |  12.498 μs | baseline |         | 26593.8 |         - |          NA |
| NativeStream  | False             | 0     | random-4MB       |   225.75 μs |    52.348 μs |   2.869 μs |     +44% |    6.7% | 18579.8 |     248 B |          NA |
| ManagedBuffer | False             | 0     | random-4MB       |   201.70 μs |     8.816 μs |   0.483 μs |     +28% |    6.6% | 20795.1 |         - |          NA |
| Managed       | False             | 0     | random-4MB       |   201.58 μs |     6.283 μs |   0.344 μs |     +28% |    6.6% | 20807.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 0     | text-8MB         | 1,756.77 μs |   481.801 μs |  26.409 μs | baseline |         |  4775.0 |         - |          NA |
| NativeStream  | False             | 0     | text-8MB         | 1,860.76 μs |    73.584 μs |   4.033 μs |      +6% |    1.3% |  4508.2 |     248 B |          NA |
| ManagedBuffer | False             | 0     | text-8MB         | 1,687.10 μs |    12.134 μs |   0.665 μs |      -4% |    1.3% |  4972.2 |         - |          NA |
| Managed       | False             | 0     | text-8MB         | 1,805.74 μs |   159.605 μs |   8.749 μs |      +3% |    1.4% |  4645.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | compressible-8MB | 1,471.84 μs |   158.616 μs |   8.694 μs | baseline |         |  5699.4 |         - |          NA |
| NativeStream  | False             | 9     | compressible-8MB | 1,556.51 μs |   224.898 μs |  12.327 μs |      +6% |    0.9% |  5389.4 |     248 B |          NA |
| ManagedBuffer | False             | 9     | compressible-8MB | 1,436.52 μs |    35.111 μs |   1.925 μs |      -2% |    0.5% |  5839.5 |         - |          NA |
| Managed       | False             | 9     | compressible-8MB | 1,490.85 μs |    54.546 μs |   2.990 μs |      +1% |    0.5% |  5626.7 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | corelib          | 4,054.58 μs | 1,327.507 μs |  72.765 μs | baseline |         |  4496.9 |         - |          NA |
| NativeStream  | False             | 9     | corelib          | 4,431.60 μs | 1,279.881 μs |  70.155 μs |      +9% |    2.1% |  4114.4 |     248 B |          NA |
| ManagedBuffer | False             | 9     | corelib          | 4,021.32 μs |   226.537 μs |  12.417 μs |      -1% |    1.6% |  4534.1 |         - |          NA |
| Managed       | False             | 9     | corelib          | 4,252.87 μs |   300.669 μs |  16.481 μs |      +5% |    1.6% |  4287.3 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | lz4-sources      |   184.78 μs |     6.222 μs |   0.341 μs | baseline |         |  4827.0 |         - |          NA |
| NativeStream  | False             | 9     | lz4-sources      |   193.90 μs |    59.185 μs |   3.244 μs |      +5% |    1.5% |  4600.1 |     248 B |          NA |
| ManagedBuffer | False             | 9     | lz4-sources      |   185.21 μs |     7.918 μs |   0.434 μs |      +0% |    0.3% |  4815.9 |         - |          NA |
| Managed       | False             | 9     | lz4-sources      |   189.92 μs |    15.398 μs |   0.844 μs |      +3% |    0.4% |  4696.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | random-4MB       |   147.02 μs |     6.898 μs |   0.378 μs | baseline |         | 28529.4 |         - |          NA |
| NativeStream  | False             | 9     | random-4MB       |   224.17 μs |    17.326 μs |   0.950 μs |     +52% |    0.4% | 18710.4 |     248 B |          NA |
| ManagedBuffer | False             | 9     | random-4MB       |   204.92 μs |    57.628 μs |   3.159 μs |     +39% |    1.4% | 20468.1 |         - |          NA |
| Managed       | False             | 9     | random-4MB       |   205.61 μs |    13.050 μs |   0.715 μs |     +40% |    0.4% | 20399.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | False             | 9     | text-8MB         | 1,948.39 μs |     5.673 μs |   0.311 μs | baseline |         |  4305.4 |         - |          NA |
| NativeStream  | False             | 9     | text-8MB         | 2,070.95 μs |   414.058 μs |  22.696 μs |      +6% |    0.9% |  4050.6 |     248 B |          NA |
| ManagedBuffer | False             | 9     | text-8MB         | 1,973.83 μs |   109.413 μs |   5.997 μs |      +1% |    0.3% |  4249.9 |         - |          NA |
| Managed       | False             | 9     | text-8MB         | 2,044.97 μs |    18.048 μs |   0.989 μs |      +5% |    0.0% |  4102.1 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | compressible-8MB | 1,300.28 μs |    29.054 μs |   1.593 μs | baseline |         |  6451.4 |         - |          NA |
| NativeStream  | True              | 0     | compressible-8MB | 1,389.37 μs |    85.092 μs |   4.664 μs |      +7% |    0.3% |  6037.7 |     248 B |          NA |
| ManagedBuffer | True              | 0     | compressible-8MB | 1,303.59 μs |    59.442 μs |   3.258 μs |      +0% |    0.2% |  6435.0 |         - |          NA |
| Managed       | True              | 0     | compressible-8MB | 1,510.45 μs |   200.444 μs |  10.987 μs |     +16% |    0.6% |  5553.7 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | corelib          | 4,079.51 μs |    25.786 μs |   1.413 μs | baseline |         |  4469.5 |         - |          NA |
| NativeStream  | True              | 0     | corelib          | 4,427.23 μs |   610.495 μs |  33.463 μs |      +9% |    0.7% |  4118.4 |     248 B |          NA |
| ManagedBuffer | True              | 0     | corelib          | 4,242.51 μs |    70.280 μs |   3.852 μs |      +4% |    0.1% |  4297.7 |         - |          NA |
| Managed       | True              | 0     | corelib          | 4,731.03 μs |    18.474 μs |   1.013 μs |     +16% |    0.0% |  3854.0 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | lz4-sources      |   210.92 μs |     3.097 μs |   0.170 μs | baseline |         |  4228.9 |         - |          NA |
| NativeStream  | True              | 0     | lz4-sources      |   220.03 μs |     2.051 μs |   0.112 μs |      +4% |    0.1% |  4053.9 |     248 B |          NA |
| ManagedBuffer | True              | 0     | lz4-sources      |   216.72 μs |     3.176 μs |   0.174 μs |      +3% |    0.1% |  4115.7 |         - |          NA |
| Managed       | True              | 0     | lz4-sources      |   237.37 μs |     8.509 μs |   0.466 μs |     +13% |    0.2% |  3757.7 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | random-4MB       |    84.49 μs |     2.944 μs |   0.161 μs | baseline |         | 49640.8 |         - |          NA |
| NativeStream  | True              | 0     | random-4MB       |   146.77 μs |     8.439 μs |   0.463 μs |     +74% |    0.3% | 28578.0 |     248 B |          NA |
| ManagedBuffer | True              | 0     | random-4MB       |    82.10 μs |     9.895 μs |   0.542 μs |      -3% |    0.6% | 51088.7 |         - |          NA |
| Managed       | True              | 0     | random-4MB       |    82.94 μs |     0.436 μs |   0.024 μs |      -2% |    0.2% | 50573.3 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 0     | text-8MB         | 1,689.10 μs |     2.167 μs |   0.119 μs | baseline |         |  4966.3 |         - |          NA |
| NativeStream  | True              | 0     | text-8MB         | 1,819.68 μs |    49.234 μs |   2.699 μs |      +8% |    0.1% |  4609.9 |     248 B |          NA |
| ManagedBuffer | True              | 0     | text-8MB         | 1,777.48 μs |     9.359 μs |   0.513 μs |      +5% |    0.0% |  4719.4 |         - |          NA |
| Managed       | True              | 0     | text-8MB         | 2,015.69 μs |    49.370 μs |   2.706 μs |     +19% |    0.1% |  4161.7 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | compressible-8MB | 1,276.89 μs |    16.843 μs |   0.923 μs | baseline |         |  6569.6 |         - |          NA |
| NativeStream  | True              | 9     | compressible-8MB | 1,366.19 μs |    99.263 μs |   5.441 μs |      +7% |    0.4% |  6140.2 |     248 B |          NA |
| ManagedBuffer | True              | 9     | compressible-8MB | 1,301.38 μs |    55.119 μs |   3.021 μs |      +2% |    0.2% |  6445.9 |         - |          NA |
| Managed       | True              | 9     | compressible-8MB | 1,500.76 μs |    65.612 μs |   3.596 μs |     +18% |    0.2% |  5589.6 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | corelib          | 3,675.19 μs |   514.068 μs |  28.178 μs | baseline |         |  4961.2 |         - |          NA |
| NativeStream  | True              | 9     | corelib          | 4,208.14 μs | 2,428.761 μs | 133.129 μs |     +15% |    2.8% |  4332.8 |     248 B |          NA |
| ManagedBuffer | True              | 9     | corelib          | 3,728.86 μs |    52.326 μs |   2.868 μs |      +1% |    0.7% |  4889.7 |         - |          NA |
| Managed       | True              | 9     | corelib          | 4,196.57 μs |   124.647 μs |   6.832 μs |     +14% |    0.7% |  4344.8 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | lz4-sources      |   170.36 μs |     4.175 μs |   0.229 μs | baseline |         |  5235.7 |         - |          NA |
| NativeStream  | True              | 9     | lz4-sources      |   177.00 μs |     3.317 μs |   0.182 μs |      +4% |    0.1% |  5039.4 |     248 B |          NA |
| ManagedBuffer | True              | 9     | lz4-sources      |   172.80 μs |     5.417 μs |   0.297 μs |      +1% |    0.2% |  5161.8 |         - |          NA |
| Managed       | True              | 9     | lz4-sources      |   191.55 μs |     1.778 μs |   0.097 μs |     +12% |    0.1% |  4656.5 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | random-4MB       |    84.31 μs |     3.125 μs |   0.171 μs | baseline |         | 49746.3 |         - |          NA |
| NativeStream  | True              | 9     | random-4MB       |   157.56 μs |    14.395 μs |   0.789 μs |     +87% |    0.5% | 26620.9 |     248 B |          NA |
| ManagedBuffer | True              | 9     | random-4MB       |    82.89 μs |     1.200 μs |   0.066 μs |      -2% |    0.2% | 50602.3 |         - |          NA |
| Managed       | True              | 9     | random-4MB       |    83.05 μs |     1.424 μs |   0.078 μs |      -1% |    0.2% | 50502.3 |     248 B |          NA |
|               |                   |       |                  |             |              |            |          |         |         |           |             |
| Native        | True              | 9     | text-8MB         | 1,649.83 μs |    20.564 μs |   1.127 μs | baseline |         |  5084.5 |         - |          NA |
| NativeStream  | True              | 9     | text-8MB         | 1,769.12 μs |    39.362 μs |   2.158 μs |      +7% |    0.1% |  4741.7 |     248 B |          NA |
| ManagedBuffer | True              | 9     | text-8MB         | 1,739.06 μs |   116.777 μs |   6.401 μs |      +5% |    0.3% |  4823.6 |         - |          NA |
| Managed       | True              | 9     | text-8MB         | 2,024.25 μs | 1,535.633 μs |  84.173 μs |     +23% |    3.6% |  4144.1 |     248 B |          NA |
