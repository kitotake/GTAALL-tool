using System.Buffers.Binary;

namespace GtaAll.Audio.Codecs;

/// <summary>Séparateur de pages Ogg : renvoie les paquets du premier flux logique, avec la position (granule) de la dernière page.</summary>
public static class OggDemux
{
    public sealed record Stream(List<byte[]> Packets, long LastGranule, uint Serial);

    public static bool HasSignature(ReadOnlySpan<byte> d) => d.Length >= 4 && d[..4].SequenceEqual("OggS"u8);

    public static Stream Read(byte[] d)
    {
        var packets = new List<byte[]>();
        var cur = new MemoryStream();
        long lastGranule = -1; uint serial = 0; bool haveSerial = false;
        int pos = 0;
        while (pos + 27 <= d.Length)
        {
            if (!d.AsSpan(pos, 4).SequenceEqual("OggS"u8)) { pos++; continue; }   // resynchronisation après une zone corrompue
            int nseg = d[pos + 26];
            if (pos + 27 + nseg > d.Length) break;
            uint ser = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 14, 4));
            long granule = BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(pos + 6, 8));
            int bodyLen = 0;
            for (int i = 0; i < nseg; i++) bodyLen += d[pos + 27 + i];
            int bodyPos = pos + 27 + nseg;
            if (bodyPos + bodyLen > d.Length) break;   // page tronquée
            if (!haveSerial) { serial = ser; haveSerial = true; }
            if (ser == serial)
            {
                int p = bodyPos;
                for (int i = 0; i < nseg; i++)
                {
                    int lace = d[pos + 27 + i];
                    cur.Write(d, p, lace); p += lace;
                    if (lace < 255) { packets.Add(cur.ToArray()); cur.SetLength(0); }
                }
                if (granule >= 0) lastGranule = granule;
                if ((d[pos + 5] & 0x04) != 0) break;   // fin de flux : on ignore les flux chaînés suivants
            }
            pos = bodyPos + bodyLen;
        }
        return new Stream(packets, lastGranule, serial);
    }
}
