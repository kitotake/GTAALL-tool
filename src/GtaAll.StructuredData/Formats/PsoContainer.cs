using System.Buffers.Binary;

namespace GtaAll.Core.Formats;

public sealed record PsoSection(string Tag, long Offset, long Length);

/// <summary>Un bloc de la table de la section PSIN : identifiant de type brut (sans sens connu), taille, et position de sa charge utile.</summary>
public sealed record PsoBlock(int Index, uint Type, uint Size, long PayloadOffset);

/// <summary>Résultat de l'analyse d'un fichier PSIN. Aucun champ ne dit ce que contiennent les blocs : seule l'enveloppe est décrite.</summary>
public sealed class PsoInfo
{
    /// <summary>Les sept sections pavent exactement le fichier.</summary>
    public bool IsComplete { get; init; }
    /// <summary>La section PSIN annonce plus d'octets qu'il n'y en a : fragment d'une ressource découpée en pages.</summary>
    public bool IsFragment { get; init; }
    public long DeclaredFirstSection { get; init; }
    public long Available { get; init; }
    public IReadOnlyList<PsoSection> Sections { get; init; } = Array.Empty<PsoSection>();
    public uint? StoredChecksum { get; init; }
    public uint? ComputedChecksum { get; init; }
    public uint? PlatformTag { get; init; }
    public bool? ChecksumValid => StoredChecksum is { } s && ComputedChecksum is { } c ? s == c : null;
    /// <summary>Table de blocs de la section PSIN, lorsqu'elle est complète et que les tailles et le remplissage sont cohérents.</summary>
    public IReadOnlyList<PsoBlock> Blocks { get; init; } = Array.Empty<PsoBlock>();
    /// <summary>Pourquoi la table de blocs n'a pas pu être décrite (null si elle l'a été).</summary>
    public string? BlocksReason { get; init; }
    public long? LogicalPayload { get; init; }
}

/// <summary>
/// Analyse de l'enveloppe d'un fichier <c>PSIN</c> (grand-boutiste) : sept sections « étiquette + u32 longueur » qui pavent le fichier
/// (PSIN, LSCH, LENM, LSNS, LGID, LRSC, CHKS), pied CHKS de 20 octets (longueur totale, somme de contrôle, plateforme), table de blocs du corps.
/// Somme de contrôle : JOOAT sur octets signés, graine 0x3FAC7125, sur tout le fichier avec les 8 octets (longueur + somme) du pied mis à zéro.
/// D'après gta6-explorer/gta6x/psin.py (MIT) ; implémentation C# originale. Jamais essayée sur un PSO réel du jeu.
/// </summary>
public static class PsoAnalyzer
{
    public const int MaxBytes = 64 << 20;
    public const uint ChecksumSeed = 0x3FAC7125;
    private const int ChksLength = 20;
    private static readonly string[] Tags = { "PSIN", "LSCH", "LENM", "LSNS", "LGID", "LRSC", "CHKS" };

    public static bool HasMagic(ReadOnlySpan<byte> d) => d.Length >= 8 && d[..4].SequenceEqual("PSIN"u8);

    /// <summary>Renvoie null si le fichier ne commence pas par PSIN. Ne lève jamais : une structure non reconnue est décrite dans le résultat.</summary>
    public static PsoInfo? Analyze(ReadOnlySpan<byte> data)
    {
        if (!HasMagic(data)) return null;
        long declared = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (declared > data.Length)
            return new PsoInfo { IsFragment = true, DeclaredFirstSection = declared, Available = data.Length, BlocksReason = "fragment : la section PSIN annonce plus d'octets que le fichier n'en contient" };

        var sections = Tile(data);
        var body = ReadBlocks(data, declared);
        if (sections == null)
            return new PsoInfo { DeclaredFirstSection = declared, Available = data.Length, Blocks = body.Blocks, BlocksReason = body.Reason, LogicalPayload = body.Logical };

        var chks = sections[^1];
        uint? stored = null, computed = null, platform = null;
        if (chks.Length == ChksLength && BinaryPrimitives.ReadUInt32BigEndian(data[(int)(chks.Offset + 8)..]) == data.Length)
        {
            stored = BinaryPrimitives.ReadUInt32BigEndian(data[(int)(chks.Offset + 12)..]);
            platform = BinaryPrimitives.ReadUInt32BigEndian(data[(int)(chks.Offset + 16)..]);
            computed = ContainerChecksum(data, chks.Offset);
        }
        return new PsoInfo
        {
            IsComplete = stored != null, DeclaredFirstSection = declared, Available = data.Length, Sections = sections,
            StoredChecksum = stored, ComputedChecksum = computed, PlatformTag = platform,
            Blocks = body.Blocks, BlocksReason = body.Reason, LogicalPayload = body.Logical
        };
    }

