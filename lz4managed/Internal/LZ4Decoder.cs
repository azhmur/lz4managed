using System.Runtime.CompilerServices;
using static LZ4Managed.Internal.Mem;

namespace LZ4Managed.Internal;

/// <summary>
/// Port of LZ4_decompress_safe() : LZ4_decompress_generic() instantiated with
/// decode_full_block, noDict, complete_input, and LZ4_FAST_DEC_LOOP / LZ4_WILDCOPY64 enabled (x64 / arm64 defaults).
/// Never reads beyond src + srcSize, nor writes beyond dst + dstCapacity, whatever the input.
/// Return values are the same as the native implementation : decoded size, or -1 (malformed input),
/// -2 (output buffer too small), -3 (offset outside of the decoded data).
/// </summary>
internal static unsafe class LZ4Decoder
{
    private static nuint RvlError => nuint.MaxValue;

    private static ReadOnlySpan<byte> Inc32Table => [0, 1, 2, 1, 0, 4, 4, 4];
    private static ReadOnlySpan<sbyte> Dec64Table => [0, 0, 0, -1, -4, 1, 2, 3];

    /// <summary>read_variable_length() : reads are forbidden from ilimit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint ReadVariableLength(ref byte* ip, byte* ilimit)
    {
        nuint s, length = 0;
        if (ip >= ilimit) return RvlError;
        s = *ip++;
        length += s;
        if (s != 255) return length;
        do
        {
            if (ip >= ilimit) return RvlError;
            s = *ip++;
            length += s;
            if ((sizeof(nuint) < 8) && (length > nuint.MaxValue / 2)) return RvlError;
        } while (s == 255);
        return length;
    }

    /// <summary>LZ4_memcpy_using_offset_base() : can overwrite up to 12 bytes beyond dstEnd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MemcpyUsingOffsetBase(byte* dstPtr, byte* srcPtr, byte* dstEnd, nuint offset)
    {
        if (offset < 8)
        {
            Write32(dstPtr, 0);
            dstPtr[0] = srcPtr[0];
            dstPtr[1] = srcPtr[1];
            dstPtr[2] = srcPtr[2];
            dstPtr[3] = srcPtr[3];
            srcPtr += Inc32Table[(int)offset];
            Write32(dstPtr + 4, Read32(srcPtr));
            srcPtr -= Dec64Table[(int)offset];
        }
        else
        {
            Copy8(dstPtr, srcPtr);
            srcPtr += 8;
        }
        dstPtr += 8;

        // srcPtr is now at least 8 bytes behind dstPtr
        Copy8(dstPtr, srcPtr);
        if (dstEnd > dstPtr + 8) WildCopy8(dstPtr + 8, srcPtr + 8, dstEnd);
    }

    /// <summary>LZ4_memcpy_using_offset() : presumes dstEnd >= dstPtr + MINMATCH, and 12 writable bytes beyond dstEnd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MemcpyUsingOffset(byte* dstPtr, byte* srcPtr, byte* dstEnd, nuint offset)
    {
        ulong v;
        switch (offset)
        {
            case 1:
                v = 0x0101010101010101UL * *srcPtr;
                break;
            case 2:
                v = 0x0001000100010001UL * Read16(srcPtr);
                break;
            case 4:
                v = 0x0000000100000001UL * Read32(srcPtr);
                break;
            default:
                MemcpyUsingOffsetBase(dstPtr, srcPtr, dstEnd, offset);
                return;
        }

        Write64(dstPtr, v);
        dstPtr += 8;
        while (dstPtr < dstEnd)
        {
            Write64(dstPtr, v);
            dstPtr += 8;
        }
    }

    /// <summary>LZ4_copyMatchExact() : writes nothing beyond op+length. Invalid offset 0 clears the segment.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte* CopyMatchExact(byte* op, byte* match, nuint length)
    {
        if (match == op)
        {
            new Span<byte>(op, checked((int)length)).Clear();
            return op + length;
        }
        while (length > (nuint)(op - match))
        {
            nuint available = (nuint)(op - match);
            Buffer.MemoryCopy(match, op, available, available);
            op += available;
            length -= available;
            if (available >= 2048) match += available;
        }
        Buffer.MemoryCopy(match, op, length, length);
        return op + length;
    }

