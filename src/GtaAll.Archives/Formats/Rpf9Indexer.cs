using System.Buffers.Binary;
using System.Text;

namespace GtaAll.Core.Formats;

public sealed record IndexProgress(long Position, long Length, long Streams, long Entries, string? Phase = null);

/// <summary>
/// Indexation par « carving » zlib d'une archive RPF9, en lecture seule
/// (algorithme décrit dans GTA6-Asset-Info/formats/01-rpf9.md ; implémentation originale), puis repérage des AWC stockés sans compression
/// (<see cref="RawAwcCarver"/>, seconde lecture de l'archive).
/// Monothread : les performances sur de très gros fichiers ne sont pas mesurées.
/// </summary>
public static class Rpf9Indexer
{
    private const int ScanChunk = 1 << 20;
    private const int DecodeWindow = 16 << 20;
    private const int FirstWindow = 256 << 10;   // fenêtre de décodage initiale ; agrandie (×8, jusqu'à DecodeWindow) seulement si le flux est tronqué par la fenêtre
    private const int MaxInflated = 256 << 20;
    private const int ReadAhead = 4 << 20;        // lecture anticipée de la fenêtre de décodage : les flux suivants s'y trouvent déjà
    private const int MaxKeptOutput = 4 << 20;    // au-delà, le tampon de sortie agrandi n'est pas conservé
    private const int HeadSize = 32;
    private const long MinCoverageCheckBytes = 64 << 10;     // en dessous, l'alignement suffit à expliquer un écart : pas d'avertissement de couverture
    private const double MaxUncoveredFraction = 0.25;
    private const int MaxReportedNested = 50;

