using LZ4.Managed.Reference;

namespace LZ4.Managed.Benchmarks;

/// <summary>A benchmark input : data processed as independent blocks of BlockSize bytes (single-shot each).</summary>
public sealed class DataSet(string name, Func<byte[]> load, int blockSize = 0)
{
    private readonly Lazy<byte[]> _data = new(load);

    public string Name { get; } = name;

    /// <summary>Cut into blocks smaller than the data (known without loading the data).</summary>
    public bool IsSplit => blockSize > 0;
    public byte[] Data => _data.Value;
    public int BlockSize => blockSize > 0 ? Math.Min(blockSize, Data.Length) : Data.Length;

    /// <summary>Bytes processed when limited to maxBytes (0 : no limit).</summary>
    public int Size(int maxBytes = 0) => maxBytes > 0 ? Math.Min(maxBytes, Data.Length) : Data.Length;

    /// <summary>The first Size(maxBytes) bytes of the data set, split into blocks of BlockSize.</summary>
    public ArraySegment<byte>[] Blocks(int maxBytes = 0)
    {
        var list = new List<ArraySegment<byte>>();
        byte[] data = Data;
        int size = Size(maxBytes);
        int blockSize = Math.Min(BlockSize, size);
        for (int pos = 0; pos < size; pos += blockSize)
        {
            list.Add(new ArraySegment<byte>(data, pos, Math.Min(blockSize, size - pos)));
        }

        return [.. list];
    }

    public override string ToString() => Name;
}

/// <summary>Registry of data sets ; benchmark parameters refer to them by name.</summary>
public static class DataSets
{
    private static readonly Lazy<byte[]> s_sources = new(TestData.Lz4Sources);
    private static readonly Lazy<byte[]> s_corelib = new(TestData.CoreLib);

    public static readonly DataSet[] All =
    [
        new("lz4-sources", () => s_sources.Value),
        new("corelib", () => s_corelib.Value),
        new("compressible-8MB", () => TestData.Compressible(8 << 20, 1, 0.6)),
        new("text-8MB", () => TestData.Text(8 << 20, 2)),
        new("random-4MB", () => TestData.Random(4 << 20, 3)),
        new("lz4-sources-4KB-blocks", () => s_sources.Value, 4 << 10),
        new("corelib-64KB-blocks", () => s_corelib.Value, 64 << 10),
    ];

    public static IEnumerable<string> Names => All.Select(d => d.Name);

    /// <summary>Data sets processed as a whole (not cut into blocks) : inputs of the stream benchmarks.</summary>
    public static IEnumerable<string> WholeNames => All.Where(d => !d.IsSplit).Select(d => d.Name);

    public static DataSet Get(string name) =>
        All.FirstOrDefault(d => d.Name == name) ?? throw new ArgumentException($"unknown data set {name}");
}
