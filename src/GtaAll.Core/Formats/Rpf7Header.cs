using System.Buffers.Binary;

namespace GtaAll.Core.Formats;

public sealed class Rpf7Header
{
    public const int Size = 16;
    public const uint OpenEncryptionTag = 0x4E45504F;
    public const uint MaxEntries = 1_000_000;
    public const long MaxIndexBytes = 256L << 20;
    public static readonly byte[] Magic = { 0x37, 0x46, 0x50, 0x52 };

    private Rpf7Header(uint entryCount, uint namesSize, uint encryption, long indexEnd)
    {
        EntryCount = entryCount;
        NamesSize = namesSize;
        Encryption = encryption;
        IndexEnd = indexEnd;
    }

    public uint EntryCount { get; }
    public uint NamesSize { get; }
    public uint Encryption { get; }
    public long IndexEnd { get; }
    public bool CanReadIndex => Encryption is 0 or OpenEncryptionTag;

    public static bool HasMagic(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= Magic.Length && bytes[..Magic.Length].SequenceEqual(Magic);

    public static Rpf7Header Parse(ReadOnlySpan<byte> bytes, long fileLength)
    {
        if (bytes.Length < Size || !HasMagic(bytes))
            throw new InvalidDataException("Signature RPF7 absente ou en-tête tronqué.");
        if (fileLength < Size)
            throw new InvalidDataException("Archive RPF7 plus courte que son en-tête.");

        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        uint namesSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        uint encryption = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        if (encryption is not 0 and not OpenEncryptionTag)
            return new Rpf7Header(entryCount, namesSize, encryption, -1);
        if (entryCount is 0 or > MaxEntries)
            throw new InvalidDataException("Nombre d'entrées RPF7 nul ou hors limites.");

        long tableSize = (long)entryCount * 16;
        long indexSize = checked(tableSize + namesSize);
        if (indexSize > MaxIndexBytes)
            throw new InvalidDataException("Index RPF7 trop volumineux.");

        long indexEnd = checked(Size + indexSize);
        if (indexEnd > fileLength)
            throw new InvalidDataException("Index RPF7 tronqué.");

        return new Rpf7Header(entryCount, namesSize, encryption, indexEnd);
    }
}
