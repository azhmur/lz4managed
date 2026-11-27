using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace LZ4Managed.Internal;

/// <summary>
/// XXH32 (xxhash.c), used by the LZ4 frame format : header checksum, block checksums, content checksum.
/// <see cref="Hash"/> hashes a whole buffer ; <see cref="State"/> hashes data received in pieces (XXH32_update()),
/// with the same result.
/// </summary>
internal static class XxHash32
{
    private const uint Prime1 = 0x9E3779B1U;
    private const uint Prime2 = 0x85EBCA77U;
    private const uint Prime3 = 0xC2B2AE3DU;
    private const uint Prime4 = 0x27D4EB2FU;
    private const uint Prime5 = 0x165667B1U;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Round(uint acc, uint input)
    {
        acc += input * Prime2;
        acc = BitOperations.RotateLeft(acc, 13);
        return acc * Prime1;
    }

    /// <summary>XXH32(data, length, seed)</summary>
    public static uint Hash(ReadOnlySpan<byte> data, uint seed = 0)
    {
        uint h32;
        int pos = 0;
        if (data.Length >= 16)
        {
            uint v1 = seed + Prime1 + Prime2;
            uint v2 = seed + Prime2;
            uint v3 = seed;
            uint v4 = seed - Prime1;
            pos = ConsumeStripes(data, ref v1, ref v2, ref v3, ref v4);
            h32 = Converge(v1, v2, v3, v4);
        }
        else
        {
            h32 = seed + Prime5;
        }

        return Avalanche(h32 + (uint)data.Length, data.Slice(pos));
    }

    /// <summary>Processes the 16-byte stripes of data : returns the number of bytes consumed.</summary>
    private static int ConsumeStripes(ReadOnlySpan<byte> data, ref uint v1, ref uint v2, ref uint v3, ref uint v4)
    {
        int pos = 0;
        int limit = data.Length - 16;
        while (pos <= limit)
        {
            v1 = Round(v1, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos)));
            v2 = Round(v2, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4)));
            v3 = Round(v3, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 8)));
            v4 = Round(v4, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 12)));
            pos += 16;
        }

        return pos;
    }

    private static uint Converge(uint v1, uint v2, uint v3, uint v4) =>
        BitOperations.RotateLeft(v1, 1) + BitOperations.RotateLeft(v2, 7)
        + BitOperations.RotateLeft(v3, 12) + BitOperations.RotateLeft(v4, 18);

    /// <summary>XXH32_finalize() of the remaining bytes (&lt; 16), then XXH32_avalanche().</summary>
    private static uint Avalanche(uint h32, ReadOnlySpan<byte> tail)
    {
        int pos = 0;
        while (tail.Length - pos >= 4)
        {
            h32 += BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(pos)) * Prime3;
            h32 = BitOperations.RotateLeft(h32, 17) * Prime4;
            pos += 4;
        }

        while (pos < tail.Length)
        {
            h32 += tail[pos] * Prime5;
            h32 = BitOperations.RotateLeft(h32, 11) * Prime1;
            pos++;
        }

        h32 ^= h32 >> 15;
        h32 *= Prime2;
        h32 ^= h32 >> 13;
        h32 *= Prime3;
        h32 ^= h32 >> 16;
        return h32;
    }

    /// <summary>XXH32_state_t : XXH32 of data received in pieces.</summary>
    internal struct State
    {
        private uint _v1;
        private uint _v2;
        private uint _v3;
        private uint _v4;
        private ulong _totalLength;
        private Stripe _buffer;   // pending bytes (< 16) of an incomplete stripe
        private int _bufferSize;

        [InlineArray(16)]
        private struct Stripe
        {
            private byte _element0;
        }

        /// <summary>XXH32_reset()</summary>
        public static State Create(uint seed = 0)
        {
            State s = default;
            s._v1 = seed + Prime1 + Prime2;
            s._v2 = seed + Prime2;
            s._v3 = seed;
            s._v4 = seed - Prime1;
            return s;
        }

        /// <summary>XXH32_update()</summary>
        public void Update(ReadOnlySpan<byte> data)
        {
            _totalLength += (ulong)data.Length;
            Span<byte> buffer = _buffer;
            if (_bufferSize > 0)
            {
                int toCopy = Math.Min(16 - _bufferSize, data.Length);
                data.Slice(0, toCopy).CopyTo(buffer.Slice(_bufferSize));
                _bufferSize += toCopy;
                data = data.Slice(toCopy);
                if (_bufferSize < 16)
                {
                    return;
                }

                ConsumeStripes(buffer, ref _v1, ref _v2, ref _v3, ref _v4);
                _bufferSize = 0;
            }

            int consumed = ConsumeStripes(data, ref _v1, ref _v2, ref _v3, ref _v4);
            data.Slice(consumed).CopyTo(buffer);
            _bufferSize = data.Length - consumed;
        }

        /// <summary>XXH32_digest() : the state remains usable.</summary>
        public readonly uint Digest()
        {
            uint h32 = _totalLength >= 16 ? Converge(_v1, _v2, _v3, _v4) : _v3 + Prime5;   // _v3 == seed until a stripe is consumed
            ReadOnlySpan<byte> buffer = _buffer;
            return Avalanche(h32 + (uint)_totalLength, buffer.Slice(0, _bufferSize));
        }
    }
}
