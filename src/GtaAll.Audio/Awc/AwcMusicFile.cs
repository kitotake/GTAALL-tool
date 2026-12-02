using System.Buffers.Binary;
using GtaAll.Audio.Codecs;

namespace GtaAll.Audio.Awc;

/// <summary>L'AWC est valide mais ce n'est pas un conteneur « musique » (effets sonores, voix, MIDI…) : seul le type musique est décrit.</summary>
public sealed class AwcNotMusicException : Exception
{
    public AwcNotMusicException(string message) : base(message) { }
}

/// <summary>Un flux indépendant du conteneur. Pour un AWC multicanal, chaque « canal » est un flux séparé (souvent stéréo), pas un signal à N voies.</summary>
public sealed record AwcStreamInfo(int Index, uint Id, int SampleRate, byte Codec, uint HeaderSamples, int OpusChannels, double Seconds)
{
    public const byte CodecOpus = 0x0B;
    public bool IsOpus => Codec == CodecOpus;

    /// <summary>Noms de codecs d'après les notes de l'outil de référence ; seul Opus est décodé ici.</summary>
    public string CodecName => Codec switch
    {
        0x00 or 0x01 => "PCM", 0x04 => "IMA-ADPCM", 0x05 => "XMA2", 0x07 => "MPEG", 0x08 => "Vorbis", 0x0B => "Opus",
        0x0C or 0x10 => "DSP", 0x0D => "Opus (variante)", 0x0F => "ATRAC9", 0x11 => "MS-ADPCM", _ => $"codec 0x{Codec:X2}"
    };

    public string ChannelsLabel => !IsOpus || OpusChannels == 0 ? "?" : OpusChannels == 1 ? "mono" : "stéréo";
    public string FileName => $"stream_{Index:00}_{Id:X8}.opus";
}

/// <summary>Un repère du chunk 0xBD : type (joaat d'un nom), valeur, position en échantillons à 48 kHz.</summary>
public sealed record AwcMarker(uint Type, float Value, uint Time, uint Flags)
{
    public double Seconds => Time / 48000.0;
    public string Name => AwcMarkerNames.Lookup(Type);
}

/// <summary>Noms de repères connus. Les identifiants sont recalculés par joaat (insensible à la casse), pas copiés : un nom ne s'affiche que si son hachage correspond.</summary>
public static class AwcMarkerNames
{
    private static readonly Dictionary<uint, string> Known =
        new[] { "beat", "trackid", "dj", "intro", "outro", "low", "high" }.ToDictionary(Joaat, n => n);

    public static string Lookup(uint type) => Known.TryGetValue(type, out var n) ? n : $"0x{type:X8}";

    /// <summary>Hachage « Jenkins one-at-a-time » en minuscules, utilisé par le moteur pour ses identifiants.</summary>
    public static uint Joaat(string name)
    {
        uint h = 0;
        foreach (var c in name.ToLowerInvariant()) { h += (byte)c; h += h << 10; h ^= h >> 6; }
        h += h << 3; h ^= h >> 11; h += h << 15;
        return h;
    }
}

/// <summary>Statistiques d'une lecture de flux : ce qui a été lu et ce qui a dû être ignoré.</summary>
public sealed record AwcReadStats(int Packets, int DamagedUnits, bool Truncated);

/// <summary>
/// Conteneur AWC « musique » (signature <c>ADAT</c>, chunks 0x48 format / 0x55 données / 0xBD repères), lecture seule.
/// Structure d'après les notes de AWC_from_RPF9_Extractor (MIT, docs/FORMAT.md) et de GTA6-Asset-Info : déduites d'échantillons,
/// <b>non confirmées par le code du jeu</b>. Implémentation C# originale. Seul le codec Opus (0x0B) est pris en charge.
/// </summary>
public sealed class AwcMusicFile
{
    public const int UnitSize = 0x800;
    public const int HeaderPerStream = 0x18;
    private const int MaxHeaderBytes = 0x10000;
    private const int MaxStreams = 32;
    private const int MaxEntriesPerStream = 4096;
    private const int MaxMarkerBytes = 1 << 20;
    private const long MaxBlockSize = 64L << 20;
    private const byte TagFormat = 0x48, TagData = 0x55, TagMarkers = 0xBD;
    private const int MaxBlocksProbedForChannels = 32;

    private readonly List<AwcStreamInfo> _streams = new();
    private readonly List<AwcMarker> _markers = new();

    private AwcMusicFile() { }

