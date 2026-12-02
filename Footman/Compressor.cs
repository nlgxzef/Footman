using System;
using System.Buffers.Binary;

namespace Footman;

/// <summary>
/// Writes compressed blocks (a 16 byte header and the payload) that the games and <see cref="Decompressor"/> read.
/// The headers are little-endian on every platform; the console versions of the games store them the same way.
/// </summary>
public static class Compressor
{
    /// <summary>Compresses <paramref name="data"/> into one block of the given format.</summary>
    public static byte[] Compress(byte[] data, CompressionType type = CompressionType.BEST)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        return Compress(data.AsSpan(), type);
    }

    /// <summary>Compresses <paramref name="count"/> bytes of <paramref name="data"/> from <paramref name="offset"/> into one block.</summary>
    public static byte[] Compress(byte[] data, int offset, int count, CompressionType type = CompressionType.BEST)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        return Compress(data.AsSpan(offset, count), type);
    }

    /// <summary>Compresses <paramref name="data"/> into one block of the given format.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> data, CompressionType type = CompressionType.BEST)
    {
        if (data.Length > Limits.MaxBlockSize)
            throw new ArgumentException($"Blocks hold at most {Limits.MaxBlockSize} bytes.", nameof(data));

        switch (type)
        {
            case CompressionType.RAWW: return Raww.Encode(data);
            case CompressionType.JDLZ: return Jdlz.Encode(data);
            case CompressionType.HUFF: return Huff.Encode(data);
            case CompressionType.RFPK: return RefPack.Encode(data);
            case CompressionType.COMP: return Comp.Encode(data);
            case CompressionType.BEST:
                // like the games' LZCompress, a block that does not get smaller is stored
                var jdlz = Jdlz.Encode(data);
                var huff = Huff.Encode(data);
                var best = huff.Length < jdlz.Length ? huff : jdlz;
                return best.Length < data.Length + LzHeader.Size ? best : Raww.Encode(data);
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown compression type.");
        }
    }

    /// <summary>Writes a block header; <paramref name="compressedSize"/> is stored as the format counts it.</summary>
    internal static void WriteHeader(byte[] block, uint magic, byte version, int uncompressedSize, int compressedSize)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0), magic);
        block[4] = version;
        block[5] = LzHeader.Size;
        block[6] = 0;
        block[7] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(8), uncompressedSize);
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(12), compressedSize);
    }
}
