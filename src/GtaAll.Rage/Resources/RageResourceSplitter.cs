using System.Buffers.Binary;

namespace GtaAll.Rage.Resources;

/// <summary>
/// Sépare les flux décompressés d'une ressource RAGE en page système et page graphique (fiche P9-2).
/// Règle appliquée, d'après la description tierce : le premier flux ouvre la page système ; tant que des pointeurs <c>0x5…</c>
/// alignés sur 4 octets visent la zone que couvrirait le flux suivant, ce flux est un flux système supplémentaire ; les flux restants
/// forment la page graphique. Ne modifie ni l'indexeur ni l'exporteur : l'entrée brute reste la concaténation de tous les flux.
/// <para>
/// Un pointeur 0x5… isolé ne prouve rien : une donnée (hash, entier) suivie d'un mot nul lui est identique octet pour octet.
/// Après la règle, un recoupement défait donc les flux ajoutés qui augmentent le nombre de pointeurs hors page (système et graphiques
/// confondus), et signale les cas où le recoupement ne tranche pas. Il ne lève pas l'ambiguïté quand les données sont indiscernables
/// de vrais pointeurs : seul un échantillon réel ou <see cref="Split(IReadOnlyList{byte[]}, int)"/> la lève.
/// </para>
/// </summary>
public static class RageResourceSplitter
{
    public const string SpecificationStatus =
        "Découpage d'après une description tierce, non confirmée par le code du jeu : non vérifié sur échantillon réel.";

    /// <summary>Taille maximale d'une page assemblée ; au-delà la ressource est refusée avant toute allocation excessive.</summary>
    public const int MaxPageBytes = 1 << 30;

    /// <summary>Taille maximale cumulée des flux d'une ressource (pages système + graphique). Plafonne la mémoire d'une ressource à quelques Gio au pire.</summary>
    public const int MaxTotalBytes = 1 << 30;

    /// <summary>Nombre maximal de flux système chaînés par la règle des pointeurs ; borne le coût du balayage sur une ressource malformée.</summary>
    public const int MaxChainedStreams = 256;

    /// <summary>Nombre maximal de pointeurs candidats retenus par espace (0x5…, 0x6…) ; au-delà ils sont comptés mais ignorés.</summary>
    public const int MaxTrackedPointers = 4 << 20;

    private const int HeaderSize = 0x10;
    private const int PageMapPointerOffset = 0x08;

    /// <summary>Découpe par la règle des pointeurs, puis recoupe le résultat avec l'ensemble des pointeurs.</summary>
    public static RageResourcePages Split(IReadOnlyList<byte[]> streams)
    {
        long total = Validate(streams);
        var system = new SystemPageBuffer();
        system.Append(streams[0]);
        var reaching = new List<int> { 0 };
        var ends = new List<int> { system.Length };          // longueur de la page système après chaque flux retenu
        var notes = new List<string>();
        for (int next = 1; next < streams.Count; next++)
        {
            int count = system.CountPointersInto(system.Length, streams[next].Length);
            if (count == 0) break;
            if (reaching.Count >= MaxChainedStreams)
            {
                notes.Add($"Plus de {MaxChainedStreams} flux système chaînés : la recherche s'arrête, les flux suivants sont classés en page graphique.");
                break;
            }
            system.Append(streams[next]);
            reaching.Add(count);
            ends.Add(system.Length);
        }

        // Recoupement : un flux système ajouté doit réduire les contradictions entre pointeurs et pages, pas les augmenter.
        int undone = 0;
        while (reaching.Count > 1)
        {
            int withIt = system.OutOfRange(ends[^1], total - ends[^1]);
            int withoutIt = system.OutOfRange(ends[^2], total - ends[^2]);
            if (withoutIt < withIt)
            {
                reaching.RemoveAt(reaching.Count - 1);
                ends.RemoveAt(ends.Count - 1);
                undone++;
                continue;
            }
            if (withoutIt == withIt)
                notes.Add($"Découpage ambigu : avec {reaching.Count - 1} flux système au lieu de {reaching.Count}, les pointeurs se contredisent autant " +
                          $"({withIt:N0} hors page). À confirmer sur échantillon réel, ou à imposer avec Split(flux, nombre).");
            break;
        }
        if (undone > 0)
            notes.Add($"{undone} flux système écarté(s) : les pointeurs système et graphiques se contredisaient davantage avec eux que sans eux.");

        return Build(streams, system, reaching, ends[^1], RageSplitMode.Heuristic, notes);
    }

    /// <summary>Découpe imposée : les <paramref name="systemStreamCount"/> premiers flux forment la page système.</summary>
    public static RageResourcePages Split(IReadOnlyList<byte[]> streams, int systemStreamCount)
    {
        Validate(streams);
        if (systemStreamCount < 1 || systemStreamCount > streams.Count)
            throw new ArgumentOutOfRangeException(nameof(systemStreamCount), systemStreamCount, $"Entre 1 et {streams.Count} flux système attendus.");
        var system = new SystemPageBuffer();
        for (int i = 0; i < systemStreamCount; i++) system.Append(streams[i]);
        return Build(streams, system, Enumerable.Repeat(0, systemStreamCount).ToList(), system.Length, RageSplitMode.Explicit, new List<string>());
    }

