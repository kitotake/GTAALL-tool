using System.Diagnostics;
using System.Text;
using GtaAll.BuiltIn;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

static class ModelTests
{
    static bool Near(double a, double b, double rel = 1e-4, double abs = 1e-5) => Math.Abs(a - b) <= Math.Max(abs, rel * Math.Max(Math.Abs(a), Math.Abs(b)));

    static (bool ok, string why) SameGeometry(MeshData m, ModelEntry e, bool checkVolume = true)
    {
        if (m.TriangleCount != e.tris) return (false, $"{m.TriangleCount} triangles au lieu de {e.tris}");
        for (int k = 0; k < 3; k++)
            if (!Near(m.Min[k], e.bmin[k], 1e-4, 1e-4) || !Near(m.Max[k], e.bmax[k], 1e-4, 1e-4)) return (false, $"bornes {k} : [{m.Min[k]},{m.Max[k]}] au lieu de [{e.bmin[k]},{e.bmax[k]}]");
        if (!Near(m.SurfaceArea(), e.area, 2e-4, 1e-4)) return (false, $"surface {m.SurfaceArea()} au lieu de {e.area}");
        if (checkVolume && e.volume is double v && !Near(m.SignedVolume(), v, 2e-3, 1e-3)) return (false, $"volume {m.SignedVolume()} au lieu de {v}");
        return (true, "");
    }

    static bool Rejects(Func<object> f, string? mustContain = null)
    {
        try { f(); return false; }
        catch (InvalidDataException ex) { return mustContain == null || ex.Message.Contains(mustContain, StringComparison.OrdinalIgnoreCase); }
        catch (NotSupportedException ex) { return mustContain == null || ex.Message.Contains(mustContain, StringComparison.OrdinalIgnoreCase); }
    }

