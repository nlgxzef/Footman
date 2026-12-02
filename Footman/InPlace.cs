using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Footman;

/// <summary>
/// Files compressed in place, as NFS World's <c>GlobalC.lzc</c> and the track sections: a 16 byte file header (0x66113388,
/// uncompressed size, compressed size, 0), then blocks of a 24 byte header (0x55441122, uncompressed size, compressed size
/// with the header, position in the output, position among the blocks, 0) and a compressed block. The games write block 1
/// to the last block first and block 0 last, so a file can be decompressed over itself.
/// </summary>
public static class InPlace
{
    /// <summary>The first word of a file compressed in place.</summary>
    public const uint FileMagic = 0x66113388;

    /// <summary>The first word of each block of a file compressed in place.</summary>
    public const uint BlockMagic = 0x55441122;

    /// <summary>Size of the file header.</summary>
    public const int FileHeaderSize = 16;

    /// <summary>Size of a block header.</summary>
    public const int BlockHeaderSize = 24;

    /// <summary>The uncompressed size of the blocks the games write, 32 KB.</summary>
    public const int DefaultBlockSize = 0x8000;

    /// <summary>True if a file compressed in place starts at <paramref name="offset"/>.</summary>
    public static bool IsInPlace(byte[] data, int offset = 0) =>
        data != null && offset >= 0 && offset <= data.Length - FileHeaderSize &&
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset)) == FileMagic;

    /// <summary>Decompresses the file compressed in place starting at <paramref name="offset"/>; returns null on failure.</summary>
    public static byte[] Decompress(byte[] data, int offset = 0) =>
        Decompress(data, offset, data?.Length ?? 0, data == null ? null : new DecompressionBudget(data.Length));

    /// <summary>
    /// Decompresses the file compressed in place starting at <paramref name="offset"/>, which has to end before
    /// <paramref name="limit"/>; the output is taken from <paramref name="budget"/> (when there is one). Returns null on failure.
    /// </summary>
    public static byte[] Decompress(byte[] data, int offset, int limit, DecompressionBudget budget)
    {
        if (data == null || limit > data.Length || !IsInPlace(data, offset) || offset > limit - FileHeaderSize)
            return null;

        var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
        var blocksSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 8));
        var start = offset + FileHeaderSize;
        if (size < 0 || blocksSize < 0 || (long)start + blocksSize > limit)
            return null;

        return DecompressBlocks(data, start, start + blocksSize, size, budget);
    }

    /// <summary>
    /// Decompresses the blocks from <paramref name="offset"/> to <paramref name="end"/> into <paramref name="size"/> bytes, as
    /// a file compressed in place holds them after its header; returns null on failure.
    /// </summary>
    public static byte[] DecompressBlocks(byte[] data, int offset, int end, int size, DecompressionBudget budget)
    {
        if (data == null || offset < 0 || end > data.Length || offset > end || size < 0 || (budget != null && !budget.TryTake(size)))
            return null;

        try
        {
            var output = new byte[size];
            var pos = offset;
            while (pos < end)
            {
                if (pos > end - BlockHeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos)) != BlockMagic)
                    return null;

                var blockSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 4));
                var stored = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 8));
                var at = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 12));
                if (blockSize < 0 || stored < BlockHeaderSize || stored > end - pos || at < 0 || at > size - blockSize)
                    return null;

                var payload = pos + BlockHeaderSize;
                var payloadEnd = pos + stored;
                if (Decompressor.IsCompressed(data, payload))
                {
                    var block = Decompressor.Decompress(data, payload, payloadEnd, null);
                    if (block == null || block.Length != blockSize)
                        return null;
                    block.CopyTo(output, at);
                }
                else
                {
                    if (blockSize > payloadEnd - payload)
                        return null;
                    data.AsSpan(payload, blockSize).CopyTo(output.AsSpan(at));
                }

                pos = payloadEnd;
            }

            return output;
        }
        catch (Exception ex) when (ReadFailure.Is(ex))
        {
            return null;
        }
    }

    /// <summary>Compresses <paramref name="data"/> into a file compressed in place, in blocks of the given format.</summary>
    public static byte[] Compress(byte[] data, CompressionType type = CompressionType.JDLZ, int blockSize = DefaultBlockSize)
    {
        if (data == null)
            throw new ArgumentNullException(nameof(data));
        return Compress(data.AsSpan(), type, blockSize);
    }

    /// <summary>
    /// Compresses <paramref name="data"/> into a file compressed in place: blocks of <paramref name="blockSize"/> bytes in the
    /// given format (JDLZ, as the games write them, by default), written in the games' order.
    /// </summary>
    public static byte[] Compress(ReadOnlySpan<byte> data, CompressionType type = CompressionType.JDLZ, int blockSize = DefaultBlockSize)
    {
        if (blockSize <= 0 || blockSize > Limits.MaxBlockSize)
            throw new ArgumentOutOfRangeException(nameof(blockSize), blockSize, $"Blocks hold 1 to {Limits.MaxBlockSize} bytes.");

        var blocks = new List<byte[]>();
        for (var at = 0; at < data.Length; at += blockSize)
            blocks.Add(Compressor.Compress(data.Slice(at, Math.Min(blockSize, data.Length - at)), type));

        // block 1 to the last one, then block 0
        var order = new List<int>(blocks.Count);
        for (var i = 1; i < blocks.Count; i++)
            order.Add(i);
        if (blocks.Count > 0)
            order.Add(0);

        long blocksSize = 0;
        foreach (var block in blocks)
            blocksSize += BlockHeaderSize + Padded(block.Length);
        if (FileHeaderSize + blocksSize > int.MaxValue)
            throw new ArgumentException("The compressed file would be over 2 GB.", nameof(data));

        var output = new byte[FileHeaderSize + blocksSize];
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0), FileMagic);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), (int)blocksSize);

        var pos = FileHeaderSize;
        foreach (var i in order)
        {
            var block = blocks[i];
            var stored = BlockHeaderSize + Padded(block.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(pos), BlockMagic);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(pos + 4), Math.Min(blockSize, data.Length - i * blockSize));
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(pos + 8), stored);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(pos + 12), i * blockSize);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(pos + 16), pos - FileHeaderSize);
            block.CopyTo(output, pos + BlockHeaderSize);
            pos += stored;
        }

        return output;
    }

    // the blocks are padded to 4 bytes
    private static int Padded(int length) => (length + 3) & ~3;
}