    /// <summary>Contrôle les flux et renvoie leur taille cumulée ; refuse une ressource dont les flux dépassent <see cref="MaxTotalBytes"/> avant tout assemblage.</summary>
    private static long Validate(IReadOnlyList<byte[]> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0) throw new InvalidDataException("Ressource RAGE sans flux décompressé.");
        long total = 0;
        foreach (var stream in streams)
        {
            if (stream == null) throw new ArgumentException("Un flux de la ressource est null.", nameof(streams));
            total += stream.Length;
        }
        if (total > MaxTotalBytes)
            throw new InvalidDataException($"Ressource de plus de {MaxTotalBytes / (1 << 20):N0} Mio décompressés : refusée.");
        return total;
    }

    private static RageResourcePages Build(IReadOnlyList<byte[]> streams, SystemPageBuffer system, List<int> reaching, int systemLength,
        RageSplitMode mode, List<string> notes)
    {
        int systemCount = reaching.Count;
        byte[] systemBytes = system.ToArray(systemLength);
        byte[] graphicsBytes = ConcatFrom(streams, systemCount);

        var roles = new List<RageStreamRole>(streams.Count);
        for (int i = 0; i < streams.Count; i++)
            roles.Add(new RageStreamRole(i, streams[i].Length, i < systemCount ? RagePage.System : RagePage.Graphics, i < systemCount ? reaching[i] : 0));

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

    /// <summary>Page système en cours d'assemblage, avec les pointeurs 0x5…/0x6… trouvés (alignés sur 4 octets, valeur 64 bits) et leur position.</summary>
    private sealed class SystemPageBuffer
    {
        /// <summary>Pointeur candidat : <paramref name="At"/> = position du pointeur dans la page système, <paramref name="Offset"/> = offset visé (28 bits).</summary>
        private readonly record struct Hit(int At, int Offset);

        private byte[] _buffer = Array.Empty<byte>();
        private int _scanned;
        private int _dropped;
        private readonly List<Hit> _systemPointers = new();
        private readonly List<Hit> _graphicsPointers = new();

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
                var list = space == 5 ? _systemPointers : _graphicsPointers;
                if (list.Count >= MaxTrackedPointers) { _dropped++; continue; }
                list.Add(new Hit(i, (int)(low & RagePointer.OffsetMask)));
            }
            _scanned = i;
        }

        public int CountPointersInto(int start, int length)
        {
            long end = (long)start + length;
            int count = 0;
            foreach (var hit in _systemPointers)
                if (hit.Offset >= start && hit.Offset < end) count++;
            return count;
        }

        /// <summary>
        /// Pointeurs qui contrediraient un découpage où la page système ferait <paramref name="systemLength"/> octets et la page graphique
        /// <paramref name="graphicsLength"/> : seuls comptent ceux situés dans cette page système, et qui visent au-delà de leur page.
        /// </summary>
        public int OutOfRange(int systemLength, long graphicsLength)
        {
            int outside = 0;
            foreach (var hit in _systemPointers)
                if (hit.At < systemLength && hit.Offset >= systemLength) outside++;
            foreach (var hit in _graphicsPointers)
                if (hit.At < systemLength && hit.Offset >= graphicsLength) outside++;
            return outside;
        }

        public byte[] ToArray(int length) => length == _buffer.Length ? _buffer : _buffer.AsSpan(0, length).ToArray();

        public void Diagnose(int systemLength, int graphicsLength, List<string> notes)
        {
            Report(notes, _systemPointers, systemLength, systemLength, "système");
            Report(notes, _graphicsPointers, systemLength, graphicsLength, "graphique");
            long addressable = (long)RagePointer.OffsetMask + 1;
            if (systemLength > addressable)
                notes.Add($"Page système de {systemLength:N0} octets : les pointeurs sur 28 bits n'en adressent que {addressable / (1 << 20)} Mio.");
            if (graphicsLength > addressable)
                notes.Add($"Page graphique de {graphicsLength:N0} octets : les pointeurs sur 28 bits n'en adressent que {addressable / (1 << 20)} Mio.");
            if (_dropped > 0)
                notes.Add($"{_dropped:N0} pointeur(s) candidat(s) ignoré(s) au-delà des {MaxTrackedPointers:N0} retenus : le recoupement des pointeurs n'est plus fiable pour cette ressource.");
        }

        private static void Report(List<string> notes, List<Hit> hits, int systemLength, int pageLength, string page)
        {
            int outside = 0, max = -1;
            foreach (var hit in hits)
            {
                if (hit.At >= systemLength || hit.Offset < pageLength) continue;   // un pointeur d'un flux devenu graphique n'est pas dans la page système
                outside++;
                max = Math.Max(max, hit.Offset);
            }
            if (outside > 0)
                notes.Add($"{outside:N0} pointeur(s) {page} visent au-delà de la page {page} ({pageLength:N0} octets ; plus grand offset 0x{max:X}) : ressource coupée ou découpage à reconfirmer.");
        }
    }
}
