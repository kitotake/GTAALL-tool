using System.Text;
using System.Text.Json.Nodes;
using GtaAll.BuiltIn;
using GtaAll.Core.Resources;
using static T;

/// <summary>
/// Éléments que les lecteurs de modèles ignorent (fiche M-3) : le panneau de propriétés doit le dire, pour que l'utilisateur ne prenne pas
/// un modèle simplifié pour le modèle complet. Détection par la présence des clés glTF, des lignes OBJ vt et mtllib, et des propriétés PLY.
/// </summary>
static class ModelUnreadTests
{
    const string Label = "Éléments non lus";

    /// <summary>Triangle glTF minimal à tampon intégré ; <paramref name="customize"/> ajoute ce que le test veut y trouver.</summary>
    static JsonObject Triangle()
    {
        var buffer = new byte[44];
        var positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
        Buffer.BlockCopy(positions, 0, buffer, 0, 36);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 36);
        BitConverter.GetBytes((ushort)1).CopyTo(buffer, 38);
        BitConverter.GetBytes((ushort)2).CopyTo(buffer, 40);
        return JsonNode.Parse($$"""
        {
          "asset": { "version": "2.0" },
          "buffers": [ { "byteLength": 44, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(buffer)}}" } ],
          "bufferViews": [ { "buffer": 0, "byteOffset": 0, "byteLength": 36 }, { "buffer": 0, "byteOffset": 36, "byteLength": 6 } ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0,0,0], "max": [1,1,0] },
            { "bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR" } ],
          "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0 }, "indices": 1 } ] } ],
          "nodes": [ { "mesh": 0 } ], "scenes": [ { "nodes": [0] } ], "scene": 0
        }
        """)!.AsObject();
    }

    static JsonObject FirstPrimitive(JsonObject gltf) => gltf["meshes"]![0]!["primitives"]![0]!.AsObject();

    static byte[] Glb(JsonObject gltf)
    {
        // le tampon intégré en base64 devient le bloc BIN du GLB ; le JSON est complété par des espaces pour l'alignement sur 4 octets
        var uri = gltf["buffers"]![0]!["uri"]!.GetValue<string>();
        var bin = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
        gltf["buffers"]![0]!.AsObject().Remove("uri");
        var json = Encoding.UTF8.GetBytes(gltf.ToJsonString());
        int jsonLength = (json.Length + 3) & ~3, binLength = (bin.Length + 3) & ~3;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(12 + 8 + jsonLength + 8 + binLength));
        writer.Write((uint)jsonLength); writer.Write(0x4E4F534Au); writer.Write(json); for (int i = json.Length; i < jsonLength; i++) writer.Write((byte)' ');
        writer.Write((uint)binLength); writer.Write(0x004E4942u); writer.Write(bin); for (int i = bin.Length; i < binLength; i++) writer.Write((byte)0);
        return output.ToArray();
    }

    static (PreviewContent Content, string? Unread) Preview(ResourceRegistry registry, string name, byte[] data)
    {
        var dir = TempDir("unread");
        File.WriteAllBytes(Path.Combine(dir, name), data);
        using var container = new FolderContainer(dir);
        var item = container.GetChildren("").First(i => i.Name == name);
        registry.Classify(item);
        var content = registry.LoadPreview(container, item, null, default);
        var unread = (content as ModelContent)?.Properties.FirstOrDefault(p => p.Name == Label)?.Value;
        return (content, unread);
    }

    public static void Run()
    {
        var registry = new ResourceRegistry();
        BuiltInModules.RegisterAll(registry);
        string Gltf(JsonObject g) => g.ToJsonString();
        (PreviewContent Content, string? Unread) PreviewGltf(JsonObject g) => Preview(registry, "m.gltf", Encoding.UTF8.GetBytes(Gltf(g)));

        // ---------------- glTF ----------------
        var plain = PreviewGltf(Triangle());
        Check(plain.Content is ModelContent { Mesh.TriangleCount: 1 } && plain.Unread == null, "glTF simple : aucune ligne « Éléments non lus »");

        var animated = Triangle();
        animated["animations"] = JsonNode.Parse("""[ { "channels": [], "samplers": [] } ]""");
        var animatedPreview = PreviewGltf(animated);
        Check(animatedPreview.Content is ModelContent { Mesh.TriangleCount: 1 } && animatedPreview.Unread != null && animatedPreview.Unread.StartsWith("animations :") && !animatedPreview.Unread.Contains("textures"),
            "glTF avec animation : la ligne « Éléments non lus » cite les animations, le modèle s'affiche quand même");
        var glbAnimated = Triangle();
        glbAnimated["animations"] = JsonNode.Parse("""[ { "channels": [], "samplers": [] } ]""");
        var glbPreview = Preview(registry, "m.glb", Glb(glbAnimated));
        Check(glbPreview.Content is ModelContent { Mesh.TriangleCount: 1 } && glbPreview.Unread != null && glbPreview.Unread.StartsWith("animations :"), "GLB avec animation : même remarque");

        var skinned = Triangle();
        skinned["skins"] = JsonNode.Parse("""[ { "joints": [0] } ]""");
        var onlyJoints = Triangle();
        FirstPrimitive(onlyJoints)["attributes"]!.AsObject()["JOINTS_0"] = 0;
        Check(PreviewGltf(skinned).Unread!.StartsWith("peaux (squelette) :") && PreviewGltf(onlyJoints).Unread!.StartsWith("peaux (squelette) :"), "glTF : peau déclarée ou JOINTS_0 seul -> « peaux (squelette) »");

        var textured = Triangle();
        textured["images"] = JsonNode.Parse("""[ { "uri": "t.png" } ]""");
        textured["textures"] = JsonNode.Parse("""[ { "source": 0 } ]""");
        var texturedOnlyImages = Triangle();
        texturedOnlyImages["images"] = JsonNode.Parse("""[ { "uri": "t.png" } ]""");
        Check(PreviewGltf(textured).Unread!.StartsWith("textures :") && PreviewGltf(texturedOnlyImages).Unread!.StartsWith("textures :"), "glTF : textures ou images déclarées -> « textures »");

        var uv = Triangle();
        FirstPrimitive(uv)["attributes"]!.AsObject()["TEXCOORD_0"] = 0;
        Check(PreviewGltf(uv).Unread == null, "glTF : TEXCOORD_0 n'est plus un élément non lu (les coordonnées de texture sont lues depuis M-4)");

        var everything = Triangle();
        var attributes = FirstPrimitive(everything)["attributes"]!.AsObject();
        attributes["TEXCOORD_0"] = 0; attributes["TANGENT"] = 0; attributes["COLOR_0"] = 0; attributes["WEIGHTS_0"] = 0;
        FirstPrimitive(everything)["targets"] = JsonNode.Parse("""[ { "POSITION": 0 } ]""");
        everything["images"] = JsonNode.Parse("""[ { "uri": "t.png" } ]""");
        everything["animations"] = JsonNode.Parse("""[ { "channels": [], "samplers": [] } ]""");
        var all = PreviewGltf(everything).Unread!;
        var order = new[] { "textures", "animations", "peaux (squelette)", "cibles de morphing", "tangentes", "couleurs par sommet" };
        Check(order.All(all.Contains) && order.Select(o => all.IndexOf(o, StringComparison.Ordinal)).SequenceEqual(order.Select(o => all.IndexOf(o, StringComparison.Ordinal)).OrderBy(i => i)),
            "glTF : tous les éléments non lus sont cités, dans un ordre stable");
        var emptyArrays = Triangle();
        emptyArrays["animations"] = new JsonArray(); emptyArrays["skins"] = new JsonArray(); emptyArrays["textures"] = new JsonArray(); emptyArrays["images"] = new JsonArray();
        Check(PreviewGltf(emptyArrays).Unread == null, "glTF : des tableaux vides ne sont pas des éléments non lus");

        // ---------------- OBJ ----------------
        const string cube = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
        Check(Preview(registry, "a.obj", Encoding.UTF8.GetBytes(cube)).Unread == null, "OBJ simple : aucune ligne « Éléments non lus »");
        var withVt = Preview(registry, "b.obj", Encoding.UTF8.GetBytes("mtllib m.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nusemtl rouge\nf 1/1 2/2 3/3\n"));
        Check(withVt.Content is ModelContent { Mesh.TriangleCount: 1, Mesh.HasTexCoords: true } && withVt.Unread!.StartsWith("bibliothèque de matériaux (.mtl) :") && !withVt.Unread.Contains("vt"),
            "OBJ avec vt et mtllib : les vt sont lus (plus signalés), seule la bibliothèque .mtl reste non lue");
        Check(Preview(registry, "c.obj", Encoding.UTF8.GetBytes("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0 0\nf 1/1 2/1 3/1\n")).Unread == null
              && Preview(registry, "d.obj", Encoding.UTF8.GetBytes("mtllib m.mtl\n" + cube)).Unread!.StartsWith("bibliothèque de matériaux (.mtl) :"), "OBJ : vt seul -> rien de non lu ; mtllib seul -> la bibliothèque .mtl");

        // ---------------- PLY ----------------
        const string plyBody = "element face 1\nproperty list uchar int vertex_indices\nend_header\n";
        string Ply(string vertexProps, string rows) => $"ply\nformat ascii 1.0\nelement vertex 3\nproperty float x\nproperty float y\nproperty float z\n{vertexProps}{plyBody}{rows}3 0 1 2\n";
        Check(Preview(registry, "a.ply", Encoding.ASCII.GetBytes(Ply("", "0 0 0\n1 0 0\n0 1 0\n"))).Unread == null, "PLY simple : aucune ligne « Éléments non lus »");
        var colored = Preview(registry, "b.ply", Encoding.ASCII.GetBytes(Ply("property uchar red\nproperty uchar green\nproperty uchar blue\nproperty float s\nproperty float t\n", "0 0 0 255 0 0 0 0\n1 0 0 0 255 0 1 0\n0 1 0 0 0 255 0 1\n")));
        Check(colored.Content is ModelContent { Mesh.TriangleCount: 1 } && colored.Unread!.StartsWith("coordonnées de texture, couleurs par sommet :"), "PLY avec couleurs et coordonnées de texture : les deux sont signalés");
        Check(Preview(registry, "c.ply", Encoding.ASCII.GetBytes(Ply("property uchar red\nproperty uchar green\nproperty uchar blue\n", "0 0 0 1 2 3\n1 0 0 1 2 3\n0 1 0 1 2 3\n"))).Unread!.StartsWith("couleurs par sommet :"), "PLY : couleurs seules");
    }
}
