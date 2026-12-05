using System.Buffers.Binary;

namespace GtaAll.Rage.Resources;

/// <summary>
/// Sépare les flux décompressés d'une ressource RAGE en page système et page graphique (fiche P9-2).
/// Règle appliquée, d'après la description tierce : le premier flux ouvre la page système ; tant que des pointeurs <c>0x5…</c>
/// alignés sur 4 octets visent la zone que couvrirait le flux suivant, ce flux est un flux système supplémentaire ; les flux restants
/// forment la page graphique. Ne modifie ni l'indexeur ni l'exporteur : l'entrée brute reste la concaténation de tous les flux.
/// </summary>
public static class RageResourceSplitter
{
    public const string SpecificationStatus =
        "Découpage d'après une description tierce, non confirmée par le code du jeu : non vérifié sur échantillon réel.";

    /// <summary>Taille maximale d'une page assemblée ; au-delà la ressource est refusée avant toute allocation excessive.</summary>
    public const int MaxPageBytes = 1 << 30;

    private const int HeaderSize = 0x10;
    private const int PageMapPointerOffset = 0x08;

    /// <summary>Découpe par la règle des pointeurs.</summary>
    public static RageResourcePages Split(IReadOnlyList<byte[]> streams)
    {
        Validate(streams);
        var system = new SystemPageBuffer();
        system.Append(streams[0]);
        var reaching = new List<int> { 0 };
        for (int next = 1; next < streams.Count; next++)
        {
            int count = system.CountPointersInto(system.Length, streams[next].Length);
            if (count == 0) break;
            system.Append(streams[next]);
            reaching.Add(count);
        }
        return Build(streams, system, reaching, RageSplitMode.Heuristic);
    }

    /// <summary>Découpe imposée : les <paramref name="systemStreamCount"/> premiers flux forment la page système.</summary>
    public static RageResourcePages Split(IReadOnlyList<byte[]> streams, int systemStreamCount)
    {
        Validate(streams);
        if (systemStreamCount < 1 || systemStreamCount > streams.Count)
            throw new ArgumentOutOfRangeException(nameof(systemStreamCount), systemStreamCount, $"Entre 1 et {streams.Count} flux système attendus.");
        var system = new SystemPageBuffer();
        for (int i = 0; i < systemStreamCount; i++) system.Append(streams[i]);
        return Build(streams, system, Enumerable.Repeat(0, systemStreamCount).ToList(), RageSplitMode.Explicit);
    }

