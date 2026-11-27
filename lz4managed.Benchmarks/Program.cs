using System.Diagnostics;
using System.Runtime.InteropServices;
using LZ4Managed;
using LZ4Managed.Reference;

// Throughput benchmark : managed port vs native reference (lz4native.dll, MSVC /O2 /GL build of the lz4 submodule).
// Methodology (similar to lz4 -b / fullbench) : each trial repeats the operation over the whole data set for at least
// `trialMs`, native and managed trials are interleaved, the best trial is reported. Speeds are in MB/s of uncompressed data
// (1 MB = 1,000,000 bytes). Usage : lz4managed.Benchmarks [--quick] [--filter <text>]

bool quick = args.Contains("--quick");
string? filter = args.SkipWhile(a => a != "--filter").Skip(1).FirstOrDefault();
int trials = quick ? 3 : 7;
int trialMs = quick ? 150 : 400;

Console.WriteLine($"lz4 managed vs native benchmark");
Console.WriteLine($"  runtime : {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.OSDescription}");
Console.WriteLine($"  cpu     : {CpuName()} ({Environment.ProcessorCount} logical cores)");
Console.WriteLine($"  native  : lz4 {LZ4Native.LZ4_versionNumber()} (lz4native.dll)");
Console.WriteLine($"  trials  : best of {trials} x >= {trialMs} ms");
Console.WriteLine();

byte[] sources = TestData.Lz4Sources();
byte[] corelib = TestData.CoreLib();
var dataSets = new List<DataSet>
{
    new("lz4 sources (text)", sources, sources.Length),
    new("CoreLib.dll (binary)", corelib, corelib.Length),
    new("synthetic compressible", TestData.Compressible(8 << 20, 1, 0.6), 8 << 20),
    new("synthetic text", TestData.Text(8 << 20, 2), 8 << 20),
    new("random (incompressible)", TestData.Random(4 << 20, 3), 4 << 20),
    new("lz4 sources, 4 KB blocks", sources, 4 << 10),
    new("CoreLib.dll, 64 KB blocks", corelib, 64 << 10),
};

var operations = new List<Operation>
{
    new("compress fast", (s, d) => LZ4Native.CompressFast(s, d, 1), (s, d) => LZ4Codec.Compress(s, d, 1)),
    new("compress fast a8", (s, d) => LZ4Native.CompressFast(s, d, 8), (s, d) => LZ4Codec.Compress(s, d, 8)),
    new("compress HC 2", (s, d) => LZ4Native.CompressHCReusedState(s, d, 2), (s, d) => LZ4Codec.CompressHC(s, d, 2)),
    new("compress HC 9", (s, d) => LZ4Native.CompressHCReusedState(s, d, 9), (s, d) => LZ4Codec.CompressHC(s, d, 9)),
    new("compress HC 12", (s, d) => LZ4Native.CompressHCReusedState(s, d, 12), (s, d) => LZ4Codec.CompressHC(s, d, 12), MaxBytes: 2 << 20),
    new("decompress", null!, null!, IsDecompression: true),
};

var results = new List<string>();
const string header = "| Data set | Operation | Ratio | Native MB/s | Managed MB/s | Managed / Native |";
const string sep = "|---|---|--:|--:|--:|--:|";
Console.WriteLine(header);
Console.WriteLine(sep);

