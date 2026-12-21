using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using GtaAll.BuiltIn;
using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

/// <summary>
/// Peau GLB (indices et poids d'os, squelette) : écriture (JOINTS_0, WEIGHTS_0, un nœud par os, armature, matrices de repos inverses) et lecture
/// (un seul squelette, repli sur la géométrie seule avec la raison dès que le fichier sort de ce cadre). Fichiers synthétiques : ces tests prouvent la
/// cohérence du code et la validité glTF vérifiée hors de C# (validateur Khronos, voir tools/validate-glb.js), pas la conformité avec les modèles du jeu.
/// </summary>
static class ModelSkinTests
{
    // ---------------- matrices 4×4 en double, colonne par colonne ----------------
    static double[] Id() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    static double[] Mul(double[] a, double[] b)
    {
        var r = new double[16];
        for (int c = 0; c < 4; c++) for (int row = 0; row < 4; row++) { double s = 0; for (int k = 0; k < 4; k++) s += a[k * 4 + row] * b[c * 4 + k]; r[c * 4 + row] = s; }
        return r;
    }
    static double[] Tr(double x, double y, double z) { var m = Id(); m[12] = x; m[13] = y; m[14] = z; return m; }
    static double[] Sc(double x, double y, double z) { var m = Id(); m[0] = x; m[5] = y; m[10] = z; return m; }
    static double[] RotZ(double degrees) { double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a); return new[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }; }
    static double[] RotX(double degrees) { double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a); return new[] { 1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0, 0, 0, 0, 1 }; }
    /// <summary>Cisaillement : la colonne 1 contient k fois la colonne 0 (aucune décomposition en translation, rotation, échelle n'existe).</summary>
    static double[] Shear(double k) { var m = Id(); m[4] = k; return m; }
    static double[] Invert(double[] a)
    {
        var m = new double[4, 8];
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) { m[r, c] = a[c * 4 + r]; m[r, 4 + c] = r == c ? 1 : 0; }
        for (int col = 0; col < 4; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 4; r++) if (Math.Abs(m[r, col]) > Math.Abs(m[pivot, col])) pivot = r;
            for (int c = 0; c < 8; c++) (m[col, c], m[pivot, c]) = (m[pivot, c], m[col, c]);
            double d = m[col, col];
            for (int c = 0; c < 8; c++) m[col, c] /= d;
            for (int r = 0; r < 4; r++) { if (r == col) continue; double f = m[r, col]; for (int c = 0; c < 8; c++) m[r, c] -= f * m[col, c]; }
        }
        var inverse = new double[16];
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) inverse[c * 4 + r] = m[r, 4 + c];
        return inverse;
    }
    static float[] ToFloats(double[] m) => m.Select(v => (float)v).ToArray();
    static bool Near(double a, double b, double tolerance = 1e-5) => Math.Abs(a - b) <= tolerance;
    static bool SameBytes(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    /// <summary>Matrice locale d'un nœud glTF : « matrix », ou translation · rotation (quaternion x, y, z, w) · échelle.</summary>
    static double[] Local(JsonNode node)
    {
        if (node["matrix"] is JsonArray matrix) return matrix.Select(v => (double)v!).ToArray();
        double[] t = node["translation"] is JsonArray ta ? ta.Select(v => (double)v!).ToArray() : new double[] { 0, 0, 0 };
        double[] q = node["rotation"] is JsonArray qa ? qa.Select(v => (double)v!).ToArray() : new double[] { 0, 0, 0, 1 };
        double[] s = node["scale"] is JsonArray sa ? sa.Select(v => (double)v!).ToArray() : new double[] { 1, 1, 1 };
        double x = q[0], y = q[1], z = q[2], w = q[3];
        return new[]
        {
            (1 - 2 * (y * y + z * z)) * s[0], 2 * (x * y + z * w) * s[0], 2 * (x * z - y * w) * s[0], 0,
            2 * (x * y - z * w) * s[1], (1 - 2 * (x * x + z * z)) * s[1], 2 * (y * z + x * w) * s[1], 0,
            2 * (x * z + y * w) * s[2], 2 * (y * z - x * w) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
            t[0], t[1], t[2], 1
        };
    }

    static JsonObject GlbJson(byte[] glb)
    {
        int length = BitConverter.ToInt32(glb, 12);
        return JsonNode.Parse(Encoding.UTF8.GetString(glb, 20, length))!.AsObject();
    }

    /// <summary>Plus grand écart entre (matrice monde de chaque os, déduite des nœuds du fichier) × (sa matrice de repos inverse) et l'identité.</summary>
    static double RestPoseDeviation(JsonObject gltf, IReadOnlyList<MeshBone> bones)
    {
        var nodes = gltf["nodes"]!.AsArray(); var parent = new int[nodes.Count]; Array.Fill(parent, -1);
        for (int n = 0; n < nodes.Count; n++) if (nodes[n]!["children"] is JsonArray kids) foreach (var kid in kids) parent[(int)kid!] = n;
        double[] World(int n) => parent[n] < 0 ? Local(nodes[n]!) : Mul(World(parent[n]), Local(nodes[n]!));
        var joints = gltf["skins"]![0]!["joints"]!.AsArray();
        double worst = 0;
        for (int i = 0; i < joints.Count; i++)
        {
            var product = Mul(World((int)joints[i]!), bones[i].InverseBind.Select(v => (double)v).ToArray());
            for (int k = 0; k < 16; k++) worst = Math.Max(worst, Math.Abs(product[k] - Id()[k]));
        }
        return worst;
    }

    // ---------------- un maillage à peau ----------------
    static readonly string[] BoneNames = { "base", "milieu", "pointe", "autre", "miroir", "cisaille" };
    static readonly int[] BoneParents = { -1, 0, 1, -1, 3, 0 };

    /// <summary>Six os en deux arbres : translations, rotations, échelle, échelle négative (miroir) et un cisaillement (non décomposable).</summary>
    static double[][] BoneWorlds()
    {
        var local = new[]
        {
            Id(),
            Mul(Mul(Tr(0.5, 1, 2), RotZ(30)), Id()),
            Mul(Mul(Tr(0, 0, 3), RotX(-20)), Id()),
            Mul(Tr(5, 0, 0), Sc(2, 1, 0.5)),
            Sc(-1, 1, 1),
            Mul(Tr(1, 0, 0), Shear(0.5)),
        };
        var world = new double[6][];
        for (int i = 0; i < 6; i++) world[i] = BoneParents[i] < 0 ? local[i] : Mul(world[BoneParents[i]], local[i]);
        return world;
    }

    static MeshBone[] Bones() => BoneWorlds().Select((w, i) => new MeshBone(BoneNames[i], BoneParents[i], ToFloats(Invert(w)))).ToArray();

    /// <summary>Boîte 1 × 2 × 5 (8 sommets) ; les huit sommets ont des influences choisies pour exercer la normalisation.</summary>
    static MeshData SkinnedTower(ushort[]? joints = null, float[]? weights = null, IReadOnlyList<MeshBone>? bones = null, bool influences = true)
    {
        var pos = new float[] { 0, 0, 0, 1, 0, 0, 1, 2, 0, 0, 2, 0, 0, 0, 5, 1, 0, 5, 1, 2, 5, 0, 2, 5 };
        var idx = new[] { 0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5 };
        joints ??= new ushort[]
        {
            0, 0, 0, 0,   0, 1, 0, 0,   1, 1, 2, 0,   0, 1, 0, 0,   3, 3, 3, 3,   3, 2, 1, 3,   4, 5, 0, 0,   5, 5, 5, 5,
        };
        weights ??= new float[]
        {
            1, 0, 0, 0,   0.7f, 0.3f, 0, 0,   0.2f, 0.3f, 0.5f, 0,   2, 2, 0, 0,   0, 0, 0, 0,   0.4f, 0.6f, 0, 0,   0.25f, 0.75f, 0, 0,   0.1f, 0.1f, 0.1f, 0.1f,
        };
        return new MeshData(pos, idx, MeshData.ComputeSmoothNormals(pos, idx), null, "peau", null, null, influences ? joints : null, influences ? weights : null, null, bones ?? Bones());
    }

    /// <summary>Ce que l'écriture doit avoir fait des influences ci-dessus : doublons fusionnés, poids renormalisés, places inutilisées à l'indice 0.</summary>
    static readonly ushort[] ExpectedJoints =
    {
        0, 0, 0, 0,   0, 1, 0, 0,   1, 2, 0, 0,   0, 1, 0, 0,   0, 0, 0, 0,   3, 2, 0, 0,   4, 5, 0, 0,   5, 0, 0, 0,
    };
    static readonly float[] ExpectedWeights =
    {
        1, 0, 0, 0,   0.7f, 0.3f, 0, 0,   0.5f, 0.5f, 0, 0,   0.5f, 0.5f, 0, 0,   1, 0, 0, 0,   0.4f, 0.6f, 0, 0,   0.25f, 0.75f, 0, 0,   1, 0, 0, 0,
    };

    static byte[] WriteGlb(MeshData mesh, bool? zUp = null)
    {
        using var ms = new MemoryStream();
        if (zUp == null) ModelFormats.Write(mesh, "glb", ms); else ModelFormats.Write(mesh, "glb", ms, zUp.Value);
        return ms.ToArray();
    }

    // ---------------- glTF fabriqués à la main ----------------
    /// <summary>
    /// Triangle à peau, tampon intégré : deux os (nœuds 1 et 2, l'os 2 est l'enfant du premier, 2 unités plus haut), trois sommets liés à l'os 0, à l'os 1,
    /// puis moitié-moitié. Les accesseurs 0 à 4 sont : positions, indices, JOINTS_0, WEIGHTS_0, matrices de repos inverses.
    /// </summary>
    static JsonObject SkinnedTriangle(bool byteInfluences = false)
    {
        using var buffer = new MemoryStream(); var views = new JsonArray();
        int View(byte[] data)
        {
            while (buffer.Length % 4 != 0) buffer.WriteByte(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)buffer.Length, ["byteLength"] = data.Length });
            buffer.Write(data);
            return views.Count - 1;
        }
        static byte[] F(params float[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        static byte[] U16(params ushort[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        int positions = View(F(0, 0, 0, 1, 0, 0, 0, 1, 0)), indices = View(U16(0, 1, 2));
        int joints = byteInfluences ? View(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }) : View(U16(0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0));
        int weights = byteInfluences ? View(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 128, 127, 0, 0 }) : View(F(1, 0, 0, 0, 1, 0, 0, 0, 0.5f, 0.5f, 0, 0));
        int matrices = View(F(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -2, 0, 1));
        return JsonNode.Parse($$"""
        {
          "asset": { "version": "2.0" },
          "buffers": [ { "byteLength": {{buffer.Length}}, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(buffer.ToArray())}}" } ],
          "bufferViews": {{views.ToJsonString()}},
          "accessors": [
            { "bufferView": {{positions}}, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [1,1,0] },
            { "bufferView": {{indices}}, "componentType": 5123, "count": 3, "type": "SCALAR" },
            { "bufferView": {{joints}}, "componentType": {{(byteInfluences ? 5121 : 5123)}}, "count": 3, "type": "VEC4" },
            { "bufferView": {{weights}}, "componentType": {{(byteInfluences ? 5121 : 5126)}}, {{(byteInfluences ? "\"normalized\": true," : "")}} "count": 3, "type": "VEC4" },
            { "bufferView": {{matrices}}, "componentType": 5126, "count": 2, "type": "MAT4" } ],
          "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0, "JOINTS_0": 2, "WEIGHTS_0": 3 }, "indices": 1 } ] } ],
          "nodes": [ { "mesh": 0, "skin": 0, "name": "peau" }, { "name": "racine", "children": [2] }, { "name": "enfant", "translation": [0, 2, 0] } ],
          "scenes": [ { "nodes": [0, 1] } ], "scene": 0,
          "skins": [ { "joints": [1, 2], "inverseBindMatrices": 4 } ]
        }
        """)!.AsObject();
    }

    static (ModelContent Content, string? Note, string? Unread) Preview(ResourceRegistry registry, JsonObject gltf)
    {
        var dir = TempDir("skin");
        File.WriteAllBytes(Path.Combine(dir, "m.gltf"), Encoding.UTF8.GetBytes(gltf.ToJsonString()));
        using var container = new FolderContainer(dir);
        var item = container.GetChildren("").First(i => i.Name == "m.gltf");
        registry.Classify(item);
        var content = (ModelContent)registry.LoadPreview(container, item, null, default);
        return (content, content.Properties.FirstOrDefault(p => p.Name == "Remarque")?.Value, content.Properties.FirstOrDefault(p => p.Name == "Éléments non lus")?.Value);
    }

    public static void Run()
    {
        var registry = new ResourceRegistry();
        BuiltInModules.RegisterAll(registry);
        var keep = Environment.GetEnvironmentVariable("GTAALL_KEEP_MODELS");

        // ---------------- écriture ----------------
        var tower = SkinnedTower();
        var glb = WriteGlb(tower);
        var gltf = GlbJson(glb);
        var nodes = gltf["nodes"]!.AsArray(); var skin = gltf["skins"]![0]!;
        var primitiveAttributes = gltf["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject();
        Check(primitiveAttributes.ContainsKey("JOINTS_0") && primitiveAttributes.ContainsKey("WEIGHTS_0") && gltf["skins"]!.AsArray().Count == 1, "peau : JOINTS_0, WEIGHTS_0 et une peau écrits");
        Check(nodes[0]!["mesh"] != null && (int)nodes[0]!["skin"]! == 0 && gltf["scenes"]![0]!["nodes"]!.AsArray().Select(n => (int)n!).SequenceEqual(new[] { 0, 1 }), "peau : le nœud du maillage porte la peau ; la scène a le maillage et l'armature");
        Check(nodes.Count == 2 + 6 && (string)nodes[1]!["name"]! == "Squelette" && nodes[1]!["children"]!.AsArray().Select(n => (int)n!).SequenceEqual(new[] { 2, 5 }),
            "peau : une armature racine commune (les deux arbres d'os y sont rattachés) puis un nœud par os");
        Check(skin["joints"]!.AsArray().Select(n => (int)n!).SequenceEqual(Enumerable.Range(2, 6)) && (int)skin["skeleton"]! == 1, "peau : joints dans l'ordre des os, squelette = armature");
        var accessors = gltf["accessors"]!.AsArray(); var matrixAccessor = accessors[(int)skin["inverseBindMatrices"]!]!;
        Check((string)matrixAccessor["type"]! == "MAT4" && (int)matrixAccessor["count"]! == 6 && (int)matrixAccessor["componentType"]! == 5126, "peau : un accesseur MAT4 flottant avec une matrice de repos inverse par os");
        var jointAccessor = accessors[(int)primitiveAttributes["JOINTS_0"]!]!;
        Check((int)jointAccessor["componentType"]! == 5123 && (string)jointAccessor["type"]! == "VEC4" && (int)jointAccessor["count"]! == 8, "peau : JOINTS_0 en entiers 16 bits non signés, VEC4, un par sommet");
        Check(nodes.Skip(2).Select(n => (string)n!["name"]!).SequenceEqual(BoneNames) && nodes[2]!["children"]!.AsArray().Select(n => (int)n!).SequenceEqual(new[] { 3, 7 }), "peau : noms et enfants des nœuds d'os");

        Check(RestPoseDeviation(gltf, tower.Skeleton) < 1e-4, "peau : à la pose de repos, (matrice monde du nœud) × (matrice de repos inverse) vaut l'identité pour les six os");
        Check(!nodes[2]!.AsObject().ContainsKey("matrix") && !nodes[2]!.AsObject().ContainsKey("translation") && !nodes[2]!.AsObject().ContainsKey("rotation") && !nodes[2]!.AsObject().ContainsKey("scale"),
            "peau : un os à l'identité n'écrit aucune transformation");
        Check(nodes[3]!.AsObject().ContainsKey("translation") && nodes[3]!.AsObject().ContainsKey("rotation") && !nodes[3]!.AsObject().ContainsKey("matrix") && !nodes[3]!.AsObject().ContainsKey("scale"),
            "peau : translation et rotation écrites pour un os rigide, sans échelle ni matrice");
        Check(nodes[5]!.AsObject().ContainsKey("scale") && nodes[6]!.AsObject().ContainsKey("scale") && (double)nodes[6]!["scale"]![0]! < 0, "peau : échelle écrite, négative pour le miroir");
        Check(nodes[7]!.AsObject().ContainsKey("matrix") && !nodes[7]!.AsObject().ContainsKey("rotation"), "peau : un cisaillement, qui n'a pas de décomposition, est écrit en matrice");

        // ---------------- aller-retour ----------------
        var back = ModelFormats.Read(glb, ".glb");
        var bm = back.Mesh;
        Check(bm.Skeleton.Count == 6 && bm.Skeleton.Select(b => b.Name).SequenceEqual(BoneNames) && bm.Skeleton.Select(b => b.Parent).SequenceEqual(BoneParents), "peau : relue, mêmes os, mêmes noms, mêmes parents");
        Check(Enumerable.Range(0, 6).All(i => bm.Skeleton[i].InverseBind.SequenceEqual(tower.Skeleton[i].InverseBind)), "peau : matrices de repos inverses relues à l'identique (flottants)");
        Check(bm.BoneIndices!.SequenceEqual(ExpectedJoints) && bm.BoneWeights!.Zip(ExpectedWeights).All(p => Near(p.First, p.Second, 1e-6)),
            "peau : influences relues = influences normalisées (doublons fusionnés, poids de somme 1, sommet sans poids lié à l'os 0, places inutilisées à 0)");
        bool sums = Enumerable.Range(0, 8).All(v => Near(bm.BoneWeights!.Skip(v * 4).Take(4).Sum(), 1, 1e-6));
        Check(sums, "peau : la somme des poids de chaque sommet vaut 1");
        Check(bm.Positions.SequenceEqual(tower.Positions) && bm.Indices.SequenceEqual(tower.Indices) && !back.ZUp, "peau : la géométrie est relue sans transformation de nœud");
        var again = ModelFormats.Read(WriteGlb(bm), ".glb").Mesh;
        Check(again.BoneIndices!.SequenceEqual(bm.BoneIndices) && again.BoneWeights!.SequenceEqual(bm.BoneWeights) && again.Skeleton.Select(b => b.InverseBind).SelectMany(m => m).SequenceEqual(bm.Skeleton.SelectMany(b => b.InverseBind)),
            "peau : écrire puis relire un maillage déjà relu ne change plus rien");

        // ---------------- ce qui n'écrit pas de peau ----------------
        var plainBytes = WriteGlb(new MeshData(tower.Positions, tower.Indices, tower.Normals, null, "peau"));
        Check(SameBytes(WriteGlb(SkinnedTower(influences: false)), plainBytes), "peau : un squelette sans indices ni poids d'os n'écrit aucune peau (fichier identique à celui sans squelette)");
        Check(SameBytes(WriteGlb(SkinnedTower(bones: Array.Empty<MeshBone>())), plainBytes), "peau : des indices et des poids sans squelette n'écrivent aucune peau");

        // ---------------- influences aléatoires : 3 000 sommets, 40 os, des doublons, des zéros, des poids non normalisés ----------------
        {
            var random = new Random(20261220);
            const int vertexCount = 3000, boneCount = 40;
            var pos = new float[vertexCount * 3]; for (int i = 0; i < pos.Length; i++) pos[i] = (float)(random.NextDouble() * 10 - 5);
            var idx = new int[(vertexCount - 2) * 3]; for (int i = 0; i < idx.Length; i++) idx[i] = random.Next(vertexCount);
            var joints = new ushort[vertexCount * 4]; var weights = new float[vertexCount * 4];
            for (int v = 0; v < vertexCount; v++)
                for (int k = 0; k < 4; k++)
                {
                    joints[v * 4 + k] = (ushort)random.Next(boneCount);
                    weights[v * 4 + k] = random.Next(4) == 0 ? 0 : (float)(random.NextDouble() * (v % 3 == 0 ? 7 : 1));      // un tiers des sommets : poids bien au-delà de 1
                }
            var worlds = new double[boneCount][]; var bones = new MeshBone[boneCount];
            for (int b = 0; b < boneCount; b++)
            {
                int parent = b < 3 ? -1 : random.Next(b);                      // trois arbres, l'indice d'un parent est toujours plus petit
                var local = Mul(Mul(Tr(random.NextDouble() * 4 - 2, random.NextDouble() * 4 - 2, random.NextDouble() * 4 - 2), Mul(RotZ(random.Next(360)), RotX(random.Next(360)))), Sc(0.5 + random.NextDouble(), 0.5 + random.NextDouble(), 0.5 + random.NextDouble()));
                worlds[b] = parent < 0 ? local : Mul(worlds[parent], local);
                bones[b] = new MeshBone("os" + b, parent, ToFloats(Invert(worlds[b])));
            }
            var random3000 = new MeshData(pos, idx, null, null, "aléatoire", null, null, joints, weights, null, bones);
            var written = WriteGlb(random3000); var readBack = ModelFormats.Read(written, ".glb").Mesh;
            bool good = readBack.BoneIndices!.Length == vertexCount * 4 && readBack.Skeleton.Count == boneCount;
            for (int v = 0; good && v < vertexCount; v++)
            {
                double sum = 0; var seen = new HashSet<int>();
                for (int k = 0; k < 4; k++)
                {
                    float w = readBack.BoneWeights![v * 4 + k]; int j = readBack.BoneIndices[v * 4 + k];
                    sum += w;
                    if (w > 0 && !seen.Add(j)) good = false;                  // aucun os cité deux fois avec un poids non nul
                    if (w == 0 && j != 0) good = false;                       // place inutilisée : indice 0
                    if (j >= boneCount) good = false;
                }
                if (Math.Abs(sum - 1) > 1e-6) good = false;
            }
            Check(good, "peau : 3 000 sommets aux influences quelconques sortent valides (somme des poids 1, aucun doublon, places inutilisées à 0)");
            Check(RestPoseDeviation(GlbJson(written), readBack.Skeleton) < 1e-3, "peau : 40 os à rotations et échelles quelconques : nœuds et matrices de repos inverses cohérents");
            // le résultat du skinning ne change pas : pour chaque sommet, Σ poids · pose · IBM · v est le même avant et après normalisation (poses quelconques)
            var poses = Enumerable.Range(0, boneCount).Select(b => Mul(worlds[b], Mul(Tr(random.NextDouble(), random.NextDouble(), random.NextDouble()), RotZ(random.Next(90))))).ToArray();
            double Skin(MeshData m, int v, int axis, bool normalize)
            {
                double total = 0, sumWeights = 0;
                for (int k = 0; k < 4; k++) sumWeights += m.BoneWeights![v * 4 + k];
                for (int k = 0; k < 4; k++)
                {
                    double w = m.BoneWeights![v * 4 + k]; if (w == 0) continue;
                    int bone = m.BoneIndices![v * 4 + k];
                    var p = Mul(Mul(poses[bone], m.Skeleton[bone].InverseBind.Select(x => (double)x).ToArray()), Tr(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]));
                    total += (normalize ? w / sumWeights : w) * p[12 + axis];
                }
                return total;
            }
            bool sameSkinning = true;
            for (int v = 0; v < vertexCount; v += 7)
                for (int axis = 0; axis < 3; axis++)
                {
                    bool anyWeight = Enumerable.Range(0, 4).Any(k => random3000.BoneWeights![v * 4 + k] > 0);
                    if (!anyWeight) continue;                                // un sommet sans poids est lié à l'os 0 : pas de référence à comparer
                    if (Math.Abs(Skin(random3000, v, axis, normalize: true) - Skin(readBack, v, axis, normalize: false)) > 2e-3) sameSkinning = false;
                }
            Check(sameSkinning, "peau : la normalisation des influences ne change pas la position skinnée d'un sommet (poses quelconques)");
            if (keep != null) { Directory.CreateDirectory(keep); File.WriteAllBytes(Path.Combine(keep, "peau_aleatoire__glb.glb"), written); }
        }

        // ---------------- peau et axe vertical (M-5) ----------------
        var rotated = WriteGlb(tower, zUp: true);
        var rotatedJson = GlbJson(rotated); var rotatedMesh = ModelFormats.Read(rotated, ".glb").Mesh;
        Check(RestPoseDeviation(rotatedJson, rotatedMesh.Skeleton) < 1e-4 && Enumerable.Range(0, 6).All(i => rotatedMesh.Skeleton[i].InverseBind.SequenceEqual(tower.ZUpToYUp().Skeleton[i].InverseBind)),
            "peau : exportée depuis un modèle Z haut, la peau est tournée avec la géométrie (les os restent cohérents avec leurs matrices)");
        if (keep != null) { Directory.CreateDirectory(keep); File.WriteAllBytes(Path.Combine(keep, "peau_tour__glb.glb"), glb); File.WriteAllBytes(Path.Combine(keep, "peau_tour_zup__glb.glb"), rotated); }

        // ---------------- lecture : un fichier valide ----------------
        {
            var baseline = SkinnedTriangle();
            var (content, note, unread) = Preview(registry, baseline);
            var mesh = content.Mesh;
            Check(mesh.Skeleton.Count == 2 && mesh.Skeleton[0].Name == "racine" && mesh.Skeleton[1].Name == "enfant" && mesh.Skeleton[0].Parent == -1 && mesh.Skeleton[1].Parent == 0, "peau lue : deux os, noms des nœuds, parent de l'enfant");
            Check(Near(mesh.Skeleton[1].InverseBind[13], -2) && mesh.Skeleton[0].InverseBind[0] == 1, "peau lue : matrices de repos inverses de l'accesseur");
            Check(mesh.BoneIndices!.SequenceEqual(new ushort[] { 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }) && mesh.BoneWeights!.SequenceEqual(new[] { 1f, 0, 0, 0, 1, 0, 0, 0, 0.5f, 0.5f, 0, 0 }), "peau lue : indices et poids de chaque sommet");
            Check(note == null && unread == null, "peau lue : ni remarque ni élément non lu pour un fichier cohérent");

            var bytes = SkinnedTriangle(byteInfluences: true);
            var fromBytes = Preview(registry, bytes);
            Check(fromBytes.Content.Mesh.BoneIndices!.SequenceEqual(mesh.BoneIndices) && Near(fromBytes.Content.Mesh.BoneWeights![8], 128 / 255.0, 1e-6) && Near(fromBytes.Content.Mesh.BoneWeights[9], 127 / 255.0, 1e-6) && fromBytes.Unread == null,
                "peau lue : indices sur 8 bits et poids entiers normalisés acceptés");

            var moved = SkinnedTriangle(); moved["nodes"]![0]!.AsObject()["translation"] = new JsonArray(10, 0, 0);
            Check(Preview(registry, moved).Content.Mesh.Positions.SequenceEqual(mesh.Positions), "peau lue : la transformation du nœud d'un maillage à peau est ignorée (spécification glTF)");
            var unskinned = SkinnedTriangle(); unskinned["nodes"]![0]!.AsObject().Remove("skin"); unskinned["nodes"]![0]!.AsObject()["translation"] = new JsonArray(10, 0, 0);
            unskinned["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject().Remove("JOINTS_0"); unskinned["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject().Remove("WEIGHTS_0"); unskinned.Remove("skins");
            Check(Near(Preview(registry, unskinned).Content.Mesh.Positions[0], 10), "peau lue : sans peau, la même transformation est appliquée aux sommets (témoin)");

            var intermediate = SkinnedTriangle();
            var intermediateNodes = intermediate["nodes"]!.AsArray();
            intermediateNodes[1]!["children"] = new JsonArray(3); intermediateNodes.Add(new JsonObject { ["name"] = "intermédiaire", ["children"] = new JsonArray(2) });
            Check(Preview(registry, intermediate).Content.Mesh.Skeleton[1].Parent == 0, "peau lue : le parent d'un os est son ancêtre le plus proche qui est un os (un nœud intermédiaire est traversé)");

            var posed = SkinnedTriangle(); posed["nodes"]![2]!["translation"] = new JsonArray(0, 5, 0);
            var posedResult = Preview(registry, posed);
            Check(posedResult.Content.Mesh.Skeleton.Count == 2 && posedResult.Note != null && posedResult.Note.Contains("pose du fichier diffère"), "peau lue : une pose différente de la pose de repos est signalée, la peau est lue quand même");

            var extra = SkinnedTriangle();
            var extraAttributes = extra["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject(); extraAttributes["JOINTS_1"] = 2; extraAttributes["WEIGHTS_1"] = 3;
            var extraResult = Preview(registry, extra);
            Check(extraResult.Content.Mesh.Skeleton.Count == 2 && extraResult.Unread != null && extraResult.Unread.Contains("au-delà de 4") && !extraResult.Unread.Contains("peaux"), "peau lue : le jeu d'influences JOINTS_1 est signalé comme non lu, sans empêcher la lecture de la peau");

            var unusedSlot = SkinnedTriangle(); var jointData = unusedSlot["buffers"]![0]!["uri"]!.GetValue<string>();
            var raw = Convert.FromBase64String(jointData[(jointData.IndexOf(',') + 1)..]);
            int jointOffset = (int)unusedSlot["bufferViews"]![2]!["byteOffset"]!; raw[jointOffset + 2] = 9;                  // sommet 0, deuxième place : os 9 (hors liste) avec un poids nul
            unusedSlot["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(raw);
            var unusedResult = Preview(registry, unusedSlot);
            Check(unusedResult.Content.Mesh.Skeleton.Count == 2 && unusedResult.Content.Mesh.BoneIndices![1] == 0, "peau lue : un indice hors liste sur une place de poids nul est ramené à 0");

            if (keep != null) File.WriteAllBytes(Path.Combine(keep, "peau_triangle__gltf.gltf"), Encoding.UTF8.GetBytes(baseline.ToJsonString()));
        }

        // ---------------- pire cas : temps linéaire, jamais quadratique ----------------
        {
            // beaucoup d'os, en chaînes de 100 niveaux (le lecteur refuse plus de 128 niveaux de nœuds) : écriture puis relecture (65 536 os, le maximum, avec les cas lourds)
            bool heavy = Environment.GetEnvironmentVariable("GTAALL_HEAVY_TESTS") == "1";
            int boneCount = heavy ? 65_536 : 3_000; const int chainLength = 100;
            var chain = new MeshBone[boneCount];
            for (int b = 0; b < boneCount; b++) chain[b] = new MeshBone("o" + b, b % chainLength == 0 ? -1 : b - 1, ToFloats(Tr(0, -(b % chainLength) * 0.01, 0)));
            var chained = SkinnedTower(bones: chain);
            var sw = Stopwatch.StartNew(); var chainGlb = WriteGlb(chained); double tWrite = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); var chainBack = ModelFormats.Read(chainGlb, ".glb").Mesh; double tRead = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] peau de {boneCount:N0} os en chaînes de {chainLength} : écriture {tWrite:N0} ms, relecture {tRead:N0} ms ({chainGlb.Length / 1024:N0} Kio)");
            Check(chainBack.Skeleton.Count == boneCount && chainBack.Skeleton.Select(b => b.Parent).SequenceEqual(chain.Select(b => b.Parent)) && tWrite < 10_000 && tRead < 10_000,
                $"peau : {boneCount:N0} os en chaînes de {chainLength} niveaux écrits et relus avec leurs parents, en moins de 10 s (temps linéaire)");

            // une chaîne plus profonde que ce que le lecteur accepte : refus clair (le même que pour n'importe quelle hiérarchie de nœuds), jamais de dépassement de pile
            MeshBone[] Chain(int length) => Enumerable.Range(0, length).Select(b => new MeshBone("c" + b, b - 1, ToFloats(Tr(0, -b * 0.01, 0)))).ToArray();
            string? refusal = null;
            try { ModelFormats.Read(WriteGlb(SkinnedTower(bones: Chain(3_000))), ".glb"); } catch (InvalidDataException ex) { refusal = ex.Message; }
            Check(refusal != null && refusal.Contains("trop profonde"), "peau : une chaîne de 3 000 os, au-delà des 128 niveaux de nœuds que le lecteur accepte, est refusée avec un message clair");
            Check(ModelFormats.Read(WriteGlb(SkinnedTower(bones: Chain(120))), ".glb").Mesh.Skeleton.Count == 120, "peau : une chaîne de 120 os, sous cette limite, se relit");

            // 20 000 os rattachés à l'extrémité d'une chaîne de 20 000 nœuds ordinaires : le parent d'un os se cherche sur 128 nœuds au plus
            var hostile = SkinnedTriangle();
            var hostileNodes = hostile["nodes"]!.AsArray();
            const int ordinary = 20_000, bonesInFile = 20_000;
            int firstOrdinary = hostileNodes.Count, firstBone = firstOrdinary + ordinary;
            for (int i = 0; i < ordinary; i++)
            {
                var node = new JsonObject();
                if (i + 1 < ordinary) node["children"] = new JsonArray(firstOrdinary + i + 1);
                else node["children"] = new JsonArray(Enumerable.Range(0, bonesInFile).Select(j => (JsonNode)(firstBone + j)).ToArray());
                hostileNodes.Add(node);
            }
            for (int j = 0; j < bonesInFile; j++) hostileNodes.Add(new JsonObject());
            var uri = hostile["buffers"]![0]!["uri"]!.GetValue<string>(); var raw = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]).ToList();
            while (raw.Count % 4 != 0) raw.Add(0);
            int matricesOffset = raw.Count;
            for (int j = 0; j < bonesInFile; j++) raw.AddRange(new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }.SelectMany(BitConverter.GetBytes));
            hostile["buffers"]![0]!["byteLength"] = raw.Count; hostile["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(raw.ToArray());
            hostile["bufferViews"]!.AsArray().Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = matricesOffset, ["byteLength"] = bonesInFile * 64 });
            hostile["accessors"]!.AsArray().Add(new JsonObject { ["bufferView"] = 5, ["componentType"] = 5126, ["count"] = bonesInFile, ["type"] = "MAT4" });
            hostile["skins"]![0] = new JsonObject { ["inverseBindMatrices"] = 5, ["joints"] = new JsonArray(Enumerable.Range(0, bonesInFile).Select(j => (JsonNode)(firstBone + j)).ToArray()) };
            sw.Restart(); var hostileResult = Preview(registry, hostile); double tHostile = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   [mesure] {bonesInFile:N0} os au bout d'une chaîne de {ordinary:N0} nœuds ordinaires : lecture {tHostile:N0} ms");
            Check(hostileResult.Content.Mesh.Skeleton.Count == bonesInFile && hostileResult.Content.Mesh.Skeleton.All(b => b.Parent == -1) && tHostile < 10_000,
                "peau lue : 20 000 os séparés de tout parent par une très longue chaîne de nœuds ordinaires : tous racines, lus en moins de 10 s");
        }

        // ---------------- lecture : tout ce qui sort du cadre est lu sans peau, avec la raison ----------------
        void NotRead(string label, Action<JsonObject> mutate, string reason)
        {
            var model = SkinnedTriangle(); mutate(model);
            var (content, note, unread) = Preview(registry, model);
            Check(content.Mesh.VertexCount >= 3 && content.Mesh.Skeleton.Count == 0 && content.Mesh.BoneIndices == null && content.Mesh.BoneWeights == null
                && note != null && note.Contains("Peau non lue") && note.Contains(reason) && unread != null && unread.Contains("peaux (squelette)"),
                $"peau non lue ({label}) : géométrie seule, raison « {reason} » dans la remarque, peau listée comme non lue" + (note == null ? "" : $" — remarque obtenue : {note}"));
        }
        NotRead("matrices de repos inverses absentes", g => g["skins"]![0]!.AsObject().Remove("inverseBindMatrices"), "matrices de repos inverses absentes");
        NotRead("deux peaux", g =>
        {
            g["skins"]!.AsArray().Add(new JsonObject { ["joints"] = new JsonArray(1, 2), ["inverseBindMatrices"] = g["skins"]![0]!["inverseBindMatrices"]!.DeepClone() });
            g["nodes"]!.AsArray().Add(new JsonObject { ["mesh"] = 0, ["skin"] = 1 }); g["scenes"]![0]!["nodes"]!.AsArray().Add(3);
        }, "2 peaux distinctes");
        NotRead("un maillage sans peau à côté", g => { g["nodes"]!.AsArray().Add(new JsonObject { ["mesh"] = 0 }); g["scenes"]![0]!["nodes"]!.AsArray().Add(3); }, "sans peau voisinent");
        NotRead("peau inexistante", g => g["nodes"]![0]!["skin"] = 5, "la peau 5 n'existe pas");
        NotRead("aucun os", g => g["skins"]![0]!["joints"] = new JsonArray(), "peau sans os");
        NotRead("os en double", g => g["skins"]![0]!["joints"] = new JsonArray(1, 1), "nœuds distincts");
        NotRead("nombre de matrices faux", g => g["accessors"]![4]!["count"] = 1, "matrices de repos inverses invalides");
        NotRead("JOINTS_0 sans WEIGHTS_0", g => g["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject().Remove("WEIGHTS_0"), "JOINTS_0 sans WEIGHTS_0");
        NotRead("JOINTS_0 en flottants", g => g["accessors"]![2]!["componentType"] = 5126, "JOINTS_0 doit être en entiers");
        NotRead("poids négatif", g =>
        {
            var uri = g["buffers"]![0]!["uri"]!.GetValue<string>(); var raw = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
            BitConverter.GetBytes(-0.5f).CopyTo(raw, (int)g["bufferViews"]![3]!["byteOffset"]!);
            g["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(raw);
        }, "poids d'os négatif");
        NotRead("poids sur un os absent de la liste", g =>
        {
            var uri = g["buffers"]![0]!["uri"]!.GetValue<string>(); var raw = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
            BitConverter.GetBytes((ushort)7).CopyTo(raw, (int)g["bufferViews"]![2]!["byteOffset"]!);
            g["buffers"]![0]!["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(raw);
        }, "absent de la liste");
        NotRead("une primitive sans influences", g =>
        {
            var primitives = g["meshes"]![0]!["primitives"]!.AsArray();
            primitives.Add(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = 0 }, ["indices"] = 1 });
        }, "sans JOINTS_0 ni WEIGHTS_0");
    }
}
