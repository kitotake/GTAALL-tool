using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace GtaAll.Core.Formats;

/// <summary>
/// Repère les conteneurs AWC stockés <b>sans compression</b> dans une archive RPF9 : chaque AWC commence par <c>ADAT</c> et son en-tête est vérifié
/// comme le décrit AWC_from_RPF9_Extractor (MIT, docs/FORMAT.md) : version 1, 1 à 65 536 flux, longueur d'en-tête de 0x10 à 0xFFF0, au moins un chunk
/// d'étiquette connue (0x48, 0x55, 0xA3, 0xBD) tenant dans l'archive. La longueur est le bout du dernier chunk.
/// La signature est cherchée à <b>toutes</b> les positions (l'alignement réel n'est pas connu). Un en-tête seul ne distingue pas un AWC d'une copie partielle de son en-tête dont les chunks annoncés tiennent dans l'archive : c'est une limite connue.
/// Implémentation originale. Jamais essayée sur une archive réelle : seuls des RPF9 synthétiques ont servi aux tests.
/// </summary>
public static class RawAwcCarver
{
    private const int Chunk = 4 << 20;
    private const int ProbeBytes = 0x10000;
    private const int HeadSize = 32;

    /// <summary>Candidats triés par offset croissant. Le filtrage des candidats situés dans un flux zlib est fait par l'indexeur, qui connaît les flux.</summary>
    public static List<Rpf9Entry> Find(SafeFileHandle h, long from, long length, Action<long>? progress, CancellationToken ct)
    {
        var found = new List<Rpf9Entry>();
        var buf = new byte[Chunk];
        var probe = new byte[ProbeBytes];
        long pos = Math.Max(0, from);

        while (pos + 4 <= length)
        {
            ct.ThrowIfCancellationRequested();
            int n = RandomAccess.Read(h, buf.AsSpan(0, (int)Math.Min(buf.Length, length - pos)), pos);
            if (n < 4) break;
            int start = 0;
            while (start + 4 <= n)
            {
                int i = buf.AsSpan(start, n - start).IndexOf("ADAT"u8);
                if (i < 0) break;
                long at = pos + start + i;
                start += i + 1;
                if (TryProbe(h, at, length, probe, out long awcLength))
                {
                    var head = new byte[Math.Min(HeadSize, length - at)];
                    RandomAccess.Read(h, head, at);
                    found.Add(new Rpf9Entry { Offset = at, EndOffset = at + awcLength, InflatedSize = awcLength, StreamCount = 0, Kind = EntryKind.Awc, Head = head });
                }
            }
            progress?.Invoke(Math.Min(length, pos + n));
            if (pos + n >= length) break;
            pos += n - 3;   // recouvrement de 3 octets : une signature à cheval sur deux blocs est vue une seule fois
        }
        return found;
    }

    /// <summary>Vérifie l'en-tête à <paramref name="at"/> et calcule la longueur (bout du dernier chunk connu) ; faux si ce n'est pas un AWC plausible.</summary>
    internal static bool TryProbe(SafeFileHandle h, long at, long archiveLength, byte[] probe, out long awcLength)
    {
        awcLength = 0;
        int n = RandomAccess.Read(h, probe.AsSpan(0, (int)Math.Min(probe.Length, archiveLength - at)), at);
        if (n < 0x20) return false;
        int version = BinaryPrimitives.ReadUInt16LittleEndian(probe.AsSpan(4));
        uint streams = BinaryPrimitives.ReadUInt32LittleEndian(probe.AsSpan(8));
        uint info = BinaryPrimitives.ReadUInt32LittleEndian(probe.AsSpan(12));
        if (version != 1 || streams < 1 || streams > 65536 || info < 0x10 || info > 0xFFF0) return false;
        long end = 0;
        for (int i = 0x10; i + 8 <= Math.Min(info, n); i += 4)
        {
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(probe.AsSpan(i));
            byte tag = (byte)(v >> 56);
            if (tag is not (0x48 or 0x55 or 0xA3 or 0xBD)) continue;
            long off = (long)(v & 0xFFFFFFF), size = (long)((v >> 28) & 0xFFFFFFF);
            if (size > 0 && off >= info && at + off + size <= archiveLength) end = Math.Max(end, off + size);
        }
        awcLength = end;
        return end > 0;
    }
}