    public static Rpf9Index Build(string path, IProgress<IndexProgress>? progress, CancellationToken ct, bool findRawAwc = true)
    {
        var fi = new FileInfo(path);
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = RandomAccess.GetLength(h);

        var hdrBytes = new byte[Rpf9Header.Size];
        if (RandomAccess.Read(h, hdrBytes, 0) < Rpf9Header.Size) throw new InvalidDataException("Fichier trop court.");
        var header = Rpf9Header.Parse(hdrBytes, length);

        var idx = new Rpf9Index
        {
            Version = Rpf9Index.CurrentVersion, ArchivePath = fi.FullName, ArchiveLength = length, LastWriteTicks = fi.LastWriteTimeUtc.Ticks,
            HeaderFields = header.Fields.Select(f => new Rpf9Index.HeaderFieldDto(f.Offset, f.Size, f.Name, f.Value, f.Confidence)).ToList(),
            Warnings = header.Warnings.ToList()
        };
        if (header.TocEnd < Rpf9Header.Size || header.TocEnd > length) return idx;

        var scan = new byte[ScanChunk];
        var win = new byte[DecodeWindow];
        long winStart = -1; int winLen = 0;   // partie de l'archive présente dans win : réutilisée d'un candidat à l'autre
        var output = new byte[1 << 16];       // tampon de décompression réutilisé (sinon 64 Kio alloués par candidat)
        // Les AWC sont stockés bruts (pas de flux zlib) : on les cherche d'abord, pour que le passage zlib sache où ils sont.
        // Sans cela, un flux zlib situé après un AWC serait joint à l'entrée précédente par-dessus l'AWC.
        var awcs = findRawAwc
            ? RawAwcCarver.Find(h, header.TocEnd, length,
                p => progress?.Report(new IndexProgress(p, length, 0, 0, "Recherche des AWC non compressés")), ct)
            : new List<Rpf9Entry>();
        var awcDead = new bool[awcs.Count];   // AWC finalement situé à l'intérieur d'un flux zlib : écarté

        long pos = Align16(header.TocEnd);
        long nestedCount = 0;                      // signatures 9FPR vues aux frontières de 4 Kio après la table des matières
        var nestedOffsets = new List<long>();
        Rpf9Entry? cur = null;
        bool prevFull = false;
        long prevEnd = header.TocEnd;
        var lastReport = Environment.TickCount64;

        long bufStart = -1; int bufLen = 0;   // fenêtre de scan déjà lue : réutilisée tant que pos y reste (pas de relecture après chaque flux)

        while (pos + 2 <= length)
        {
            ct.ThrowIfCancellationRequested();
            if (bufStart < 0 || pos < bufStart || pos + 2 > bufStart + bufLen)
            {
                bufLen = RandomAccess.Read(h, scan.AsSpan(0, (int)Math.Min(ScanChunk, length - pos)), pos);
                bufStart = pos;
                if (bufLen < 2) break;
            }
            int baseIdx = (int)(pos - bufStart);
            int n = bufLen - baseIdx;                       // octets restants dans la fenêtre à partir de pos
            bool advanced = false;
            for (int i = 0; i + 2 <= n; i += 16)
            {
                // Sous-archive RPF9 possible (fiche P9-5) : signature 9FPR sur une frontière de 4 Kio dans ce qui n'est pas un flux déjà
                // trouvé. Seulement signalée : son index propre n'est pas lu. Coût nul : une comparaison par frontière visitée.
                if (((pos + i) & 0xFFF) == 0 && i + 4 <= n && scan.AsSpan(baseIdx + i, 4).SequenceEqual(Rpf9Header.Magic))
                {
                    nestedCount++;
                    if (nestedOffsets.Count < MaxReportedNested) nestedOffsets.Add(pos + i);
                }
                if (scan[baseIdx + i] != 0x78 || scan[baseIdx + i + 1] != 0xDA) continue;
                long at = pos + i;

                // fenêtre de décodage progressive : un flux valide est trouvé comme avant (jusqu'à 16 Mio), mais un faux candidat
                // (données invalides) ne coûte plus une copie de 16 Mio ; on n'agrandit que si le flux est réellement tronqué par la fenêtre
                ZlibInflater.InflateStatus status; int outLen, used;
                for (int size = FirstWindow; ; size = Math.Min(size * 8, DecodeWindow))
                {
                    int wn = (int)Math.Min(size, length - at);
                    if (winStart < 0 || at < winStart || at + wn > winStart + winLen)
                    {
                        winLen = RandomAccess.Read(h, win.AsSpan(0, (int)Math.Min(Math.Max(size, ReadAhead), length - at)), at);
                        winStart = at;
                    }
                    int offset = (int)(at - winStart);
                    int available = Math.Min(wn, winLen - offset);
                    status = ZlibInflater.InflateInto(win, offset, offset + available, MaxInflated, ref output, out outLen, out used);
                    if (status != ZlibInflater.InflateStatus.NeedMoreInput || available < size || size >= DecodeWindow) break;
                }
                if (status != ZlibInflater.InflateStatus.Ok) continue;

                var head = output.AsSpan(0, Math.Min(HeadSize, outLen)).ToArray();
                var kind = EntryClassifier.Classify(head);
                long end = at + used;
                bool looksLikeStart = kind != EntryKind.Bin;
                bool resourceMisaligned = (kind == EntryKind.Resource || kind == EntryKind.RageObj) && (at & 0xFFF) != 0x10;
                bool awcBetween = HasLiveAwcIn(awcs, awcDead, prevEnd, at);
                // Règles de jointure (bit 1 : flux précédent plein ; bit 2 : début non reconnaissable ; bit 4 : ressource mal alignée).
                int rules = (prevFull ? 1 : 0) | (!looksLikeStart ? 2 : 0) | (resourceMisaligned ? 4 : 0);
                bool join = cur != null && !awcBetween && rules != 0;

                if (join)
                {
                    cur!.EndOffset = end; cur.InflatedSize += outLen; cur.StreamCount++;
                    cur.JoinRules |= rules;
                    idx.JoinsByRule[(rules & 1) != 0 ? 0 : (rules & 2) != 0 ? 1 : 2]++;   // une jointure compte une fois : règle principale
                }
                else
                {
                    cur = new Rpf9Entry
                    {
                        Offset = at, EndOffset = end, InflatedSize = outLen, StreamCount = 1, Kind = kind, Head = head,
                        InternalName = kind is EntryKind.Resource or EntryKind.RageObj ? TryReadInternalName(output, outLen) : null
                    };
                    idx.Entries.Add(cur);
                }
                if (output.Length > MaxKeptOutput) output = new byte[1 << 16];
                prevFull = outLen == 65536;
                prevEnd = end;
                KillAwcInside(awcs, awcDead, at, end);
                idx.StreamCount++; idx.CoveredBytes += used;
                pos = Align16(end);
                advanced = true;
                break;
            }
            // aucun flux dans ce qui reste de la fenêtre : on la passe entièrement. Toujours avancer d'au moins 16 octets (queue de fichier
            // de 2 à 15 octets : l'ancienne avance était nulle et l'indexation ne se terminait jamais).
            if (!advanced) pos += Math.Max(16, n - n % 16);

            long now = Environment.TickCount64;
            if (now - lastReport > 500)
            {
                lastReport = now;
                progress?.Report(new IndexProgress(pos, length, idx.StreamCount, idx.Entries.Count));
            }
        }
        progress?.Report(new IndexProgress(length, length, idx.StreamCount, idx.Entries.Count));

        for (int k = 0; k < awcs.Count; k++) if (!awcDead[k]) idx.Entries.Add(awcs[k]);
        if (awcs.Count > 0) idx.Entries.Sort((a, b) => a.Offset.CompareTo(b.Offset));

        // Octets de données que ni un flux zlib 78 DA ni un AWC ne couvre (fiche P9-3) : un flux zlib d'un autre niveau de compression
        // (78 9C, 78 01, 78 5E), des données stockées ou chiffrées. Le cas « aucun flux du tout » a son propre avertissement plus bas.
        long dataBytes = length - header.TocEnd;
        if (dataBytes >= MinCoverageCheckBytes && (idx.StreamCount > 0 || idx.Entries.Count > 0))
        {
            long covered = idx.CoveredBytes + idx.Entries.Where(e => e.StreamCount == 0).Sum(e => e.CompressedSize);
            long uncovered = Math.Max(0, dataBytes - covered);
            if (uncovered > dataBytes * MaxUncoveredFraction)
                idx.Warnings.Add($"{100.0 * uncovered / dataBytes:0} % des octets de données ({uncovered:N0} sur {dataBytes:N0}) ne sont couverts par aucun flux zlib 78 DA ni AWC : "
                    + "autres niveaux de compression zlib (78 9C, 78 01, 78 5E), données stockées ou chiffrées possibles ; ces octets ne sont pas indexés.");
        }
        if (nestedCount > 0)
            idx.Warnings.Add($"{nestedCount:N0} signature(s) 9FPR aux frontières de 4 Kio (premières : {string.Join(", ", nestedOffsets.Take(5).Select(o => $"0x{o:X}"))}) : "
                + "sous-archive(s) RPF9 possible(s), non explorée(s) ; leur contenu est traité comme des flux zlib ordinaires.");

        if (idx.StreamCount == 0 && idx.Entries.Count == 0 && length > header.TocEnd)
        {
            double e = DataEntropy(h, header.TocEnd, length);
            idx.Warnings.Add(e >= 7.5
                ? $"Aucun flux zlib trouvé dans les {length - header.TocEnd:N0} octets de données (entropie {e:0.00}/8) : contenu probablement chiffré ou compressé autrement. L'indexation par flux zlib ne peut rien en tirer."
                : $"Aucun flux zlib trouvé dans les {length - header.TocEnd:N0} octets de données (entropie {e:0.00}/8) : contenu probablement stocké sans compression zlib ; il n'est pas indexé.");
        }
        return idx;
    }