    public static int DecompressSafe(byte* src, byte* dst, int srcSize, int outputSize)
    {
        if ((src == null) || (outputSize < 0)) return -1;

        byte* ip = src;
        byte* iend = ip + srcSize;

        byte* op = dst;
        byte* oend = op + outputSize;
        byte* lowPrefix = dst;

        // Set up the "end" pointers for the shortcut.
        byte* shortiend = iend - 14 /*maxLL*/ - 2 /*offset*/;
        byte* shortoend = oend - 14 /*maxLL*/ - 18 /*maxML*/;

        byte* match;
        nuint offset;
        nuint ml;
        uint token;
        nuint ll;
        byte* cpy;

        // Special cases
        if (outputSize == 0)
        {
            // Empty output buffer
            if ((srcSize == 1) && (*ip == 0)) return 0;   // empty block
            return (srcSize > 1) ? -2 : -1;
        }
        if (srcSize <= 0) return -1;

        if ((oend - op) < FASTLOOP_SAFE_DISTANCE) goto _safe_decode;

        // Fast loop : decode sequences as long as output < oend-FASTLOOP_SAFE_DISTANCE,
        // and input is not too close to iend.
        while (true)
        {
            token = *ip++;
            ll = token >> ML_BITS;

            // too close to input end : the safe loop restarts this sequence
            if (ip > iend - (16 + 1)) { ip--; break; }

            // decode literal length
            if (ll == RUN_MASK)
            {
                byte* tokenPos = ip - 1;
                nuint addl = ReadVariableLength(ref ip, iend - RUN_MASK);
                if (addl == RvlError) goto _output_error;
                ll += addl;
                if ((nuint)op + ll < (nuint)op) goto _output_error;   // overflow detection
                if ((nuint)ip + ll < (nuint)ip) goto _output_error;   // overflow detection

                cpy = op + ll;
                if ((cpy > oend - 64) || (ip + ll > iend - 64)) { ip = tokenPos; break; }
                WildCopy64(op, ip, cpy);
                ip += ll; op = cpy;
            }
            else
            {
                Copy16(op, ip);
                ip += ll; op += ll;
            }

            // get offset
            offset = Read16(ip); ip += 2;
            match = op - offset;

            // get matchlength
            ml = token & ML_MASK;

            if (ml == ML_MASK)
            {
                nuint addl = ReadVariableLength(ref ip, iend - (1 + LASTLITERALS));
                if (addl == RvlError) goto _output_error;
                ml += addl;
                if ((nuint)op + ml + MINMATCH < (nuint)op) goto _output_error;   // overflow detection
            }
            ml += MINMATCH;

            if (op + ml >= oend - FASTLOOP_SAFE_DISTANCE) goto _safe_match_copy;

            // match length from token only (<= 18), no overlap, within prefix : copy 18 bytes
            if (((token & ML_MASK) != ML_MASK) && (offset >= 8) && (match >= lowPrefix))
            {
                Copy8(op, match);
                Copy8(op + 8, match + 8);
                Write16(op + 16, Read16(match + 16));
                op += ml;
                continue;
            }

            if (match < lowPrefix) goto _offset_error;   // checkOffset : match + dictSize(0) < lowPrefix

            // copy match within block
            cpy = op + ml;
            if (offset < 16)
            {
                MemcpyUsingOffset(op, match, cpy, offset);
            }
            else if (offset >= 64)
            {
                WildCopy64(op, match, cpy);
            }
            else
            {
                WildCopy32(op, match, cpy);
            }
            op = cpy;   // wildcopy correction
        }

    _safe_decode:
        // Safe loop : decode remaining sequences, without writing beyond oend nor reading beyond iend.
        token = *ip++;
        ll = token >> ML_BITS;

        if ((ll != RUN_MASK) && ((ip < shortiend) & (op <= shortoend)))
        {
            // Copy the literals
            Copy16(op, ip);
            op += ll; ip += ll;

            offset = Read16(ip); ip += 2;
            match = op - offset;
            ml = token & ML_MASK;

            // Do not deal with overlapping matches.
            if ((ml != ML_MASK) && (offset >= 8) && (match >= lowPrefix))
            {
                Copy8(op, match);
                Copy8(op + 8, match + 8);
                Write16(op + 16, Read16(match + 16));
                op += ml + MINMATCH;
                goto _safe_decode;
            }
            // The second stage didn't work out, but the info is ready for the match copy below.
        }
        else
        {
            // decode literal length
            if (ll == RUN_MASK)
            {
                nuint addl = ReadVariableLength(ref ip, iend - RUN_MASK);
                if (addl == RvlError) goto _output_error;
                ll += addl;
                if ((nuint)op + ll < (nuint)op) goto _output_error;
                if ((nuint)ip + ll < (nuint)ip) goto _output_error;
            }

            // copy literals
            cpy = op + ll;
            if ((cpy > oend - MFLIMIT) || (ip + ll > iend - (2 + 1 + LASTLITERALS)))
            {
                // close to input or output end : these must be the last literals of the block
                if ((ip + ll != iend) || (cpy > oend))
                {
                    if ((ip + ll <= iend) && (cpy > oend - MFLIMIT)) goto _dst_too_small;   // output full, input left
                    goto _output_error;
                }
                Buffer.MemoryCopy(ip, op, ll, ll);   // memmove semantics
                ip += ll;
                op += ll;
                goto _end;
            }
            WildCopy8(op, ip, cpy);   // can overwrite up to 8 bytes beyond cpy
            ip += ll; op = cpy;

            // get offset
            offset = Read16(ip); ip += 2;
            match = op - offset;

            // get matchlength
            ml = token & ML_MASK;
        }

        // literals copied, offset decoded, ml == match length token
        if (ml == ML_MASK)
        {
            nuint addl = ReadVariableLength(ref ip, iend - (1 + LASTLITERALS));
            if (addl == RvlError) goto _output_error;
            ml += addl;
            if ((nuint)op + ml + MINMATCH < (nuint)op) goto _output_error;
        }
        ml += MINMATCH;

    _safe_match_copy:
        // literals copied, match fully decoded (ml includes MINMATCH), offset not validated yet
        if (match < lowPrefix) goto _offset_error;   // Error : offset outside buffers

        // end of block : the last LASTLITERALS bytes must be literals
        if (op + ml > oend - LASTLITERALS) goto _dst_too_small;

        // close to block end : no wild copy
        if (op + ml > oend - MATCH_SAFEGUARD_DISTANCE)
        {
            op = CopyMatchExact(op, match, ml);
            goto _safe_decode;
        }

        // copy match within block
        cpy = op + ml;
        MemcpyUsingOffsetBase(op, match, cpy, offset);
        op = cpy;   // wildcopy correction
        goto _safe_decode;

    _end:
        return (int)(op - dst);

    _output_error:
        return -1;
    _dst_too_small:
        return -2;
    _offset_error:
        return -3;
    }
}