    /// <summary>Les sept sections dans l'ordre, si leurs longueurs (en-tête de 8 octets compris) pavent exactement le fichier ; sinon null.</summary>
    private static List<PsoSection>? Tile(ReadOnlySpan<byte> d)
    {
        if (d.Length < 8 + 5 * 8 + ChksLength) return null;
        var list = new List<PsoSection>(); long pos = 0;
        foreach (var tag in Tags)
        {
            if (pos + 8 > d.Length) return null;
            if (!d.Slice((int)pos, 4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(tag))) return null;
            long len = BinaryPrimitives.ReadUInt32BigEndian(d[(int)(pos + 4)..]);
            if (len < 8 || len > d.Length - pos) return null;
            list.Add(new PsoSection(tag, pos, len));
            pos += len;
        }
        return pos == d.Length ? list : null;
    }

    /// <summary>JOOAT « RAGE » : octets signés, une passe, finalisation classique.</summary>
    public static uint Jooat(ReadOnlySpan<byte> data, uint seed = ChecksumSeed)
    {
        uint v = seed;
        foreach (var b in data) { v += unchecked((uint)(sbyte)b); v += v << 10; v ^= v >> 6; }
        v += v << 3; v ^= v >> 11; v += v << 15;
        return v;
    }

    private static uint ContainerChecksum(ReadOnlySpan<byte> data, long chksOffset)
    {
        var copy = data.ToArray();
        Array.Clear(copy, (int)(chksOffset + 8), 8);
        return Jooat(copy);
    }

    /// <summary>
    /// Table de blocs à +8 de la section PSIN : paires (type u32, taille u32 petit-boutiste) suivies de huit octets 0xAA, terminée par huit « p » ;
    /// les charges utiles suivent dans l'ordre, chacune complétée par des zéros jusqu'à 16 octets, et épuisent exactement la section.
    /// </summary>
    private static (IReadOnlyList<PsoBlock> Blocks, string? Reason, long? Logical) ReadBlocks(ReadOnlySpan<byte> data, long declared)
    {
        var none = Array.Empty<PsoBlock>();
        if (declared < 16) return (none, "section PSIN plus courte que la plus petite table prise en charge", null);
        var body = data[..(int)declared];
        int pos = 8;
        var entries = new List<(uint Type, uint Size)>();
        while (true)
        {
            if (pos + 8 > body.Length) return (none, "terminateur de table de blocs incomplet", null);
            if (body.Slice(pos, 8).SequenceEqual("pppppppp"u8)) { pos += 8; break; }
            if (pos + 16 > body.Length) return (none, "entrée de table de blocs incomplète", null);
            if (body.Slice(pos + 8, 8).ToArray().Any(b => b != 0xAA)) return (none, "marqueur de table de blocs non pris en charge", null);
            if (entries.Count >= 65536) return (none, "plus de 65 536 blocs", null);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(body[pos..]), size = BinaryPrimitives.ReadUInt32LittleEndian(body[(pos + 4)..]);
            if (size == 0) return (none, "bloc de taille nulle non pris en charge", null);
            entries.Add((type, size));
            pos += 16;
        }
        var blocks = new List<PsoBlock>(); long logical = 0, at = pos;
        for (int i = 0; i < entries.Count; i++)
        {
            long end = at + entries[i].Size, aligned = (end + 15) & ~15L;
            if (aligned > declared) return (none, "bloc ou remplissage au-delà de la section", null);
            if (body[(int)end..(int)aligned].ToArray().Any(b => b != 0)) return (none, "remplissage de bloc non nul non pris en charge", null);
            blocks.Add(new PsoBlock(i, entries[i].Type, entries[i].Size, at));
            logical += entries[i].Size; at = aligned;
        }
        if (at != declared) return (none, "octets de corps non pris en compte après les blocs", null);
        return (blocks, null, logical);
    }
}