    private static void Validate(IReadOnlyList<byte[]> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0) throw new InvalidDataException("Ressource RAGE sans flux décompressé.");
        foreach (var stream in streams)
            if (stream == null) throw new ArgumentException("Un flux de la ressource est null.", nameof(streams));
    }

    private static RageResourcePages Build(IReadOnlyList<byte[]> streams, SystemPageBuffer system, List<int> reaching, RageSplitMode mode)
    {
        int systemCount = reaching.Count;
        byte[] systemBytes = system.ToArray();
        byte[] graphicsBytes = ConcatFrom(streams, systemCount);

        var roles = new List<RageStreamRole>(streams.Count);
        for (int i = 0; i < streams.Count; i++)
            roles.Add(new RageStreamRole(i, streams[i].Length, i < systemCount ? RagePage.System : RagePage.Graphics, i < systemCount ? reaching[i] : 0));

        var notes = new List<string>();
        int? pageMap = ReadPageMapOffset(systemBytes, notes);
        system.Diagnose(systemBytes.Length, graphicsBytes.Length, notes);
        return new RageResourcePages(systemBytes, graphicsBytes, roles, pageMap, mode, notes);
    }

    private static byte[] ConcatFrom(IReadOnlyList<byte[]> streams, int first)
    {
        long total = 0;
        for (int i = first; i < streams.Count; i++) total += streams[i].Length;
        if (total == 0) return Array.Empty<byte>();
        if (total > MaxPageBytes) throw new InvalidDataException($"Page graphique de plus de {MaxPageBytes / (1 << 20):N0} Mio : ressource refusée.");
        var result = new byte[total];
        int at = 0;
        for (int i = first; i < streams.Count; i++)
        {
            streams[i].CopyTo(result, at);
            at += streams[i].Length;
        }
        return result;
    }

    private static int? ReadPageMapOffset(byte[] system, List<string> notes)
    {
        if (system.Length < HeaderSize)
        {
            notes.Add($"Page système de {system.Length} octet(s) : trop courte pour un en-tête de ressource (0x{HeaderSize:X} octets).");
            return null;
        }
        ulong raw = BinaryPrimitives.ReadUInt64LittleEndian(system.AsSpan(PageMapPointerOffset, 8));
        if (RagePointer.TryParse(raw, out var pointer) && pointer.Page == RagePage.System && pointer.Offset < system.Length)
            return pointer.Offset;
        notes.Add($"Le pointeur de carte de pages (+0x{PageMapPointerOffset:X2} = 0x{raw:X}) n'est pas un pointeur système valide dans la page : offset de carte de pages non repéré.");
        return null;
    }

    /// <summary>Page système en cours d'assemblage, avec les pointeurs 0x5…/0x6… trouvés (alignés sur 4 octets, valeur 64 bits).</summary>
    private sealed class SystemPageBuffer
    {
        private byte[] _buffer = Array.Empty<byte>();
        private int _scanned;
        private readonly List<int> _systemPointers = new();
        private readonly List<int> _graphicsPointers = new();

        public int Length { get; private set; }

        public void Append(byte[] data)
        {
            if ((long)Length + data.Length > MaxPageBytes)
                throw new InvalidDataException($"Page système de plus de {MaxPageBytes / (1 << 20):N0} Mio : ressource refusée.");
            if (Length + data.Length > _buffer.Length)
                Array.Resize(ref _buffer, (int)Math.Min(Math.Max(_buffer.Length * 2L, Length + (long)data.Length), MaxPageBytes));
            data.CopyTo(_buffer, Length);
            Length += data.Length;
            Scan();
        }

        // Un pointeur candidat : 32 bits bas dans 0x5…/0x6…, 32 bits hauts nuls. Les positions à cheval sur deux flux sont vues
        // grâce au tampon unique ; _scanned garde la première position pas encore examinée.
        private void Scan()
        {
            int i = _scanned;
            for (; i + 8 <= Length; i += 4)
            {
                uint low = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.AsSpan(i, 4));
                uint space = low >> 28;
                if (space != 5 && space != 6) continue;
                if (BinaryPrimitives.ReadUInt32LittleEndian(_buffer.AsSpan(i + 4, 4)) != 0) continue;
                (space == 5 ? _systemPointers : _graphicsPointers).Add((int)(low & RagePointer.OffsetMask));
            }
            _scanned = i;
        }

        public int CountPointersInto(int start, int length)
        {
            long end = (long)start + length;
            int count = 0;
            foreach (int offset in _systemPointers)
                if (offset >= start && offset < end) count++;
            return count;
        }

        public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();

        public void Diagnose(int systemLength, int graphicsLength, List<string> notes)
        {
            Report(notes, _systemPointers, systemLength, "système");
            Report(notes, _graphicsPointers, graphicsLength, "graphique");
            long addressable = (long)RagePointer.OffsetMask + 1;
            if (systemLength > addressable)
                notes.Add($"Page système de {systemLength:N0} octets : les pointeurs sur 28 bits n'en adressent que {addressable / (1 << 20)} Mio.");
            if (graphicsLength > addressable)
                notes.Add($"Page graphique de {graphicsLength:N0} octets : les pointeurs sur 28 bits n'en adressent que {addressable / (1 << 20)} Mio.");
        }

        private static void Report(List<string> notes, List<int> offsets, int pageLength, string page)
        {
            int outside = 0, max = -1;
            foreach (int offset in offsets)
            {
                if (offset < pageLength) continue;
                outside++;
                max = Math.Max(max, offset);
            }
            if (outside > 0)
                notes.Add($"{outside:N0} pointeur(s) {page} visent au-delà de la page {page} ({pageLength:N0} octets ; plus grand offset 0x{max:X}) : ressource coupée ou découpage à reconfirmer.");
        }
    }
}
