namespace LZ4.Managed;

/// <summary>
/// An LZ4 dictionary : content typical of the data, which the first 64 KB of each frame (and each independent block,
/// and each block compressed with it) can reference, as if it preceded them. Writer and reader must use the same
/// dictionary. Equivalent of the native LZ4F_CDict (LZ4F_createCDict()) : created once, it can be shared by any number of
/// threads, compressions and decompressions.
/// </summary>
/// <remarks>
/// Only the last 64 KB of the content are kept : matches can't reach further. The tables the compressor uses
/// are computed on first need, and kept.
/// </remarks>
public sealed class LZ4Dictionary
{
    /// <summary>Largest useful dictionary : matches reach at most 64 KB back.</summary>
    public const int MaxSize = 64 * 1024;

    private readonly byte[] _content;

    /// <summary>Creates a dictionary from <paramref name="content"/> (copied ; only its last 64 KB are kept).</summary>
    public LZ4Dictionary(ReadOnlySpan<byte> content)
    {
        _content = content.Length > MaxSize ? content.Slice(content.Length - MaxSize).ToArray() : content.ToArray();
    }

    /// <summary>
    /// Trains a dictionary from samples of the data with FastCover, as zstd's <c>ZDICT_trainFromBuffer_fastCover()</c>
    /// does, and returns its raw content, without the zstd header and entropy tables, which LZ4 doesn't use: the
    /// segments of the samples made of the strings most frequent in all of them.
    /// </summary>
    /// <remarks>
    /// Unlike samples concatenated up to <see cref="MaxSize"/>, which hold the last few samples only, the segments hold
    /// what the samples have in common, so every sample counts: zstd suggests about 100 times the dictionary size of
    /// samples. The segments chosen first are last in the content, nearest the data. Native LZ4 has no trainer:
    /// <c>zstd --train-fastcover</c> gives the same segments, after the zstd header.
    /// </remarks>
    /// <param name="samples">The training samples, e.g. typical messages, each read once.</param>
    /// <param name="maxSize">The maximum size of the content, at most <see cref="MaxSize"/> to be reachable.</param>
    /// <param name="matchLength">The length of the strings counted (zstd's <c>d</c>), 6 or 8 bytes.</param>
    /// <param name="segmentLength">The maximum length of a segment (zstd's <c>k</c>), from the match length to 64 KB.</param>
    /// <exception cref="ArgumentException">The samples hold fewer bytes than a match, or a parameter is out of range.</exception>
    public static LZ4Dictionary Train(IEnumerable<ReadOnlyMemory<byte>> samples, int maxSize = MaxSize,
        int matchLength = 8, int segmentLength = 512)
        => Internal.FastCover.Train(samples, maxSize, matchLength, segmentLength);

    /// <summary>The dictionary content (at most 64 KB).</summary>
    public ReadOnlyMemory<byte> Content => _content;

    internal ReadOnlySpan<byte> Span => _content;

    private Internal.LZ4Fast.Digest? _fast;

    /// <summary>The dictionary digested for the fast levels (LZ4_loadDictSlow()), computed once.</summary>
    internal Internal.LZ4Fast.Digest Fast
    {
        get
        {
            Internal.LZ4Fast.Digest? digest = Volatile.Read(ref _fast);
            return digest ?? Interlocked.CompareExchange(ref _fast, new Internal.LZ4Fast.Digest(_content), null) ?? _fast!;
        }
    }
}
