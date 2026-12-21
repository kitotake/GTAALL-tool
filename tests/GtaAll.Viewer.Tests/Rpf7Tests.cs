using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using GtaAll.Archives;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// RPF7 (fiches P7-1, P7-2, P7-9) : lecture complète ou erreur explicite, entrée anormale isolée sans perdre l'archive,
/// erreurs de structure toujours refusées, fuzz sur archives corrompues. Archives synthétiques uniquement :
/// ces tests prouvent la cohérence du code, pas la conformité avec les archives du jeu.
/// </summary>
static class Rpf7Tests
{
    /// <summary>Une entrée de fichier à écrire. Size = taille déclarée (champ C), PackedField = taille stockée (0 = non compressé), Flag = champ D.</summary>
    sealed record Spec(string Name, byte[] Payload, uint Size, uint PackedField = 0, uint Flag = 0)
    {
        public byte[]? NameBytes { get; init; }
        public uint? NameOffset { get; init; }
        /// <summary>Secteur imposé (charge utile non écrite) : plages hors fichier ou posées sur l'index.</summary>
        public long? Sector { get; init; }
        /// <summary>Enregistrement brut (packed, c, d) à la place de celui d'un fichier : dossiers, cycles.</summary>
        public (ulong Packed, uint C, uint D)? RawRecord { get; init; }
    }