    public long Length { get; private set; }
    public int BlockSize { get; private set; }
    public int BlockCount { get; private set; }
    public long DataOffset { get; private set; }
    public long DataSize { get; private set; }
    /// <summary>La taille déclarée du chunk de données dépasse ce que le fichier contient (fichier coupé).</summary>
    public bool Truncated { get; private set; }
    /// <summary>Un bloc a un en-tête incohérent : la lecture s'est arrêtée là et la durée est sous-estimée.</summary>
    public bool Damaged { get; private set; }
    public IReadOnlyList<AwcStreamInfo> Streams => _streams;
    public IReadOnlyList<AwcMarker> Markers => _markers;

    public static bool HasMagic(ReadOnlySpan<byte> head) => head.Length >= 4 && head[..4].SequenceEqual("ADAT"u8);

    /// <summary>Lit l'en-tête et décrit les flux. Le flux doit être positionnable ; rien n'est modifié, tout est borné.</summary>
    /// <exception cref="InvalidDataException">Pas un AWC valide, ou structure incohérente.</exception>
    /// <exception cref="AwcNotMusicException">AWC valide mais pas de type musique (exception distincte : les appelants l'attrapent avant InvalidDataException).</exception>
    public static AwcMusicFile Open(Stream s)
    {
        if (!s.CanSeek) throw new ArgumentException("Un flux positionnable est requis.", nameof(s));
        var f = new AwcMusicFile { Length = s.Length };

        Span<byte> fixedHeader = stackalloc byte[16];
        ReadExactAt(s, 0, fixedHeader, "en-tête");
        if (!HasMagic(fixedHeader)) throw new InvalidDataException("Signature ADAT absente : ce n'est pas un conteneur AWC.");
        int version = BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader[4..]);
        uint streamCount = BinaryPrimitives.ReadUInt32LittleEndian(fixedHeader[8..]);
        uint infoOffset = BinaryPrimitives.ReadUInt32LittleEndian(fixedHeader[12..]);
        if (version != 1) throw new NotSupportedException($"Version AWC {version} non prise en charge (seule la version 1 est connue).");
        if (infoOffset < 0x10 || infoOffset > MaxHeaderBytes || infoOffset > f.Length) throw new InvalidDataException("Longueur d'en-tête AWC invalide.");
        if (streamCount == 0) throw new AwcNotMusicException("AWC sans aucun flux.");
        if (streamCount > 65536) throw new InvalidDataException("Nombre de flux AWC invraisemblable.");

        var header = new byte[infoOffset];
        ReadExactAt(s, 0, header, "table des chunks");