    public static void Run()
    {
        var keep = Environment.GetEnvironmentVariable("GTAALL_KEEP_MODELS");

        // ---- lecture de tous les fichiers de référence (géométrie produite par trimesh) ----
        foreach (var (name, e) in MM)
        {
            var ext = Path.GetExtension(name);
            if (name == "mesh_box_external.gltf")
            {
                Check(Rejects(() => ModelFormats.Read(Bytes(name), ext), "externe"), "glTF à tampon externe : refusé avec un message explicite (« externe »)");
                continue;
            }
            try
            {
                var (mesh, fmt, _) = ModelFormats.Read(Bytes(name), ext);
                var (ok, why) = SameGeometry(mesh, e);
                Check(ok, $"modèle de référence {name} [{fmt}] : {mesh.TriangleCount} triangles, bornes, surface, volume identiques à trimesh {why}");
            }
            catch (Exception ex) { Check(false, $"modèle de référence {name} : exception {ex.GetType().Name} {ex.Message}"); }
        }

        // ---- détails de format ----
        string F(string n) => ModelFormats.Read(Bytes(n), Path.GetExtension(n)).Format;
        Check(F("mesh_box.stl") == "STL binaire" && F("mesh_box_ascii.stl") == "STL ASCII", "STL : binaire et ASCII distingués");
        Check(F("hand_solid_header.stl") == "STL binaire", "STL binaire dont l'en-tête commence par « solid » : détecté par la taille, pas par le mot");
        Check(F("hand_big_endian.ply").Contains("gros-boutiste") && F("hand_little_endian.ply").Contains("petit-boutiste") && F("mesh_box_ascii.ply") == "PLY ASCII", "PLY : ASCII, petit-boutiste et gros-boutiste");
        Check(F("mesh_sphere.glb").StartsWith("glTF binaire") && F("mesh_sphere_embedded.gltf").StartsWith("glTF (JSON)"), "glTF : GLB et JSON à tampon intégré");
        Check(!ModelFormats.Read(Bytes("mesh_sphere.glb"), ".glb").Mesh.HasNormals && !ModelFormats.Read(Bytes("mesh_sphere.obj"), ".obj").Mesh.HasNormals, "fichiers sans normales (trimesh n'en écrit pas par défaut) : aucune normale inventée à la lecture");
        foreach (var nf in new[] { "mesh_sphere_normals.obj", "mesh_sphere_normals.glb", "mesh_sphere_normals.ply", "mesh_sphere_normals_ascii.ply" })
        {
            var nm = ModelFormats.Read(Bytes(nf), Path.GetExtension(nf)).Mesh;
            bool has = nm.HasNormals, unit = has, agree = has;
            if (has)
            {
                var own = MeshData.ComputeSmoothNormals(nm.Positions, nm.Indices);
                for (int i = 0; i < nm.VertexCount; i++)
                {
                    double nx = nm.Normals![i * 3], ny = nm.Normals[i * 3 + 1], nz = nm.Normals[i * 3 + 2];
                    unit &= Math.Abs(Math.Sqrt(nx * nx + ny * ny + nz * nz) - 1) < 1e-3;
                    agree &= nx * own[i * 3] + ny * own[i * 3 + 1] + nz * own[i * 3 + 2] > 0.97;   // même direction que mes normales lissées
                }
            }
            Check(has && unit && agree, $"normales fournies par {nf} : lues, unitaires, cohérentes avec le calcul (sommets {nm.VertexCount})");
        }
        Check(ModelFormats.Read(Bytes("mesh_box.stl"), ".stl").Mesh.VertexCount == 8, "STL : sommets identiques soudés (cube : 8 sommets, pas 36)");
        var red = ModelFormats.Read(Bytes("mesh_red.glb"), ".glb").Mesh;
        Check(red.Parts.Count == 1 && red.Parts[0].Rgb == 0xFF0000, "glTF : couleur de base du matériau lue (rouge)");
        var objQuads = ModelFormats.Read(Bytes("hand_quads.obj"), ".obj").Mesh;
        Check(objQuads.Parts.Count >= 1 && objQuads.Parts.Any(p => p.Name == "top"), "OBJ : groupe « g » conservé comme partie");
        Check(ModelFormats.Read(Bytes("hand_big_endian.ply"), ".ply").Mesh.VertexCount == 8, "PLY : propriétés et éléments inconnus ignorés sans décalage de lecture");
        // axe vertical probable
        Check(!ModelFormats.Read(Bytes("mesh_box.glb"), ".glb").ZUp && ModelFormats.Read(Bytes("mesh_box.stl"), ".stl").ZUp && ModelFormats.Read(Bytes("mesh_box.ply"), ".ply").ZUp, "axe vertical : Y pour glTF, Z pour STL et PLY (modifiable dans la visionneuse)");

        // ---- échelle négative : l'orientation des faces est rétablie (volume positif) ----
        {
            var json = "{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0,\"scale\":[-1,1,1]}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}],"
                      + "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":5123,\"count\":12,\"type\":\"SCALAR\"}],"
                      + "\"bufferViews\":[{\"buffer\":0,\"byteLength\":48},{\"buffer\":0,\"byteOffset\":48,\"byteLength\":24}],\"buffers\":[{\"byteLength\":72,\"uri\":\"data:application/octet-stream;base64,{B64}\"}]}";
            var buf = new byte[72]; float[] p = { 0,0,0, 1,0,0, 0,1,0, 0,0,1 }; Buffer.BlockCopy(p, 0, buf, 0, 48);
            ushort[] ix = { 0,2,1, 0,1,3, 0,3,2, 1,2,3 }; Buffer.BlockCopy(ix, 0, buf, 48, 24);
            string Make(string scale) => json.Replace("{B64}", Convert.ToBase64String(buf)).Replace("[-1,1,1]", scale);
            var mirrored = ModelFormats.Read(Encoding.UTF8.GetBytes(Make("[-1,1,1]")), ".gltf").Mesh;
            var normal = ModelFormats.Read(Encoding.UTF8.GetBytes(Make("[1,1,1]")), ".gltf").Mesh;
            Check(Near(normal.SignedVolume(), 1.0 / 6) && Near(mirrored.SignedVolume(), 1.0 / 6) && mirrored.Min[0] < -0.99, $"glTF : échelle négative (miroir) : géométrie inversée, orientation des faces rétablie (volume {mirrored.SignedVolume():0.####} > 0)");
        }

        // ---- MeshData ----
        {
            var cube = ModelFormats.Read(Bytes("hand_quads.obj"), ".obj").Mesh;
            Check(Near(cube.SurfaceArea(), 6) && Near(cube.SignedVolume(), 1) && Near(cube.Radius, Math.Sqrt(3) / 2), "MeshData : cube unité (surface 6, volume 1, rayon √3/2)");
            var s = ModelFormats.Read(Bytes("mesh_sphere_ascii.stl"), ".stl").Mesh.WithNormals();
            bool unit = true, outward = true;
            var c = s.Center;
            for (int i = 0; i < s.VertexCount; i++)
            {
                double nx = s.Normals![i * 3], ny = s.Normals[i * 3 + 1], nz = s.Normals[i * 3 + 2];
                unit &= Math.Abs(Math.Sqrt(nx * nx + ny * ny + nz * nz) - 1) < 1e-4;
                outward &= nx * (s.Positions[i * 3] - c[0]) + ny * (s.Positions[i * 3 + 1] - c[1]) + nz * (s.Positions[i * 3 + 2] - c[2]) > 0;
            }
            Check(unit && outward, "normales lisses calculées : unitaires et dirigées vers l'extérieur sur une sphère");
            var flat = s.Unrolled();
            Check(flat.VertexCount == s.TriangleCount * 3 && flat.TriangleCount == s.TriangleCount && flat.Normals!.Length == flat.Positions.Length && Near(flat.SurfaceArea(), s.SurfaceArea()), "ombrage facettes : un jeu de sommets par triangle, même surface");
            Check(ReferenceEquals(s.WithNormals(), s), "WithNormals : inchangé si les normales existent");
            var deg = new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 2, 0, 0 }, new[] { 0, 1, 2 }).WithNormals();
            Check(deg.Normals!.All(float.IsFinite), "triangle dégénéré : normales finies (jamais NaN)");
            Check(Rejects(() => new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, 5 })), "MeshData : indice hors limites refusé");
            Check(Rejects(() => new MeshData(new float[] { 0, 0, float.NaN, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, 2 })), "MeshData : coordonnée NaN refusée");
            Check(Rejects(() => new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1 })), "MeshData : nombre d'indices non multiple de 3 refusé");
        }

        // ---- écrivains : aller-retour, puis relecture par la même chaîne ----
        foreach (var src in new[] { "mesh_box.obj", "mesh_sphere.glb", "mesh_torus.ply", "mesh_squashed.stl", "scene_nodes.glb", "mesh_red.glb" })
        {
            var e = MM[src]; var orig = ModelFormats.Read(Bytes(src), Path.GetExtension(src)).Mesh;
            foreach (var fmt in new[] { "obj", "stl", "ply", "glb" })
            {
                try
                {
                    using var ms = new MemoryStream(); ModelFormats.Write(orig, fmt, ms);
                    var bytes = ms.ToArray();
                    if (keep != null) { Directory.CreateDirectory(keep); File.WriteAllBytes(Path.Combine(keep, Path.GetFileNameWithoutExtension(src) + "__" + Path.GetExtension(src)[1..] + "." + fmt), bytes); }
                    var back = ModelFormats.Read(bytes, "." + fmt).Mesh;
                    var (ok, why) = SameGeometry(back, e);
                    Check(ok, $"aller-retour {src} → {fmt.ToUpper()} → relecture : géométrie identique {why}");
                    if (fmt is "obj" or "ply" or "glb" && orig.HasNormals) Check(back.HasNormals, $"aller-retour {src} → {fmt.ToUpper()} : normales conservées");
                    if (fmt == "glb" && src == "mesh_red.glb") Check(back.Parts[0].Rgb == 0xFF0000, "aller-retour GLB : couleur de la partie conservée");
                    if (fmt == "glb" && src == "scene_nodes.glb") Check(back.Parts.Count == orig.Parts.Count, "aller-retour GLB : parties conservées");
                }
                catch (Exception ex) { Check(false, $"aller-retour {src} → {fmt} : exception {ex.GetType().Name} {ex.Message}"); }
            }
        }

        // ---- glTF à tampons externes (.bin voisins) : lus via le conteneur, jamais ailleurs ----
        {
            byte[]? FromData(string uri) { var f = Path.Combine(Data, uri); return File.Exists(f) ? File.ReadAllBytes(f) : null; }
            var (mx, _, _) = ModelFormats.Read(Bytes("mesh_box_external.gltf"), ".gltf", FromData);
            var (okx, whyx) = SameGeometry(mx, MM["mesh_box_external.gltf"]);
            Check(okx, $"glTF à tampons externes : géométrie identique à trimesh avec un lecteur de fichiers voisins {whyx}");
            Check(Rejects(() => ModelFormats.Read(Bytes("mesh_box_external.gltf"), ".gltf", _ => null), "introuvable"), "glTF : tampon externe absent → « introuvable à côté du fichier »");

            var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
            var gltfText = Encoding.UTF8.GetString(Bytes("mesh_box_external.gltf"));
            PreviewContent PreviewIn(string dir, string gltfRelPath)
            {
                using var c = new FolderContainer(dir);
                var parts = gltfRelPath.Split('/'); string folder = string.Join('/', parts.Take(parts.Length - 1));
                var it = c.GetChildren(folder).First(i => i.Name == parts[^1]); reg.Classify(it);
                return reg.LoadPreview(c, it, null, default);
            }
            // même dossier
            var d1 = TempDir("gltf_same"); File.WriteAllText(Path.Combine(d1, "box.gltf"), gltfText);
            foreach (var b in new[] { "gltf_buffer_0.bin", "gltf_buffer_1.bin" }) File.WriteAllBytes(Path.Combine(d1, b), Bytes(b));
            Check(PreviewIn(d1, "box.gltf") is ModelContent { Mesh.TriangleCount: 12 }, "aperçu d'un .gltf avec ses .bin dans le même dossier : modèle affiché");
            // sans les .bin
            var d2 = TempDir("gltf_missing"); File.WriteAllText(Path.Combine(d2, "box.gltf"), gltfText);
            Check(PreviewIn(d2, "box.gltf") is InfoContent { IsError: true, Message: var m2 } && m2.Contains("introuvable"), "aperçu d'un .gltf sans ses .bin : message d'erreur explicite");
            // sous-dossier, nom avec espace encodé, casse différente
            var d3 = TempDir("gltf_sub"); Directory.CreateDirectory(Path.Combine(d3, "m", "buffers"));
            File.WriteAllText(Path.Combine(d3, "m", "box.gltf"), gltfText.Replace("gltf_buffer_0.bin", "buffers/mon%20tampon.bin").Replace("gltf_buffer_1.bin", "BUFFERS/Autre.BIN"));
            File.WriteAllBytes(Path.Combine(d3, "m", "buffers", "mon tampon.bin"), Bytes("gltf_buffer_0.bin"));
            File.WriteAllBytes(Path.Combine(d3, "m", "buffers", "autre.bin"), Bytes("gltf_buffer_1.bin"));
            Check(PreviewIn(d3, "m/box.gltf") is ModelContent { Mesh.TriangleCount: 12 }, "tampons dans un sous-dossier : « %20 » décodé, casse différente tolérée");

            // tentatives d'évasion : le fichier visé EXISTE réellement (copie du bon .bin hors du dossier), l'aperçu doit pourtant échouer
            var root = TempDir("gltf_escape"); var inner = Path.Combine(root, "inner"); Directory.CreateDirectory(inner);
            File.WriteAllBytes(Path.Combine(root, "secret.bin"), Bytes("gltf_buffer_0.bin")); File.WriteAllBytes(Path.Combine(root, "secret1.bin"), Bytes("gltf_buffer_1.bin"));
            foreach (var evil in new[] { "../secret.bin", "%2e%2e/secret.bin", "..%2fsecret.bin", "..\\secret.bin", "a/../../secret.bin", "/etc/passwd", "C:/Windows/win.ini", "file:///etc/passwd", "\\\\serveur\\partage\\x.bin", "." , "" })
            {
                File.WriteAllText(Path.Combine(inner, "evil.gltf"), gltfText.Replace("gltf_buffer_0.bin", evil.Replace("\\", "\\\\")));
                var res = PreviewIn(inner, "evil.gltf");
                Check(res is InfoContent { IsError: true }, $"évasion « {evil} » : refusée (l'aperçu échoue même si le fichier visé existe)");
            }
            Check(SiblingFiles.Normalize("a/./b//c.bin") == "a/b/c.bin" && SiblingFiles.Normalize("mon%20fichier.bin") == "mon fichier.bin" && SiblingFiles.Normalize("dossier\\x.bin") == "dossier/x.bin", "Normalize : « . » et « // » retirés, « %20 » décodé, « \\ » converti en « / »");
            Check(new[] { "..", "../x", "a/../b", "%2e%2e/x", "/x", "C:x", "a:b", "http://x", "x\0y", "...", "a/.../b", "" }.All(r => SiblingFiles.Normalize(r) == null), "Normalize : chemins dangereux ou ambigus refusés (.., absolu, schéma, lecteur, nul, « ... »)");

            // dans une archive ZIP
            var zdir = TempDir("gltf_zip"); var zpath = Path.Combine(zdir, "pack.zip");
            using (var fs = File.Create(zpath)) using (var za = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                void Add(string name, byte[] data) { var e = za.CreateEntry(name); using var st = e.Open(); st.Write(data); }
                Add("m/box.gltf", Encoding.UTF8.GetBytes(gltfText)); Add("m/gltf_buffer_0.bin", Bytes("gltf_buffer_0.bin")); Add("m/gltf_buffer_1.bin", Bytes("gltf_buffer_1.bin"));
                Add("secret.bin", Bytes("gltf_buffer_0.bin"));
                Add("m2/evil.gltf", Encoding.UTF8.GetBytes(gltfText.Replace("gltf_buffer_0.bin", "../secret.bin")));
            }
            using (var zc = new GtaAll.Archives.ZipContainer(zpath))
            {
                var box = zc.GetChildren("m").First(i => i.Name == "box.gltf"); reg.Classify(box);
                Check(reg.LoadPreview(zc, box, null, default) is ModelContent { Mesh.TriangleCount: 12 }, "ZIP : un .gltf trouve ses .bin dans le même dossier de l'archive");
                var evil = zc.GetChildren("m2").First(i => i.Name == "evil.gltf"); reg.Classify(evil);
                Check(reg.LoadPreview(zc, evil, null, default) is InfoContent { IsError: true }, "ZIP : « ../secret.bin » refusé même si l'entrée existe dans l'archive");
                // export en lot : le .gltf à tampons externes est converti en GLB autonome
                var outDir = TempDir("gltf_out");
                var r = new BatchExporter(reg).Run(zc, new[] { box }, new BatchExportOptions(outDir, new Dictionary<ResourceCategory, string> { [ResourceCategory.Model] = "glb" }, KeepStructure: false), null, default);
                Check(r.Succeeded == 1 && ModelFormats.Read(File.ReadAllBytes(Path.Combine(outDir, "box.glb")), ".glb").Mesh.TriangleCount == 12, "export d'un .gltf à tampons externes (dans un ZIP) vers un GLB autonome : réussi");
            }
        }

        // ---- données hostiles : refus clair, avant toute grosse allocation, en peu de temps ----
        {
            var sw = Stopwatch.StartNew();
            byte[] Ply(long verts, long faces) => Encoding.ASCII.GetBytes($"ply\nformat binary_little_endian 1.0\nelement vertex {verts}\nproperty float x\nproperty float y\nproperty float z\nelement face {faces}\nproperty list uchar int vertex_indices\nend_header\n").Concat(new byte[64]).ToArray();
            Check(Rejects(() => ModelFormats.Read(Ply(2_000_000_000, 1), ".ply")), "PLY annonçant 2 milliards de sommets : refusé");
            Check(Rejects(() => ModelFormats.Read(Ply(10, 4_000_000_000), ".ply")), "PLY annonçant 4 milliards de faces : refusé");
            Check(Rejects(() => ModelFormats.Read(Ply(10, 1), ".ply"), "tronqu"), "PLY dont le corps est trop court : « tronqué »");
            var stl = new byte[84 + 50]; BitConverter.GetBytes(4_000_000_000u).CopyTo(stl, 80);
            Check(Rejects(() => ModelFormats.Read(stl, ".stl")), "STL binaire annonçant 4 milliards de triangles : refusé");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 9\n"), ".obj"), "hors limites"), "OBJ : indice de face hors limites refusé (ligne indiquée)");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 -7\n"), ".obj")), "OBJ : indice négatif trop grand refusé");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 99999999999\n"), ".obj")), "OBJ : indice démesuré refusé");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 nan\nv 1 0 0\nv 0 1 0\nf 1 2 3\n"), ".obj")), "OBJ : coordonnée NaN refusée");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 zero\n"), ".obj"), "ligne 1"), "OBJ : nombre invalide, numéro de ligne dans le message");
            Check(Rejects(() => ModelFormats.Read(Encoding.ASCII.GetBytes("v 0 0 0\n"), ".obj")), "OBJ sans face : refusé");
            string Gltf(string accessorCount, string nodes = "[{\"mesh\":0}]") => "{\"asset\":{\"version\":\"2.0\"},\"scenes\":[{\"nodes\":[0]}],\"nodes\":" + nodes + ",\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}],"
                + $"\"accessors\":[{{\"bufferView\":0,\"componentType\":5126,\"count\":{accessorCount},\"type\":\"VEC3\"}}],\"bufferViews\":[{{\"buffer\":0,\"byteLength\":36}}],\"buffers\":[{{\"byteLength\":36,\"uri\":\"data:application/octet-stream;base64,{Convert.ToBase64String(new byte[36])}\"}}]}}";
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes(Gltf("1000000000")), ".gltf")), "glTF : accesseur de 1 milliard d'éléments refusé");
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes(Gltf("100")), ".gltf"), "hors"), "glTF : accesseur dépassant son tampon refusé");
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes(Gltf("3", "[{\"mesh\":0,\"children\":[0]}]")), ".gltf"), "profond"), "glTF : hiérarchie de nœuds cyclique détectée");
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"extensionsRequired\":[\"KHR_draco_mesh_compression\"],\"meshes\":[]}"), ".gltf"), "Draco"), "glTF : compression Draco refusée avec son nom");
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes("{pas du json"), ".gltf"), "glTF invalide"), "glTF : JSON invalide → message « glTF invalide »");
            Check(Rejects(() => ModelFormats.Read(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"1.0\"}}"), ".gltf"), "version"), "glTF 1.0 refusé");
            var glb = Bytes("mesh_box.glb"); var cut = glb.AsSpan(0, glb.Length - 40).ToArray();
            Check(Rejects(() => ModelFormats.Read(cut, ".glb"), "tronqu"), "GLB tronqué : refusé");
            Check(sw.Elapsed.TotalSeconds < 10, $"données hostiles : tous les refus en {sw.Elapsed.TotalMilliseconds:0} ms (aucune allocation démesurée)");
        }

        // ---- fuzz ----
        {
            var rnd = new Random(11); int ok = 0, total = 0;
            foreach (var n in new[] { "mesh_box.obj", "mesh_sphere.stl", "mesh_sphere_ascii.stl", "mesh_box.ply", "mesh_box_ascii.ply", "hand_big_endian.ply", "mesh_sphere.glb", "mesh_sphere_embedded.gltf", "scene_nodes.glb" })
                for (int k = 0; k < 40; k++)
                {
                    var b = Bytes(n); for (int j = 0; j < 8; j++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
                    total++;
                    try { ModelFormats.Read(b, Path.GetExtension(n)); ok++; }
                    catch (InvalidDataException) { ok++; } catch (NotSupportedException) { ok++; }
                    catch (Exception ex) { Console.WriteLine($"   exception inattendue sur {n} : {ex.GetType().Name} {ex.Message}"); }
                }
            Check(ok == total, $"fuzz 3D : {total} fichiers corrompus, uniquement des erreurs prévues ({ok}/{total})");
        }

        // ---- registre et gestionnaire ----
        {
            var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
            var obj = new ResourceItem("a.obj", "a.obj", false); reg.Classify(obj);
            Check(obj.Category == ResourceCategory.Model && obj.TypeLabel == "OBJ", "registre : .obj classé en « Modèle 3D »");
            Check(reg.ExportFormats(obj).Select(f => f.Id).SequenceEqual(new[] { "raw", "stl", "ply", "glb" }), "formats d'export d'un OBJ : original, STL, PLY, GLB");
            Check(reg.ExportFormats(new ResourceItem("a.glb", "a.glb", false)).Select(f => f.Id).SequenceEqual(new[] { "raw", "obj", "stl", "ply" }), "formats d'export d'un GLB : original, OBJ, STL, PLY");
            var dir = TempDir("models"); foreach (var n in new[] { "mesh_box.glb", "mesh_sphere.stl", "hand_quads.obj", "mesh_torus.ply" }) File.WriteAllBytes(Path.Combine(dir, n), Bytes(n));
            using var c = new FolderContainer(dir);
            foreach (var it in c.GetChildren("")) reg.Classify(it);
            var prevs = c.GetChildren("").ToDictionary(i => i.Name, i => reg.LoadPreview(c, i, null, default));
            Check(prevs["mesh_box.glb"] is ModelContent { ZUp: false } && prevs["mesh_sphere.stl"] is ModelContent { ZUp: true, Mesh.HasNormals: true }, "aperçu : ModelContent, axe vertical probable, normales toujours présentes");
            var props = ((ModelContent)prevs["mesh_sphere.stl"]).Properties;
            Check(props.Any(p => p.Name == "Triangles" && p.Value == "320") && props.Any(p => p.Name == "Format" && p.Value == "STL binaire") && props.Any(p => p.Name == "Normales" && p.Value.Contains("calculées")), "aperçu : propriétés (format, triangles, normales calculées)");
            // export en lot avec conversion
            var outDir = TempDir("models_out");
            var res = new BatchExporter(reg).Run(c, c.GetChildren("").ToList(), new BatchExportOptions(outDir, new Dictionary<ResourceCategory, string> { [ResourceCategory.Model] = "glb" }), null, default);
            Check(res.Succeeded == 4 && res.Failed == 0 && File.Exists(Path.Combine(outDir, "mesh_sphere.glb")) && File.Exists(Path.Combine(outDir, "hand_quads.glb")) && File.Exists(Path.Combine(outDir, "mesh_box.glb")),
                  $"export en lot Model → GLB : 4 fichiers (le GLB source est copié tel quel) ({res.Succeeded}/{res.Failed})");
            Check(Near(ModelFormats.Read(File.ReadAllBytes(Path.Combine(outDir, "mesh_torus.glb")), ".glb").Mesh.SurfaceArea(), MM["mesh_torus.ply"].area, 2e-4), "export PLY → GLB : surface conservée");
        }

        // ---- formats texte volumineux : pas de dégradation, débit mesuré ----
        {
            const int N = 360; int quads = (N - 1) * (N - 1);
            var sb = new StringBuilder(); var inv = System.Globalization.CultureInfo.InvariantCulture;
            sb.Append($"ply\nformat ascii 1.0\nelement vertex {N * N}\nproperty float x\nproperty float y\nproperty float z\nproperty uchar red\nelement face {quads * 2}\nproperty list uchar int vertex_indices\nend_header\n");
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) sb.Append(x.ToString(inv)).Append(' ').Append(y.ToString(inv)).Append(' ').Append(((x * y) % 7).ToString(inv)).Append(" 200\n");
            for (int y = 0; y < N - 1; y++) for (int x = 0; x < N - 1; x++) { int a = y * N + x, b = a + 1, c = a + N, d = c + 1; sb.Append($"3 {a} {b} {d}\n3 {a} {d} {c}\n"); }
            var ply = Encoding.ASCII.GetBytes(sb.ToString());
            var sw = Stopwatch.StartNew(); var m = ModelFormats.Read(ply, ".ply").Mesh; var tPly = sw.Elapsed.TotalMilliseconds;
            using var oms = new MemoryStream(); ModelFormats.Write(m, "obj", oms); var obj = oms.ToArray();
            sw.Restart(); var m2 = ModelFormats.Read(obj, ".obj").Mesh; var tObj = sw.Elapsed.TotalMilliseconds;
            var stl = new StringBuilder("solid g\n");
            for (int t = 0; t < m.Indices.Length; t += 3) { stl.Append("facet normal 0 0 1\nouter loop\n"); for (int k = 0; k < 3; k++) { int v = m.Indices[t + k] * 3; stl.Append("vertex ").Append(m.Positions[v].ToString(inv)).Append(' ').Append(m.Positions[v + 1].ToString(inv)).Append(' ').Append(m.Positions[v + 2].ToString(inv)).Append('\n'); } stl.Append("endloop\nendfacet\n"); }
            stl.Append("endsolid g\n"); var stlBytes = Encoding.ASCII.GetBytes(stl.ToString());
            sw.Restart(); var m3 = ModelFormats.Read(stlBytes, ".stl").Mesh; var tStl = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] {quads * 2:N0} triangles en texte : PLY ASCII {ply.Length >> 20} Mo en {tPly:0} ms, OBJ {obj.Length >> 20} Mo en {tObj:0} ms, STL ASCII {stlBytes.Length >> 20} Mo en {tStl:0} ms");
            Check(m.TriangleCount == quads * 2 && m2.TriangleCount == m.TriangleCount && m3.TriangleCount == m.TriangleCount && m3.VertexCount == m.VertexCount, "texte volumineux : PLY ASCII, OBJ et STL ASCII relus avec le même nombre de triangles (STL : sommets soudés comme à l'origine)");
            Check(Near(m2.SurfaceArea(), m.SurfaceArea(), 1e-5) && Near(m3.SurfaceArea(), m.SurfaceArea(), 1e-5), "texte volumineux : surface identique dans les trois formats");
            Check(tPly < 8000 && tObj < 8000 && tStl < 8000, "texte volumineux : chaque lecture en moins de 8 s (seuil large)");
        }

        // ---- gros modèle : aperçu refusé proprement, performances mesurées ----
        {
            const int N = 1030; int verts = N * N; int quads = (N - 1) * (N - 1);
            using var ms = new MemoryStream();
            var head = Encoding.ASCII.GetBytes($"ply\nformat binary_little_endian 1.0\nelement vertex {verts}\nproperty float x\nproperty float y\nproperty float z\nelement face {quads * 2}\nproperty list uchar int vertex_indices\nend_header\n");
            ms.Write(head); var b4 = new byte[4];
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { foreach (var f in new float[] { x, y, (x * y) % 7 }) { BitConverter.TryWriteBytes(b4, f); ms.Write(b4); } }
            var rec = new byte[13]; rec[0] = 3;
            for (int y = 0; y < N - 1; y++) for (int x = 0; x < N - 1; x++)
                {
                    int a = y * N + x, b = a + 1, cc = a + N, d = cc + 1;
                    foreach (var (i0, i1, i2) in new[] { (a, b, d), (a, d, cc) }) { BitConverter.TryWriteBytes(rec.AsSpan(1), i0); BitConverter.TryWriteBytes(rec.AsSpan(5), i1); BitConverter.TryWriteBytes(rec.AsSpan(9), i2); ms.Write(rec); }
                }
            var big = ms.ToArray();
            var reg = new ResourceRegistry(); BuiltInModules.RegisterAll(reg);
            var dir = TempDir("bigmodel"); File.WriteAllBytes(Path.Combine(dir, "grand.ply"), big);
            using var c = new FolderContainer(dir); var it = c.GetChildren("")[0]; reg.Classify(it);
            var sw = Stopwatch.StartNew(); var prev = reg.LoadPreview(c, it, null, default); var t = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] PLY de {quads * 2:N0} triangles ({big.Length >> 20} Mo) : lu et analysé en {t:0} ms");
            Check(prev is InfoContent { IsError: false } ic && ic.Message.Contains("trop lourd") && ic.Properties.Any(p => p.Name == "Triangles"), "modèle de plus de 2 millions de triangles : aperçu refusé avec explication, informations conservées");
            Check(t < 15000, "gros modèle : lecture en moins de 15 s (seuil large)");
            // modèle moyen (500 000 triangles) : lecture et conversion chronométrées
            var mid = ModelFormats.Read(big, ".ply").Mesh;
            sw.Restart(); using var o = new MemoryStream(); ModelFormats.Write(mid, "glb", o); var tw = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); var back = ModelFormats.Read(o.ToArray(), ".glb").Mesh; var tr = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] {mid.TriangleCount:N0} triangles : écriture GLB {tw:0} ms ({o.Length >> 20} Mo), relecture GLB {tr:0} ms");
            Check(back.TriangleCount == mid.TriangleCount && Near(back.SurfaceArea(), mid.SurfaceArea(), 1e-5), "gros modèle : aller-retour GLB sans perte");
        }
    }
}
