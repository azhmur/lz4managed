using System.Text;

namespace LZ4.Managed.Reference;

/// <summary>Deterministic sample generators, and real-world files, used by tests and benchmarks.</summary>
internal static class TestData
{
    /// <summary>Random bytes : incompressible.</summary>
    public static byte[] Random(int size, int seed)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>
    /// Synthetic compressible data, in the spirit of lz4's datagen :
    /// a mix of literals from a skewed alphabet and copies of earlier content at various distances and lengths.
    /// </summary>
    public static byte[] Compressible(int size, int seed, double matchProbability = 0.5, int alphabet = 64)
    {
        var rng = new Random(seed);
        var data = new byte[size];
        int pos = 0;
        while (pos < size)
        {
            if (pos > 16 && rng.NextDouble() < matchProbability)
            {
                int maxDist = Math.Min(pos, rng.Next(4) == 0 ? 65535 : 4096);
                int dist = 1 + rng.Next(maxDist);
                int len = rng.Next(8) == 0 ? 4 + rng.Next(300) : 4 + rng.Next(24);
                for (int i = 0; i < len && pos < size; i++, pos++)
                {
                    data[pos] = data[pos - dist];
                }
            }
            else
            {
                int len = 1 + rng.Next(rng.Next(16) == 0 ? 200 : 12);
                for (int i = 0; i < len && pos < size; i++, pos++)
                {
                    // skewed : low values more frequent
                    double r = rng.NextDouble();
                    data[pos] = (byte)(32 + (int)(r * r * alphabet));
                }
            }
        }

        return data;
    }

    /// <summary>Long runs of repeated bytes and short repeated patterns : exercises overlapping matches and pattern analysis.</summary>
    public static byte[] Repetitive(int size, int seed)
    {
        var rng = new Random(seed);
        var data = new byte[size];
        int pos = 0;
        while (pos < size)
        {
            int period = rng.Next(5) switch
            {
                0 => 1,
                1 => 2,
                2 => 3,
                3 => 4,
                _ => 1 + rng.Next(16),
            };
            int len = 1 + rng.Next(rng.Next(4) == 0 ? 70000 : 500);
            var pattern = new byte[period];
            rng.NextBytes(pattern);
            for (int i = 0; i < len && pos < size; i++, pos++)
            {
                data[pos] = pattern[i % period];
            }
        }

        return data;
    }

    /// <summary>Text-like data : words drawn from a vocabulary with Zipf-like frequencies.</summary>
    public static byte[] Text(int size, int seed)
    {
        var rng = new Random(seed);
        var vocab = new string[2000];
        for (int i = 0; i < vocab.Length; i++)
        {
            int len = 2 + rng.Next(9);
            var sb = new StringBuilder(len);
            for (int j = 0; j < len; j++)
            {
                sb.Append((char)('a' + rng.Next(26)));
            }

            vocab[i] = sb.ToString();
        }

        var text = new StringBuilder(size + 64);
        while (text.Length < size)
        {
            double r = rng.NextDouble();
            text.Append(vocab[(int)(r * r * r * vocab.Length)]);
            text.Append(rng.Next(12) == 0 ? ".\n" : " ");
        }

        return Encoding.ASCII.GetBytes(text.ToString(0, size));
    }

    /// <summary>All zeros.</summary>
    public static byte[] Zeros(int size) => new byte[size];

    /// <summary>Concatenation of the lz4 C sources and documentation (real text / source code).</summary>
    public static byte[] Lz4Sources()
    {
        string root = FindRepoRoot();
        var files = Directory.GetFiles(Path.Combine(root, "lz4", "lib"), "*.*")
            .Concat(Directory.GetFiles(Path.Combine(root, "lz4", "programs"), "*.c"))
            .Concat(Directory.GetFiles(Path.Combine(root, "lz4", "doc"), "*.md"))
            .Where(f => f.EndsWith(".c") || f.EndsWith(".h") || f.EndsWith(".md"))
            .OrderBy(f => f, StringComparer.Ordinal);
        using var ms = new MemoryStream();
        foreach (var f in files)
        {
            var bytes = File.ReadAllBytes(f);
            ms.Write(bytes);
        }

        return ms.ToArray();
    }

    /// <summary>A large real binary file : the .NET core library (x64 code + metadata).</summary>
    public static byte[] CoreLib() => File.ReadAllBytes(typeof(object).Assembly.Location);

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LZ4.Managed.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("repository root (LZ4.Managed.slnx) not found");
    }
}