        // La table des chunks n'est pas interprétée champ par champ (sa disposition varie selon les drapeaux) : on repère, alignées sur 4 octets,
        // les valeurs 64 bits dont l'étiquette est connue et dont le décalage tombe après l'en-tête. Première occurrence retenue.
        var chunks = new Dictionary<byte, (long Offset, long Size)>();
        for (int i = 0x10; i + 8 <= header.Length; i += 4)
        {
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(i));
            byte tag = (byte)(v >> 56);
            if (tag is not (TagFormat or TagData or TagMarkers)) continue;
            long off = (long)(v & 0xFFFFFFF), size = (long)((v >> 28) & 0xFFFFFFF);
            if (size > 0 && off >= infoOffset && off < f.Length) chunks.TryAdd(tag, (off, size));
        }
        if (!chunks.TryGetValue(TagFormat, out var fmt) || !chunks.TryGetValue(TagData, out var data))
            throw new AwcNotMusicException("Ce n'est pas un AWC musique (chunks 0x48 et 0x55 absents) : effets sonores, voix et autres types d'AWC ne sont pas pris en charge.");

        // --- chunk de format (0x48) ---
        if (fmt.Size < 12) throw new InvalidDataException("Chunk de format AWC trop court.");
        Span<byte> top = stackalloc byte[12];
        ReadExactAt(s, fmt.Offset, top, "chunk de format");
        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(top[4..]);
        uint channels = BinaryPrimitives.ReadUInt32LittleEndian(top[8..]);
        if (channels == 0 || channels > MaxStreams) throw new InvalidDataException($"Nombre de flux invraisemblable dans le chunk de format ({channels}).");
        if (blockSize < UnitSize || blockSize > MaxBlockSize) throw new InvalidDataException($"Taille de bloc AWC invraisemblable ({blockSize}).");
        if (fmt.Size < 12 + 16L * channels) throw new InvalidDataException("Chunk de format AWC tronqué.");
        var entries = new byte[16 * channels];
        ReadExactAt(s, fmt.Offset + 12, entries, "entrées de flux");

        f.BlockSize = (int)blockSize;
        f.DataOffset = data.Offset;
        f.DataSize = Math.Min(data.Size, f.Length - data.Offset);
        f.Truncated = f.DataSize < data.Size;
        f.BlockCount = (int)((f.DataSize + blockSize - 1) / blockSize);

        var ids = new uint[channels]; var rates = new int[channels]; var codecs = new byte[channels]; var headerSamples = new uint[channels];
        for (int c = 0; c < channels; c++)
        {
            var e = entries.AsSpan(16 * c, 16);
            ids[c] = BinaryPrimitives.ReadUInt32LittleEndian(e);
            headerSamples[c] = BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            rates[c] = BinaryPrimitives.ReadUInt16LittleEndian(e[10..]);
            codecs[c] = e[12];
        }

        // --- un passage sur les en-têtes de blocs : durée de repli et nombre de canaux Opus (octet TOC du premier paquet) ---
        int n = (int)channels;
        var totals = new double[n];
        var opusChannels = new int[n];
        var hdr = new byte[HeaderPerStream * n];
        var ents = new int[n];
        long dataEnd = f.DataOffset + f.DataSize;
        Span<byte> probe = stackalloc byte[3];
        for (int b = 0; b < f.BlockCount; b++)
        {
            long start = f.DataOffset + (long)b * f.BlockSize;
            long avail = Math.Min(f.BlockSize, dataEnd - start);
            if (avail < hdr.Length) { f.Damaged = true; break; }
            ReadExactAt(s, start, hdr, "en-tête de bloc");
            if (!TryReadBlockLayout(hdr, n, ents, out long unitsStart)) { f.Damaged = true; break; }
            double frac = avail >= f.BlockSize ? 1.0 : (double)avail / f.BlockSize;
            long pos = unitsStart;
            for (int c = 0; c < n; c++)
            {
                totals[c] += BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(HeaderPerStream * c + 0x0C)) * frac;
                if (opusChannels[c] == 0 && ents[c] > 0 && b < MaxBlocksProbedForChannels && pos + 3 <= avail)
                {
                    ReadExactAt(s, start + pos, probe, "paquet");
                    int len = BinaryPrimitives.ReadUInt16LittleEndian(probe);
                    if (len > 0) opusChannels[c] = (probe[2] & 0x04) != 0 ? 2 : 1;
                }
                pos += (long)ents[c] * UnitSize;
            }
        }

        for (int c = 0; c < n; c++)
        {
            int rate = rates[c] > 0 ? rates[c] : 48000;
            int ch = codecs[c] == AwcStreamInfo.CodecOpus && opusChannels[c] > 0 ? opusChannels[c] : 2;
            // « nombre d'échantillons » du chunk de format compte les canaux entrelacés (≈ 2× la durée réelle en stéréo) ; sinon somme des blocs
            double interleaved = headerSamples[c] > 0 ? headerSamples[c] : totals[c];
            f._streams.Add(new AwcStreamInfo(c, ids[c], rate, codecs[c], headerSamples[c], codecs[c] == AwcStreamInfo.CodecOpus ? opusChannels[c] : 0, interleaved / (rate * (double)ch)));
        }

        // --- repères (0xBD) : tableau de 16 octets sans en-tête ---
        if (chunks.TryGetValue(TagMarkers, out var mk) && mk.Size >= 16 && mk.Size <= MaxMarkerBytes && mk.Offset + mk.Size <= f.Length)
        {
            var raw = new byte[mk.Size];
            ReadExactAt(s, mk.Offset, raw, "repères");
            for (int i = 0; i + 16 <= raw.Length; i += 16)
                f._markers.Add(new AwcMarker(
                    BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i)),
                    BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i + 4))),
                    BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i + 8)),
                    BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i + 12))));
        }
        return f;
    }

    /// <summary>
    /// Lit l'en-tête d'un bloc : pour chaque flux, nombre d'unités de 0x800 octets (décalage 4). Les unités commencent après l'en-tête,
    /// la table de recherche (u32 par unité) et le remplissage jusqu'à la frontière suivante de 0x800.
    /// </summary>
    private static bool TryReadBlockLayout(byte[] hdr, int streams, int[] entries, out long unitsStart)
    {
        unitsStart = 0;
        long sum = 0;
        for (int c = 0; c < streams; c++)
        {
            int e = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(HeaderPerStream * c + 4));
            if (e < 0 || e > MaxEntriesPerStream) return false;
            entries[c] = e; sum += e;
        }
        unitsStart = (HeaderPerStream * (long)streams + 4 * sum + (UnitSize - 1)) & ~(long)(UnitSize - 1);
        // Des unités qui sortent du bloc (dernier bloc coupé) ne sont pas une incohérence de l'en-tête : l'appelant borne ses lectures à « available ».
        return true;
    }

    /// <summary>
    /// Envoie à <paramref name="sink"/> chaque paquet Opus du flux <paramref name="streamIndex"/>, dans l'ordre. Un seul passage ; seules les unités du flux demandé sont lues.
    /// Une unité dont la longueur de paquet sort de l'unité est comptée comme endommagée et le reste de l'unité est ignoré.
    /// </summary>
    public AwcReadStats ReadPackets(Stream s, int streamIndex, PacketSink sink, CancellationToken ct = default)
    {
        if ((uint)streamIndex >= (uint)_streams.Count) throw new ArgumentOutOfRangeException(nameof(streamIndex));
        if (!_streams[streamIndex].IsOpus) throw new NotSupportedException($"Codec {_streams[streamIndex].CodecName} non pris en charge (seul Opus est décodé).");
        int n = _streams.Count;
        var hdr = new byte[HeaderPerStream * n];
        var ents = new int[n];
        long dataEnd = DataOffset + DataSize;
        int packets = 0, damaged = 0; bool truncated = Truncated || Damaged;
        byte[] region = Array.Empty<byte>();

        for (int b = 0; b < BlockCount; b++)
        {
            ct.ThrowIfCancellationRequested();
            long start = DataOffset + (long)b * BlockSize;
            long avail = Math.Min(BlockSize, dataEnd - start);
            if (avail < hdr.Length) { truncated = true; break; }
            ReadExactAt(s, start, hdr, "en-tête de bloc");
            if (!TryReadBlockLayout(hdr, n, ents, out long unitsStart)) { truncated = true; break; }

            long before = 0;
            for (int c = 0; c < streamIndex; c++) before += (long)ents[c] * UnitSize;
            long from = unitsStart + before;
            long units = ents[streamIndex];
            long wanted = units * UnitSize;
            if (from >= avail) { if (units > 0) truncated = true; continue; }
            if (from + wanted > avail) { wanted = (avail - from) / UnitSize * UnitSize; truncated = true; }
            if (wanted <= 0) continue;

            if (region.Length < wanted) region = new byte[wanted];
            ReadExactAt(s, start + from, region.AsSpan(0, (int)wanted), "unités audio");
            for (long u = 0; u < wanted; u += UnitSize)
            {
                var unit = region.AsSpan((int)u, UnitSize);
                int p = 0;
                while (p + 2 <= UnitSize)
                {
                    int len = BinaryPrimitives.ReadUInt16LittleEndian(unit[p..]);
                    if (len == 0) break;                                   // fin des paquets de l'unité ; le reste est du remplissage
                    if (p + 2 + len > UnitSize) { damaged++; break; }      // longueur incohérente : on abandonne cette unité
                    sink(unit.Slice(p + 2, len));
                    packets++;
                    p += 2 + len;
                }
            }
        }
        return new AwcReadStats(packets, damaged, truncated);
    }

    public delegate void PacketSink(ReadOnlySpan<byte> packet);

    /// <summary>Reconstitue un flux sous forme de fichier Ogg Opus (paquets recopiés tels quels) et le renvoie positionné au début.</summary>
    public MemoryStream ToOggOpus(Stream source, int streamIndex, CancellationToken ct = default)
    {
        var info = _streams[streamIndex];
        var ms = new MemoryStream();
        var tags = new Dictionary<string, string> { ["ENCODER"] = "GTAALL-tool (AWC)", ["AWC_STREAM_ID"] = $"{info.Id:X8}" };
        var w = new OggOpusWriter(ms, 0x41574300u + (uint)streamIndex, info.SampleRate, tags);
        ReadPackets(source, streamIndex, p => w.Add(p), ct);
        w.Complete();
        ms.Position = 0;
        return ms;
    }

    private static void ReadExactAt(Stream s, long position, Span<byte> buffer, string what)
    {
        s.Position = position;
        try { s.ReadExactly(buffer); }
        catch (EndOfStreamException) { throw new InvalidDataException($"Fichier AWC tronqué : {what} illisible."); }
    }
}