    private static long Align16(long v) => (v + 15) & ~15L;

    private const int InternalNamePointerOffset = 0xA8;
    private const int MaxInternalNameLength = 120;

    /// <summary>
    /// Nom interne d'une ressource (fiche P9-1) : u64 à +0xA8 de la page système = pointeur 0x5… vers une chaîne ASCII terminée par NUL de la
    /// forme « nom.#xx » (#dr, #td, #ft…). Description tierce, non confirmée par le code du jeu : non vérifié sur échantillon réel. Seul le
    /// premier flux (déjà décompressé pour la classification) est lu ; un nom situé dans un flux système supplémentaire reste inconnu.
    /// Tout ce qui ne ressemble pas exactement à un nom est refusé : mieux vaut aucun nom qu'un faux nom.
    /// </summary>
    private static string? TryReadInternalName(byte[] data, int length)
    {
        if (length < InternalNamePointerOffset + 8) return null;
        ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(InternalNamePointerOffset, 8));
        if (pointer > uint.MaxValue || (pointer >> 28) != 5) return null;
        int start = (int)(pointer & 0x0FFFFFFF);
        if (start >= length) return null;

        int limit = Math.Min(length, start + MaxInternalNameLength + 1);
        int end = start;
        while (end < limit && data[end] != 0) end++;
        if (end == limit) return null;                       // pas de terminateur dans la limite
        for (int i = start; i < end; i++)
            if (data[i] < 0x20 || data[i] > 0x7E) return null;

