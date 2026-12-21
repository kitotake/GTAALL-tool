using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GtaAll.Core.Media;
using GtaAll.Models;
using static T;

/// <summary>
/// glTF et GLB : coordonnées de texture, tangentes et matériaux (fiche M-4). Le lecteur les charge dans MeshData, l'écrivain les écrit, et un
/// maillage sans UV, tangente ni matériau produit exactement les mêmes octets qu'avant (empreintes SHA-256 relevées avant la refonte).
/// </summary>
static class ModelGltfAttributesTests
{
    static float[] Series(int count, float start, float step = 0.0625f) => Enumerable.Range(0, count).Select(i => start + i * step).ToArray();

    /// <summary>Boîte 1 × 2 × 3, quatre sommets par face (24 sommets, 36 indices) ; extras : UV, tangentes, matériaux et parties qui y renvoient.</summary>
    static MeshData Box(bool normals, bool colors, bool extras = false)
    {
        float sx = 1, sy = 2, sz = 3;
        var faces = new (float, float, float)[][]
        {
            new[] { (0f, 0f, 0f), (0f, sy, 0f), (sx, sy, 0f), (sx, 0f, 0f) }, new[] { (0f, 0f, sz), (sx, 0f, sz), (sx, sy, sz), (0f, sy, sz) },
            new[] { (0f, 0f, 0f), (sx, 0f, 0f), (sx, 0f, sz), (0f, 0f, sz) }, new[] { (0f, sy, 0f), (0f, sy, sz), (sx, sy, sz), (sx, sy, 0f) },
            new[] { (0f, 0f, 0f), (0f, 0f, sz), (0f, sy, sz), (0f, sy, 0f) }, new[] { (sx, 0f, 0f), (sx, sy, 0f), (sx, sy, sz), (sx, 0f, sz) },
        };
        var positions = new List<float>(); var indices = new List<int>();
        foreach (var face in faces)
        {
            int first = positions.Count / 3;
            foreach (var (x, y, z) in face) positions.AddRange(new[] { x, y, z });
            indices.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
        }
        if (extras)
            return new MeshData(positions.ToArray(), indices.ToArray(), null,
                new[] { new MeshPart("dessus", 0, 18, 0xFF0000, 0), new MeshPart("dessous", 18, 12, null, 1), new MeshPart("reste", 30, 6, 0x2244FF) }, "boîte",
                texCoords: new[] { Series(48, 0.125f), Series(48, 0.5f, 0.015625f) }, tangents: Series(96, 1f, 0.25f),
                materials: new[] { new MeshMaterial("Rouge", 0xFF0000), new MeshMaterial("Bleu translucide", 0x0000FF, 0.5f, true) });
        var parts = colors ? new[] { new MeshPart("haut", 0, 18, 0xFF8800), new MeshPart("bas", 18, 18, 0x2244FF) } : null;
        var mesh = new MeshData(positions.ToArray(), indices.ToArray(), null, parts, "boite");
        return normals ? mesh.WithNormals() : mesh;
    }

