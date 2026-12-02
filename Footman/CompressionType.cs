namespace Footman;

/// <summary>Block formats <see cref="Compressor"/> can write; the values are the magic of each block read as a little-endian integer.</summary>
public enum CompressionType : int
{
    /// <summary>Stored without compression.</summary>
    RAWW = 0x57574152,

    /// <summary>JDLZ: LZ77 with a 2064 byte window; fast to decompress.</summary>
    JDLZ = 0x5A4C444A,

    /// <summary>HUFF: Huffman codes with runs of repeated bytes.</summary>
    HUFF = 0x46465548,

    /// <summary>RFPK: EA RefPack, LZ77 with a 128 KB window. Only NFS Undercover reads it.</summary>
    RFPK = 0x4B504652,

    /// <summary>COMP (OldLZ): LZ77 with a 4 KB window, the format of NFS Hot Pursuit 2; the later games read it too.</summary>
    COMP = 0x504D4F43,

    /// <summary>The smallest of JDLZ, HUFF and RAWW, which every game reads.</summary>
    BEST = 0x54534542,
}
