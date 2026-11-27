using System.Runtime.CompilerServices;
using static LZ4Managed.Internal.Mem;
using static System.Runtime.CompilerServices.Unsafe;

namespace LZ4Managed.Internal;

/// <summary>
/// Port of LZ4_decompress_safe() : LZ4_decompress_generic() instantiated with
/// decode_full_block, noDict, complete_input, and LZ4_FAST_DEC_LOOP / LZ4_WILDCOPY64 enabled (x64 / arm64 defaults).
/// Never reads beyond src + srcSize, nor writes beyond dst + dstCapacity, whatever the input.
/// Return values are the same as the native implementation : decoded size, or -1 (malformed input),
/// -2 (output buffer too small), -3 (offset outside of the decoded data).
/// </summary>
/// <remarks>
/// The C code compares pointers which can be far out of the buffers with malformed input (op + length, op - offset),
/// or before them with small buffers (iend - 16, oend - 32). Managed references must stay within their buffer,
/// so these tests compare lengths instead : iRem = iend - ip, oRem = oend - op. A match reference is only formed
/// once its offset is known to be valid.
/// </remarks>
internal static class LZ4Decoder
{
    private const nint RvlError = -1;

    private static ReadOnlySpan<byte> Inc32Table => [0, 1, 2, 1, 0, 4, 4, 4];
    private static ReadOnlySpan<sbyte> Dec64Table => [0, 0, 0, -1, -4, 1, 2, 3];

    /// <summary>
    /// read_variable_length() : reads at most <paramref name="available"/> bytes (iLimit - ip, may be negative).
    /// Advances ip. Returns the length, or RvlError.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nint ReadVariableLength(ref byte ip, nint available, out nint consumed)
    {
        nint length = 0;
        consumed = 0;
        if (available <= 0)
        {
            return RvlError;
        }

        nint s = Add(ref ip, consumed++);
        length += s;
        if (s != 255)
        {
            return length;
        }

        do
        {
            if (consumed >= available)
            {
                return RvlError;
            }

            s = Add(ref ip, consumed++);
            length += s;
        } while (s == 255);
        return length;   // <= 255 * available : can't overflow on 64-bit targets
    }

    /// <summary>LZ4_memcpy_using_offset_base() : can overwrite up to 12 bytes beyond dstEnd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MemcpyUsingOffsetBase(ref byte dstPtr, ref byte srcPtr, ref byte dstEnd, nint offset)
    {
        if (offset < 8)
        {
            Write32(ref dstPtr, 0);
            dstPtr = srcPtr;
            Add(ref dstPtr, 1) = Add(ref srcPtr, 1);
            Add(ref dstPtr, 2) = Add(ref srcPtr, 2);
            Add(ref dstPtr, 3) = Add(ref srcPtr, 3);
            srcPtr = ref Add(ref srcPtr, Inc32Table[(int)offset]);
            Write32(ref Add(ref dstPtr, 4), Read32(ref srcPtr));
            srcPtr = ref Subtract(ref srcPtr, Dec64Table[(int)offset]);
        }
        else
        {
            Copy8(ref dstPtr, ref srcPtr);
            srcPtr = ref Add(ref srcPtr, 8);
        }
        dstPtr = ref Add(ref dstPtr, 8);

        // srcPtr is now at least 8 bytes behind dstPtr
        Copy8(ref dstPtr, ref srcPtr);
        if (Diff(ref dstEnd, ref dstPtr) > 8)
        {
            WildCopy8(ref Add(ref dstPtr, 8), ref Add(ref srcPtr, 8), ref dstEnd);
        }
    }

    /// <summary>LZ4_memcpy_using_offset() : presumes dstEnd >= dstPtr + MINMATCH, and 12 writable bytes beyond dstEnd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MemcpyUsingOffset(ref byte dstPtr, ref byte srcPtr, ref byte dstEnd, nint offset)
    {
        ulong v;
        switch (offset)
        {
            case 1:
                v = 0x0101010101010101UL * srcPtr;
                break;
            case 2:
                v = 0x0001000100010001UL * Read16(ref srcPtr);
                break;
            case 4:
                v = 0x0000000100000001UL * Read32(ref srcPtr);
                break;
            default:
                MemcpyUsingOffsetBase(ref dstPtr, ref srcPtr, ref dstEnd, offset);
                return;
        }

        Write64(ref dstPtr, v);
        dstPtr = ref Add(ref dstPtr, 8);
        while (Lt(ref dstPtr, ref dstEnd))
        {
            Write64(ref dstPtr, v);
            dstPtr = ref Add(ref dstPtr, 8);
        }
    }

