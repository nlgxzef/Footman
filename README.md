# Footman

Footman compresses and decompresses the data blocks of the Black Box Need for Speed games. It is a managed C# library
with no native code, so the same DLL works in 32-bit and 64-bit programs. It replaces LZCompressLib in
[Binarius](https://github.com/nlgxzef/Binarius) and [Darius](https://github.com/nlgxzef/Darius), and is used by
FEngTextures.

By 379Felipe & nlgxzef.

## Formats

| Magic | Format | Decompress | Compress |
|---|---|---|---|
| `JDLZ` | LZ77 with a 2064 byte window and two flag streams | Yes | Yes |
| `HUFF` | EA's Huffman codec, with runs of repeated bytes | Yes | Yes |
| `RAWW` | Stored, no compression | Yes | Yes |
| `COMP` | The older LZ format (OldLZ) of Hot Pursuit 2, with a 4 KB window | Yes | Yes |
| `RFPK` | EA RefPack, LZ77 with a 128 KB window | Yes | Yes |

Most Wanted, Carbon and Undercover read all of them (as their `LZDecompress` shows), except RFPK: **only NFS
Undercover reads RFPK blocks.** NFS Hot Pursuit 2 (PlayStation 2) reads and writes only COMP.

Every block starts with a 16 byte header, which is little-endian in the PC and console versions alike:

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | Magic (`JDLZ`, `HUFF`, `RAWW`, `COMP` or `RFPK`) |
| 4 | 1 | Version: 2 for JDLZ, 1 for the others |
| 5 | 1 | Header size, 16 |
| 6 | 2 | Flags, 0 (a COMP block with flag 1 is stored) |
| 8 | 4 | Uncompressed size |
| 12 | 4 | Compressed size: with the header for JDLZ and COMP, without it for HUFF, RFPK and RAWW |

Footman writes the headers as the games' own encoders do (`RAWCompress`, `JLZCompress`, `HUFFCompress`,
`REFPACKCompress`, and Hot Pursuit 2's `LZCompress` for COMP). It also reads RAWW blocks that count the header in their compressed size, as LZCompressLib wrote
them; the games ignore that field.

## Using it

Add a reference to `Footman.dll` (or to `Footman\Footman.csproj`). Everything is in the `Footman` namespace.

### Decompressing

```csharp
using Footman;

byte[] file = File.ReadAllBytes(path);

if (Decompressor.IsCompressed(file, 0))
{
    byte[] data = Decompressor.Decompress(file, 0);
    if (data == null)
        Console.WriteLine("The block is damaged.");
}
```

`Decompress` reads the block that starts at the given offset and returns its data, or `null` if the block is
damaged or isn't a block at all. It doesn't throw for bad data; it checks every length and distance against the
buffers.

To read many blocks from one file, give each call a limit and a shared budget. A block can then never read past the
limit, and a damaged or crafted file can't make the reads expand into gigabytes:

```csharp
var budget = new DecompressionBudget(file.Length);
byte[] data = Decompressor.Decompress(file, offset, limit: file.Length, budget);
```

The budget allows 256 bytes of output per byte of the file, at least 256 MB and at most 4 GB (see `Limits`). A
single block may hold at most 64 MB.

`LzHeader.TryRead(data, offset, out var header)` reads a header on its own; `header.PayloadLength` is the number of
bytes after it, whichever way the format counts its compressed size.

### Compressing

```csharp
byte[] block = Compressor.Compress(data);                           // the smallest of JDLZ, HUFF and RAWW
byte[] jdlz = Compressor.Compress(data, CompressionType.JDLZ);
byte[] part = Compressor.Compress(data, offset, count, CompressionType.HUFF);
byte[] comp = Compressor.Compress(data, CompressionType.COMP);         // for Hot Pursuit 2
```

`Compress` returns a whole block, header included. `CompressionType.BEST`, the default, writes whichever of JDLZ
and HUFF is smaller, or a RAWW block when neither is smaller than the stored data, like the games' `LZCompress`. It
leaves out RFPK, which only NFS Undercover can read; ask for `CompressionType.RFPK` explicitly for Undercover files.
It leaves out COMP as well; ask for `CompressionType.COMP` for Hot Pursuit 2 files. A COMP block that does not get
smaller is stored, with flag 1 in its header, as Hot Pursuit 2 does it.

The values of `CompressionType` are the magic of each block read as a little-endian integer, the same values as
Darius' `LZCompressionType`.

`Compress` throws `ArgumentNullException` for null data, `ArgumentException` for data over 64 MB and
`ArgumentOutOfRangeException` for an unknown type.

### Files compressed in place

NFS World's `GlobalC.lzc` and the track sections are compressed in place: a 16 byte file header (`0x66113388`,
uncompressed size, compressed size, 0), then blocks of a 24 byte header (`0x55441122`, uncompressed size, compressed
size with the header, position in the output, position among the blocks, 0) and a compressed block, padded to 4 bytes.
The games write blocks 1 to the last one first and block 0 last.