        string name = Encoding.ASCII.GetString(data, start, end - start);
        int hash = name.LastIndexOf(".#", StringComparison.Ordinal);
        if (hash < 1) return null;
        int suffix = name.Length - hash - 2;
        if (suffix is < 2 or > 3) return null;
        for (int i = hash + 2; i < name.Length; i++)
            if (name[i] is < 'a' or > 'z') return null;
        return name;
    }

    // Les AWC sont triés par offset croissant (ordre de découverte).
    private static int LowerBound(List<Rpf9Entry> awcs, long offset)
    {
        int lo = 0, hi = awcs.Count;
        while (lo < hi) { int mid = (lo + hi) >>> 1; if (awcs[mid].Offset < offset) lo = mid + 1; else hi = mid; }
        return lo;
    }

    /// <summary>Un AWC encore valide commence-t-il dans [from, to) ? (entre la fin du flux précédent et le début du suivant)</summary>
    private static bool HasLiveAwcIn(List<Rpf9Entry> awcs, bool[] dead, long from, long to)
    {
        for (int k = LowerBound(awcs, from); k < awcs.Count && awcs[k].Offset < to; k++) if (!dead[k]) return true;
        return false;
    }

    /// <summary>Un AWC dont l'en-tête tombe à l'intérieur d'un flux zlib trouvé fait partie de ce flux (contenu stocké tel quel) : écarté.</summary>
    private static void KillAwcInside(List<Rpf9Entry> awcs, bool[] dead, long streamStart, long streamEnd)
    {
        for (int k = LowerBound(awcs, streamStart + 1); k < awcs.Count && awcs[k].Offset < streamEnd; k++) dead[k] = true;
    }

    /// <summary>Entropie de Shannon (0–8 bits/octet) d'un échantillon des données ; sert uniquement à qualifier un avertissement.</summary>
    private static double DataEntropy(Microsoft.Win32.SafeHandles.SafeFileHandle h, long from, long length)
    {
        int n = (int)Math.Min(1 << 20, length - from);
        if (n <= 0) return 0;
        var b = new byte[n];
        int got = RandomAccess.Read(h, b, from);
        if (got <= 0) return 0;
        var c = new long[256];
        long total = 0;
        // les plages de zéros (remplissage d'alignement) ne disent rien du contenu : on les ignore
        for (int i = 0; i < got;)
        {
            if (b[i] == 0)
            {
                int j = i; while (j < got && b[j] == 0) j++;
                if (j - i >= 32) { i = j; continue; }
            }
            c[b[i]]++; total++; i++;
        }
        if (total == 0) return 0;
        double ent = 0;
        foreach (var v in c) if (v > 0) { double p = (double)v / total; ent -= p * Math.Log2(p); }
        return ent;
    }
}
