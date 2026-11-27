# lz4 managed vs native : benchmark results

- runtime : .NET 11.0.0, X64, Microsoft Windows 10.0.26300
- cpu : 12th Gen Intel(R) Core(TM) i7-12700K
- native : lz4 11102, MSVC x64 /O2 /GL
- best of 7 trials of >= 400 ms, MB/s of uncompressed data (1 MB = 10^6 bytes)

| Data set | Operation | Ratio | Native MB/s | Managed MB/s | Managed / Native |
|---|---|--:|--:|--:|--:|
| lz4 sources (text) | compress fast | 2.598 | 681.2 | 639.2 | 94% |
| lz4 sources (text) | compress fast a8 | 1.986 | 815.4 | 756.7 | 93% |
| lz4 sources (text) | compress HC 2 | 3.012 | 409.7 | 399.9 | 98% |
| lz4 sources (text) | compress HC 9 | 3.553 | 43.1 | 43.0 | 100% |
| lz4 sources (text) | compress HC 12 | 3.595 | 19.7 | 19.7 | 100% |
| lz4 sources (text) | decompress | 2.598 | 4726.4 | 5231.9 | 111% |
| CoreLib.dll (binary) | compress fast | 1.720 | 865.1 | 786.4 | 91% |
| CoreLib.dll (binary) | compress fast a8 | 1.437 | 1291.6 | 1220.3 | 94% |
| CoreLib.dll (binary) | compress HC 2 | 1.888 | 326.2 | 337.6 | 104% |
| CoreLib.dll (binary) | compress HC 9 | 2.041 | 51.2 | 52.8 | 103% |
| CoreLib.dll (binary) (first 2 MB) | compress HC 12 | 1.384 | 25.3 | 27.5 | 109% |
| CoreLib.dll (binary) | decompress | 1.720 | 4759.9 | 4886.7 | 103% |
| synthetic compressible | compress fast | 2.781 | 1182.4 | 1077.6 | 91% |
| synthetic compressible | compress fast a8 | 1.826 | 1878.8 | 1761.4 | 94% |
| synthetic compressible | compress HC 2 | 3.183 | 355.3 | 400.8 | 113% |
| synthetic compressible | compress HC 9 | 3.510 | 156.1 | 155.1 | 99% |
| synthetic compressible (first 2 MB) | compress HC 12 | 3.487 | 64.6 | 69.2 | 107% |
| synthetic compressible | decompress | 2.781 | 6494.6 | 6429.4 | 99% |
| synthetic text | compress fast | 1.790 | 652.1 | 596.6 | 91% |
| synthetic text | compress fast a8 | 1.350 | 1001.2 | 929.1 | 93% |
| synthetic text | compress HC 2 | 2.273 | 330.8 | 325.4 | 98% |
| synthetic text | compress HC 9 | 2.547 | 61.6 | 62.3 | 101% |
| synthetic text (first 2 MB) | compress HC 12 | 2.546 | 34.3 | 34.9 | 102% |
| synthetic text | decompress | 1.790 | 5383.5 | 5510.0 | 102% |
| random (incompressible) | compress fast | 0.996 | 23091.5 | 22686.1 | 98% |
| random (incompressible) | compress fast a8 | 0.996 | 23584.1 | 22791.4 | 97% |
| random (incompressible) | compress HC 2 | 0.996 | 26268.7 | 27002.6 | 103% |
| random (incompressible) | compress HC 9 | 0.996 | 62.6 | 70.0 | 112% |
| random (incompressible) (first 2 MB) | compress HC 12 | 0.996 | 53.6 | 62.0 | 116% |
| random (incompressible) | decompress | 0.996 | 30226.2 | 29922.9 | 99% |
| lz4 sources, 4 KB blocks | compress fast | 1.888 | 675.2 | 653.2 | 97% |
| lz4 sources, 4 KB blocks | compress fast a8 | 1.432 | 1117.0 | 1030.8 | 92% |
| lz4 sources, 4 KB blocks | compress HC 2 | 1.989 | 315.8 | 314.5 | 100% |
| lz4 sources, 4 KB blocks | compress HC 9 | 2.069 | 131.9 | 128.2 | 97% |
| lz4 sources, 4 KB blocks | compress HC 12 | 2.074 | 56.1 | 56.1 | 100% |
| lz4 sources, 4 KB blocks | decompress | 1.888 | 4094.8 | 4403.0 | 108% |
| CoreLib.dll, 64 KB blocks | compress fast | 1.714 | 744.2 | 720.1 | 97% |
| CoreLib.dll, 64 KB blocks | compress fast a8 | 1.470 | 1158.1 | 1075.8 | 93% |
| CoreLib.dll, 64 KB blocks | compress HC 2 | 1.828 | 254.5 | 261.0 | 103% |
| CoreLib.dll, 64 KB blocks | compress HC 9 | 1.933 | 67.9 | 68.8 | 101% |
| CoreLib.dll, 64 KB blocks (first 2 MB) | compress HC 12 | 1.361 | 36.7 | 39.2 | 107% |
| CoreLib.dll, 64 KB blocks | decompress | 1.714 | 4288.4 | 4362.1 | 102% |
