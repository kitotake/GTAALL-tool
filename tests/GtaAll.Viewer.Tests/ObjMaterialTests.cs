using System.Text;
using GtaAll.BuiltIn;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

/// <summary>
/// Sortie OBJ multi-fichiers : les matériaux (couleur diffuse, opacité) vont dans un .mtl voisin, cité par mtllib en tête de l'OBJ et par usemtl
/// avant chaque partie. Le nom du .mtl suit celui de l'OBJ (sans espace : mtllib sépare ses noms par des espaces), ne remplace jamais un fichier
/// étranger, et rien ne reste si l'export échoue. L'ancienne écriture (sans hôte qui offre des voisins) reste inchangée.
/// </summary>
static class ObjMaterialTests
{
    static bool Near(double a, double b, double tolerance = 1e-5) => Math.Abs(a - b) <= tolerance;

    /// <summary>Quatre triangles, quatre parties : matériau 0, matériau 1, une couleur seule, rien du tout.</summary>
    static MeshData Painted(IReadOnlyList<MeshMaterial>? materials = null, MeshPart[]? parts = null)
    {
        var pos = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 2, 0, 0, 3, 0, 0, 2, 1, 0, 4, 0, 0, 5, 0, 0, 4, 1, 0, 6, 0, 0, 7, 0, 0, 6, 1, 0 };
        var idx = Enumerable.Range(0, 12).ToArray();
        parts ??= new[] { new MeshPart("Capot avant", 0, 3, null, 0), new MeshPart("Vitre", 3, 3, null, 1), new MeshPart("Peinture", 6, 3, 0x3366CC), new MeshPart("Nue", 9, 3) };
        materials ??= new[] { new MeshMaterial("Rouge mat", 0xFF0000), new MeshMaterial("Verre", 0x88CCFF, 0.5f, true) };
        return new MeshData(pos, idx, null, parts, "peint", null, null, null, null, materials);
    }

    /// <summary>Lit un .mtl : par matériau, la couleur diffuse (Kd) et l'opacité (d, 1 si absente).</summary>
    static Dictionary<string, (float[] Kd, float D)> ParseMtl(string text)
    {
        var result = new Dictionary<string, (float[], float)>(); string? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim(); if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split(' ', 2);
            if (parts[0] == "newmtl") { current = parts[1]; result[current] = (new float[3], 1f); }
            else if (current != null && parts[0] == "Kd") result[current] = (parts[1].Split(' ').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray(), result[current].Item2);
            else if (current != null && parts[0] == "d") result[current] = (result[current].Item1, float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
        }
        return result;
    }

    /// <summary>Par groupe (g), le matériau cité par usemtl juste après lui, ou null.</summary>
    static Dictionary<string, string?> GroupMaterials(string objText)
    {
        var result = new Dictionary<string, string?>(); string? group = null;
        foreach (var raw in objText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("g ")) { group = line[2..]; result[group] = null; }
            else if (line.StartsWith("usemtl ") && group != null) result[group] = line[7..];
        }
        return result;
    }

    static byte[] Glb(MeshData mesh) { using var ms = new MemoryStream(); ModelFormats.Write(mesh, "glb", ms); return ms.ToArray(); }
    static string[] Names(string dir) => Directory.GetFileSystemEntries(dir).Select(f => Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    public static void Run()
    {
        // ---------------- le texte écrit ----------------
        var mesh = Painted();
        string objText, mtlText;
        using (var obj = new MemoryStream()) using (var mtl = new MemoryStream())
        {
            bool written = ModelFormats.WriteObj(mesh, obj, mtl, "peint.mtl");
            objText = Encoding.UTF8.GetString(obj.ToArray()); mtlText = Encoding.UTF8.GetString(mtl.ToArray());
            Check(written && objText.Split('\n')[1] == "mtllib peint.mtl", "OBJ + MTL : l'OBJ cite son fichier de matériaux (mtllib) juste après le commentaire d'en-tête");
        }
        var groups = GroupMaterials(objText);
        Check(groups.Count == 4 && groups["Capot_avant"] == "Rouge_mat" && groups["Vitre"] == "Verre" && groups["Peinture"] == "couleur_3366CC" && groups["Nue"] == "sans_materiau",
            "OBJ + MTL : chaque partie cite son matériau (usemtl) ; une couleur seule devient « couleur_RRGGBB » ; une partie sans rien cite le matériau par défaut, pour ne pas hériter de la précédente");
        var materials = ParseMtl(mtlText);
        Check(materials.Count == 4 && materials.Keys.SequenceEqual(new[] { "Rouge_mat", "Verre", "couleur_3366CC", "sans_materiau" }), "OBJ + MTL : un bloc newmtl par matériau, nommés comme usemtl les cite (espaces remplacées par _)");
        Check(materials["sans_materiau"].Kd.SequenceEqual(new[] { 0.8f, 0.8f, 0.8f }) && materials["sans_materiau"].D == 1f, "OBJ + MTL : le matériau par défaut est un gris clair (Kd 0.8 0.8 0.8) opaque");
        Check(materials["Rouge_mat"].Kd.SequenceEqual(new[] { 1f, 0f, 0f }) && materials["Rouge_mat"].D == 1f && mtlText.Split('\n').Count(l => l.StartsWith("d ")) == 1, "OBJ + MTL : couleur diffuse 0xFF0000 -> Kd 1 0 0 ; seule la vitre, à 50 %, écrit une opacité");
        Check(Near(materials["Verre"].Kd[0], 0x88 / 255.0) && Near(materials["Verre"].Kd[1], 0xCC / 255.0) && Near(materials["Verre"].Kd[2], 1) && Near(materials["Verre"].D, 0.5), "OBJ + MTL : couleur 0x88CCFF et opacité 0,5 (d 0.5)");
        Check(Near(materials["couleur_3366CC"].Kd[0], 0.2) && Near(materials["couleur_3366CC"].Kd[1], 0.4) && Near(materials["couleur_3366CC"].Kd[2], 0.8), "OBJ + MTL : la couleur de partie 0x3366CC devient Kd 0.2 0.4 0.8");
        Check(groups.Values.Where(v => v != null).All(v => materials.ContainsKey(v!)), "OBJ + MTL : tout matériau cité par usemtl est défini dans le .mtl");
        Check(mtlText.Split('\n').Count(l => l == "illum 1") == 4 && mtlText.IndexOf('\r') < 0, "OBJ + MTL : modèle d'éclairage diffus, fins de ligne \\n");
        var reread = ModelFormats.Read(Encoding.UTF8.GetBytes(objText), ".obj").Mesh;
        Check(reread.Indices.Length == 12 && reread.Parts.Count == 4 && reread.Parts.Select(p => p.Name).SequenceEqual(new[] { "Capot_avant", "Vitre", "Peinture", "Nue" }),
            "OBJ + MTL : l'OBJ écrit se relit, parties comprises (g puis usemtl ne créent pas de partie vide)");

        // ---------------- noms ----------------
        var odd = Painted(new[] { new MeshMaterial("mat"), new MeshMaterial("mat"), new MeshMaterial(" "), new MeshMaterial("a b\tc"), new MeshMaterial(""), new MeshMaterial("couleur_3366CC") },
            new[] { new MeshPart("p", 0, 3, null, 0), new MeshPart("q", 3, 3, null, 1), new MeshPart("r", 6, 3, 0x3366CC), new MeshPart("s", 9, 3, null, 3) });
        using (var obj = new MemoryStream()) using (var mtl = new MemoryStream())
        {
            ModelFormats.WriteObj(odd, obj, mtl, "n.mtl");
            var names = ParseMtl(Encoding.UTF8.GetString(mtl.ToArray())).Keys.ToArray();
            Check(names.SequenceEqual(new[] { "mat", "mat_2", "materiau_2", "a_b_c", "materiau_4", "couleur_3366CC", "couleur_3366CC_2" }),
                "OBJ + MTL : noms de matériaux uniques (doublons numérotés), sans espace, « materiau_N » quand il ne reste rien, couleur de partie qui évite un nom déjà pris");
            var odd2 = GroupMaterials(Encoding.UTF8.GetString(obj.ToArray()));
            Check(odd2["r"] == "couleur_3366CC_2" && odd2["s"] == "a_b_c" && odd2["q"] == "mat_2", "OBJ + MTL : usemtl suit les noms rendus uniques");
        }

        // ---------------- le matériau par défaut ----------------
        var takenName = Painted(new[] { new MeshMaterial("sans_materiau", 0x112233) }, new[] { new MeshPart("a", 0, 6, null, 0), new MeshPart("b", 6, 6) });
        using (var obj = new MemoryStream()) using (var mtl = new MemoryStream())
        {
            ModelFormats.WriteObj(takenName, obj, mtl, "d.mtl");
            var cited = GroupMaterials(Encoding.UTF8.GetString(obj.ToArray()));
            var defined = ParseMtl(Encoding.UTF8.GetString(mtl.ToArray()));
            Check(cited["a"] == "sans_materiau" && cited["b"] == "sans_materiau_2" && defined.Keys.SequenceEqual(new[] { "sans_materiau", "sans_materiau_2" }) && Near(defined["sans_materiau"].Kd[0], 0x11 / 255.0),
                "OBJ + MTL : le matériau par défaut évite le nom d'un matériau existant (sans_materiau_2)");
        }
        var unusedMaterials = Painted(new[] { new MeshMaterial("inutilisé", 0x445566) }, new[] { new MeshPart("a", 0, 6), new MeshPart("b", 6, 6) });
        using (var obj = new MemoryStream()) using (var mtl = new MemoryStream())
        {
            ModelFormats.WriteObj(unusedMaterials, obj, mtl, "u.mtl");
            string text = Encoding.UTF8.GetString(obj.ToArray());
            Check(!text.Contains("usemtl") && text.Contains("mtllib u.mtl") && ParseMtl(Encoding.UTF8.GetString(mtl.ToArray())).ContainsKey("inutilisé"),
                "OBJ + MTL : des matériaux que aucune partie n'utilise sont définis mais rien n'est cité, et aucun matériau par défaut n'est inventé");
        }
        // sémantique d'OBJ : usemtl reste actif jusqu'au suivant ; le matériau effectif de chaque partie doit être celui voulu
        {
            string effective = ""; var seen = new List<string>();
            foreach (var line in objText.Split('\n'))
            {
                if (line.StartsWith("usemtl ")) effective = line[7..];
                else if (line.StartsWith("f ")) seen.Add(effective);
            }
            Check(seen.SequenceEqual(new[] { "Rouge_mat", "Verre", "couleur_3366CC", "sans_materiau" }), "OBJ + MTL : lues dans l'ordre, avec usemtl actif jusqu'au suivant, les quatre faces ont chacune le matériau voulu");
        }

        // ---------------- sans matériau, ou sans hôte ----------------
        var bare = Painted(Array.Empty<MeshMaterial>(), new[] { new MeshPart("a", 0, 6), new MeshPart("b", 6, 6) });
        byte[] oldBare; using (var ms = new MemoryStream()) { ModelFormats.Write(bare, "obj", ms); oldBare = ms.ToArray(); }
        using (var obj = new MemoryStream()) using (var mtl = new MemoryStream())
        {
            bool written = ModelFormats.WriteObj(bare, obj, mtl, "x.mtl");
            Check(!written && mtl.Length == 0 && obj.ToArray().AsSpan().SequenceEqual(oldBare), "OBJ + MTL : sans matériau ni couleur de partie, aucun .mtl et un OBJ identique à l'ancien (rien n'est cité)");
        }
        byte[] oldPainted; using (var ms = new MemoryStream()) { ModelFormats.Write(mesh, "obj", ms); oldPainted = ms.ToArray(); }
        string oldText = Encoding.UTF8.GetString(oldPainted);
        Check(!oldText.Contains("mtllib") && !oldText.Contains("usemtl"), "OBJ + MTL : l'ancienne signature Write(..., \"obj\", flux) n'écrit toujours aucune référence de matériau");
        using (var destination = new MemoryStream())
        {
            new ModelHandler().Export(new ExportRequest(new ResourceItem("m.glb", "m.glb", false), new MemoryStream(Glb(mesh)), new ExportFormat("obj", "OBJ", "obj"), destination, default));
            string text = Encoding.UTF8.GetString(destination.ToArray());
            Check(!text.Contains("mtllib") && !text.Contains("usemtl"), "OBJ + MTL : un hôte sans fichiers voisins obtient l'OBJ d'avant (une référence pendante serait pire)");
        }
        bool refused = false;
        foreach (var bad in new[] { "", "a b.mtl", "a\tb.mtl", "a\nb.mtl" })
        {
            try { ModelFormats.WriteObj(mesh, new MemoryStream(), new MemoryStream(), bad); }
            catch (ArgumentException) { continue; }
            refused = true;
        }
        Check(!refused, "OBJ + MTL : un nom de .mtl vide, avec espace, tabulation ou saut de ligne est refusé");

        // ---------------- l'export tel que l'application le fait ----------------
        var registry = new ResourceRegistry(); BuiltInModules.RegisterAll(registry);
        var exporter = new BatchExporter(registry);
        var objFormat = new ExportFormat("obj", "OBJ", "obj");
        var keep = Environment.GetEnvironmentVariable("GTAALL_KEEP_MODELS");

        ResourceItem Source(string dir, out FolderContainer container, string name)
        {
            container = new FolderContainer(dir);
            var item = container.GetChildren("").First(i => i.Name == name);
            registry.Classify(item);
            return item;
        }

        {   // un nom avec espaces : le .mtl n'en a pas
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "my house.glb"), Glb(mesh));
            var item = Source(src, out var container, "my house.glb");
            using (container) exporter.ExportOne(container, item, objFormat, Path.Combine(outDir, "my house.obj"));
            Check(Names(outDir).SequenceEqual(new[] { "my house.obj", "my_house.mtl" }), "export OBJ : « my house.obj » s'écrit avec « my_house.mtl » (sans espace), sans fichier .part");
            string text = File.ReadAllText(Path.Combine(outDir, "my house.obj"));
            var written = ParseMtl(File.ReadAllText(Path.Combine(outDir, "my_house.mtl")));
            Check(text.Split('\n')[1] == "mtllib my_house.mtl" && GroupMaterials(text).Values.Where(v => v != null).All(v => written.ContainsKey(v!)) && written.Count == 4 && written.ContainsKey("sans_materiau"),
                "export OBJ : l'OBJ cite le .mtl écrit, dont les quatre matériaux (trois d'origine et celui par défaut) sont tous définis");
            Check(written.Values.Any(m => Near(m.D, 0.5) && Near(m.Kd[0], 0x88 / 255.0)) && written.Values.Any(m => Near(m.Kd[0], 1) && Near(m.Kd[1], 0)) && written.Values.Any(m => Near(m.Kd[0], 0.2) && Near(m.Kd[2], 0.8)),
                "export OBJ : couleurs et opacité retrouvées après le passage par un GLB (rouge, bleu clair à 50 %, bleu de la couleur de partie)");
            if (keep != null) { Directory.CreateDirectory(keep); File.Copy(Path.Combine(outDir, "my house.obj"), Path.Combine(keep, "materiaux__obj.obj"), true); File.Copy(Path.Combine(outDir, "my_house.mtl"), Path.Combine(keep, "my_house.mtl"), true); }
        }
        {   // un fichier du même nom qui n'est pas le nôtre n'est jamais écrasé
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "x.glb"), Glb(mesh));
            File.WriteAllText(Path.Combine(outDir, "x.mtl"), "ETRANGER");
            var item = Source(src, out var container, "x.glb");
            using (container) exporter.ExportOne(container, item, objFormat, Path.Combine(outDir, "x.obj"));
            Check(Names(outDir).SequenceEqual(new[] { "x.mtl", "x.obj", "x_2.mtl" }) && File.ReadAllText(Path.Combine(outDir, "x.mtl")) == "ETRANGER" && File.ReadAllText(Path.Combine(outDir, "x.obj")).Contains("mtllib x_2.mtl"),
                "export OBJ : un x.mtl étranger est intact, le .mtl écrit s'appelle x_2.mtl et l'OBJ le cite");
        }
        {   // un ancien couple est remplacé ensemble
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "x.glb"), Glb(mesh));
            File.WriteAllText(Path.Combine(outDir, "x.obj"), "ANCIEN OBJ"); File.WriteAllText(Path.Combine(outDir, "x.mtl"), "ANCIEN MTL");
            var item = Source(src, out var container, "x.glb");
            using (container) exporter.ExportOne(container, item, objFormat, Path.Combine(outDir, "x.obj"));
            Check(Names(outDir).SequenceEqual(new[] { "x.mtl", "x.obj" }) && File.ReadAllText(Path.Combine(outDir, "x.mtl")).Contains("newmtl") && File.ReadAllText(Path.Combine(outDir, "x.obj")).Contains("mtllib x.mtl"),
                "export OBJ : en remplaçant x.obj on remplace aussi son x.mtl (pas de x_2.mtl)");
        }
        {   // dans un lot : un a.mtl déjà dans la source ne se heurte pas au .mtl de a.obj
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "a.glb"), Glb(mesh)); File.WriteAllText(Path.Combine(src, "a.mtl"), "# ORIGINAL a.mtl\n");
            using var container = new FolderContainer(src);
            var result = exporter.Run(container, container.GetChildren(""), new BatchExportOptions(outDir, new Dictionary<ResourceCategory, string> { [ResourceCategory.Model] = "obj" }), null, default);
            var mtlFiles = Directory.GetFiles(outDir, "*.mtl");
            var generated = mtlFiles.Where(f => File.ReadAllText(f).Contains("newmtl")).ToArray(); var copied = mtlFiles.Where(f => File.ReadAllText(f).Contains("ORIGINAL")).ToArray();
            string objName = Path.GetFileName(Directory.GetFiles(outDir, "*.obj").Single());
            string cited = File.ReadAllLines(Path.Combine(outDir, objName))[1].Substring("mtllib ".Length);
            Check(result.Succeeded == 2 && result.Failed == 0 && mtlFiles.Length == 2 && generated.Length == 1 && copied.Length == 1 && Path.GetFileName(generated[0]) == cited && !Directory.GetFiles(outDir, "*.part").Any(),
                "export OBJ en lot : le .mtl d'origine copié et le .mtl généré cohabitent sous deux noms, l'OBJ cite le généré (" + string.Join(", ", Names(outDir)) + ")");
        }
        {   // le .mtl d'origine est copié d'abord (ordre inverse) : réservation faite par le lot
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "a.glb"), Glb(mesh)); File.WriteAllText(Path.Combine(src, "a.mtl"), "# ORIGINAL a.mtl\n");
            using var container = new FolderContainer(src);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine(outDir, "a.mtl") };
            File.WriteAllText(Path.Combine(outDir, "a.mtl"), "# ORIGINAL a.mtl\n");
            exporter.ExportOne(container, container.GetChildren("").First(i => i.Name == "a.glb"), objFormat, Path.Combine(outDir, "a.obj"), default, reserved);
            Check(Names(outDir).SequenceEqual(new[] { "a.mtl", "a.obj", "a_2.mtl" }) && reserved.Contains(Path.Combine(outDir, "a_2.mtl")) && File.ReadAllText(Path.Combine(outDir, "a.mtl")).Contains("ORIGINAL"),
                "export OBJ en lot : un chemin déjà réservé par le lot n'est pas pris par le .mtl, qui s'ajoute lui-même aux chemins réservés");
        }
        {   // un échec laisse tout comme avant : ni .part, ni .mtl
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "y.glb"), Glb(mesh));
            Directory.CreateDirectory(Path.Combine(outDir, "y.obj"));                      // le nom du fichier principal est celui d'un dossier : le renommage final échouera
            var item = Source(src, out var container, "y.glb");
            bool failed = false;
            using (container) { try { exporter.ExportOne(container, item, objFormat, Path.Combine(outDir, "y.obj")); } catch (Exception) { failed = true; } }
            Check(failed && Names(outDir).SequenceEqual(new[] { "y.obj" }) && Directory.Exists(Path.Combine(outDir, "y.obj")), "export OBJ : si l'export échoue, ni .part ni .mtl ne restent");
        }
        {   // un format sans voisins n'en crée pas : STL depuis la même source
            var src = TempDir("obj_src"); var outDir = TempDir("obj_out");
            File.WriteAllBytes(Path.Combine(src, "z.glb"), Glb(mesh));
            var item = Source(src, out var container, "z.glb");
            using (container) exporter.ExportOne(container, item, new ExportFormat("stl", "STL", "stl"), Path.Combine(outDir, "z.stl"));
            Check(Names(outDir).SequenceEqual(new[] { "z.stl" }), "export STL : aucun fichier voisin");
        }
    }
}
