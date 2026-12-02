using System;

namespace Footman;

/// <summary>
/// COMP (OldLZ): a 16 bit flag word per 16 items, the first item in the lowest bit; a set bit is a copy (12 bit distance in
/// the high nibble of its first byte and all of its second, length 3..18 in the low nibble of the first), a clear bit a
/// literal. Flag 1 in the header marks a stored block. The games' decoders (OldLZDecompress) read until the end of the
/// payload, taking all 16 items of a flag word unless it is in the last 32 bytes.
/// </summary>
internal static class Comp
{
    private const int MinMatch = 3;
    private const int MaxMatch = 18;
    private const int MaxDistance = 4095;

    private const int HashBits = 15;
    private const int ChainDepth = 256; // candidates looked at; 1024 gains 0.3% and takes twice as long
    private const int Window = 4096; // the size of the chain ring, above MaxDistance
    private const int Segment = 1 << 16; // positions parsed at a time, to keep the parser's memory small

    // bits each item costs: a flag bit and one or two bytes
    private const int LiteralCost = 9;
    private const int CopyCost = 17;

    public static byte[] Decode(byte[] d, int pos, int end, int outSize)
    {
        var o = new byte[outSize];
        var op = 0;
        uint flags = 1;

        while (op < outSize)
        {
            if (flags == 1)
            {
                if (pos + 1 >= end)
                    return null;
                flags = (uint)(d[pos] | (d[pos + 1] << 8)) | 0x10000u;
                pos += 2;
            }

            if ((flags & 1) == 1)
            {
                if (pos + 1 >= end)
                    return null;

                int c0 = d[pos], c1 = d[pos + 1];
                pos += 2;

                var back = op - (c1 | ((c0 & 0xF0) << 4));
                if (back < 0)
                    return null;

                // a distance of zero reads the (still zeroed) bytes about to be written, like the original decoder
                for (var i = 0; i < (c0 & 0x0F) + 3 && op < outSize; i++)
                    o[op++] = o[back++];
            }
            else
            {
                if (pos >= end)
                    return null;
                o[op++] = d[pos++];
            }

            flags >>= 1;
        }

        return o;
    }

    /// <summary>
    /// Compresses into a COMP block, as NFS Hot Pursuit 2's LZCompress writes it: version 1, the header counted in the
    /// compressed size, no flag word without items after it, and the unused bits of the last flag word set. The game's encoder
    /// takes the first copy its hash finds; this one finds the longest copy at every position in a hash chain and picks the
    /// cheapest literals and copies over each 64 KB (an optimal parse). A block that does not get smaller is stored, flag 1.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> src)
    {
        var n = src.Length;
        var o = new byte[LzHeader.Size + n + (n + 15) / 16 * 2 + 2];
        var op = LzHeader.Size;
        var flagPos = -1;
        var flags = 0;
        var count = 0;

        var finder = new MatchFinder(src);
        var length = new byte[Math.Min(n, Segment) + 1];
        var distance = new ushort[length.Length];
        var cost = new int[length.Length];
        var step = new byte[length.Length];
        for (var start = 0; start < n; start += Segment)
        {
            var size = Math.Min(Segment, n - start);
            for (var j = 0; j < size; j++)
            {
                var (l, d) = finder.Find(start + j, size - j);
                length[j] = (byte)l;
                distance[j] = (ushort)d;
            }

            // the cheapest way to the end of the segment from each position; any copy shorter than the longest one there is
            // also a copy, so the longest one is enough
            cost[size] = 0;
            for (var j = size - 1; j >= 0; j--)
            {
                cost[j] = cost[j + 1] + LiteralCost;
                step[j] = 1;
                for (var l = MinMatch; l <= length[j]; l++)
                {
                    var c = cost[j + l] + CopyCost;
                    if (c < cost[j] || (c == cost[j] && step[j] == 1))
                    {
                        cost[j] = c;
                        step[j] = (byte)l;
                    }
                }
            }

            for (var j = 0; j < size; j += step[j])
            {
                if (count == 0)
                {
                    flagPos = op;
                    op += 2;
                }

                if (step[j] == 1)
                {
                    o[op++] = src[start + j];
                }
                else
                {
                    flags |= 1 << count;
                    var d = distance[j];
                    o[op++] = (byte)(((d >> 4) & 0xF0) | (step[j] - MinMatch));
                    o[op++] = (byte)d;
                }

                if (++count == 16)
                {
                    o[flagPos] = (byte)flags;
                    o[flagPos + 1] = (byte)(flags >> 8);
                    flags = count = 0;
                }
            }
        }

        if (count > 0)
        {
            flags |= 0xFFFF << count;
            o[flagPos] = (byte)flags;
            o[flagPos + 1] = (byte)(flags >> 8);
        }

        if (op >= LzHeader.Size + n)
        {
            var stored = new byte[LzHeader.Size + n];
            Compressor.WriteHeader(stored, (uint)CompressionType.COMP, 1, n, stored.Length);
            stored[6] = 1;
            src.CopyTo(stored.AsSpan(LzHeader.Size));
            return stored;
        }

        Compressor.WriteHeader(o, (uint)CompressionType.COMP, 1, n, op);
        Array.Resize(ref o, op);
        return o;
    }

    private ref struct MatchFinder
    {
        private readonly ReadOnlySpan<byte> _src;
        private readonly int[] _head;
        private readonly int[] _chain;
        private int _inserted;

        public MatchFinder(ReadOnlySpan<byte> src)
        {
            _src = src;
            _head = new int[1 << HashBits];
            _head.AsSpan().Fill(-1);
            _chain = new int[Window];
            _inserted = 0;
        }

        // the longest copy (of at most max bytes) for the bytes at i, the nearest one of that length; positions before i are
        // added to the chain first
        public (int Length, int Distance) Find(int i, int max)
        {
            var src = _src;
            var n = src.Length;
            for (; _inserted < i; _inserted++)
            {
                if (_inserted + MinMatch <= n)
                {
                    var h = Hash(src, _inserted);
                    _chain[_inserted & (Window - 1)] = _head[h];
                    _head[h] = _inserted;
                }
            }

            max = Math.Min(max, MaxMatch);
            if (max < MinMatch || i + MinMatch > n)
                return (0, 0);

            var length = 0;
            var distance = 0;
            var candidate = _head[Hash(src, i)];
            for (var depth = 0; candidate >= 0 && depth < ChainDepth; depth++)
            {
                var back = i - candidate;
                if (back > MaxDistance)
                    break;

                if (src[candidate + length] == src[i + length])
                {
                    var l = Jdlz.MatchLength(src, candidate, i, max);
                    if (l > length)
                    {
                        length = l;
                        distance = back;
                        if (l >= max)
                            break;
                    }
                }

                candidate = _chain[candidate & (Window - 1)];
            }

            return length >= MinMatch ? (length, distance) : (0, 0);
        }
    }

    private static int Hash(ReadOnlySpan<byte> s, int i) => (int)((uint)((s[i] << 16) | (s[i + 1] << 8) | s[i + 2]) * 2654435761u >> (32 - HashBits));
}
