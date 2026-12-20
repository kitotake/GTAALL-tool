using System.IO.Compression;
using System.Buffers.Binary;
using System.Text;
using GtaAll.Archives;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Imaging;
using GtaAll.Textures.Containers;
using GtaAll.Textures.Decoding;
using static T;

sealed class SyncProgress<TVal> : IProgress<TVal> { public readonly List<TVal> Items = new(); public void Report(TVal v) => Items.Add(v); }

/// <summary>Conteneur factice aux chemins hostiles : les exports ne doivent jamais sortir du dossier de destination.</summary>
sealed class HostileContainer : IResourceContainer
{
    public string Id => "hostile"; public string DisplayName => "hostile"; public string? SourceDirectory => null; public string? Notice => null;
    public static readonly string[] Paths = { "../../evil1.txt", "..\\..\\evil2.txt", "/abs/evil3.txt", "C:\\evil4.txt", "a/../../evil5.txt", "CON", "ok/fine.txt", "nul.txt", "trail. " };
    public IReadOnlyList<ResourceItem> GetChildren(string f) => Paths.Select(p => new ResourceItem(System.IO.Path.GetFileName(p.Replace('\\', '/')), p, false) { Size = 3 }).ToList();
    public IEnumerable<ResourceItem> EnumerateFiles(string f, CancellationToken ct = default) => GetChildren(f);
    public Stream OpenRead(ResourceItem item) => new MemoryStream(new byte[] { 1, 2, 3 });
    public void Dispose() { }
}

static class ResourceTests
{
    static ResourceRegistry NewRegistry(Func<ModuleId, bool>? enabled = null) { var r = new ResourceRegistry(enabled); BuiltInModules.RegisterAll(r); return r; }

