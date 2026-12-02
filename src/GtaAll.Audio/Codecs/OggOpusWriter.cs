using System.Buffers.Binary;
using System.Text;

namespace GtaAll.Audio.Codecs;

/// <summary>
/// Emballe des paquets Opus déjà encodés dans un flux Ogg (RFC 3533 / RFC 7845), sans ré-encodage : les paquets sont écrits tels quels.
/// Sert à exposer un flux AWC comme un fichier <c>.opus</c> ordinaire, que <see cref="OpusCodec"/> et tout lecteur externe savent lire.
/// Implémentation originale ; le pré-roulement (312 échantillons) et le découpage en pages suivent la même convention que l'outil de référence AWC_from_RPF9_Extractor (MIT).
/// </summary>
public sealed class OggOpusWriter
{
    public const int PreSkip = 312;
    private const int MaxPacketsPerPage = 40;
    private const int MaxSegmentsPerPage = 255;
    private const int MaxPacketBytes = 64000;   // un paquet Opus réel fait quelques Kio au plus ; au-delà, la source est corrompue

    private static readonly uint[] CrcTable = BuildCrcTable();
    // durées de trame en échantillons à 48 kHz, par numéro de configuration du TOC (RFC 6716 §3.1)
    private static readonly int[] SilkFrames = { 480, 960, 1920, 2880 };
    private static readonly int[] HybridFrames = { 480, 960 };
    private static readonly int[] CeltFrames = { 120, 240, 480, 960 };

    private readonly Stream _out;
    private readonly uint _serial;
    private readonly int _inputRate;
    private readonly IReadOnlyDictionary<string, string>? _tags;
    private readonly List<byte[]> _pending = new();
    private int _pendingSegments;
    private uint _sequence;
    private long _granule;
    private bool _started;
    private bool _completed;

    public OggOpusWriter(Stream output, uint serial, int inputRate, IReadOnlyDictionary<string, string>? tags = null)
    {
        _out = output ?? throw new ArgumentNullException(nameof(output));
        _serial = serial;
        _inputRate = inputRate;
        _tags = tags;
    }

    /// <summary>Nombre d'échantillons (à 48 kHz, par canal) écrits jusqu'ici.</summary>
    public long Granule => _granule;
    public int PacketCount { get; private set; }
    /// <summary>Canaux annoncés dans OpusHead (1 ou 2), déduits du bit stéréo du premier paquet ; 0 tant qu'aucun paquet n'a été ajouté.</summary>
    public int Channels { get; private set; }

    /// <summary>Ajoute un paquet Opus. Les paquets vides sont ignorés.</summary>
    public void Add(ReadOnlySpan<byte> packet)
    {
        if (_completed) throw new InvalidOperationException("Flux déjà terminé.");
        if (packet.Length == 0) return;
        if (packet.Length > MaxPacketBytes) throw new InvalidDataException($"Paquet Opus démesuré ({packet.Length} octets) : données corrompues.");

        if (!_started)
        {
            Channels = (packet[0] & 0x04) != 0 ? 2 : 1;
            WriteHeaders();
            _started = true;
        }

        int segs = packet.Length / 255 + 1;
        if (_pending.Count >= MaxPacketsPerPage || _pendingSegments + segs > MaxSegmentsPerPage) FlushPage(0);
        _pending.Add(packet.ToArray());
        _pendingSegments += segs;
        PacketCount++;
        _granule += PacketSamples(packet);
    }

    /// <summary>Écrit la dernière page (drapeau de fin de flux). Lève <see cref="InvalidDataException"/> si aucun paquet n'a été ajouté.</summary>
    public void Complete()
    {
        if (_completed) return;
        if (!_started) throw new InvalidDataException("Aucun paquet audio dans ce flux.");
        FlushPage(0);
        WritePage(Array.Empty<byte[]>(), _granule, 0x04);   // page vide portant le drapeau de fin
        _completed = true;
    }

    /// <summary>Nombre d'échantillons à 48 kHz contenus dans un paquet Opus, d'après son octet TOC (RFC 6716 §3.1).</summary>
    public static int PacketSamples(ReadOnlySpan<byte> packet)
    {
        if (packet.Length == 0) return 0;
        int toc = packet[0], config = toc >> 3;
        int frameSamples;
        if (config < 12) frameSamples = SilkFrames[config & 3];          // SILK : 10, 20, 40, 60 ms
        else if (config < 16) frameSamples = HybridFrames[config & 1];   // hybride : 10, 20 ms
        else frameSamples = CeltFrames[config & 3];                      // CELT : 2,5 / 5 / 10 / 20 ms
        int code = toc & 3;
        int frames = code == 0 ? 1 : code < 3 ? 2 : (packet.Length > 1 ? packet[1] & 0x3F : 0);
        return frameSamples * frames;
    }

    private void WriteHeaders()
    {
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;                                                   // version
        head[9] = (byte)Channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), PreSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), (uint)Math.Max(0, _inputRate));
        BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(16), 0);   // gain
        head[18] = 0;                                                  // mappage de canaux 0 : mono ou stéréo
        WritePage(new[] { head }, 0, 0x02);

        var ms = new MemoryStream();
        ms.Write("OpusTags"u8);
        var vendor = Encoding.UTF8.GetBytes("GTAALL-tool");
        WriteU32(ms, (uint)vendor.Length); ms.Write(vendor);
        var comments = (_tags ?? new Dictionary<string, string>())
            .Where(kv => kv.Key.Length > 0 && !kv.Key.Contains('=') && kv.Value.Length > 0)
            .Select(kv => Encoding.UTF8.GetBytes($"{kv.Key}={kv.Value}")).ToList();
        WriteU32(ms, (uint)comments.Count);
        foreach (var c in comments) { WriteU32(ms, (uint)c.Length); ms.Write(c); }
        WritePage(new[] { ms.ToArray() }, 0, 0);
    }

    private static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    private void FlushPage(byte flags)
    {
        if (_pending.Count == 0) return;
        // granule d'une page = position à la fin du dernier paquet qu'elle contient
        WritePage(_pending.ToArray(), _granule, flags);
        _pending.Clear();
        _pendingSegments = 0;
    }

    private void WritePage(IReadOnlyList<byte[]> packets, long granule, byte flags)
    {
        var segments = new List<byte>();
        int bodyLen = 0;
        foreach (var p in packets)
        {
            int n = p.Length;
            while (n >= 255) { segments.Add(255); n -= 255; }
            segments.Add((byte)n);                                    // un paquet de 255·k octets se termine par un segment nul
            bodyLen += p.Length;
        }
        if (segments.Count > MaxSegmentsPerPage) throw new InvalidDataException("Page Ogg trop grande.");

        var page = new byte[27 + segments.Count + bodyLen];
        "OggS"u8.CopyTo(page);
        page[4] = 0;                                                  // version du format Ogg
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), _serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), _sequence++);
        // octets 22..25 : somme de contrôle, calculée une fois la page complète avec ce champ à zéro
        page[26] = (byte)segments.Count;
        segments.CopyTo(page, 27);
        int o = 27 + segments.Count;
        foreach (var p in packets) { p.CopyTo(page, o); o += p.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), Crc(page));
        _out.Write(page);
    }

    /// <summary>CRC32 d'Ogg : polynôme 0x04C11DB7, non réfléchi, valeur initiale 0.</summary>
    public static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c = 0;
        foreach (var b in data) c = (c << 8) ^ CrcTable[(c >> 24) ^ b];
        return c;
    }

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            t[i] = r;
        }
        return t;
    }
}