    static string Build(string path, Spec[] files, int? rootChildren = null, bool rootIsDirectory = true, int? cutAt = null)
    {
        var names = new MemoryStream();
        names.Write("root\0"u8);
        var offsets = new uint[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            offsets[i] = (uint)names.Length;
            names.Write(files[i].NameBytes ?? Encoding.UTF8.GetBytes(files[i].Name));
            names.WriteByte(0);
        }

        int count = files.Length + 1;
        long indexEnd = Rpf7Header.Size + count * 16L + names.Length;
        long nextSector = (indexEnd + 511) / 512;
        var table = new byte[count * 16];
        void Record(int index, ulong packed, uint c, uint d)
        {
            var span = table.AsSpan(index * 16, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)packed);
            BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(packed >> 32));
            BinaryPrimitives.WriteUInt32LittleEndian(span[8..], c);
            BinaryPrimitives.WriteUInt32LittleEndian(span[12..], d);
        }

        if (rootIsDirectory) Record(0, 0x7FFFFF00UL << 32, 1, (uint)(rootChildren ?? files.Length));
        else Record(0, 0, 4, 0);

        var placed = new List<(long Offset, byte[] Data)>();
        for (int i = 0; i < files.Length; i++)
        {
            var f = files[i];
            if (f.RawRecord is { } rawRecord) { Record(i + 1, rawRecord.Packed, rawRecord.C, rawRecord.D); continue; }
            long sector;
            if (f.Sector is { } forced) sector = forced;
            else
            {
                sector = nextSector;
                nextSector += Math.Max(1, (f.Payload.Length + 511) / 512);
                placed.Add((sector * 512, f.Payload));
            }
            ulong packed = (f.NameOffset ?? offsets[i]) | ((ulong)f.PackedField << 16) | ((ulong)sector << 40);
            Record(i + 1, packed, f.Size, f.Flag);
        }

        long end = Math.Max(indexEnd, placed.Count == 0 ? 0 : placed.Max(p => p.Offset + p.Data.Length));
        var image = new byte[end];
        var header = new byte[Rpf7Header.Size];
        Rpf7Header.Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)names.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 0);
        header.CopyTo(image, 0);
        table.CopyTo(image, Rpf7Header.Size);
        names.ToArray().CopyTo(image, Rpf7Header.Size + table.Length);
        foreach (var (offset, data) in placed) data.CopyTo(image, (int)offset);
        File.WriteAllBytes(path, cutAt is { } cut ? image[..cut] : image);
        return path;
    }

    static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, true)) deflate.Write(data);
        return buffer.ToArray();
    }

    static byte[] ReadAll(IResourceContainer container, ResourceItem item)
    {
        using var stream = container.OpenRead(item);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Lit par petits blocs avec Read(byte[]) : l'autre surcharge doit lever la même erreur.</summary>
    static int ReadByArray(IResourceContainer container, ResourceItem item)
    {
        using var stream = container.OpenRead(item);
        var buffer = new byte[7];
        int total = 0, read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) total += read;
        return total;
    }

    static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    static bool Throws<TEx>(Action action, out string message) where TEx : Exception
    {
        try { action(); message = ""; return false; }
        catch (TEx ex) { message = ex.Message; return true; }
    }

    static bool Expected(Exception ex) => ex is InvalidDataException or NotSupportedException or EndOfStreamException;

    /// <summary>(ouverte ?, anomalie) : une anomalie est toute exception hors des erreurs prévues, ou une entrée indisponible qui s'ouvre.</summary>
    static (bool Opened, string? Unexpected) FuzzOne(string path)
    {
        try
        {
            using var container = new Rpf7Container(path);
            foreach (var item in container.EnumerateFiles(""))
            {
                try
                {
                    using var stream = container.OpenRead(item);
                    if (item.Unavailable != null) return (true, $"entrée indisponible ouverte sans erreur : {item.Path}");
                    var buffer = new byte[8192];
                    long total = 0;
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0 && (total += read) < (8 << 20)) { }
                }
                catch (Exception ex) when (Expected(ex)) { }
            }
            return (true, null);
        }
        catch (Exception ex) when (Expected(ex)) { return (false, null); }
        catch (Exception ex) { return (false, ex.GetType().Name + " : " + ex.Message); }
    }

    public static void Run()
    {
        string dir = TempDir("rpf7");
        byte[] text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 60).Select(i => $"ligne {i} de l'entrée RPF7 compressée\n")));
        byte[] packed = Deflate(text);
        byte[] raw = Encoding.UTF8.GetBytes("stored entry");
        uint tl = (uint)text.Length, pl = (uint)packed.Length, rl = (uint)raw.Length;

        // ---------------- P7-1 : jamais de contenu tronqué en silence ----------------
        string shortPath = Build(Path.Combine(dir, "short.rpf"), new[]
        {
            new Spec("ok.txt", packed, tl, pl),
            new Spec("declares_more.txt", packed, tl + 100, pl),
            new Spec("cut_stream.txt", packed[..(packed.Length / 2)], tl, pl / 2),
            new Spec("stored.bin", raw, rl),
        });
        using (var c = new Rpf7Container(shortPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 4 && items.All(i => i.Unavailable == null), "RPF7 : 4 entrées listées, aucune marquée indisponible");
            Check(Same(ReadAll(c, items[0]), text), "RPF7 : entrée Deflate complète relue à l'identique");
            Check(Throws<InvalidDataException>(() => ReadAll(c, items[1]), out var shortMessage) && shortMessage.Contains("tronquée"),
                "RPF7 : Deflate plus court que la taille déclarée -> erreur explicite (CopyTo)");
            Check(Throws<InvalidDataException>(() => ReadByArray(c, items[1]), out _),
                "RPF7 : même erreur par Read(byte[]) (aucune surcharge ne contourne le contrôle)");
            Check(Throws<InvalidDataException>(() => ReadAll(c, items[2]), out _), "RPF7 : flux compressé coupé -> erreur explicite");
            Check(Same(ReadAll(c, items[3]), raw), "RPF7 : entrée stockée inchangée");
        }

        // ---------------- P7-2 : une entrée anormale ne fait plus échouer l'archive ----------------
        string flagPath = Build(Path.Combine(dir, "flag.rpf"), new[]
        {
            new Spec("a.txt", packed, tl, pl),
            new Spec("bad_flag.bin", raw, rl, 0, Flag: 2),
            new Spec("c.bin", raw, rl),
        });
        using (var c = new Rpf7Container(flagPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[1].Unavailable?.Contains("inconnu") == true && items[0].Unavailable == null && items[2].Unavailable == null,
                "RPF7 : drapeau D > 1 -> seule cette entrée est indisponible (3 listées)");
            Check(Same(ReadAll(c, items[0]), text) && Same(ReadAll(c, items[2]), raw), "RPF7 : les 2 autres entrées restent lisibles");
            Check(Throws<InvalidDataException>(() => c.OpenRead(items[1]), out var flagMessage) && flagMessage.Contains("inconnu"),
                "RPF7 : lecture de l'entrée anormale refusée (InvalidDataException)");
            Check(c.Notice!.Contains("1 entrée(s) anormale(s)"), "RPF7 : le bandeau d'information compte les entrées anormales");
        }

        string dupPath = Build(Path.Combine(dir, "dup.rpf"), new[]
        {
            new Spec("Data.txt", raw, rl), new Spec("dATA.txt", raw, rl), new Spec("other.bin", raw, rl),
        });
        using (var c = new Rpf7Container(dupPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[0].Unavailable == null && items[1].Unavailable?.Contains("doublon") == true && items[2].Unavailable == null,
                "RPF7 : deux noms identiques à la casse près -> le second est indisponible, l'archive s'ouvre");
            Check(items.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3 && Same(ReadAll(c, items[0]), raw) && Same(ReadAll(c, items[2]), raw),
                "RPF7 : chemins tous distincts, entrées saines lisibles");
        }

        string rangePath = Build(Path.Combine(dir, "range.rpf"), new[]
        {
            new Spec("ok.bin", raw, rl),
            new Spec("outside.bin", raw, rl) { Sector = 0x7FFF },
            new Spec("on_index.bin", raw, rl) { Sector = 0 },
        });
        using (var c = new Rpf7Container(rangePath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[0].Unavailable == null && items[1].Unavailable?.Contains("hors du fichier") == true && items[2].Unavailable?.Contains("hors du fichier") == true,
                "RPF7 : plage hors fichier ou chevauchant l'index -> entrée indisponible");
            Check(Same(ReadAll(c, items[0]), raw), "RPF7 : l'entrée saine voisine reste lisible");
        }

        string sepPath = Build(Path.Combine(dir, "sep.rpf"), new[]
        {
            new Spec("../evil.txt", raw, rl), new Spec("..\\evil2.txt", raw, rl), new Spec("good.bin", raw, rl),
        });
        using (var c = new Rpf7Container(sepPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items.All(i => i.Path == i.Name && !i.Name.Contains('/') && !i.Name.Contains('\\')),
                "RPF7 : nom avec séparateur -> aucun séparateur dans les noms ni chemins listés (pas d'évasion)");
            Check(items[0].Unavailable?.Contains("séparateur") == true && items[1].Unavailable?.Contains("séparateur") == true && items[2].Unavailable == null,
                "RPF7 : nom avec séparateur -> entrée indisponible avec la raison");
            Check(Throws<InvalidDataException>(() => c.OpenRead(items[0]), out _) && Same(ReadAll(c, items[2]), raw),
                "RPF7 : lecture du nom d'évasion refusée, entrée saine lisible");
        }

        string namePath = Build(Path.Combine(dir, "names.rpf"), new[]
        {
            new Spec("x", raw, rl) { NameBytes = new byte[] { 0xFF, 0xFE, 0x41 } },
            new Spec("y", raw, rl) { NameOffset = 60000 },
            new Spec("fine.bin", raw, rl),
        });
        using (var c = new Rpf7Container(namePath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[0].Unavailable?.Contains("UTF-8") == true && items[1].Unavailable?.Contains("hors de la table") == true && items[2].Unavailable == null,
                "RPF7 : nom UTF-8 invalide ou décalage hors table -> entrée indisponible, archive ouverte");
            Check(items[0].Name.StartsWith("entrée_") && items[1].Name.StartsWith("entrée_") && Same(ReadAll(c, items[2]), raw),
                "RPF7 : noms de remplacement lisibles, entrée saine lisible");
        }

        // P7-5 : un nom valide dans l'archive mais interdit sous Windows reste lisible ; l'export l'assainit
        string winPath = Build(Path.Combine(dir, "win.rpf"), new[]
        {
            new Spec("aux.txt", raw, rl), new Spec("trail. ", raw, rl), new Spec("fine.bin", raw, rl),
            new Spec("q?x.bin", raw, rl), new Spec("nul.tar.gz", raw, rl), new Spec("a:b.bin", raw, rl),
        });
        using (var c = new Rpf7Container(winPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 6 && items.All(i => i.Unavailable == null), "RPF7 : nom réservé Windows, point ou espace final, caractère interdit -> entrée lisible (P7-5)");
            Check(items[0].Name == "aux.txt" && items[1].Name == "trail. " && items[3].Name == "q?x.bin" && items[4].Name == "nul.tar.gz" && items[5].Name == "a:b.bin",
                "RPF7 : le nom d'origine reste affiché dans l'explorateur");
            Check(items[0].Detail!.Contains("exporté sous « _aux.txt »") && items[1].Detail!.Contains("exporté sous « trail »") && items[3].Detail!.Contains("exporté sous « q_x.bin »")
                && items[4].Detail!.Contains("exporté sous « _nul.tar.gz »") && items[5].Detail!.Contains("exporté sous « a_b.bin »") && !items[2].Detail!.Contains("exporté"),
                "RPF7 : le détail annonce le nom d'export assaini, et rien pour un nom sain");
            Check(c.Notice!.Contains("5 entrée(s) au nom interdit sous Windows") && !c.Notice.Contains("anormale"), "RPF7 : l'avis compte les entrées renommées à l'export, sans les prendre pour des anomalies");
            Check(items.All(i => Same(ReadAll(c, i), raw)), "RPF7 : ces entrées se lisent comme les autres");
        }
        {
            using var c = new Rpf7Container(winPath);
            var registry = new ResourceRegistry(); GtaAll.BuiltIn.BuiltInModules.RegisterAll(registry);
            string outDir = TempDir("rpf7_export");
            var result = new BatchExporter(registry).Run(c, c.GetChildren(""), new BatchExportOptions(outDir, new Dictionary<ResourceCategory, string>()), null, default);
            var written = Directory.GetFiles(outDir).Select(f => Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            var expectedNames = new[] { "_aux.txt", "_nul.tar.gz", "a_b.bin", "fine.bin", "q_x.bin", "trail" };
            Check(result.Failed == 0 && result.Succeeded == 6 && written.SequenceEqual(expectedNames), "RPF7 : export en lot sous des noms Windows valides (" + string.Join(", ", written) + ")");
            Check(Directory.GetFiles(outDir).All(f => Same(File.ReadAllBytes(f), raw)), "RPF7 : les fichiers exportés ont le contenu exact des entrées");
            Check(Directory.GetDirectories(outDir).Length == 0 && Directory.GetFiles(Path.GetDirectoryName(outDir)!, "*aux*").Length == 0, "RPF7 : rien n'est écrit en dehors du dossier de sortie");
        }
        // ce qui reste inutilisable : un caractère de contrôle ou un nom vide dans l'archive elle-même
        string ctlPath = Build(Path.Combine(dir, "control.rpf"), new[]
        {
            new Spec("ctl\u0001.bin", raw, rl), new Spec("fine.bin", raw, rl), new Spec("..", raw, rl),
        });
        using (var c = new Rpf7Container(ctlPath))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[0].Unavailable != null && items[0].Unavailable!.Contains("caractère de contrôle") && items[1].Unavailable == null && items[2].Unavailable != null,
                "RPF7 : un caractère de contrôle ou « .. » dans un nom rend toujours l'entrée indisponible (P7-5 ne change que les noms Windows)");
            Check(!c.Notice!.Contains("nom interdit sous Windows") && Same(ReadAll(c, items[1]), raw), "RPF7 : ces deux cas ne comptent pas comme noms Windows ; l'entrée saine reste lisible");
        }

        // P7-8 : signature inconnue -> un message qui dit ce qui a été lu et ce qui est reconnu
        {
            string sigDir = TempDir("rpf_signature");
            File.WriteAllBytes(Path.Combine(sigDir, "other.rpf"), new byte[] { 0x38, 0x46, 0x50, 0x52, 1, 2, 3, 4 });           // « 8FPR »
            File.WriteAllBytes(Path.Combine(sigDir, "reversed7.rpf"), new byte[] { 0x52, 0x50, 0x46, 0x37, 0, 0, 0, 0 });      // « RPF7 » dans l'ordre des octets
            File.WriteAllBytes(Path.Combine(sigDir, "reversed9.rpf"), new byte[] { 0x52, 0x50, 0x46, 0x39, 0, 0, 0, 0 });
            File.WriteAllBytes(Path.Combine(sigDir, "zeros.rpf"), new byte[16]);
            File.WriteAllBytes(Path.Combine(sigDir, "tiny.rpf"), new byte[] { 1, 2 });
            using var folder = new FolderContainer(sigDir);
            var provider = new Rpf9ContainerProvider();
            string Refusal(string name)
            {
                try { provider.Open(folder, folder.GetChildren("").Single(i => i.Name == name), new ContainerOpenContext(sigDir)).Dispose(); return ""; }
                catch (InvalidDataException ex) { return ex.Message; }
            }
            string other = Refusal("other.rpf");
            Check(other.Contains("Signature RPF inconnue : 38 46 50 52 (« 8FPR »)") && other.Contains("RPF7 (37 46 50 52 (« 7FPR »))") && other.Contains("RPF9 (39 46 50 52 (« 9FPR »))") && !other.Contains("à l'envers"),
                "P7-8 : signature inconnue -> le message donne les octets lus (hexadécimal et ASCII) et les deux signatures reconnues");
            string reversed = Refusal("reversed7.rpf");
            Check(reversed.Contains("52 50 46 37 (« RPF7 »)") && reversed.Contains("à l'envers") && Refusal("reversed9.rpf").Contains("à l'envers"),
                "P7-8 : « RPF7 » ou « RPF9 » dans l'ordre des octets -> le message évoque une archive d'une autre plate-forme");
            string zeros = Refusal("zeros.rpf");
            Check(zeros.Contains("Signature RPF inconnue : 00 00 00 00.") && !zeros.Contains("00 00 00 00 ("), "P7-8 : octets non imprimables -> hexadécimal seul, sans ASCII trompeur");
            Check(Refusal("tiny.rpf").Contains("tronquée"), "P7-8 : fichier de moins de 4 octets -> toujours « tronquée ou illisible »");
            var inspected = new Rpf9Module().Classify(Path.Combine(sigDir, "other.rpf"), ".rpf");
            Check(inspected.Type == GtaAll.Core.Sources.SourceType.RpfOther && inspected.Status.Contains("38 46 50 52"), "P7-8 : la classification d'un fichier de signature inconnue cite aussi les octets lus");
            Check(RpfSignature.Describe(new byte[] { 0x37, 0x46, 0x50, 0x52, 9, 9 }) == "37 46 50 52 (« 7FPR »)" && RpfSignature.Describe(ReadOnlySpan<byte>.Empty) == "aucun octet",
                "P7-8 : seuls les quatre premiers octets sont décrits ; une entrée vide est dite telle");
        }

        // ---------------- erreurs de structure : l'archive entière reste refusée ----------------
        var three = new[] { new Spec("a.bin", raw, rl), new Spec("b.bin", raw, rl), new Spec("c.bin", raw, rl) };
        string cyclePath = Build(Path.Combine(dir, "cycle.rpf"), new[] { new Spec("loop", Array.Empty<byte>(), 0) { RawRecord = (0x7FFFFF00UL << 32, 0u, 1u) } });
        Check(Throws<InvalidDataException>(() => new Rpf7Container(cyclePath).Dispose(), out var cycleMessage) && cycleMessage.Contains("Cycle"),
            "RPF7 : cycle dans l'index -> archive refusée");
        string orphanPath = Build(Path.Combine(dir, "orphan.rpf"), three, rootChildren: 2);
        Check(Throws<InvalidDataException>(() => new Rpf7Container(orphanPath).Dispose(), out _), "RPF7 : entrées inaccessibles -> archive refusée");
        string beyondPath = Build(Path.Combine(dir, "beyond.rpf"), three, rootChildren: 10);
        Check(Throws<InvalidDataException>(() => new Rpf7Container(beyondPath).Dispose(), out _), "RPF7 : plage d'enfants hors de l'index -> archive refusée");
        string rootPath = Build(Path.Combine(dir, "root.rpf"), three, rootIsDirectory: false);
        Check(Throws<InvalidDataException>(() => new Rpf7Container(rootPath).Dispose(), out _), "RPF7 : racine qui n'est pas un dossier -> archive refusée");
        string cutPath = Build(Path.Combine(dir, "cut_index.rpf"), three, cutAt: 40);
        Check(Throws<InvalidDataException>(() => new Rpf7Container(cutPath).Dispose(), out _), "RPF7 : index tronqué -> archive refusée");

        // ---------------- entrée chiffrée : toujours refusée, jamais déchiffrée ----------------
        string fuzzBase = Build(Path.Combine(dir, "fuzz_base.rpf"), new[]
        {
            new Spec("a.txt", packed, tl, pl),
            new Spec("raw.bin", raw, rl),
            new Spec("locked.bin", raw, rl, 0, Flag: 1),
        });
        using (var c = new Rpf7Container(fuzzBase))
        {
            var items = c.GetChildren("");
            Check(items.Count == 3 && items[2].Unavailable?.Contains("protégée") == true && Throws<NotSupportedException>(() => c.OpenRead(items[2]), out _),
                "RPF7 : entrée chiffrée signalée et refusée sans déchiffrement");
        }

        // ---------------- P7-9 : fuzz (octets au hasard dans l'en-tête, l'index et les données ; fichiers coupés) ----------------
        byte[] original = File.ReadAllBytes(fuzzBase);
        var rng = new Random(7);
        int total = 200, safe = 0, reopened = 0;
        string? firstProblem = null;
        for (int i = 0; i < total; i++)
        {
            var mutated = (byte[])original.Clone();
            if (i % 4 == 3) mutated = mutated[..rng.Next(0, mutated.Length)];
            else
            {
                int zone = i % 4 == 0 ? Math.Min(mutated.Length, 256) : mutated.Length;
                for (int k = 0, flips = 1 + rng.Next(8); k < flips; k++) mutated[rng.Next(zone)] = (byte)rng.Next(256);
            }
            string file = Path.Combine(dir, $"fuzz_{i}.rpf");
            File.WriteAllBytes(file, mutated);
            var task = Task.Run(() => FuzzOne(file));
            if (!task.Wait(TimeSpan.FromSeconds(10))) { firstProblem ??= $"#{i} : blocage"; continue; }
            var (opened, unexpected) = task.Result;
            if (unexpected == null) { safe++; if (opened) reopened++; }
            else firstProblem ??= $"#{i} : {unexpected}";
        }
        Check(safe == total, $"fuzz RPF7 : {total} archives corrompues ou coupées, uniquement des erreurs prévues, aucun blocage ({safe}/{total}, dont {reopened} encore ouvertes)"
            + (firstProblem == null ? "" : " ; premier écart " + firstProblem));

        try { Directory.Delete(dir, true); } catch { }
    }
}