foreach (var ds in dataSets)
{
    foreach (var opDef in operations)
    {
        string label = $"{ds.Name} / {opDef.Name}";
        if (filter != null && !label.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

        byte[] data = opDef.MaxBytes > 0 && ds.Data.Length > opDef.MaxBytes ? ds.Data[..opDef.MaxBytes] : ds.Data;
        var blocks = Split(data, Math.Min(ds.BlockSize, data.Length));
        string dsName = data.Length != ds.Data.Length ? $"{ds.Name} (first {data.Length >> 20} MB)" : ds.Name;

        string row;
        if (!opDef.IsDecompression)
        {
            var dst = new byte[LZ4Codec.CompressBound(blocks.Max(b => b.Count))];
            // sanity : identical output
            long cTotal = 0;
            var dstN = new byte[dst.Length];
            foreach (var b in blocks)
            {
                int n = opDef.Native(b, dstN);
                int m = opDef.Managed(b, dst);
                if (n != m || !dstN.AsSpan(0, n).SequenceEqual(dst.AsSpan(0, m)))
                    throw new InvalidOperationException($"{label} : managed output differs from native");
                cTotal += n;
            }
            Action native = () => { foreach (var b in blocks) opDef.Native(b, dst); };
            Action managed = () => { foreach (var b in blocks) opDef.Managed(b, dst); };
            var (tn, tm) = Measure(native, managed, data.Length);
            row = Row(dsName, opDef.Name, (double)data.Length / cTotal, tn, tm);
        }
        else
        {
            // decompress blocks compressed by the fast compressor
            var compressed = blocks.Select(b =>
            {
                var c = new byte[LZ4Codec.CompressBound(b.Count)];
                int n = LZ4Native.CompressFast(b, c, 1);
                return c[..n];
            }).ToArray();
            long cTotal = compressed.Sum(c => (long)c.Length);
            var dst = new byte[blocks.Max(b => b.Count)];
            for (int i = 0; i < blocks.Count; i++)
            {
                int r = LZ4Codec.Decompress(compressed[i], dst);
                if (r != blocks[i].Count || !dst.AsSpan(0, r).SequenceEqual(blocks[i]))
                    throw new InvalidOperationException($"{label} : managed decompression failed");
            }
            Action native = () => { for (int i = 0; i < compressed.Length; i++) LZ4Native.Decompress(compressed[i], dst.AsSpan(0, blocks[i].Count)); };
            Action managed = () => { for (int i = 0; i < compressed.Length; i++) LZ4Codec.Decompress(compressed[i], dst.AsSpan(0, blocks[i].Count)); };
            var (tn, tm) = Measure(native, managed, data.Length);
            row = Row(dsName, opDef.Name, (double)data.Length / cTotal, tn, tm);
        }
        Console.WriteLine(row);
        results.Add(row);
    }
}

string outFile = Path.Combine(TestData.FindRepoRoot(), "benchmark-results.md");
File.WriteAllLines(outFile,
[
    "# lz4 managed vs native : benchmark results",
    "",
    $"- runtime : {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.OSDescription}",
    $"- cpu : {CpuName()}",
    $"- native : lz4 {LZ4Native.LZ4_versionNumber()}, MSVC x64 /O2 /GL",
    $"- best of {trials} trials of >= {trialMs} ms, MB/s of uncompressed data (1 MB = 10^6 bytes)",
    "",
    header, sep, .. results,
]);
Console.WriteLine();
Console.WriteLine($"results written to {outFile}");

// ------------------------------------------------------------------------------------------------

(double native, double managed) Measure(Action native, Action managed, long bytes)
{
    // warm up : reaches tier-1 JIT (with dynamic PGO) for the managed code
    var warm = Stopwatch.StartNew();
    while (warm.ElapsedMilliseconds < (quick ? 300 : 1000)) { native(); managed(); }

    double bestN = 0, bestM = 0;
    for (int t = 0; t < trials; t++)
    {
        bestN = Math.Max(bestN, Trial(native, bytes));
        bestM = Math.Max(bestM, Trial(managed, bytes));
    }
    return (bestN, bestM);
}

double Trial(Action action, long bytes)
{
    GC.Collect();
    long iterations = 0;
    var sw = Stopwatch.StartNew();
    do { action(); iterations++; } while (sw.ElapsedMilliseconds < trialMs);
    sw.Stop();
    return bytes * iterations / sw.Elapsed.TotalSeconds / 1e6;
}

static string Row(string ds, string op, double ratio, double native, double managed) =>
    $"| {ds} | {op} | {ratio:F3} | {native:F1} | {managed:F1} | {managed / native * 100:F0}% |";

static List<ArraySegment<byte>> Split(byte[] data, int blockSize)
{
    var list = new List<ArraySegment<byte>>();
    for (int pos = 0; pos < data.Length; pos += blockSize)
        list.Add(new ArraySegment<byte>(data, pos, Math.Min(blockSize, data.Length - pos)));
    return list;
}

static string CpuName()
{
    if (OperatingSystem.IsWindows())
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string s) return s.Trim();
        }
        catch { }
    }
    return "unknown";
}

record DataSet(string Name, byte[] Data, int BlockSize);

delegate int Codec(ArraySegment<byte> src, Span<byte> dst);

record Operation(string Name, Codec Native, Codec Managed, int MaxBytes = 0, bool IsDecompression = false);