    static string BuildRpf7(string path, uint encryption = 0, string compressedName = "text.txt")
    {
        byte[] text = Encoding.UTF8.GetBytes("RPF7 compressed entry");
        byte[] raw = Encoding.UTF8.GetBytes("stored entry");
        byte[] locked = Encoding.UTF8.GetBytes("protected entry");
        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, true)) deflate.Write(text);
            compressed = buffer.ToArray();
        }

        byte[] names = Encoding.UTF8.GetBytes($"root\0{compressedName}\0raw.bin\0locked.bin\0");
        uint compressedNameOffset = (uint)Encoding.UTF8.GetByteCount("root\0");
        uint rawNameOffset = compressedNameOffset + (uint)Encoding.UTF8.GetByteCount(compressedName) + 1;
        uint lockedNameOffset = rawNameOffset + (uint)Encoding.UTF8.GetByteCount("raw.bin") + 1;
        var header = new byte[Rpf7Header.Size];
        Rpf7Header.Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)names.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), encryption);

        var table = new byte[4 * 16];
        void WriteRecord(int index, ulong packed, uint size, uint flags)
        {
            var record = table.AsSpan(index * 16, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)packed);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)(packed >> 32));
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], size);
            BinaryPrimitives.WriteUInt32LittleEndian(record[12..], flags);
        }
        static ulong Packed(uint nameOffset, int storedSize, int sector) =>
            nameOffset | ((ulong)(uint)storedSize << 16) | ((ulong)(uint)sector << 40);

        WriteRecord(0, 0x7FFFFF00UL << 32, 1, 3);
        WriteRecord(1, Packed(compressedNameOffset, compressed.Length, 1), (uint)text.Length, 0);
        WriteRecord(2, Packed(rawNameOffset, 0, 2), (uint)raw.Length, 0);
        WriteRecord(3, Packed(lockedNameOffset, locked.Length, 3), (uint)locked.Length, 1);

        using var archive = new MemoryStream();
        archive.Write(header);
        archive.Write(table);
        archive.Write(names);
        archive.SetLength(1536 + compressed.Length + raw.Length + locked.Length);
        archive.Position = 512;
        archive.Write(compressed);
        archive.Position = 1024;
        archive.Write(raw);
        archive.Position = 1536;
        archive.Write(locked);
        File.WriteAllBytes(path, archive.ToArray());
        return path;
    }

    public static void Run()
    {
        var tree = Tree.Build();
        var reg = NewRegistry();
        var cacheDir = Path.Combine(tree.Root, "..", "cache_" + Guid.NewGuid().ToString("N")[..6]);

        // ---------------- registre ----------------
        Check(reg.Modules.Count == 8, "registre : 8 modules livrés");
        var png = new ResourceItem("x.png", "x.png", false); reg.Classify(png);
        var unk = new ResourceItem("x.zzz", "x.zzz", false); reg.Classify(unk);
        var zip = new ResourceItem("x.zip", "x.zip", false); reg.Classify(zip);
        Check(png.Category == ResourceCategory.Image && png.TypeLabel == "PNG" && unk.Category == ResourceCategory.Other && unk.TypeLabel == "ZZZ" && zip.Category == ResourceCategory.Archive, "classement par extension : image, inconnu, archive");
        var off = NewRegistry(id => id != ModuleId.Images);
        var png2 = new ResourceItem("y.png", "y.png", false); off.Classify(png2);
        Check(png2.Category == ResourceCategory.Other && off.FindHandler(png2, default) == null && reg.FindHandler(png, default) != null, "module désactivé : ses types sont ignorés (sans redémarrage)");
        bool dup = false; try { var r2 = new ResourceRegistry(); r2.Register(new ZipModule()); r2.Register(new DupModule()); } catch (InvalidOperationException) { dup = true; }
        Check(dup, "deux modules déclarant la même extension : refusé");
        Check(reg.ExportFormats(png).Select(f => f.Id).SequenceEqual(new[] { "raw", "bmp", "tga" }), "formats d'export d'un PNG : original, BMP, TGA (pas de conversion vers soi-même)");
        Check(reg.ExportFormats(new ResourceItem("s.ogg", "s.ogg", false)).Select(f => f.Id).SequenceEqual(new[] { "raw", "wav" }), "formats d'export d'un OGG : original, WAV");

        // ---------------- dossier ----------------
        using var folder = new FolderContainer(tree.Root);
        var kids = folder.GetChildren("");
        Check(kids.Any(k => k.IsFolder && k.Name == "img") && kids.Any(k => !k.IsFolder && k.Name == "pack.zip"), "dossier : sous-dossiers et fichiers listés");
        Check(folder.EnumerateFiles("img").Count() == 4 && folder.EnumerateFiles("").Count() == 18, "dossier : énumération récursive");
        bool trav = false; try { folder.GetChildren("../.."); } catch (InvalidOperationException) { trav = true; }
        Check(trav, "dossier : chemin virtuel avec « .. » refusé");
        var aPng = folder.GetChildren("img").First(k => k.Name == "a.png");
        using (var s = folder.OpenRead(aPng)) Check(StreamUtil.ReadAll(s, 1 << 20).AsSpan().SequenceEqual(Bytes("png_rgb8.png")), "dossier : lecture du contenu");

        // ---------------- aperçus ----------------
        var cache = new ResourceCache(64L << 20);
        PreviewContent Prev(IResourceContainer c, string path) { var it = c.GetChildren(System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "").First(k => k.Name == System.IO.Path.GetFileName(path)); reg.Classify(it); return reg.LoadPreview(c, it, cache, default); }
        var pi = Prev(folder, "img/a.png");
        Check(pi is ImageContent ic && ic.Image.Width == 13 && Sha1(ic.Image.Rgba) == M.images["png_rgb8.png"].sha1, "aperçu PNG : ImageContent aux pixels exacts");
        Check(Prev(folder, "img/b.dds") is ImageContent, "aperçu DDS : ImageContent");
        Check(Prev(folder, "snd/s.wav") is AudioContent ac && ac.Audio.Channels == 1, "aperçu WAV : AudioContent");
        Check(Prev(folder, "snd/o.opus") is AudioContent, "aperçu Opus : AudioContent");
        Check(Prev(folder, "snd/v.ogg") is AudioContent, "aperçu OGG Vorbis : AudioContent");
        Check(Prev(folder, "docs/readme.txt") is TextContent tc && tc.Text.Contains("monde") && tc.Properties.Any(p => p.Value == "UTF-8"), "aperçu texte : contenu et encodage");
        var xmlP = (TextContent)Prev(folder, "docs/data.xml");
        Check(xmlP.Syntax == "xml" && xmlP.Text.Contains("\n") && xmlP.Text.Contains("  <a"), "aperçu XML : mis en forme (indentation)");
        var jsonP = (TextContent)Prev(folder, "docs/conf.json");
        Check(jsonP.Syntax == "json" && jsonP.Text.Contains("\n  \"a\": 1"), "aperçu JSON : mis en forme");
        Check(Prev(folder, "docs/noext") is TextContent, "fichier sans extension mais textuel : repli sur l'aperçu texte");
        Check(Prev(folder, "bin/raw.bin") is HexContent hc && hc.Data.Length == 300 && hc.TotalLength == 300, "fichier binaire inconnu : vue hexadécimale");
        var cor = Prev(folder, "img/corrupt.png");
        Check(cor is InfoContent { IsError: true } && ((InfoContent)cor).Message.Length > 0, "PNG corrompu : message d'erreur, pas d'exception");
        var un = new ResourceItem("u.dds", "u.dds", false) { Unavailable = "raison X" };
        Check(reg.LoadPreview(folder, un, cache, default) is InfoContent { Message: "raison X" }, "élément indisponible : sa raison est affichée");
        var before = cache.Stats; var again = Prev(folder, "img/a.png"); var after = cache.Stats;
        Check(ReferenceEquals(pi, again) && after.Hits == before.Hits + 1, "cache : le 2e aperçu vient du cache (même instance)");
        var cts = new CancellationTokenSource(); cts.Cancel();
        bool canceled = false; try { reg.LoadPreview(folder, folder.GetChildren("img").First(k => k.Name == "c.bmp"), null, cts.Token); } catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "aperçu : annulation propagée");
        // fichier modifié -> ancienne entrée du cache non réutilisée (clé = taille)
        var changed = new ResourceItem("a.png", "img/a.png", false) { Size = 12345 }; reg.Classify(changed);
        Check(!ReferenceEquals(reg.LoadPreview(folder, changed, cache, default), pi), "cache : une taille différente donne une autre entrée");

        // ---------------- ZIP ----------------
        var ctx = new ContainerOpenContext(cacheDir);
        var provider = reg.FindContainerProvider(folder.GetChildren("").First(k => k.Name == "pack.zip"));
        Check(provider is ZipContainerProvider, "ZIP : fournisseur trouvé par extension");
        using var zc = (ZipContainer)provider!.Open(folder, folder.GetChildren("").First(k => k.Name == "pack.zip"), ctx);
        var zroot = zc.GetChildren("");
        Check(zroot.Any(k => k.IsFolder && k.Name == "tex") && zroot.Any(k => k.Name == "sound.opus") && zroot.Any(k => k.Name == "inner.zip"), "ZIP : arborescence reconstruite");
        Check(!zc.EnumerateFiles("").Any(k => k.Path.Contains("..") || k.Name == "evil.txt"), "ZIP : entrée d'évasion « ../evil.txt » ignorée");
        Check(zc.EnumerateFiles("tex").Count() == 2 && zc.GetChildren("tex/deep").Single().Name == "t2.tga", "ZIP : sous-dossiers et énumération récursive");
        Check(zroot.Any(k => k.Name == "weird:name?.txt"), "ZIP : nom exotique conservé dans la liste");
        var t1 = zc.GetChildren("tex").Single(k => k.Name == "t1.png");
        Check(t1.Size == Bytes("png_rgba8.png").Length && t1.PackedSize > 0, "ZIP : tailles décompressée et compressée");
        Check(Prev(zc, "tex/t1.png") is ImageContent, "ZIP : aperçu d'une image de l'archive");
        Check(Prev(zc, "tex/deep/t2.tga") is ImageContent, "ZIP : aperçu d'un TGA d'un sous-dossier");
        Check(Prev(zc, "sound.opus") is AudioContent, "ZIP : aperçu d'un Opus de l'archive");
        var innerItem = zroot.Single(k => k.Name == "inner.zip"); reg.Classify(innerItem);
        Check(innerItem.Category == ResourceCategory.Archive && reg.CanOpenAsContainer(innerItem), "ZIP imbriqué : reconnu comme ouvrable");
        using var inner = (ZipContainer)reg.FindContainerProvider(innerItem)!.Open(zc, innerItem, ctx);
        Check(inner.GetChildren("").Single().Name == "x.bmp" && Prev(inner, "x.bmp") is ImageContent, "ZIP imbriqué : ouvert via le cache, contenu affichable");
        bool bad = false; try { provider.Open(folder, folder.GetChildren("").First(k => k.Name == "garbage.zip"), ctx); } catch (InvalidDataException ex) { bad = ex.Message.Contains("ZIP"); }
        Check(bad, "ZIP invalide : InvalidDataException avec message clair");
        // grosse entrée : lecture indépendante, bornée à la taille déclarée
        {
            var bigZip = Path.Combine(tree.Root, "big.zip"); var payload = new byte[70 << 20]; new Random(2).NextBytes(payload.AsSpan(0, 1000));
            using (var fs = File.Create(bigZip)) using (var za = new ZipArchive(fs, ZipArchiveMode.Create)) { var e = za.CreateEntry("big.bin", CompressionLevel.Fastest); using var s = e.Open(); s.Write(payload); }
            using var bz = new ZipContainer(bigZip);
            var it = bz.GetChildren("").Single();
            using var st = bz.OpenRead(it);
            Check(!st.CanSeek && StreamUtil.ReadAll(st, 100 << 20).AsSpan().SequenceEqual(payload), "ZIP : entrée > 64 Mo lue en flux indépendant, contenu identique");
            File.Delete(bigZip);
        }

        // ---------------- RPF9 ----------------
        var rpfItem = folder.GetChildren("").First(k => k.Name == "test.rpf");
        var prog1 = new SyncProgress<OperationProgress>();
        using var rc = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, new ContainerOpenContext(cacheDir, prog1));
        var rItems = rc.GetChildren("");
        Check(rItems.Count == 3 && rItems[0].Name.EndsWith(".xml") && rItems[1].Name.EndsWith(".pso") && rItems[0].Name.StartsWith("test_"), "RPF9 : 3 entrées nommées archive_offset.extension");
        Check(rItems[0].Category == ResourceCategory.Text && rItems[1].Category == ResourceCategory.Data && rItems[0].PackedSize > 0 && rItems[0].Size == tree.RpfXml.Length, "RPF9 : famille, tailles brute et compressée");
        using (var s = rc.OpenRead(rItems[0])) Check(StreamUtil.ReadAll(s, 1 << 20).AsSpan().SequenceEqual(tree.RpfXml), "RPF9 : contenu décompressé identique à l'original");
        Check(Prev(rc, rItems[0].Name) is TextContent, "RPF9 : aperçu d'une entrée XML");
        Check(Prev(rc, rItems[1].Name) is HexContent hp && hp.Properties.Count > 0, "RPF9 : entrée PSO affichée en hexadécimal avec ses champs");
        Check(rc.Notice!.Contains("3 entrée"), "RPF9 : message d'information sur les noms indisponibles");
        var prog2 = new SyncProgress<OperationProgress>();
        using var rc2 = reg.FindContainerProvider(rpfItem)!.Open(folder, rpfItem, new ContainerOpenContext(cacheDir, prog2));
        Check(prog1.Items.Any(p => p.Text.Contains("Indexation")) && prog2.Items.Any(p => p.Text.Contains("cache")) && rc2.GetChildren("").Count == 3, "RPF9 : 2e ouverture servie par l'index en cache (sans réindexer)");
        var notRpf = folder.GetChildren("").First(k => k.Name == "notrpf9.rpf");
        bool notRpfErr = false; try { reg.FindContainerProvider(notRpf)!.Open(folder, notRpf, ctx); } catch (InvalidDataException ex) { notRpfErr = ex.Message.Contains("RPF9"); }
        Check(notRpfErr, "RPF non-RPF9 : refus explicite");

        // ---------------- RPF7 ----------------
        var rpf7Path = BuildRpf7(Path.Combine(tree.Root, "open.rpf"));
        var rpf7Item = folder.GetChildren("").Single(item => item.Name == "open.rpf");
        Check(new GtaAll.Core.Formats.Rpf9Module().Classify(rpf7Path, ".rpf").Type == GtaAll.Core.Sources.SourceType.Rpf7,
            "RPF7 : signature classée séparément de RPF9");
        using var rpf7 = reg.FindContainerProvider(rpf7Item)!.Open(folder, rpf7Item, ctx);
        var rpf7Items = rpf7.GetChildren("");
        Check(rpf7Items.Count == 3 && rpf7Items[0].Name == "text.txt" && rpf7Items[1].Name == "raw.bin",
            "RPF7 : index ouvert et fichiers listés dans l'ordre");
        using (var stream = rpf7.OpenRead(rpf7Items[0]))
            Check(Encoding.UTF8.GetString(StreamUtil.ReadAll(stream, 1 << 20)) == "RPF7 compressed entry",
                "RPF7 : entrée Deflate décompressée dans sa taille déclarée");
        using (var stream = rpf7.OpenRead(rpf7Items[1]))
            Check(Encoding.UTF8.GetString(StreamUtil.ReadAll(stream, 1 << 20)) == "stored entry",
                "RPF7 : entrée stockée lue sans modification");
        Check(rpf7Items[2].Unavailable?.Contains("protégée") == true, "RPF7 : entrée chiffrée signalée");
        bool encryptedEntryRefused = false;
        try { rpf7.OpenRead(rpf7Items[2]); } catch (NotSupportedException) { encryptedEntryRefused = true; }
        Check(encryptedEntryRefused, "RPF7 : entrée chiffrée refusée sans déchiffrement");

        var protectedPath = BuildRpf7(Path.Combine(tree.Root, "protected.rpf"), 0x0FEFFFFF);
        var protectedItem = folder.GetChildren("").Single(item => item.Name == "protected.rpf");
        var protectedClass = new GtaAll.Core.Formats.Rpf9Module().Classify(protectedPath, ".rpf");
        Check(protectedClass.Type == GtaAll.Core.Sources.SourceType.RpfOther && protectedClass.Status.Contains("protégé"),
            "RPF7 : index protégé clairement classé comme non indexable");
        bool protectedIndexRefused = false;
        try { reg.FindContainerProvider(protectedItem)!.Open(folder, protectedItem, ctx); }
        catch (NotSupportedException ex) { protectedIndexRefused = ex.Message.Contains("protégé"); }
        Check(protectedIndexRefused, "RPF7 : index protégé refusé avec un message explicite");

        var traversalPath = BuildRpf7(Path.Combine(tree.Root, "traversal.rpf"), compressedName: "../evil.txt");
        var traversalItem = folder.GetChildren("").Single(item => item.Name == "traversal.rpf");
        using var traversal = reg.FindContainerProvider(traversalItem)!.Open(folder, traversalItem, ctx);
        var traversalItems = traversal.GetChildren("");
        Check(traversalItems.Count == 3 && traversalItems.All(item => item.Path == item.Name && !item.Name.Contains('/') && !item.Name.Contains('\\')),
            "RPF7 : nom d'évasion listé sans séparateur (aucun chemin ne peut sortir du dossier d'export)");
        bool traversalRefused = false;
        try { traversal.OpenRead(traversalItems[0]); } catch (InvalidDataException) { traversalRefused = true; }
        Check(traversalRefused && traversalItems[0].Unavailable?.Contains("séparateur") == true && traversalItems[1].Unavailable == null,
            "RPF7 : nom d'évasion marqué indisponible et illisible, autres entrées intactes");

        // ---------------- TTPF ----------------
        var ttItem = folder.GetChildren("").First(k => k.Name == "synth.ttpf");
        using var tt = reg.FindContainerProvider(ttItem)!.Open(folder, ttItem, ctx);
        var tItems = tt.GetChildren("");
        Check(tItems.Count == 2 && tItems[0].Unavailable == null && tItems[1].Unavailable != null && tItems[1].Unavailable!.Contains("BCPack"), "TTPF : 2 textures, la seconde (BCPack) marquée indisponible avec sa raison");
        Check(tItems[0].Name.EndsWith(".dds") && tItems[0].Category == ResourceCategory.Image && tItems[0].Size == 148 + 64 && tItems[0].Detail!.Contains("8×8"), "TTPF : texture présentée comme .dds (taille, détail)");
        var tp = reg.LoadPreview(tt, tItems[0], cache, default);
        bool gray = tp is ImageContent tic && tic.Image.Width == 8 && Enumerable.Range(0, 64).All(i => tic.Image.Rgba[i * 4] == tree.TtpfGradient[i] && tic.Image.Rgba[i * 4 + 3] == 255);
        Check(gray, "TTPF : aperçu = dégradé exact (désentrelacement Gfx10 + DDS + décodage)");
        Check(reg.LoadPreview(tt, tItems[1], cache, default) is InfoContent { IsError: false }, "TTPF : texture BCPack -> message, jamais d'image fausse");
        using (var s = tt.OpenRead(tItems[0])) { var dds = StreamUtil.ReadAll(s, 1 << 20); Check(dds.AsSpan(0, 4).SequenceEqual("DDS "u8) && dds.Length == 148 + 64, "TTPF : OpenRead produit un DDS valide"); }
        bool unavailThrows = false; try { tt.OpenRead(tItems[1]); } catch (NotSupportedException) { unavailThrows = true; }
        Check(unavailThrows, "TTPF : OpenRead d'une texture indisponible -> NotSupportedException");

        // ---------------- export ----------------
        var exp = new BatchExporter(reg);
        var allFormats = new Dictionary<ResourceCategory, string> { [ResourceCategory.Image] = "png", [ResourceCategory.Audio] = "wav" };
        var out1 = TempDir("out1");
        var folderItems = new[] { folder.GetChildren("").First(k => k.Name == "img"), folder.GetChildren("").First(k => k.Name == "snd"), folder.GetChildren("").First(k => k.Name == "docs") };
        var res1 = new BatchExporter(reg).Run(folder, folderItems, new BatchExportOptions(out1, allFormats), null, default);
        // img: a.png(copié tel quel), b.dds->png, c.bmp->png, corrupt.png(copié: même extension) ; snd: s.wav(copie), o.opus->wav, v.ogg->wav ; docs: 4 fichiers bruts
        Check(res1.Failed == 0 && res1.Succeeded == 4 + 3 + 4 && !res1.Cancelled, $"export en lot (dossiers) : 11 fichiers, 0 échec (obtenu {res1.Succeeded}/{res1.Failed})");
        Check(File.Exists(Path.Combine(out1, "img", "b.png")) && File.Exists(Path.Combine(out1, "img", "c.png")) && !File.Exists(Path.Combine(out1, "img", "b.dds")), "export : DDS et BMP convertis en PNG, arborescence conservée");
        Check(Sha1(ImageDecoding.Decode(File.ReadAllBytes(Path.Combine(out1, "img", "b.png")), ".png").Image.Rgba) == M.images["dds_argb8.dds"].sha1, "export DDS -> PNG : pixels identiques à l'image d'origine");
        Check(Sha1(ImageDecoding.Decode(File.ReadAllBytes(Path.Combine(out1, "img", "c.png")), ".png").Image.Rgba) == M.images["bmp_rgb24.bmp"].sha1, "export BMP -> PNG : pixels identiques");
        Check(File.ReadAllBytes(Path.Combine(out1, "img", "a.png")).AsSpan().SequenceEqual(Bytes("png_rgb8.png")), "export : un PNG reste copié tel quel (octets identiques)");
        var wavOut = GtaAll.Audio.Codecs.AudioDecoder.Decode(File.ReadAllBytes(Path.Combine(out1, "snd", "o.wav")));
        Check(wavOut.Format == "WAV" && wavOut.Audio.SampleRate == 48000 && File.Exists(Path.Combine(out1, "snd", "v.wav")), "export : Opus et Vorbis convertis en WAV lisibles");
        Check(File.ReadAllText(Path.Combine(out1, "docs", "readme.txt")).Contains("monde") && File.Exists(Path.Combine(out1, "docs", "noext")), "export : texte copié tel quel, fichier sans extension compris");
        Check(Directory.GetFiles(out1, "*.part", SearchOption.AllDirectories).Length == 0, "export : aucun fichier .part résiduel");

        // formats par défaut = original
        var out2 = TempDir("out2");
        var res2 = exp.Run(folder, new[] { folderItems[0] }, new BatchExportOptions(out2, new Dictionary<ResourceCategory, string>()), null, default);
        Check(res2.Succeeded == 4 && File.Exists(Path.Combine(out2, "img", "b.dds")), "export sans conversion : originaux copiés");

        // à plat + collisions de noms (img/a.png et img2/a.png)
        var out3 = TempDir("out3");
        var res3 = exp.Run(folder, new[] { folderItems[0], folder.GetChildren("").First(k => k.Name == "img2") }, new BatchExportOptions(out3, new Dictionary<ResourceCategory, string>(), KeepStructure: false), null, default);
        Check(res3.Succeeded == 5 && Directory.GetFiles(out3).Length == 5 && File.Exists(Path.Combine(out3, "a (2).png")), "export à plat : homonymes renommés « (2) », rien d'écrasé");

        // politiques de conflit
        var out4 = TempDir("out4"); var opt = new BatchExportOptions(out4, new Dictionary<ResourceCategory, string>());
        exp.Run(folder, new[] { folderItems[2] }, opt, null, default);
        var r4a = exp.Run(folder, new[] { folderItems[2] }, opt with { Conflict = ConflictPolicy.Skip }, null, default);
        Check(r4a.Skipped == 4 && r4a.Succeeded == 0, "conflit « ignorer » : fichiers existants laissés");
        var r4b = exp.Run(folder, new[] { folderItems[2] }, opt with { Conflict = ConflictPolicy.Rename }, null, default);
        Check(r4b.Succeeded == 4 && File.Exists(Path.Combine(out4, "docs", "readme (2).txt")), "conflit « renommer » : copies numérotées");
        File.WriteAllText(Path.Combine(out4, "docs", "readme.txt"), "ANCIEN");
        var r4c = exp.Run(folder, new[] { folderItems[2] }, opt with { Conflict = ConflictPolicy.Overwrite }, null, default);
        Check(r4c.Succeeded == 4 && File.ReadAllText(Path.Combine(out4, "docs", "readme.txt")).Contains("monde"), "conflit « écraser » : contenu remplacé");

        // ZIP : noms invalides assainis, aucune évasion
        var out5 = TempDir("out5");
        var rz = exp.Run(zc, zc.GetChildren("").ToList(), new BatchExportOptions(out5, allFormats), null, default);
        var written = Directory.GetFiles(out5, "*", SearchOption.AllDirectories);
        Check(rz.Failed <= 1 && written.All(w => Path.GetFullPath(w).StartsWith(Path.GetFullPath(out5))) && !File.Exists(Path.Combine(Path.GetDirectoryName(out5)!, "evil.txt")), "export ZIP : tous les fichiers sous le dossier de sortie");
        Check(written.Any(w => Path.GetFileName(w) == "weird_name_.txt") && File.Exists(Path.Combine(out5, "tex", "deep", "t2.png")) && File.Exists(Path.Combine(out5, "tex", "t1.png")), "export ZIP : nom invalide assaini, sous-dossiers recréés, TGA -> PNG");
        Check(File.Exists(Path.Combine(out5, "inner.zip")) && File.Exists(Path.Combine(out5, "sound.wav")), "export ZIP : archive imbriquée copiée telle quelle, Opus -> WAV");

        // chemins hostiles
        var out6 = Path.Combine(TempDir("out6"), "dest"); Directory.CreateDirectory(out6);
        var host = new HostileContainer();
        var rh = exp.Run(host, host.GetChildren(""), new BatchExportOptions(out6, new Dictionary<ResourceCategory, string>()), null, default);
        var parent = Path.GetDirectoryName(out6)!;
        var all6 = Directory.GetFiles(parent, "*", SearchOption.AllDirectories);
        Check(rh.Failed == 0 && all6.All(f => Path.GetFullPath(f).StartsWith(Path.GetFullPath(out6) + Path.DirectorySeparatorChar)) && all6.Length == HostileContainer.Paths.Length,
              $"chemins hostiles (.., absolus, lecteur, noms réservés) : {all6.Length} fichiers, tous sous le dossier de sortie");
        Check(!File.Exists("/abs/evil3.txt") && !File.Exists(Path.Combine(parent, "evil1.txt")), "chemins hostiles : rien écrit hors destination");

        // TTPF : 1 succès, 1 échec explicite
        var out7 = TempDir("out7");
        var r7 = exp.Run(tt, tItems.ToList(), new BatchExportOptions(out7, allFormats), null, default);
        Check(r7.Succeeded == 1 && r7.Failed == 1 && r7.Failures[0].Reason.Contains("BCPack") && Directory.GetFiles(out7, "*.png").Length == 1, "export TTPF : texture décodable en PNG, texture BCPack signalée en échec");
        Check(Sha1(ImageDecoding.Decode(File.ReadAllBytes(Directory.GetFiles(out7, "*.png")[0]), ".png").Image.Rgba[..16]) == Sha1(tree.TtpfGradient.Take(4).SelectMany(v => new byte[] { v, v, v, 255 }).ToArray()), "export TTPF -> PNG : pixels du dégradé");

        // annulation
        var out8 = TempDir("out8"); var cts8 = new CancellationTokenSource(); cts8.Cancel();
        var r8 = exp.Run(folder, new[] { folderItems[0] }, new BatchExportOptions(out8, allFormats), null, cts8.Token);
        Check(r8.Cancelled && r8.Succeeded == 0, "export : annulation avant démarrage");
        var out9 = TempDir("out9"); var cts9 = new CancellationTokenSource(); int reports = 0;
        var r9 = exp.Run(folder, new[] { folderItems[0], folderItems[1], folderItems[2] }, new BatchExportOptions(out9, allFormats), new SyncProgress2(p => { if (++reports == 3) cts9.Cancel(); }), cts9.Token);
        Check(r9.Cancelled && r9.Succeeded > 0 && r9.Succeeded < 11, $"export : annulation en cours de lot ({r9.Succeeded} fichiers déjà écrits conservés)");

        // dossier source interdit comme sortie
        var inside = Path.Combine(tree.Root, "export_ici");
        bool refused = false; try { exp.Run(folder, new[] { folderItems[2] }, new BatchExportOptions(inside, allFormats), null, default); } catch (Exception) { refused = true; }
        Check(refused && !Directory.Exists(inside), "export : dossier de sortie dans la source refusé, rien créé");

        // un format de conversion défaillant : échec isolé, le lot continue
        var out10 = TempDir("out10");
        File.WriteAllBytes(Path.Combine(tree.Root, "img", "broken.bmp"), new byte[] { (byte)'B', (byte)'M', 1, 2, 3 });
        var r10 = exp.Run(folder, new[] { folderItems[0] }, new BatchExportOptions(out10, allFormats), null, default);
        Check(r10.Failed == 1 && r10.Failures[0].Path.EndsWith("broken.bmp") && r10.Succeeded >= 4 && !File.Exists(Path.Combine(out10, "img", "broken.png")) && !File.Exists(Path.Combine(out10, "img", "broken.png.part")), "export : fichier illisible = 1 échec isolé, pas de fichier partiel, le reste est exporté");
        File.Delete(Path.Combine(tree.Root, "img", "broken.bmp"));

        // export individuel
        var single = Path.Combine(TempDir("single"), "sub", "one.bmp");
        exp.ExportOne(folder, aPng, reg.ExportFormats(aPng).First(f => f.Id == "bmp"), single);
        Check(Sha1(ImageDecoding.Decode(File.ReadAllBytes(single), ".bmp").Image.Rgba) == M.images["png_rgb8.png"].sha1, "export individuel PNG -> BMP vers un chemin choisi (dossier créé)");
        bool unavailEx = false; try { exp.ExportOne(folder, un, reg.ExportFormats(un)[0], Path.Combine(TempDir("x"), "u.dds")); } catch (InvalidOperationException) { unavailEx = true; }
        Check(unavailEx, "export individuel d'un élément indisponible : refusé avec sa raison");

        // ---------------- noms de fichiers ----------------
        Check(FileNames.SanitizeSegment("a:b*c?.txt") == "a_b_c_.txt" && FileNames.SanitizeSegment("CON") == "_CON" && FileNames.SanitizeSegment("nul.txt") == "_nul.txt" && FileNames.SanitizeSegment("..") == "_" && FileNames.SanitizeSegment("  ") == "_" && FileNames.SanitizeSegment("fin. ") == "fin", "noms : caractères interdits, réservés, points/espaces finaux");
        var longName = new string('x', 300) + ".dds"; var ls = FileNames.SanitizeSegment(longName);
        Check(ls.Length <= 120 && ls.EndsWith(".dds"), "noms : longueur bornée, extension conservée");
        var rootX = TempDir("safe");
        Check(FileNames.SafeCombine(rootX, "../../x/y.txt").StartsWith(rootX) && FileNames.SafeCombine(rootX, "/etc/passwd").StartsWith(rootX) && FileNames.SafeCombine(rootX, "").StartsWith(rootX), "SafeCombine : toujours à l'intérieur de la racine");
        var existing = Path.Combine(rootX, "f.txt"); File.WriteAllText(existing, "x");
        Check(FileNames.Unique(existing).EndsWith("f (2).txt"), "Unique : numérotation");
        Check(FileNames.SanitizeSegment("aux.tar.gz") == "_aux.tar.gz" && FileNames.SanitizeSegment("NUL.foo.bar") == "_NUL.foo.bar" && FileNames.SanitizeSegment("COM\u00B9.txt") == "_COM\u00B9.txt"
            && FileNames.SanitizeSegment("con .txt") == "_con .txt" && FileNames.SanitizeSegment("auxiliary.txt") == "auxiliary.txt" && FileNames.SanitizeSegment(".nul") == ".nul" && FileNames.SanitizeSegment("a.aux") == "a.aux",
            "FileNames : un nom réservé suivi de plusieurs extensions est assaini (P7-5) ; les noms voisins ne le sont pas");

        // ---------------- cache LRU ----------------
        var c = new ResourceCache(100);
        c.Put("a", "A", 40); c.Put("b", "B", 40); c.TryGet<string>("a", out _); c.Put("c", "C", 40);
        Check(c.TryGet<string>("a", out _) && !c.TryGet<string>("b", out _) && c.TryGet<string>("c", out _), "cache LRU : le moins récemment utilisé est évincé");
        c.Put("big", "X", 1000);
        Check(!c.TryGet<string>("big", out _) && c.Stats.Bytes <= 100, "cache : un élément plus gros que le budget n'est pas mémorisé");
        c.Budget = 40;
        Check(c.Stats.Entries == 1 && c.Stats.Bytes <= 40, "cache : réduire le budget évince immédiatement");
        c.Clear(); c.Put("z|1", "1", 1); c.Put("z|2", "2", 1); c.Put("y|1", "3", 1);
        Check(c.RemoveByPrefix("z|") == 2 && c.Stats.Entries == 1, "cache : suppression par préfixe");
        var st2 = new ResourceCache(1 << 20); st2.TryGet<string>("nope", out _); st2.Put("k", "v", 1); st2.TryGet<string>("k", out _);
        Check(st2.Stats.Hits == 1 && st2.Stats.Misses == 1 && Math.Abs(st2.Stats.HitRate - 0.5) < 1e-9, "cache : statistiques (succès, échecs, taux)");
        var par = new ResourceCache(10_000); Parallel.For(0, 2000, i => { par.Put("k" + (i % 50), i, 10); par.TryGet<object>("k" + (i % 50), out _); });
        Check(par.Stats.Bytes <= 10_000 && par.Stats.Entries <= 50, "cache : accès concurrents sans corruption");
        var typed = new ResourceCache(); typed.Put("t", "texte", 1);
        Check(!typed.TryGet<byte[]>("t", out _), "cache : une valeur d'un autre type n'est jamais renvoyée");
    }

    sealed class SyncProgress2 : IProgress<BatchProgress> { readonly Action<BatchProgress> _a; public SyncProgress2(Action<BatchProgress> a) => _a = a; public void Report(BatchProgress v) => _a(v); }

    sealed class DupModule : IResourceModule
    {
        public ModuleId Id => (ModuleId)1001;
        public IReadOnlyCollection<string> Extensions => new[] { ".zip" };
        public IReadOnlyList<ResourceTypeInfo> KnownTypes => new[] { new ResourceTypeInfo(".zip", "dup", ResourceCategory.Archive) };
        public GtaAll.Core.Modules.SourceClassification Classify(string path, string extension) => new(GtaAll.Core.Sources.SourceType.Unknown, "");
        public GtaAll.Core.Formats.InspectionResult? Inspect(GtaAll.Core.Sources.SourceFile file) => null;
    }
}