    static byte[] Write(MeshData mesh) { using var stream = new MemoryStream(); ModelFormats.Write(mesh, "glb", stream); return stream.ToArray(); }

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Lit un GLB sans passer par le lecteur du dépôt : (JSON, bloc binaire).</summary>
    static (JsonDocument Json, byte[] Bin) Container(byte[] glb)
    {
        int jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12, 4));
        var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        int binStart = 20 + jsonLength + 8;
        return (json, glb[binStart..]);
    }

    /// <summary>Valeurs flottantes d'un accesseur d'attribut (bufferView puis byteOffset de l'accesseur).</summary>
    static float[] Accessor(JsonDocument json, byte[] bin, int accessor)
    {
        var a = json.RootElement.GetProperty("accessors")[accessor];
        var view = json.RootElement.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        int components = a.GetProperty("type").GetString() switch { "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 1 };
        int offset = view.GetProperty("byteOffset").GetInt32() + (a.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0);
        return Enumerable.Range(0, a.GetProperty("count").GetInt32() * components).Select(i => BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(offset + i * 4, 4))).ToArray();
    }

    /// <summary>glTF à tampon intégré : un triangle (3 sommets), un jeu TEXCOORD_0 facultatif ; <paramref name="customize"/> modifie le JSON.</summary>
    static JsonObject Gltf(Action<JsonObject>? customize = null, float[]? uv = null)
    {
        var buffer = new byte[36 + 24 + 8];
        Buffer.BlockCopy(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, 0, buffer, 0, 36);
        Buffer.BlockCopy(uv ?? new float[] { 0, 0, 1, 0, 0, 1 }, 0, buffer, 36, 24);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 60); BitConverter.GetBytes((ushort)1).CopyTo(buffer, 62); BitConverter.GetBytes((ushort)2).CopyTo(buffer, 64);
        var root = JsonNode.Parse($$"""
        {
          "asset": { "version": "2.0" },
          "buffers": [ { "byteLength": 68, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(buffer)}}" } ],
          "bufferViews": [ { "buffer": 0, "byteOffset": 0, "byteLength": 36 }, { "buffer": 0, "byteOffset": 36, "byteLength": 24 }, { "buffer": 0, "byteOffset": 60, "byteLength": 6 } ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [1,1,0] },
            { "bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC2" },
            { "bufferView": 2, "componentType": 5123, "count": 3, "type": "SCALAR" } ],
          "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0, "TEXCOORD_0": 1 }, "indices": 2 } ] } ],
          "nodes": [ { "mesh": 0 } ], "scenes": [ { "nodes": [0] } ], "scene": 0
        }
        """)!.AsObject();
        customize?.Invoke(root);
        return root;
    }

    static JsonObject Also(this JsonObject node, Action<JsonObject> change) { change(node); return node; }

    static MeshData Read(JsonObject gltf) => ModelFormats.Read(Encoding.UTF8.GetBytes(gltf.ToJsonString()), ".gltf").Mesh;

    public static void Run()
    {
        // ---------------- compatibilité : sans UV ni matériau, les octets d'avant M-4 ----------------
        Check(Hash(Write(Box(false, false))) == "cba48809b27dca903e53021d90a9e92db937b1a1cb606d884f38e603ad309ac8"
              && Hash(Write(Box(true, false))) == "0c4fe2eac0882300bc645e515dcd6c561019adf8d59fe818b7d1b5658e160c73"
              && Hash(Write(Box(true, true))) == "c7f73527966a2f7b7a8abc7b4bc7d4501cccc06319522a811a5ab0fe4e720a98"
              && Hash(Write(Box(false, true))) == "992d8f69304cfb2ec17a9a9fd4a583f083c75ff30c05ffc2450dd565e56ec5a8",
            "GLB : un maillage sans UV, tangente ni matériau (simple, avec normales, avec couleurs) est écrit octet pour octet comme avant M-4");

        // ---------------- écriture : ce qui est dans le fichier, lu sans passer par notre lecteur ----------------
        var textured = Box(false, false, extras: true);
        var glb = Write(textured);
        var (json, bin) = Container(glb);
        var primitive = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var attributes = primitive.GetProperty("attributes");
        bool hasUv0 = attributes.TryGetProperty("TEXCOORD_0", out var uv0), hasUv1 = attributes.TryGetProperty("TEXCOORD_1", out var uv1);
        bool hasTangent = attributes.TryGetProperty("TANGENT", out var tangent);
        Check(hasUv0 && hasUv1 && hasTangent, "GLB écrit : les primitives déclarent TEXCOORD_0, TEXCOORD_1 et TANGENT");
        Check(Accessor(json, bin, uv0.GetInt32()).SequenceEqual(textured.TexCoords[0]) && Accessor(json, bin, uv1.GetInt32()).SequenceEqual(textured.TexCoords[1]),
            "GLB écrit : les deux jeux de coordonnées de texture sont dans le binaire, valeur pour valeur");
        Check(Accessor(json, bin, tangent.GetInt32()).SequenceEqual(textured.Tangents!), "GLB écrit : les tangentes (4 nombres par sommet) sont dans le binaire, valeur pour valeur");
        bool normalsAdded = attributes.TryGetProperty("NORMAL", out _);
        Check(normalsAdded && Accessor(json, bin, attributes.GetProperty("NORMAL").GetInt32()).Length == textured.Positions.Length,
            "GLB écrit : des tangentes sans normales -> les normales sont calculées et écrites (glTF exige NORMAL avec TANGENT)");
        var materials = json.RootElement.GetProperty("materials");
        Check(materials.GetArrayLength() == 3 && materials[0].GetProperty("name").GetString() == "Rouge" && materials[1].GetProperty("name").GetString() == "Bleu translucide"
              && materials[1].GetProperty("alphaMode").GetString() == "BLEND" && materials[1].GetProperty("doubleSided").GetBoolean() && !materials[0].TryGetProperty("alphaMode", out _) && !materials[0].TryGetProperty("doubleSided", out _),
            "GLB écrit : deux matériaux du maillage (le translucide en BLEND, double face) puis une couleur pour la partie sans matériau");
        var refs = json.RootElement.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray().Select(p => p.TryGetProperty("material", out var m) ? m.GetInt32() : -1).ToArray();
        Check(refs.SequenceEqual(new[] { 0, 1, 2 }), "GLB écrit : chaque partie renvoie à son matériau (0, 1 et la couleur ajoutée 2)");

        // ---------------- aller-retour : relu par notre lecteur, champ par champ ----------------
        var back = ModelFormats.Read(glb, ".glb").Mesh;
        bool cornersOk = back.TriangleCount == textured.TriangleCount;
        // le lecteur recopie les sommets pour chaque primitive : on compare coin par coin, par les indices
        for (int k = 0; k < textured.Indices.Length && cornersOk; k++)
        {
            int a = textured.Indices[k], b = back.Indices[k];
            cornersOk &= textured.Positions.AsSpan(a * 3, 3).SequenceEqual(back.Positions.AsSpan(b * 3, 3));
            for (int set = 0; set < 2; set++) cornersOk &= textured.TexCoords[set].AsSpan(a * 2, 2).SequenceEqual(back.TexCoords[set].AsSpan(b * 2, 2));
        }
        Check(back.TexCoords.Count == 2 && cornersOk, "GLB -> MeshData : les deux jeux de coordonnées de texture reviennent identiques sur chaque coin de triangle");
        Check(back.Materials.Count == 3 && back.Materials[0] == textured.Materials[0] && back.Materials[1] == textured.Materials[1]
              && back.Materials[2] == new MeshMaterial("Matériau 2", 0x2244FF, 1f, false),
            "GLB -> MeshData : matériaux relus (nom, couleur, opacité, double face) ; la couleur de partie est devenue le matériau « Matériau 2 »");
        Check(back.Parts.Select(p => p.MaterialIndex).SequenceEqual(new int?[] { 0, 1, 2 }) && back.Parts.Select(p => p.IndexCount).SequenceEqual(textured.Parts.Select(p => p.IndexCount))
              && back.Parts[0].Rgb == 0xFF0000 && back.Parts[2].Rgb == 0x2244FF && back.VertexCount == textured.VertexCount,
            "GLB -> MeshData : parties (tailles), matériaux référencés et couleurs conservés, sans recopie des sommets partagés");
        var twice = ModelFormats.Read(Write(back), ".glb").Mesh;
        Check(twice.Materials.SequenceEqual(back.Materials) && twice.TexCoords.Count == 2 && twice.TexCoords[0].SequenceEqual(back.TexCoords[0]) && twice.Parts.Select(p => p.MaterialIndex).SequenceEqual(back.Parts.Select(p => p.MaterialIndex)),
            "GLB -> MeshData -> GLB -> MeshData : stable au deuxième tour");

        // ---------------- lecture d'un glTF : coordonnées de texture ----------------
        var plain = Read(Gltf());
        Check(plain.TexCoords.Count == 1 && plain.TexCoords[0].SequenceEqual(new float[] { 0, 0, 1, 0, 0, 1 }), "glTF : TEXCOORD_0 lu (2 composantes par sommet)");
        var secondPrimitive = Read(Gltf(g => g["meshes"]![0]!["primitives"]!.AsArray().Add(JsonNode.Parse("""{ "attributes": { "POSITION": 0 }, "indices": 2 }"""))));
        Check(secondPrimitive.VertexCount == 6 && secondPrimitive.TexCoords.Count == 1 && secondPrimitive.TexCoords[0].Length == 12
              && secondPrimitive.TexCoords[0][..6].SequenceEqual(new float[] { 0, 0, 1, 0, 0, 1 }) && secondPrimitive.TexCoords[0][6..].All(v => v == 0),
            "glTF : une primitive sans UV reçoit (0, 0) pour ses sommets quand une autre en a");
        var onlySecondSet = Read(Gltf(g => { var a = g["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject(); a.Remove("TEXCOORD_0"); a["TEXCOORD_1"] = 1; }));
        Check(onlySecondSet.TexCoords.Count == 1 && onlySecondSet.TexCoords[0].SequenceEqual(new float[] { 0, 0, 1, 0, 0, 1 }), "glTF : TEXCOORD_1 sans TEXCOORD_0 -> un seul jeu, renuméroté 0");
        var wrongType = Read(Gltf(g => { g["accessors"]![1]!["type"] = "VEC3"; g["accessors"]![1]!["count"] = 2; }));
        Check(wrongType.TexCoords.Count == 0 && wrongType.TriangleCount == 1, "glTF : un jeu d'UV d'un autre type (VEC3) est ignoré, le modèle reste lu");
        var notFinite = Read(Gltf(uv: new float[] { 0, 0, float.NaN, 0, 0, 1 }));
        Check(notFinite.TexCoords.Count == 0 && notFinite.TriangleCount == 1, "glTF : un jeu d'UV contenant NaN est ignoré, le modèle reste lu (plus de refus du modèle entier)");
        var beyondLimit = Read(Gltf(g => g["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject()["TEXCOORD_9"] = 1));
        Check(beyondLimit.TexCoords.Count == 1, "glTF : TEXCOORD_9 (au-delà de 8 jeux) ignoré");

        // ---------------- sommets partagés entre primitives : plus de recopie par partie ----------------
        MeshData Triangles(int parts)
        {
            var pos = new float[parts * 9]; var idx = new int[parts * 3]; var list = new List<MeshPart>();
            for (int i = 0; i < parts; i++)
            {
                for (int k = 0; k < 3; k++) { pos[i * 9 + k * 3] = i + k; pos[i * 9 + k * 3 + 1] = k; idx[i * 3 + k] = i * 3 + k; }
                list.Add(new MeshPart("p" + i, i * 3, 3));
            }
            return new MeshData(pos, idx, null, list);
        }
        foreach (int parts in new[] { 2, 100, 1000 })
        {
            var original = Triangles(parts);
            var relu = ModelFormats.Read(Write(original), ".glb").Mesh;
            Check(relu.VertexCount == original.VertexCount && relu.TriangleCount == original.TriangleCount && relu.Positions.SequenceEqual(original.Positions) && relu.Indices.SequenceEqual(original.Indices),
                $"GLB à {parts} parties sur un tampon commun : relu avec {original.VertexCount:N0} sommets (avant : {original.VertexCount * (long)parts:N0}), géométrie identique");
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var many = ModelFormats.Read(Write(Triangles(2000)), ".glb").Mesh;
        Check(many.VertexCount == 6000 && timer.ElapsedMilliseconds < 3000, $"GLB à 2 000 parties : relu (avant : refusé comme trop volumineux) avec 6 000 sommets en {timer.ElapsedMilliseconds} ms");
        var twoInstances = Read(Gltf(g => g["nodes"] = JsonNode.Parse("""[ { "mesh": 0 }, { "mesh": 0, "translation": [10, 0, 0] } ]"""))
            .Also(g => g["scenes"] = JsonNode.Parse("""[ { "nodes": [0, 1] } ]""")));
        Check(twoInstances.VertexCount == 6 && twoInstances.Positions[0] == 0 && twoInstances.Positions[9] == 10 && twoInstances.TexCoords[0].Length == 12,
            "glTF : un même maillage instancié deux fois (translation différente) garde deux copies de ses sommets, la seconde déplacée");

        // ---------------- lecture d'un glTF : matériaux ----------------
        var withMaterials = Read(Gltf(g =>
        {
            g["materials"] = JsonNode.Parse("""
            [ { "name": "Rouge", "pbrMetallicRoughness": { "baseColorFactor": [1, 0, 0, 1] } },
              { "pbrMetallicRoughness": { "baseColorFactor": [0, 0, 1, 0.5] }, "doubleSided": true },
              { } ]
            """);
            g["meshes"]![0]!["primitives"]![0]!.AsObject()["material"] = 1;
        }));
        Check(withMaterials.Materials.Count == 3 && withMaterials.Materials[0] == new MeshMaterial("Rouge", 0xFF0000, 1f, false) && withMaterials.Materials[1] == new MeshMaterial("Matériau 1", 0x0000FF, 0.5f, true)
              && withMaterials.Materials[2] == new MeshMaterial("Matériau 2") && withMaterials.Parts[0].MaterialIndex == 1,
            "glTF : matériaux lus (nom ou « Matériau i », couleur sRGB, opacité, double face), la primitive renvoie au bon");
        var badIndex = Read(Gltf(g => { g["materials"] = JsonNode.Parse("""[ { } ]"""); g["meshes"]![0]!["primitives"]![0]!.AsObject()["material"] = 5; }));
        var negative = Read(Gltf(g => { g["materials"] = JsonNode.Parse("""[ { } ]"""); g["meshes"]![0]!["primitives"]![0]!.AsObject()["material"] = -1; }));
        Check(badIndex.Parts[0].MaterialIndex == null && negative.Parts[0].MaterialIndex == null && badIndex.Materials.Count == 1, "glTF : un indice de matériau hors limites ou négatif n'est pas référencé, sans exception");
        var badColor = Read(Gltf(g => g["materials"] = JsonNode.Parse("""[ { "pbrMetallicRoughness": { "baseColorFactor": ["a", 0, 0, 1] } } ]""")));
        Check(badColor.Materials.Count == 1 && badColor.Materials[0].BaseColorRgb == null, "glTF : une couleur de base mal formée est ignorée, le modèle reste lu");
        var noMaterials = Read(Gltf());
        Check(noMaterials.Materials.Count == 0 && noMaterials.Parts[0].MaterialIndex == null, "glTF : sans matériau, listes vides et aucune référence");
    }
}