```csharp
if (InPlace.IsInPlace(file))
{
    byte[] data = InPlace.Decompress(file);                // null if the file is damaged
}

byte[] packed = InPlace.Compress(data);                   // 32 KB JDLZ blocks, in the games' order
```

`InPlace.Decompress` follows the same rules as `Decompressor.Decompress`: it returns `null` instead of throwing, and
takes a limit and a budget in its longer form. `InPlace.DecompressBlocks` reads the blocks alone, as a section of a
track holds them without the file header.

### Threads

Footman keeps no shared state, so any number of threads can compress and decompress at the same time.

## How it compresses

- **JDLZ:** a hash chain over the window, like the games' encoder, but it checks the near copies (distance 1 to 16)
  at every distance, looks at up to 1024 candidates, and takes a copy one byte later when that one is longer.
- **RFPK:** a hash chain over the last 128 KB that weighs each copy by the bytes it saves with the shortest command
  that holds it, with the same one byte lookahead.
- **COMP:** the longest copy at every position from a hash chain over the 4 KB window (256 candidates), and the cheapest
  mix of literals and copies over each 64 KB (an optimal parse). Hot Pursuit 2's encoder takes the first copy its hash
  table finds.
- **HUFF:** optimal codes of at most 15 bits (Huffman's, or package-merge's when a Huffman code would be longer); the
  EA decoders have tables for 15 bits. Runs of a repeated byte are chosen with the code lengths they lead to, starting
  from two guesses.

## Compatibility and speed

Tested on 4,016 blocks (196.7 MB) from the PC files of Underground, Underground 2, Most Wanted, Carbon, ProStreet and
Undercover, and the Xbox 360 files of Most Wanted, Carbon and Undercover, and on 3,655 blocks of NFS Nitro (Wii):

- 10,960 blocks in the games' files decompress to the same bytes as with LZCompressLib.
- Every block Footman writes decompresses correctly with LZCompressLib, and every block LZCompressLib writes
  decompresses correctly with Footman.
- 80,280 deliberately damaged blocks were decompressed without a crash; the ones that couldn't be read returned
  `null`.
- The 81 COMP blocks (323 MB) of Hot Pursuit 2 (PlayStation 2), compressed again, decompress to the same data with
  Footman and with a copy of the games' `OldLZDecompress`, which reads until the end of the payload.
- Every block of the Carbon (Xbox 360) track files, 65,641 in all, decompresses to the same data when read in place
  from the whole file as from a copy of the block, including 47,737 blocks more than 256 MB into a 1.1 GB file.

Compared with LZCompressLib, in a 32-bit program (the best of two rounds for compression, of ten for decompression):

| | Footman | LZCompressLib |
|---|---|---|
| JDLZ, compressed size | 52,373,565 bytes (−1.3%) | 53,046,928 bytes |
| JDLZ, compression time | 14.5 s (−26%) | 19.6 s |
| HUFF, compressed size | 87,383,409 bytes (−0.5%) | 87,783,620 bytes |
| HUFF, compression time | 2.66 s (+5%) | 2.54 s |
| RFPK, compressed size against the game's own blocks | 3,428,636 bytes (−2.2%) | (no RefPack compressor) |
| COMP, compressed size against the game's own blocks | 163,227,997 bytes (−13.4%) | (no COMP compressor) |
| JDLZ, decompression time | 293 ms (−13%) | 337 ms |
| HUFF, decompression time | 113 ms (+14%) | 98 ms |
| RFPK, decompression time | 25 ms (−10%) | 28 ms |
| Decompression of all blocks | 430 ms (−7%) | 463 ms |

HUFF is slower to decompress mostly in small blocks, where building the lookup tables costs more than the few symbols
save; on large blocks it is as fast. HUFF compression takes about as long as LZCompressLib's and writes smaller blocks.

## Building

Footman targets .NET 6 and .NET 8, for any CPU:

```
dotnet build Footman.sln -c Release
```

The DLLs are built to `Footman\bin\Release\net6.0\` and `Footman\bin\Release\net8.0\`.

© 2027 379Felipe & nlgxzef - No rights reserved.
