using System.Buffers.Binary;
using GtaAll.Core.Media;

namespace GtaAll.Audio.Codecs;

/// <summary>WAV : lecture PCM 8/16/24/32 bits, flottant 32/64 bits, A-law et µ-law (y compris en-tête étendu) ; écriture PCM 16 bits.</summary>
public static class WavCodec
{
    public static bool HasSignature(ReadOnlySpan<byte> d) => d.Length >= 12 && d[..4].SequenceEqual("RIFF"u8) && d.Slice(8, 4).SequenceEqual("WAVE"u8);

    public sealed record WavInfo(int FormatTag, int Channels, int SampleRate, int BitsPerSample)
    {
        public string FormatName => FormatTag switch { 1 => $"PCM {BitsPerSample} bits", 3 => $"flottant {BitsPerSample} bits", 6 => "A-law", 7 => "µ-law", _ => $"format {FormatTag}" };
    }

    public static PcmAudio Decode(byte[] d, long maxBytes, out WavInfo info)
    {
        if (!HasSignature(d)) throw new InvalidDataException("Signature RIFF/WAVE absente.");
        int pos = 12; int tag = 0, ch = 0, rate = 0, bits = 0; bool haveFmt = false;
        int dataOff = -1; long dataLen = 0;
        while (pos + 8 <= d.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4, 4));
            var id = d.AsSpan(pos, 4);
            int body = pos + 8;
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || body + 16 > d.Length) throw new InvalidDataException("Bloc « fmt » invalide.");
                tag = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(body, 2));
                ch = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(body + 2, 2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(body + 4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(body + 14, 2));
                if (tag == 0xFFFE && size >= 40 && body + 26 <= d.Length) tag = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(body + 24, 2));   // WAVE_FORMAT_EXTENSIBLE : sous-format
                haveFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                dataOff = body;
                // taille 0 ou trop grande (WAV en flux continu, fichier tronqué) : on prend ce qui reste
                dataLen = size == 0 || body + (long)size > d.Length ? d.Length - body : size;
                break;
            }
            long next = body + (long)size + (size & 1);
            if (next > d.Length) break;
            pos = (int)next;
        }
        if (!haveFmt) throw new InvalidDataException("Bloc « fmt » absent.");
        if (dataOff < 0) throw new InvalidDataException("Bloc « data » absent.");
        info = new WavInfo(tag, ch, rate, bits);
        if (ch is < 1 or > 8) throw new NotSupportedException($"{ch} canaux : non pris en charge (1 à 8).");
        if (rate <= 0) throw new InvalidDataException("Fréquence d'échantillonnage invalide.");
        bool known = (tag == 1 && bits is 8 or 16 or 24 or 32) || (tag == 3 && bits is 32 or 64) || (tag is 6 or 7 && bits == 8);
        if (!known) throw new NotSupportedException($"WAV non pris en charge : {info.FormatName}.");

        int bytesPer = bits / 8;
        long count = dataLen / bytesPer / ch * ch;   // échantillons entiers
        if (count * 2 > maxBytes) throw new NotSupportedException($"Audio trop long pour l'aperçu (plus de {maxBytes >> 20} Mo décodés).");
        var o = new short[count];
        var s = d.AsSpan(dataOff, (int)(count * bytesPer));
        for (long i = 0; i < count; i++)
        {
            var p = s.Slice((int)(i * bytesPer), bytesPer);
            o[i] = (tag, bits) switch
            {
                (1, 8) => (short)((p[0] - 128) << 8),
                (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(p),
                (1, 24) => (short)((p[0] | p[1] << 8 | (sbyte)p[2] << 16) >> 8),
                (1, 32) => (short)(BinaryPrimitives.ReadInt32LittleEndian(p) >> 16),
                (3, 32) => FloatToShort(BinaryPrimitives.ReadSingleLittleEndian(p)),
                (3, 64) => FloatToShort((float)BinaryPrimitives.ReadDoubleLittleEndian(p)),
                (6, _) => ALaw(p[0]),
                _ => MuLaw(p[0])
            };
        }
        return new PcmAudio(rate, ch, o);
    }

    public static short FloatToShort(float v) => float.IsNaN(v) ? (short)0 : (short)Math.Clamp((int)MathF.Round(v * 32767f), -32768, 32767);

    private static short ALaw(byte a)
    {
        a ^= 0x55;
        int t = (a & 0x0F) << 4, seg = (a & 0x70) >> 4;
        t = seg switch { 0 => t + 8, 1 => t + 0x108, _ => (t + 0x108) << (seg - 1) };
        return (short)((a & 0x80) != 0 ? t : -t);
    }

    private static short MuLaw(byte u)
    {
        u = (byte)~u;
        int t = (((u & 0x0F) << 3) + 0x84) << ((u & 0x70) >> 4);
        return (short)((u & 0x80) != 0 ? 0x84 - t : t - 0x84);
    }

    /// <summary>Écrit un WAV PCM 16 bits.</summary>
    public static void Write(PcmAudio a, Stream dst)
    {
        long dataLen = (long)a.Samples.Length * 2;
        if (dataLen + 36 > uint.MaxValue) throw new NotSupportedException("Audio trop long pour un fichier WAV (4 Go).");
        Span<byte> h = stackalloc byte[44];
        "RIFF"u8.CopyTo(h); BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)(36 + dataLen));
        "WAVEfmt "u8.CopyTo(h[8..]); BinaryPrimitives.WriteUInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h[20..], 1); BinaryPrimitives.WriteUInt16LittleEndian(h[22..], (ushort)a.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], (uint)a.SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(h[28..], (uint)(a.SampleRate * a.Channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(h[32..], (ushort)(a.Channels * 2)); BinaryPrimitives.WriteUInt16LittleEndian(h[34..], 16);
        "data"u8.CopyTo(h[36..]); BinaryPrimitives.WriteUInt32LittleEndian(h[40..], (uint)dataLen);
        dst.Write(h);
        var buf = new byte[64 * 1024]; int pos = 0;
        while (pos < a.Samples.Length)
        {
            int n = Math.Min(buf.Length / 2, a.Samples.Length - pos);
            for (int i = 0; i < n; i++) BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(i * 2), a.Samples[pos + i]);
            dst.Write(buf, 0, n * 2);
            pos += n;
        }
    }
}