    /// <summary>
    /// LZ4_copyMatchExact() : writes nothing beyond op+length. Invalid offset 0 clears the segment.
    /// Returns the number of bytes written (== length).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CopyMatchExact(ref byte op, ref byte match, nint length)
    {
        if (AreSame(ref match, ref op))
        {
            InitBlockUnaligned(ref op, 0, (uint)length);
            return;
        }
        nint distance = Diff(ref op, ref match);
        while (length > distance)
        {
            nint available = Diff(ref op, ref match);
            CopyBlockUnaligned(ref op, ref match, (uint)available);
            op = ref Add(ref op, available);
            length -= available;
            if (available >= 2048)
            {
                match = ref Add(ref match, available);
            }

            distance = Diff(ref op, ref match);
        }
        CopyBlockUnaligned(ref op, ref match, (uint)length);
    }

    /// <summary>LZ4_decompress_safe() : src may be a null reference (returns -1).</summary>
    public static int DecompressSafe(ref byte src, ref byte dst, int srcSize, int outputSize)
    {
        if (IsNullRef(ref src) || (outputSize < 0))
        {
            return -1;
        }

        // Special cases
        if (outputSize == 0)
        {
            // Empty output buffer
            if ((srcSize == 1) && (src == 0))
            {
                return 0;   // empty block
            }

            return (srcSize > 1) ? -2 : -1;
        }
        if (srcSize <= 0)
        {
            return -1;
        }

        ref byte ip = ref src;
        ref byte iend = ref Add(ref src, srcSize);

        ref byte op = ref dst;
        ref byte oend = ref Add(ref dst, outputSize);
        ref byte lowPrefix = ref dst;

        ref byte match = ref dst;   // placeholder (a parameter-derived ref : same ref-safe scope)
        nint offset;
        nint ml;
        uint token;
        nint ll;
        nint addl;
        nint consumed;

        if (outputSize < FASTLOOP_SAFE_DISTANCE)
        {
            goto _safe_decode;
        }

        // Fast loop : decode sequences as long as output < oend-FASTLOOP_SAFE_DISTANCE,
        // and input is not too close to iend.
        while (true)
        {
            token = ip;
            ip = ref Add(ref ip, 1);
            ll = (nint)(token >> ML_BITS);

            // too close to input end : the safe loop restarts this sequence
            if (Diff(ref iend, ref ip) < 16 + 1)
            {
                ip = ref Subtract(ref ip, 1);
                break;
            }

            // decode literal length
            if (ll == RUN_MASK)
            {
                ref byte tokenPos = ref Subtract(ref ip, 1);
                addl = ReadVariableLength(ref ip, Diff(ref iend, ref ip) - (nint)RUN_MASK, out consumed);
                if (addl == RvlError)
                {
                    goto _output_error;
                }

                ip = ref Add(ref ip, consumed);
                ll += addl;

                // copy literals, unless too close to the end for a wild copy (cpy > oend-64 || ip+ll > iend-64)
                if ((ll > Diff(ref oend, ref op) - 64) || (ll > Diff(ref iend, ref ip) - 64))
                {
                    ip = ref tokenPos;
                    break;
                }
                WildCopy64(ref op, ref ip, ref Add(ref op, ll));
                ip = ref Add(ref ip, ll);
                op = ref Add(ref op, ll);
            }
            else
            {
                Copy16(ref op, ref ip);
                ip = ref Add(ref ip, ll);
                op = ref Add(ref op, ll);
            }

            // get offset
            offset = Read16(ref ip);
            ip = ref Add(ref ip, 2);

            // get matchlength
            ml = (nint)(token & ML_MASK);

            if (ml == ML_MASK)
            {
                addl = ReadVariableLength(ref ip, Diff(ref iend, ref ip) - (1 + LASTLITERALS), out consumed);
                if (addl == RvlError)
                {
                    goto _output_error;
                }

                ip = ref Add(ref ip, consumed);
                ml += addl;
            }
            ml += MINMATCH;

            // op + ml >= oend - FASTLOOP_SAFE_DISTANCE
            if (ml >= Diff(ref oend, ref op) - FASTLOOP_SAFE_DISTANCE)
            {
                goto _safe_match_copy;
            }

            // match length from token only (<= 18), no overlap, within prefix : copy 18 bytes
            if (((token & ML_MASK) != ML_MASK) && (offset >= 8) && (offset <= Diff(ref op, ref lowPrefix)))
            {
                match = ref Subtract(ref op, offset);
                Copy8(ref op, ref match);
                Copy8(ref Add(ref op, 8), ref Add(ref match, 8));
                Write16(ref Add(ref op, 16), Read16(ref Add(ref match, 16)));
                op = ref Add(ref op, ml);
                continue;
            }

            // checkOffset : match + dictSize(0) < lowPrefix
            if (offset > Diff(ref op, ref lowPrefix))
            {
                goto _offset_error;
            }

            match = ref Subtract(ref op, offset);

            // copy match within block
            {
                ref byte cpy = ref Add(ref op, ml);
                if (offset < 16)
                {
                    MemcpyUsingOffset(ref op, ref match, ref cpy, offset);
                }
                else if (offset >= 64)
                {
                    WildCopy64(ref op, ref match, ref cpy);
                }
                else
                {
                    WildCopy32(ref op, ref match, ref cpy);
                }
                op = ref cpy;   // wildcopy correction
            }
        }

    _safe_decode:
        // Safe loop : decode remaining sequences, without writing beyond oend nor reading beyond iend.
        token = ip;
        ip = ref Add(ref ip, 1);
        ll = (nint)(token >> ML_BITS);

        // shortcut : ip < shortiend (iend - 16) && op <= shortoend (oend - 32)
        if ((ll != RUN_MASK) && ((Diff(ref iend, ref ip) > 14 + 2) & (Diff(ref oend, ref op) >= 14 + 18)))
        {
            // Copy the literals
            Copy16(ref op, ref ip);
            op = ref Add(ref op, ll);
            ip = ref Add(ref ip, ll);

            offset = Read16(ref ip);
            ip = ref Add(ref ip, 2);
            ml = (nint)(token & ML_MASK);

            // Do not deal with overlapping matches.
            if ((ml != ML_MASK) && (offset >= 8) && (offset <= Diff(ref op, ref lowPrefix)))
            {
                match = ref Subtract(ref op, offset);
                Copy8(ref op, ref match);
                Copy8(ref Add(ref op, 8), ref Add(ref match, 8));
                Write16(ref Add(ref op, 16), Read16(ref Add(ref match, 16)));
                op = ref Add(ref op, ml + MINMATCH);
                goto _safe_decode;
            }
            // The second stage didn't work out, but the info is ready for the match copy below.
        }
        else
        {
            // decode literal length
            if (ll == RUN_MASK)
            {
                addl = ReadVariableLength(ref ip, Diff(ref iend, ref ip) - (nint)RUN_MASK, out consumed);
                if (addl == RvlError)
                {
                    goto _output_error;
                }

                ip = ref Add(ref ip, consumed);
                ll += addl;
            }

            // copy literals : (cpy > oend-MFLIMIT) || (ip+ll > iend-(2+1+LASTLITERALS))
            nint iRem = Diff(ref iend, ref ip);
            nint oRem = Diff(ref oend, ref op);
            if ((ll > oRem - MFLIMIT) || (ll > iRem - (2 + 1 + LASTLITERALS)))
            {
                // close to input or output end : these must be the last literals of the block
                if ((ll != iRem) || (ll > oRem))
                {
                    if ((ll <= iRem) && (ll > oRem - MFLIMIT))
                    {
                        goto _dst_too_small;   // output full, input left
                    }

                    goto _output_error;
                }
                Move(ref op, ref ip, ll);   // memmove : supports in-place decompression
                op = ref Add(ref op, ll);
                goto _end;
            }
            WildCopy8(ref op, ref ip, ref Add(ref op, ll));   // can overwrite up to 8 bytes beyond cpy
            ip = ref Add(ref ip, ll);
            op = ref Add(ref op, ll);

            // get offset
            offset = Read16(ref ip);
            ip = ref Add(ref ip, 2);

            // get matchlength
            ml = (nint)(token & ML_MASK);
        }

        // literals copied, offset decoded, ml == match length token
        if (ml == ML_MASK)
        {
            addl = ReadVariableLength(ref ip, Diff(ref iend, ref ip) - (1 + LASTLITERALS), out consumed);
            if (addl == RvlError)
            {
                goto _output_error;
            }

            ip = ref Add(ref ip, consumed);
            ml += addl;
        }
        ml += MINMATCH;

    _safe_match_copy:
        // literals copied, match fully decoded (ml includes MINMATCH), offset not validated yet
        if (offset > Diff(ref op, ref lowPrefix))
        {
            goto _offset_error;   // Error : offset outside buffers
        }

        match = ref Subtract(ref op, offset);

        {
            nint oRem = Diff(ref oend, ref op);

            // end of block : the last LASTLITERALS bytes must be literals
            if (ml > oRem - LASTLITERALS)
            {
                goto _dst_too_small;
            }

            // close to block end : no wild copy
            if (ml > oRem - MATCH_SAFEGUARD_DISTANCE)
            {
                CopyMatchExact(ref op, ref match, ml);
                op = ref Add(ref op, ml);
                goto _safe_decode;
            }
        }

        // copy match within block
        {
            ref byte cpy = ref Add(ref op, ml);
            MemcpyUsingOffsetBase(ref op, ref match, ref cpy, offset);
            op = ref cpy;   // wildcopy correction
        }
        goto _safe_decode;

    _end:
        return (int)Diff(ref op, ref dst);

    _output_error:
        return -1;
    _dst_too_small:
        return -2;
    _offset_error:
        return -3;
    }
}
