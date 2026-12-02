using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GtaAll.Archives;
using GtaAll.Core.Formats;
using GtaAll.Audio.Awc;
using GtaAll.Audio.Codecs;
using GtaAll.BuiltIn;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// AWC musique. Les fichiers viennent de make_awc_fixtures.py (disposition de la doc, vrais paquets libopus des fixtures opus_*.opus) ;
/// les valeurs attendues (SHA-1 des paquets, identifiants, nombre de paquets) sont écrites par le script dans awc_manifest.json, pas calculées ici.
/// Ils prouvent que le code relit ce que la doc décrit ; aucun AWC réel du jeu n'a été testé.
/// </summary>
static class AwcTests
{
    sealed record StreamExp(int index, long id, int codec, int rate, int channels, int packets, string packets_sha1, long header_samples, string? source);
    sealed record MarkerExp(long type, double value, long time);
    sealed record FileExp(List<StreamExp> streams, int? blocks, int? block_size, long? data_offset, long? data_size, List<MarkerExp>? markers, long length);

    static readonly Dictionary<string, JsonElement> Raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Path.Combine(Data, "awc_manifest.json")))!;
    static FileExp Exp(string name) => JsonSerializer.Deserialize<FileExp>(Raw[name].GetRawText())!;

    static byte[] Concat(List<byte[]> p) { using var ms = new MemoryStream(); foreach (var x in p) ms.Write(x); return ms.ToArray(); }

    static (List<byte[]> Packets, AwcReadStats Stats) Packets(AwcMusicFile f, byte[] data, int stream)
    {
        var list = new List<byte[]>();
        using var ms = new MemoryStream(data);
        var st = f.ReadPackets(ms, stream, p => list.Add(p.ToArray()));
        return (list, st);
    }

    static bool Safe(Action a)
    {
        try { a(); return true; }
        catch (InvalidDataException) { return true; }
        catch (NotSupportedException) { return true; }
        catch (AwcNotMusicException) { return true; }
        catch (EndOfStreamException) { return true; }
    }

    public static void Run()
    {
        // ---- AWC à deux flux (stéréo + mono), plusieurs blocs, dernier bloc court, repères ----
        var a = Bytes("awc_music_2streams.awc"); var ea = Exp("awc_music_2streams.awc");
        using var sa = new MemoryStream(a);
        var fa = AwcMusicFile.Open(sa);
        Check(fa.Streams.Count == 2 && fa.BlockSize == ea.block_size && fa.BlockCount == ea.blocks && fa.DataOffset == ea.data_offset && fa.DataSize == ea.data_size,
            $"AWC : en-tête relu (2 flux, {fa.BlockCount} blocs de 0x{fa.BlockSize:X}, données à 0x{fa.DataOffset:X})");
        Check(!fa.Truncated && !fa.Damaged, "AWC : fichier complet, ni tronqué ni endommagé");
        for (int i = 0; i < 2; i++)
        {
            var s = fa.Streams[i]; var e = ea.streams[i];
            Check(s.Id == (uint)e.id && s.IsOpus && s.SampleRate == e.rate && s.OpusChannels == e.channels && s.HeaderSamples == (uint)e.header_samples,
                $"AWC flux {i} : id 0x{s.Id:X8}, {s.ChannelsLabel}, {s.SampleRate} Hz");
            double expSec = e.header_samples / (double)(e.rate * e.channels);
            Check(Math.Abs(s.Seconds - expSec) < 1e-9, $"AWC flux {i} : durée {s.Seconds:0.000} s = échantillons entrelacés / (fréquence × canaux)");
            var (pk, st) = Packets(fa, a, i);
            Check(pk.Count == e.packets && st.Packets == e.packets && st.DamagedUnits == 0 && !st.Truncated,
                $"AWC flux {i} : {pk.Count}/{e.packets} paquets relus à travers {fa.BlockCount} blocs");
            Check(Sha1(Concat(pk)) == e.packets_sha1, $"AWC flux {i} : paquets identiques octet pour octet à ceux écrits par le générateur (SHA-1)");
        }

        // le décodage du flux reconstitué = le décodage du fichier Opus d'origine (mêmes paquets, même décodeur, même pré-roulement)
        foreach (var i in new[] { 0, 1 })
        {
            var src = ea.streams[i].source!;
            var orig = AudioDecoder.Decode(Bytes(src)).Audio;
            using var ogg = fa.ToOggOpus(new MemoryStream(a), i);
            var viaAwc = AudioDecoder.Decode(ogg.ToArray()).Audio;
            int n = Math.Min(orig.Samples.Length, viaAwc.Samples.Length);
            bool same = orig.Channels == viaAwc.Channels && orig.SampleRate == viaAwc.SampleRate && orig.Samples.AsSpan(0, n).SequenceEqual(viaAwc.Samples.AsSpan(0, n));
            Check(same && viaAwc.FrameCount >= orig.FrameCount && viaAwc.FrameCount - orig.FrameCount < 1920,
                $"AWC flux {i} → Ogg Opus → PCM : identique à {src} sur {n / orig.Channels} trames (le surplus final = remplissage du dernier paquet, {viaAwc.FrameCount - orig.FrameCount} trames)");
        }

        // repères : valeurs du manifeste et noms recalculés par joaat
        Check(fa.Markers.Count == ea.markers!.Count && fa.Markers.Select((m, i) => m.Type == (uint)ea.markers[i].type && m.Time == (uint)ea.markers[i].time && Math.Abs(m.Value - ea.markers[i].value) < 1e-6).All(x => x),
            $"AWC : {fa.Markers.Count} repères relus (type, valeur, temps)");
        bool namesOk = true;
        foreach (var kv in Raw["_joaat"].EnumerateObject()) namesOk &= AwcMarkerNames.Joaat(kv.Name) == kv.Value.GetUInt32() && AwcMarkerNames.Lookup(kv.Value.GetUInt32()) == kv.Name;
        Check(namesOk, "repères : joaat recalculé = valeurs du générateur Python pour beat, trackid, dj, intro, outro, low, high");
        Check(fa.Markers[0].Name == "trackid" && fa.Markers[4].Name == "0x12345678" && Math.Abs(fa.Markers[1].Seconds - 0.25) < 1e-9, "repères : nom connu, identifiant brut sinon, temps en secondes (échantillons / 48000)");

        // ---- taille de bloc réelle (0x80000), un seul bloc court ----
        var b = Bytes("awc_music_bigblock.awc"); var eb = Exp("awc_music_bigblock.awc");
        var fb = AwcMusicFile.Open(new MemoryStream(b));
        var (pb, _) = Packets(fb, b, 0);
        Check(fb.BlockSize == 0x80000 && fb.BlockCount == 1 && Sha1(Concat(pb)) == eb.streams[0].packets_sha1, "AWC : bloc de 0x80000 octets, dernier bloc court : paquets identiques");

        // ---- codecs mélangés : le flux Opus placé après un flux PCM est trouvé par saut des unités du premier ----
        var c = Bytes("awc_mixed_codecs.awc"); var ec = Exp("awc_mixed_codecs.awc");
        var fc = AwcMusicFile.Open(new MemoryStream(c));
        Check(!fc.Streams[0].IsOpus && fc.Streams[0].CodecName == "PCM" && fc.Streams[1].IsOpus, "AWC : flux PCM reconnu comme non pris en charge, flux Opus reconnu");
        var (pc, _) = Packets(fc, c, 1);
        Check(Sha1(Concat(pc)) == ec.streams[1].packets_sha1 && pc.Count == ec.streams[1].packets, "AWC : paquets du flux 1 corrects malgré les unités du flux PCM qui le précèdent");
        Check(ThrowsNotSupported(() => Packets(fc, c, 0)), "AWC : lire un flux PCM → NotSupportedException (jamais de faux audio)");

        // ---- AWC valide mais pas musique ----
        bool notMusic = false; try { AwcMusicFile.Open(new MemoryStream(Bytes("awc_not_music.awc"))); } catch (AwcNotMusicException ex) { notMusic = ex.Message.Contains("pas un AWC musique"); }
        Check(notMusic, "AWC sans chunk 0x48 : AwcNotMusicException avec un message explicite");

        // ---- conteneur via le registre, comme dans l'application ----
        var dir = TempDir("awc");
        foreach (var f in new[] { "awc_music_2streams.awc", "awc_mixed_codecs.awc", "awc_not_music.awc" }) File.WriteAllBytes(Path.Combine(dir, f), Bytes(f));
        File.WriteAllBytes(Path.Combine(dir, "garbage.awc"), new byte[300]);
        var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
        using var folder = new FolderContainer(dir);
        var items = folder.GetChildren("").ToDictionary(i => i.Name);
        reg.Classify(items.Values);
        var ctx = new ContainerOpenContext(TempDir("awccache"));
        Check(reg.CanOpenAsContainer(items["awc_music_2streams.awc"]), "registre : un .awc s'ouvre comme un conteneur");

        using var cont = reg.FindContainerProvider(items["awc_music_2streams.awc"])!.Open(folder, items["awc_music_2streams.awc"], ctx);
        var kids = cont.GetChildren("");
        Check(kids.Count == 3 && kids[0].Name == "stream_00_1A2B3C4D.opus" && kids[1].Name == "stream_01_5E6F7081.opus" && kids[2].Name == "markers.txt",
            $"conteneur AWC : {kids.Count} éléments (2 flux .opus + markers.txt) : {string.Join(", ", kids.Select(k => k.Name))}");
        Check(kids[0].Detail!.Contains("stéréo") && kids[1].Detail!.Contains("mono") && kids.All(k => k.Unavailable == null), "conteneur AWC : détails stéréo/mono, aucun élément indisponible");
        Check(cont.Id.StartsWith("awc:") && cont.Notice!.Contains("2 flux") && cont.Notice.Contains("non confirmé"), "conteneur AWC : identifiant stable et avis sur le caractère déduit du format");

        var cache = new ResourceCache(64L << 20);
        var prev = reg.LoadPreview(cont, kids[0], cache, default);
        var pcmExpected = AudioDecoder.Decode(Bytes("opus_stereo.opus")).Audio;
        Check(prev is AudioContent { Audio: { Channels: 2, SampleRate: 48000 } } && ((AudioContent)prev).Audio.Samples.AsSpan(0, pcmExpected.Samples.Length).SequenceEqual(pcmExpected.Samples),
            "aperçu d'un flux AWC : lecture audio par le gestionnaire habituel, échantillons identiques au fichier Opus d'origine");
        Check(reg.ExportFormats(kids[0]).Any(f => f.Id == "wav"), "export : conversion WAV proposée pour un flux AWC");

        using (var wav = new MemoryStream())
        {
            var h = reg.FindHandler(kids[1], ReadOnlySpan<byte>.Empty)!;
            using var content = cont.OpenRead(kids[1]);
            h.Export(new ExportRequest(kids[1], content, new ExportFormat("wav", "WAV", "wav"), wav, default));
            var w = WavCodec.Decode(wav.ToArray(), 1 << 28, out _);
            var mo = AudioDecoder.Decode(Bytes("opus_mono.opus")).Audio;
            Check(w.Channels == 1 && w.Samples.AsSpan(0, mo.Samples.Length).SequenceEqual(mo.Samples), "export WAV d'un flux AWC : PCM identique au décodage du fichier Opus d'origine");
        }

        using (var raw = cont.OpenRead(kids[0]))
        {
            var rawBytes = ReadAll(raw);
            var demux = OggDemux.Read(rawBytes);
            Check(OggDemux.HasSignature(rawBytes) && OpusCodec.IsOpus(demux) && demux.Packets.Count == 2 + ea.streams[0].packets, "export brut d'un flux AWC : fichier Ogg Opus bien formé (OpusHead, OpusTags, paquets)");
        }

        var mk = reg.LoadPreview(cont, kids[2], cache, default);
        Check(mk is TextContent t && t.Text.Contains("trackid\t7") && t.Text.Contains("beat\t0\t0") && t.Text.Contains("0.250\tbeat"),
            "repères : markers.txt lisible (temps, nom, valeur)");

        // codecs mélangés : élément grisé avec la cause, jamais d'aperçu faux
        using var cm = reg.FindContainerProvider(items["awc_mixed_codecs.awc"])!.Open(folder, items["awc_mixed_codecs.awc"], ctx);
        var mk2 = cm.GetChildren("");
        Check(mk2[0].Unavailable != null && mk2[0].Unavailable!.Contains("PCM") && mk2[1].Unavailable == null && reg.LoadPreview(cm, mk2[0], cache, default) is InfoContent,
            "conteneur AWC : flux PCM grisé avec sa cause, flux Opus lisible");

        // erreurs d'ouverture : messages clairs
        string Err(string name) { try { reg.FindContainerProvider(items[name])!.Open(folder, items[name], ctx); return ""; } catch (InvalidDataException ex) { return ex.Message; } }
        Check(Err("awc_not_music.awc").Contains("pas un AWC musique"), "ouvrir un AWC non musique : message explicite");
        Check(Err("garbage.awc").Contains("ADAT") && Err("garbage.awc").Contains("garbage.awc"), "ouvrir un fichier .awc invalide : message explicite qui nomme le fichier");

        // aperçu d'un .awc sélectionné (avant ouverture)
        var infoMusic = reg.LoadPreview(folder, items["awc_music_2streams.awc"], cache, default);
        Check(infoMusic is InfoContent { IsError: false } im && im.Message.Contains("ouvrez-le") && im.Properties.Any(p => p.Name == "Flux 0" && p.Value.Contains("0x1A2B3C4D")), "aperçu d'un AWC musique : flux décrits, invitation à l'ouvrir");
        var infoOther = reg.LoadPreview(folder, items["awc_not_music.awc"], cache, default);
        Check(infoOther is InfoContent { IsError: false } io && io.Message.Contains("autre type"), "aperçu d'un AWC non musique : en-tête seulement, dit clairement pourquoi");
        var infoBad = reg.LoadPreview(folder, items["garbage.awc"], cache, default);
        Check(infoBad is InfoContent { IsError: false } ib && ib.Message.Contains("non lisible"), "aperçu d'un .awc invalide : message, pas d'exception");

        // module désactivé : plus de conteneur
        var off = new ResourceRegistry(m => m != GtaAll.Core.Settings.ModuleId.Audio); BuiltInModules.RegisterAll(off);
        Check(!off.CanOpenAsContainer(items["awc_music_2streams.awc"]), "module Audio désactivé : le .awc ne s'ouvre plus comme un dossier");

        // ---- robustesse : fichiers coupés à toutes les tailles utiles, octets corrompus ----
        int okTrunc = 0, totalTrunc = 0;
        foreach (var cut in new[] { 0, 3, 15, 16, 40, 0x30, 0x80, 0x100, 0x7FF, 0x800, 0x801, 0x1000, 0x1900, 0x2000, 0x2800, 0x2FFF, 0x3000, 0x4000, 0x5000, a.Length - 1 })
        {
            totalTrunc++;
            var data = a.AsSpan(0, Math.Min(cut, a.Length)).ToArray();
            bool safe = Safe(() =>
            {
                var f = AwcMusicFile.Open(new MemoryStream(data));
                for (int s = 0; s < f.Streams.Count; s++) if (f.Streams[s].IsOpus) { var l = new List<byte[]>(); f.ReadPackets(new MemoryStream(data), s, p => l.Add(p.ToArray())); }
            });
            if (safe) okTrunc++;
        }
        Check(okTrunc == totalTrunc, $"AWC coupé à {totalTrunc} tailles différentes : uniquement des erreurs prévues ou une lecture partielle ({okTrunc}/{totalTrunc})");

        var cutFile = a.AsSpan(0, 0x3000).ToArray();   // coupé en plein milieu des données du second bloc
        var fcut = AwcMusicFile.Open(new MemoryStream(cutFile));
        var (pcut, scut) = Packets(fcut, cutFile, 0);
        Check(fcut.Truncated && scut.Truncated && pcut.Count > 0 && pcut.Count < ea.streams[0].packets, $"AWC coupé dans les données : drapeau « tronqué », {pcut.Count} paquets lus sur {ea.streams[0].packets}");

        var rnd = new Random(77); int survived = 0, total = 0;
        foreach (var name in new[] { "awc_music_2streams.awc", "awc_mixed_codecs.awc", "awc_music_bigblock.awc" })
            for (int k = 0; k < 40; k++)
            {
                var d = Bytes(name);
                for (int j = 0; j < 6; j++) d[rnd.Next(k % 2 == 0 ? 0x60 : d.Length)] = (byte)rnd.Next(256);   // une fois sur deux : seulement l'en-tête
                total++;
                try
                {
                    var f = AwcMusicFile.Open(new MemoryStream(d));
                    for (int s = 0; s < f.Streams.Count; s++)
                        if (f.Streams[s].IsOpus) { var ms = f.ToOggOpus(new MemoryStream(d), s); }
                    survived++;
                }
                catch (InvalidDataException) { survived++; } catch (NotSupportedException) { survived++; } catch (AwcNotMusicException) { survived++; }
                catch (Exception ex) { Console.WriteLine($"   exception inattendue sur {name} : {ex.GetType().Name} {ex.Message}"); }
            }
        Check(survived == total, $"fuzz AWC : {total} fichiers corrompus, uniquement des erreurs prévues ({survived}/{total})");

        // ---- écrivain Ogg Opus ----
        var seq = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        Check(OggOpusWriter.Crc("123456789"u8) == Exp32("crc_123456789"), "CRC Ogg : vecteur « 123456789 » identique à la valeur calculée par le script Python");
        Check(OggOpusWriter.Crc(seq) == Exp32("crc_0_255"), "CRC Ogg : vecteur 0..255 identique à la valeur calculée par le script Python");

        // durée d'un paquet d'après le TOC (RFC 6716 §3.1) : config = 5 bits de poids fort, code = 2 bits de poids faible
        int Ps(params byte[] p) => OggOpusWriter.PacketSamples(p);
        Check(Ps(0xFC, 0) == 960 && Ps(0x80, 0) == 120 && Ps(0x88, 0) == 240 && Ps(0x90, 0) == 480, "durée d'un paquet CELT d'après le TOC : 20 ms = 960, 2,5 ms = 120, 5 ms = 240, 10 ms = 480 échantillons");
        Check(Ps(0x00, 0) == 480 && Ps(0x08, 0) == 960 && Ps(0x10, 0) == 1920 && Ps(0x18, 0) == 2880, "durée d'un paquet SILK : 10, 20, 40 et 60 ms = 480, 960, 1920, 2880 échantillons");
        Check(Ps(0x60, 0) == 480 && Ps(0x68, 0) == 960 && Ps(0x70, 0) == 480 && Ps(0x78, 0) == 960, "durée d'un paquet hybride : 10 ms = 480, 20 ms = 960");
        Check(Ps(0xFD, 0) == 2 * 960 && Ps(0xFE, 0) == 2 * 960 && Ps(0xFF, 3) == 3 * 960 && Ps(0xFF) == 0 && Ps() == 0, "durée d'un paquet : codes 1 et 2 = deux trames, code 3 = nombre de trames de l'octet suivant (0 s'il manque)");

        // pagination : paquets de 255·k octets (segment nul de fin), pages pleines, aller-retour par le séparateur Ogg existant
        var packets = new List<byte[]>();
        foreach (var len in new[] { 1, 254, 255, 256, 510, 1275, 300, 255, 2000 }) { var p = new byte[len]; new Random(len).NextBytes(p); p[0] = 0xFC; packets.Add(p); }
        for (int i = 0; i < 300; i++) { var p = new byte[1275]; new Random(i).NextBytes(p); p[0] = 0xFC; packets.Add(p); }   // force plusieurs pages à 255 segments maximum
        using (var ms = new MemoryStream())
        {
            var w = new OggOpusWriter(ms, 7, 48000);
            foreach (var p in packets) w.Add(p);
            w.Complete();
            var parsed = OggDemux.Read(ms.ToArray());
            bool same = parsed.Packets.Count == packets.Count + 2 && Enumerable.Range(0, packets.Count).All(i => parsed.Packets[i + 2].AsSpan().SequenceEqual(packets[i]));
            Check(same && parsed.LastGranule == packets.Count * 960L && w.PacketCount == packets.Count, $"Ogg Opus : {packets.Count} paquets de 1 à 2000 octets relus à l'identique (granule final {parsed.LastGranule})");
            var raw = ms.ToArray(); int pos = 0, pages = 0; bool segOk = true, crcOk = true;
            while (pos + 27 <= raw.Length)
            {
                int nseg = raw[pos + 26]; int body = 0; for (int i = 0; i < nseg; i++) body += raw[pos + 27 + i];
                int total2 = 27 + nseg + body; segOk &= nseg <= 255;
                var page = raw.AsSpan(pos, total2).ToArray(); uint stored = BitConverter.ToUInt32(page, 22); page[22] = page[23] = page[24] = page[25] = 0;
                crcOk &= OggOpusWriter.Crc(page) == stored; pages++; pos += total2;
            }
            Check(pos == raw.Length && segOk && crcOk && pages > 10, $"Ogg Opus : {pages} pages, aucune au-dessus de 255 segments, somme de contrôle valide sur chacune");
        }
        Check(ThrowsInvalid(() => { using var ms = new MemoryStream(); new OggOpusWriter(ms, 1, 48000).Complete(); }), "Ogg Opus : flux sans paquet → erreur explicite (pas de fichier vide)");
        Check(ThrowsInvalid(() => { using var ms = new MemoryStream(); new OggOpusWriter(ms, 1, 48000).Add(new byte[70000]); }), "Ogg Opus : paquet démesuré refusé");
        using (var ms = new MemoryStream())
        {
            var w = new OggOpusWriter(ms, 1, 48000); w.Add(ReadOnlySpan<byte>.Empty); w.Add(new byte[] { 0xFC, 1, 2 });
            Check(w.PacketCount == 1 && w.Channels == 2, "Ogg Opus : paquet vide ignoré, canaux déduits du bit stéréo du TOC");
        }

        try { Directory.Delete(dir, true); } catch (IOException) { }
        RunRpf9();
    }

    static uint Adler32(byte[] d) { uint a = 1, b = 0; foreach (var x in d) { a = (a + x) % 65521; b = (b + a) % 65521; } return (b << 16) | a; }

    /// <summary>Flux zlib valide (en-tête 78 DA) dont le contenu est stocké tel quel : les octets de la charge utile sont visibles dans l'archive.</summary>
    static byte[] ZlibStored(byte[] payload)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78); ms.WriteByte(0xDA);
        ms.WriteByte(0x01); ms.Write(BitConverter.GetBytes((ushort)payload.Length)); ms.Write(BitConverter.GetBytes((ushort)~payload.Length));
        ms.Write(payload);
        var ad = Adler32(payload); ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
        return ms.ToArray();
    }

    static byte[] ZlibPacked(byte[] d) { using var ms = new MemoryStream(); using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true)) z.Write(d); return ms.ToArray(); }

    /// <summary>AWC non compressés dans un RPF9 synthétique : repérage, export brut, ouverture de bout en bout, leurres, ancien cache.</summary>
    static void RunRpf9()
    {
        var awc1 = Bytes("awc_music_2streams.awc"); var awc2 = Bytes("awc_music_bigblock.awc");
        var inside = Bytes("awc_music_bigblock.awc");                       // AWC valide, mais caché dans un flux zlib : ne doit pas compter
        var xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><root>" + new string('a', 3000) + "</root>");
        var pso = new byte[200]; "PSIN"u8.CopyTo(pso); new Random(1).NextBytes(pso.AsSpan(4));

        var rpf = new MemoryStream();
        var hdr = new byte[0x40]; Rpf9Header.Magic.CopyTo(hdr, 0);
        BitConverter.GetBytes(0x1000u).CopyTo(hdr, 4); BitConverter.GetBytes(5u).CopyTo(hdr, 0x24);
        rpf.Write(hdr); var toc = new byte[0x1000 - 0x40]; new Random(3).NextBytes(toc); for (int i = 0; i < toc.Length; i++) if (toc[i] == 0x78) toc[i] = 0; rpf.Write(toc);
        void Align() { while (rpf.Length % 16 != 0) rpf.WriteByte(0); }
        rpf.Write(ZlibPacked(xml)); Align();
        long offA = rpf.Length; rpf.Write(awc1); Align();
        rpf.Write(new byte[] { 1, 2, 3, 4, 5 });                           // remplissage : l'AWC suivant n'est pas aligné sur 16 octets
        long offB = rpf.Length; rpf.Write(awc2); Align();
        long offDecoyVersion = rpf.Length; var d1 = (byte[])awc1.Clone(); d1[4] = 2; rpf.Write(d1.AsSpan(0, 0x80)); Align();      // version 2 : refusé
        long offStored = rpf.Length; rpf.Write(ZlibStored(inside)); Align();
        rpf.Write(ZlibPacked(pso)); Align();
        var dir = TempDir("rpfawc"); var rpfPath = Path.Combine(dir, "mix.rpf"); File.WriteAllBytes(rpfPath, rpf.ToArray());
        // leurre « chunks hors archive » : un en-tête valide coupé tout à la fin du fichier, dont aucun chunk annoncé ne tient dans l'archive
        // (au milieu d'une archive, ces chunks tiendraient : un en-tête seul ne permet pas de les distinguer ; un seul chunk qui tient suffit à être accepté)
        var tail = new MemoryStream(); tail.Write(rpf.ToArray()); long offTail = tail.Length; tail.Write(awc1.AsSpan(0, 0x40));
        var tailPath = Path.Combine(dir, "tail.rpf"); File.WriteAllBytes(tailPath, tail.ToArray());

        var idx = Rpf9Indexer.Build(rpfPath, null, default);
        var kinds = idx.Entries.Select(e => e.Kind).ToList();
        var awcs = idx.Entries.Where(e => e.Kind == EntryKind.Awc).ToList();
        Check(awcs.Count == 2 && awcs[0].Offset == offA && awcs[1].Offset == offB, $"RPF9 : 2 AWC non compressés repérés, y compris à une position non alignée (0x{offA:X}, 0x{offB:X}) ; leurre de version et AWC caché dans un flux zlib ignorés");
        Check(awcs[0].InflatedSize == awc1.Length && awcs[1].InflatedSize == awc2.Length && awcs.All(e => e.StreamCount == 0 && e.CompressedSize == e.InflatedSize), "RPF9 : longueur d'un AWC = bout du dernier chunk (ici la taille exacte du fichier d'origine)");
        Check(idx.Entries.Zip(idx.Entries.Skip(1)).All(p => p.First.Offset < p.Second.Offset), "RPF9 : entrées triées par offset (zlib et AWC mêlés)");
        Check(idx.Entries.Count(e => e.Offset == offStored) == 1 && idx.Entries.First(e => e.Offset == offStored).Kind != EntryKind.Awc, "RPF9 : un AWC présent dans un flux zlib stocké reste une entrée zlib (pas de doublon)");
        Check(idx.Entries.Any(e => e.Kind == EntryKind.Xml) && idx.Entries.Any(e => e.Kind == EntryKind.Pso), "RPF9 : les entrées zlib habituelles sont toujours trouvées");
        Check(idx.Version == Rpf9Index.CurrentVersion && EntryClassifier.Extension(EntryKind.Awc) == "awc", "RPF9 : index versionné, extension .awc");
        Check(!Rpf9Indexer.Build(rpfPath, null, default, findRawAwc: false).Entries.Any(e => e.Kind == EntryKind.Awc), "RPF9 : repérage des AWC désactivable (paramètre), les entrées zlib restent identiques");
        var idxTail = Rpf9Indexer.Build(tailPath, null, default);
        Check(idxTail.Entries.Count(e => e.Kind == EntryKind.Awc) == 2, $"RPF9 : AWC annonçant des chunks au-delà de la fin du fichier refusé (en-tête à 0x{offTail:X}, 2 AWC seulement)");

        // export brut = copie exacte des octets
        using (var o1 = new MemoryStream()) { Rpf9Exporter.CopyEntryTo(rpfPath, awcs[0], o1, default); Check(o1.ToArray().AsSpan().SequenceEqual(awc1), "RPF9 : export brut d'un AWC = octets identiques au fichier d'origine"); }
        using (var o2 = new MemoryStream()) { Rpf9Exporter.CopyEntryTo(rpfPath, awcs[1], o2, default); Check(o2.ToArray().AsSpan().SequenceEqual(awc2), "RPF9 : export brut d'un AWC non aligné = octets identiques au fichier d'origine"); }

        // parcours complet comme dans l'application : dossier → RPF → AWC → flux → aperçu
        var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
        var cacheDir = TempDir("rpfawccache"); var ctx = new ContainerOpenContext(cacheDir);
        using var folder = new FolderContainer(dir);
        var rpfItem = folder.GetChildren("").First(i => i.Name == "mix.rpf");
        using var rc = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, ctx);
        var awcItems = rc.GetChildren("").Where(i => i.Extension == ".awc").ToList();
        Check(awcItems.Count == 2 && awcItems.All(i => i.Category == ResourceCategory.Audio && i.TypeLabel == "AWC") && rc.Notice!.Contains("2 AWC non compressé"), "RPF9 ouvert : 2 éléments .awc de famille Audio, avis qui le mentionne");
        Check(reg.CanOpenAsContainer(awcItems[0]), "RPF9 ouvert : un .awc d'une archive s'ouvre à son tour comme un dossier");
        using (var raw = rc.OpenRead(awcItems[0])) Check(raw.CanSeek && raw.Length == awc1.Length && ReadAll(raw).AsSpan().SequenceEqual(awc1), "RPF9 : lecture d'un AWC par vue sur le fichier (positionnable, sans copie), octets identiques");
        using var ac = reg.FindContainerProvider(awcItems[0])!.Open(rc, awcItems[0], ctx);
        var streams = ac.GetChildren("");
        var cache = new ResourceCache();
        var pv = reg.LoadPreview(ac, streams[0], cache, default);
        var expect = AudioDecoder.Decode(Bytes("opus_stereo.opus")).Audio;
        Check(streams.Count == 3 && pv is AudioContent ac2 && ac2.Audio.Samples.AsSpan(0, expect.Samples.Length).SequenceEqual(expect.Samples), "RPF9 → AWC → flux → aperçu audio : échantillons identiques au fichier Opus d'origine");
        using var ac3 = reg.FindContainerProvider(awcItems[1])!.Open(rc, awcItems[1], ctx);
        Check(ac3.GetChildren("").Count == 1, "RPF9 → second AWC (position non alignée) : ouvert, 1 flux");

        // ancien cache d'index (sans AWC, version 0) : refait au lieu d'être réutilisé
        var fi = new FileInfo(rpfPath);
        var stale = Rpf9Indexer.Build(rpfPath, null, default, findRawAwc: false); stale.Version = 0;
        var cache2 = TempDir("rpfawcstale"); IndexCache.Save(cache2, stale);
        Check(IndexCache.TryLoad(cache2, rpfPath)!.Entries.All(e => e.Kind != EntryKind.Awc), "ancien cache d'index : ne contient pas d'AWC (situation d'un utilisateur existant)");
        using var rc2 = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, new ContainerOpenContext(cache2));
        Check(rc2.GetChildren("").Count(i => i.Extension == ".awc") == 2 && IndexCache.TryLoad(cache2, rpfPath)!.Version == Rpf9Index.CurrentVersion, "ancien cache d'index : détecté périmé, index refait avec les AWC puis réenregistré en version courante");
        var prog = new SyncProgress<OperationProgress>();
        using var rc3 = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, new ContainerOpenContext(TempDir("rpfawccache3"), prog));
        for (int w = 0; w < 100 && !prog.Items.Any(p => p.Text.Contains("Recherche des AWC")); w++) Thread.Sleep(20);   // Progress<T> livre ses rapports sur le pool de threads
        Check(prog.Items.Any(p => p.Text.Contains("Recherche des AWC")), "indexation : la phase de recherche des AWC est annoncée dans la progression");

        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    static uint Exp32(string key) => Raw["_crc"].GetProperty(key).GetUInt32();
    static byte[] ReadAll(Stream s) { using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }
    static bool ThrowsNotSupported(Action a) { try { a(); return false; } catch (NotSupportedException) { return true; } }
    static bool ThrowsInvalid(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }
}
