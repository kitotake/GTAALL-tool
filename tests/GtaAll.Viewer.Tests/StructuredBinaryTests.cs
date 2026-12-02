using System.Text.Json;
using GtaAll.BuiltIn;
using GtaAll.Core.Formats;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// RBF (arbre de jetons) et PSO (enveloppe PSIN). Fichiers et valeurs attendues viennent de make_rbf_pso_fixtures.py, qui écrit les formats
/// d'après la grammaire de gta6-explorer sans lire le code C#. Ils prouvent que le code relit ce que la grammaire décrit ; aucun fichier du jeu n'a été testé.
/// </summary>
static class StructuredBinaryTests
{
    static readonly JsonElement M = JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "structured_manifest.json"))).RootElement;

    static byte[] Hdr(params byte[] tail) => new byte[] { (byte)'R', (byte)'B', (byte)'F', (byte)'0', 0xFB, 0xFF, 0x01, 0x00 }.Concat(tail).ToArray();

    static string? RbfError(byte[] d, RbfLimits? l = null)
    {
        try { RbfParser.Parse(d, l); return null; }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    public static void Run()
    {
        // ================= RBF =================
        var rbf = Bytes("rbf_tree.rbf"); var er = M.GetProperty("rbf");
        Check(RbfParser.HasHeader(rbf) && !RbfParser.HasHeader(rbf.AsSpan(0, 7)), "RBF : cadrage RBF0 FB FF 01 00 reconnu");
        var doc = RbfParser.Parse(rbf);
        var expNames = er.GetProperty("descriptors").EnumerateArray().Select(x => x.GetString()!).ToList();
        Check(doc.TreeNodes == er.GetProperty("tree_nodes").GetInt32() && doc.MaxDepth == er.GetProperty("max_depth").GetInt32() && doc.Descriptors.SequenceEqual(expNames) && doc.ByteLength == rbf.Length,
            $"RBF : {doc.TreeNodes} nœuds, profondeur {doc.MaxDepth}, descripteurs [{string.Join(", ", doc.Descriptors)}] comme écrits par le générateur");
        var root = doc.Root;
        Check(root.Name == "root" && root.Kind == RbfKind.Object && root.Attributes.Count == er.GetProperty("root_attributes").GetInt32() && root.Children.Count == er.GetProperty("root_children").GetInt32(), "RBF : racine « root », 2 attributs, 3 enfants");
        Check(root.Attributes[0] is { Kind: RbfKind.Text, Name: "name", Text: "hello", Role: "attribute" } && root.Attributes[1] is { Kind: RbfKind.Raw64, Name: "seed", Raw: 0x0123456789ABCDEF }, "RBF : attributs texte et valeur brute de 64 bits relus");
        var item1 = root.Children[0]; var item2 = root.Children[1]; var tail = root.Children[2];
        Check(item1.Name == "item" && item1.Attributes[0].Text == "é€ \"q\"\n" && item1.Children[0] is { Kind: RbfKind.Bytes, TextCandidate: "abc" }, "RBF : texte UTF-8 non ASCII relu, feuille d'octets terminée par un nul = candidat texte « abc »");
        Check(item2.Children[0] is { Kind: RbfKind.Raw64, Raw: ulong.MaxValue } && item2.Children[1] is { Kind: RbfKind.Text, Text: "x" }, "RBF : valeur brute 0xFFFF…FFFF conservée sans signe, texte enfant");
        Check(tail.Kind == RbfKind.Bytes && tail.TextCandidate == null && tail.Bytes!.SequenceEqual(new byte[] { 0, 1, 2, 0xFF }), "RBF : feuille d'octets quelconque, aucun texte supposé");

        var text = RbfTextFormatter.Format(doc, 1 << 20, out bool cut);
        Check(!cut && text.Contains("root { 2 attribut(s), 3 enfant(s) }") && text.Contains("@name = \"hello\"") && text.Contains("@seed = 0x0123456789ABCDEF")
              && text.Contains("\"é€ \\\"q\\\"\\n\"") && text.Contains("texte possible : \"abc\"") && text.Contains("0xFFFFFFFFFFFFFFFF") && text.Contains("signe et sens inconnus"),
            "RBF : mise en forme (attributs préfixés par @, échappements, valeurs brutes signalées comme de sens inconnu)");
        var lines = text.Split('\n');
        Check(lines.Any(l => l.StartsWith("  item {")) && lines.Any(l => l.StartsWith("    name = \"x\"")), "RBF : indentation selon la profondeur");
        RbfTextFormatter.Format(doc, 200, out bool cut2);
        Check(cut2 && RbfTextFormatter.Format(doc, 200, out _).TrimEnd().EndsWith("suite tronquée"), "RBF : texte tronqué au plafond demandé, avec indication");

        // chaque préfixe strict doit être refusé proprement (l'arbre n'est complet qu'avec le dernier jeton de fermeture)
        int refused = 0;
        for (int n = 0; n < rbf.Length; n++) if (RbfError(rbf.AsSpan(0, n).ToArray()) != null) refused++;
        Check(refused == rbf.Length, $"RBF : les {rbf.Length} préfixes tronqués sont tous refusés par une erreur explicite ({refused}/{rbf.Length})");

        Check(RbfError(rbf.Concat(new byte[] { 0 }).ToArray())!.Contains("non pris en compte"), "RBF : octets restants après l'arbre refusés");
        Check(RbfError(new byte[8])!.Contains("Cadrage"), "RBF : mauvais en-tête refusé");
        Check(RbfError(Hdr(0x00, 0x30, 1, 0, (byte)'a'))!.Contains("genre de jeton 0x3"), "RBF : genre de jeton inconnu refusé");
        Check(RbfError(Hdr(0x05, 0x00))!.Contains("hors ordre"), "RBF : descripteur inconnu refusé");
        Check(RbfError(Hdr(0x00, 0x60, 1, 0, (byte)'a', 0, 0))!.Contains("racine"), "RBF : racine qui n'est pas un objet refusée");
        Check(RbfError(Hdr(0xFD, 0xFF, 0, 0, 0, 0))!.Contains("feuille d'octets"), "RBF : feuille d'octets en racine refusée");
        Check(RbfError(Hdr(0xFF, 0xFF))!.Contains("fermeture"), "RBF : fermeture en racine refusée");
        Check(RbfError(Hdr(0x00, 0x00, 1, 0, (byte)'a', 1, 0, 0, 0, 0, 0))!.Contains("mot réservé"), "RBF : mot réservé d'objet non nul refusé");
        Check(RbfError(Hdr(0x00, 0x00, 0, 0))!.Contains("nom de descripteur vide"), "RBF : nom de descripteur vide refusé");
        Check(RbfError(Hdr(0x00, 0x00, 1, 0, 0xFF, 0, 0, 0, 0, 0, 0xFF, 0xFF))!.Contains("UTF-8"), "RBF : nom UTF-8 invalide refusé");
        Check(RbfError(Hdr(0x00, 0x00, 1, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF))!.Contains("octet nul"), "RBF : octet nul dans un texte refusé");
        // objet en attribut : racine 'a' avec 1 attribut dont le jeton est de genre objet
        Check(RbfError(Hdr(0x00, 0x00, 1, 0, (byte)'a', 0, 0, 0, 0, 1, 0, 0x01, 0x00, 1, 0, (byte)'b'))!.Contains("attribut de genre objet"), "RBF : objet en attribut refusé");

        Check(RbfError(rbf, new RbfLimits(MaxNodes: 5))!.Contains("limite"), "RBF : plafond de nœuds");
        Check(RbfError(rbf, new RbfLimits(MaxDepth: 1))!.Contains("imbrication"), "RBF : plafond de profondeur");
        Check(RbfError(rbf, new RbfLimits(MaxStringBytes: 3))!.Contains("texte de plus"), "RBF : plafond de longueur de texte");
        Check(RbfError(rbf, new RbfLimits(MaxValueBytes: 2))!.Contains("feuille d'octets de plus"), "RBF : plafond de taille de feuille d'octets");
        bool badLimits = false; try { RbfParser.Parse(rbf, new RbfLimits(MaxDepth: 500)); } catch (ArgumentException) { badLimits = true; }
        Check(badLimits && RbfError(new byte[RbfParser.MaxBytes + 1])!.Contains("trop volumineux"), "RBF : limites invalides et fichier trop gros refusés");
        var deep = new List<byte>(); deep.AddRange(new byte[] { (byte)'R', (byte)'B', (byte)'F', (byte)'0', 0xFB, 0xFF, 0x01, 0x00 });
        for (int i = 0; i < 200; i++) { deep.AddRange(BitConverter.GetBytes((ushort)i)); var nm = System.Text.Encoding.ASCII.GetBytes("n" + i); deep.AddRange(BitConverter.GetBytes((ushort)nm.Length)); deep.AddRange(nm); deep.AddRange(new byte[] { 0, 0, 0, 0, 0, 0 }); }
        Check(RbfError(deep.ToArray(), new RbfLimits(MaxDepth: 128))!.Contains("imbrication"), "RBF : 200 niveaux imbriqués → erreur de limite, jamais de dépassement de pile");

        var rnd = new Random(2024); int safe = 0, total = 0, accepted = 0;
        for (int k = 0; k < 600; k++)
        {
            var d = (byte[])rbf.Clone();
            for (int j = 0; j < 1 + k % 6; j++) d[rnd.Next(k % 2 == 0 ? d.Length : 40)] = (byte)rnd.Next(256);
            total++;
            try { RbfParser.Parse(d); accepted++; safe++; }
            catch (InvalidDataException) { safe++; }
            catch (Exception ex) { Console.WriteLine($"   exception inattendue (RBF) : {ex.GetType().Name} {ex.Message}"); }
        }
        Check(safe == total, $"fuzz RBF : {total} fichiers corrompus, uniquement des refus explicites ({safe}/{total}, dont {accepted} encore valides)");

        // ================= PSO =================
        var pso = Bytes("pso_container.pso"); var ep = M.GetProperty("pso"); var ej = M.GetProperty("jooat");
        Check(PsoAnalyzer.Jooat("123456789"u8) == ej.GetProperty("digits").GetUInt32() && PsoAnalyzer.Jooat(new byte[] { 0x00, 0xFF, 0x80, 0x7F, 0x01 }) == ej.GetProperty("signed_bytes").GetUInt32() && PsoAnalyzer.Jooat(ReadOnlySpan<byte>.Empty) == ej.GetProperty("empty").GetUInt32(),
            "PSO : JOOAT (octets signés, graine 0x3FAC7125) identique aux valeurs calculées par le script Python");
        var info = PsoAnalyzer.Analyze(pso)!;
        var expSections = ep.GetProperty("sections").EnumerateArray().Select(s => (s.GetProperty("tag").GetString()!, s.GetProperty("offset").GetInt64(), s.GetProperty("length").GetInt64())).ToList();
        Check(info.IsComplete && !info.IsFragment && info.Sections.Select(s => (s.Tag, s.Offset, s.Length)).SequenceEqual(expSections), "PSO : les 7 sections pavent le fichier, tags, décalages et longueurs identiques au générateur");
        Check(info.StoredChecksum == ep.GetProperty("checksum").GetUInt32() && info.ComputedChecksum == info.StoredChecksum && info.ChecksumValid == true && info.PlatformTag == ep.GetProperty("platform").GetUInt32(), "PSO : somme de contrôle recalculée = somme stockée = valeur du générateur ; étiquette de plateforme relue");
        var expBlocks = ep.GetProperty("blocks").EnumerateArray().Select(b => (b.GetProperty("index").GetInt32(), b.GetProperty("type").GetUInt32(), b.GetProperty("size").GetUInt32(), b.GetProperty("payload_offset").GetInt64())).ToList();
        Check(info.BlocksReason == null && info.Blocks.Select(b => (b.Index, b.Type, b.Size, b.PayloadOffset)).SequenceEqual(expBlocks) && info.LogicalPayload == ep.GetProperty("logical_payload").GetInt64(), "PSO : table de 2 blocs (types, tailles, charges utiles à 0x30 et 0x50) identique au générateur");

        var bad = (byte[])pso.Clone(); bad[110] ^= 0x55;   // un octet de la charge utile de LSCH (96..119 : étiquette, longueur, charge utile)
        var ib = PsoAnalyzer.Analyze(bad)!;
        Check(ib.IsComplete && ib.ChecksumValid == false && ib.StoredChecksum != ib.ComputedChecksum, "PSO : un octet modifié → somme de contrôle NON valide, signalée");
        var short1 = PsoAnalyzer.Analyze(pso.AsSpan(0, pso.Length - 1))!;
        Check(!short1.IsComplete && short1.Sections.Count == 0 && short1.StoredChecksum == null, "PSO : fichier raccourci d'un octet → sections qui ne pavent plus le fichier, pas de somme de contrôle supposée");
        var frag = PsoAnalyzer.Analyze(Bytes("pso_fragment.pso"))!;
        Check(frag.IsFragment && frag.DeclaredFirstSection == ep.GetProperty("fragment_declared").GetInt64() && frag.Available == ep.GetProperty("fragment_available").GetInt64() && !frag.IsComplete, "PSO : fragment (section annoncée plus longue que le fichier) reconnu comme tel");
        Check(PsoAnalyzer.Analyze("RBF0xxxx"u8) == null && PsoAnalyzer.Analyze("PSI"u8) == null && PsoAnalyzer.Analyze(ReadOnlySpan<byte>.Empty) == null, "PSO : ce qui ne commence pas par PSIN → null");

        string? Reason(Action<byte[]> mutate) { var d = (byte[])pso.Clone(); mutate(d); return PsoAnalyzer.Analyze(d)!.BlocksReason; }
        Check(Reason(d => d[8 + 8] = 0xAB)!.Contains("marqueur"), "PSO : marqueur 0xAA altéré → table de blocs refusée avec la raison");
        Check(Reason(d => { d[8 + 4] = 0; d[8 + 5] = 0; d[8 + 6] = 0; d[8 + 7] = 0; })!.Contains("taille nulle"), "PSO : bloc de taille nulle refusé");
        Check(Reason(d => d[48 + 20] = 1)!.Contains("remplissage"), "PSO : remplissage non nul refusé");
        Check(Reason(d => d[8 + 4] = 200)!.Contains("au-delà"), "PSO : bloc qui dépasse la section refusé");
        Check(Reason(d => d[8 + 32] = (byte)'q')!.Contains("terminateur") || Reason(d => d[8 + 32] = (byte)'q')!.Contains("marqueur"), "PSO : terminateur « pppppppp » altéré refusé");
        Check(PsoAnalyzer.Analyze(new byte[] { (byte)'P', (byte)'S', (byte)'I', (byte)'N', 0, 0, 0, 0 })!.BlocksReason != null, "PSO : PSIN + 4 octets nuls (cas minimal) → raison donnée, pas d'exception");

        int psafe = 0, ptotal = 0;
        for (int k = 0; k < 800; k++)
        {
            var d = (byte[])pso.Clone();
            for (int j = 0; j < 1 + k % 8; j++) d[rnd.Next(d.Length)] = (byte)rnd.Next(256);
            if (k % 5 == 0) d = d.AsSpan(0, rnd.Next(8, d.Length)).ToArray();
            ptotal++;
            try { PsoAnalyzer.Analyze(d); psafe++; }
            catch (Exception ex) { Console.WriteLine($"   exception inattendue (PSO) : {ex.GetType().Name} {ex.Message}"); }
        }
        Check(psafe == ptotal, $"fuzz PSO : {ptotal} fichiers corrompus ou coupés, aucune exception ({psafe}/{ptotal})");

        // ================= aperçu via le registre =================
        var dir = TempDir("structbin");
        File.WriteAllBytes(Path.Combine(dir, "t.rbf"), rbf);
        File.WriteAllBytes(Path.Combine(dir, "c.pso"), pso);
        File.WriteAllBytes(Path.Combine(dir, "f.pso"), Bytes("pso_fragment.pso"));
        File.WriteAllBytes(Path.Combine(dir, "bad.pso"), bad);
        var badRbf = (byte[])rbf.Clone(); badRbf[12] = 0xEE; File.WriteAllBytes(Path.Combine(dir, "bad.rbf"), badRbf);
        File.WriteAllBytes(Path.Combine(dir, "noext_psin"), pso);   // reconnu par signature, sans extension
        var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
        using var folder = new FolderContainer(dir);
        var it = folder.GetChildren("").ToDictionary(i => i.Name); reg.Classify(it.Values);
        PreviewContent P(string n) => reg.LoadPreview(folder, it[n], null, default);
        string Prop(PreviewContent c, string name) => c.Properties.FirstOrDefault(p => p.Name == name)?.Value ?? "";

        var pr = P("t.rbf");
        Check(pr is TextContent { Syntax: "arbre RBF", Truncated: false } && ((TextContent)pr).Text.Contains("@name = \"hello\"") && Prop(pr, "Nœuds") == "10" && Prop(pr, "Profondeur maximale") == "2", "aperçu RBF : arbre affiché en texte avec ses statistiques");
        Check(Prop(pr, "Note").Contains("sens des champs") && reg.ExportFormats(it["t.rbf"]).Count == 1, "aperçu RBF : limite annoncée (structure seule), export brut seul");
        var pbad = P("bad.rbf");
        Check(pbad is HexContent && Prop(pbad, "Arbre").Contains("RBF refusé"), "aperçu RBF invalide : vue hexadécimale + raison du refus (pas d'arbre faux)");

        var pp = P("c.pso");
        Check(pp is HexContent && Prop(pp, "Sections") == "PSIN, LSCH, LENM, LSNS, LGID, LRSC, CHKS" && Prop(pp, "Somme de contrôle").StartsWith("valide") && Prop(pp, "Bloc 0").Contains("type 0x00000011") && Prop(pp, "Bloc 1").Contains("5 octets"),
            "aperçu PSO : sections, somme de contrôle valide et blocs listés, avec la vue hexadécimale conservée");
        Check(Prop(pp, "Note").Contains("schéma et les objets contenus ne sont pas analysés"), "aperçu PSO : limite annoncée (schéma et objets non analysés)");
        Check(Prop(P("bad.pso"), "Somme de contrôle").Contains("NON VALIDE"), "aperçu PSO : somme de contrôle invalide clairement signalée");
        Check(Prop(P("f.pso"), "Fragment").Contains("page d'une ressource plus grande"), "aperçu PSO : fragment expliqué");
        Check(P("noext_psin") is HexContent h2 && Prop(h2, "Sections").StartsWith("PSIN"), "aperçu PSO : reconnu par signature même sans extension");

        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
