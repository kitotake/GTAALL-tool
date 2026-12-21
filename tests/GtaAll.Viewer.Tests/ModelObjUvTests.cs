using System.Text;
using GtaAll.Core.Media;
using GtaAll.Models;
using static T;

/// <summary>
/// Coordonnées de texture OBJ (fiche M-4) : lues (vt, une série) et écrites (vt et faces v/vt/vn). L'axe V d'OBJ est orienté vers le haut ; MeshData suit
/// glTF, origine en haut à gauche : v' = 1 − v dans les deux sens.
/// </summary>
static class ModelObjUvTests
{
    static bool Near(float a, float b) => Math.Abs(a - b) <= 2e-7f;

    static MeshData Read(string obj) => ModelFormats.Read(Encoding.UTF8.GetBytes(obj), ".obj").Mesh;

    static bool Throws<TEx>(Action action) where TEx : Exception { try { action(); return false; } catch (TEx) { return true; } }

    static string WriteText(MeshData mesh) { using var stream = new MemoryStream(); ModelFormats.Write(mesh, "obj", stream); return Encoding.UTF8.GetString(stream.ToArray()); }

    /// <summary>Deux triangles qui partagent une arête (4 sommets), avec un jeu d'UV (et un second pour vérifier qu'il est signalé non écrit).</summary>
    static MeshData Quad(bool normals, bool secondSet = false)
    {
        var pos = new float[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 };
        var uv = new float[] { 0.25f, 0.125f, 0.75f, 0.125f, 0.75f, 0.875f, 0.25f, 0.875f };
        var sets = secondSet ? new[] { uv, new float[] { 0, 0, 1, 0, 1, 1, 0, 1 } } : new[] { uv };
        var mesh = new MeshData(pos, new[] { 0, 1, 2, 0, 2, 3 }, null, null, "quad", texCoords: sets);
        return normals ? mesh.WithNormals() : mesh;
    }

    public static void Run()
    {
        // ---------------- écriture ----------------
        var withNormals = WriteText(Quad(true));
        Check(withNormals.Split('\n').Count(l => l.StartsWith("vt ")) == 4 && withNormals.Contains("f 1/1/1 2/2/2 3/3/3") && withNormals.Contains("vt 0.25 0.875"),
            "OBJ écrit : un vt par sommet (V retourné : 0,125 -> 0,875) et des faces v/vt/vn");
        var uvOnly = WriteText(Quad(false));
        Check(uvOnly.Contains("f 1/1 2/2 3/3") && !uvOnly.Contains("vn "), "OBJ écrit : sans normales, faces v/vt");
        var noUv = WriteText(new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, 2 }));
        Check(!noUv.Contains("vt ") && noUv.Contains("f 1 2 3"), "OBJ écrit : sans UV, aucun vt et faces v, comme avant");
        Check(WriteText(Quad(false, secondSet: true)).Contains("# 1 autre(s) jeu(x) de coordonnées de texture non écrit(s)"), "OBJ écrit : un second jeu de coordonnées de texture est signalé non écrit (OBJ n'en gère qu'un)");

        // ---------------- aller-retour ----------------
        foreach (bool normals in new[] { true, false })
        {
            var original = Quad(normals);
            var back = Read(WriteText(original));
            bool same = back.VertexCount == original.VertexCount && back.TexCoords.Count == 1 && back.Indices.SequenceEqual(original.Indices);
            for (int i = 0; i < original.TexCoords[0].Length && same; i++) same &= Near(back.TexCoords[0][i], original.TexCoords[0][i]);
            Check(same && back.Positions.SequenceEqual(original.Positions), $"OBJ aller-retour ({(normals ? "avec" : "sans")} normales) : sommets, indices et coordonnées de texture retrouvés (à 2e-7 près)");
        }

        // ---------------- lecture ----------------
        var flipped = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.25 0.75\nvt 0.5 0.5\nvt 1 1\nf 1/1 2/2 3/3\n");
        Check(flipped.TexCoords.Count == 1 && Near(flipped.TexCoords[0][0], 0.25f) && Near(flipped.TexCoords[0][1], 0.25f) && Near(flipped.TexCoords[0][3], 0.5f) && Near(flipped.TexCoords[0][5], 0f),
            "OBJ lu : V est retourné (vt 0,25 0,75 -> UV 0,25 0,25), forme v/vt");
        var full = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nvn 0 0 1\nvt 0 0\nvt 1 0\nvt 0 1\nf 1/1/1 2/2/1 3/3/1\n");
        Check(full.TexCoords.Count == 1 && full.HasNormals && full.VertexCount == 3, "OBJ lu : forme v/vt/vn");
        var negative = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.1 0.2\nvt 0.3 0.4\nvt 0.5 0.6\nf -3/-3 -2/-2 -1/-1\n");
        Check(negative.TexCoords[0].Length == 6 && Near(negative.TexCoords[0][0], 0.1f) && Near(negative.TexCoords[0][1], 0.8f) && Near(negative.TexCoords[0][4], 0.5f),
            "OBJ lu : indices négatifs (relatifs à la fin) pour vt");
        var shortAndLong = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.5\nvt 0.25 0.25 0.9\nvt 1 0\nf 1/1 2/2 3/3\n");
        Check(Near(shortAndLong.TexCoords[0][0], 0.5f) && Near(shortAndLong.TexCoords[0][1], 1f) && Near(shortAndLong.TexCoords[0][2], 0.25f) && Near(shortAndLong.TexCoords[0][3], 0.75f),
            "OBJ lu : vt à une composante (v = 0) ou à trois (la 3e est ignorée)");
        var splitByUv = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nvt 0.5 0.5\nf 1/1 2/2 3/3\nf 2/4 4/4 3/3\n");
        Check(splitByUv.VertexCount == 5, "OBJ lu : le même sommet avec deux vt différents donne deux sommets (1/1 et 2/2 et 2/4 : 5 combinaisons, 4 positions)");
        var shared = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nvt 0 0\nvt 1 0\nvt 0 1\nvt 1 1\nf 1/1 2/2 3/3\nf 2/2 4/4 3/3\n");
        Check(shared.VertexCount == 4, "OBJ lu : la même combinaison v/vt est partagée (4 sommets pour deux triangles)");
        var mixed = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\nvt 0.5 0.5\nf 1/1 2/1 3/1\nf 2 4 3\n");
        Check(mixed.TexCoords.Count == 1 && mixed.TexCoords[0].Length == mixed.VertexCount * 2 && mixed.TexCoords[0].Skip(6).All(v => v == 0),
            "OBJ lu : des sommets sans vt dans un fichier qui en a reçoivent (0, 0)");
        var unused = Read("v 0 0 0\nv 1 0 0\nv 0 1 0\nvt 0.5 0.5\nf 1 2 3\n");
        Check(unused.TexCoords.Count == 0, "OBJ lu : des vt que aucune face n'utilise ne créent pas de jeu de coordonnées");

        // ---------------- erreurs ----------------
        const string head = "v 0 0 0\nv 1 0 0\nv 0 1 0\n";
        Check(Throws<InvalidDataException>(() => Read(head + "vt abc 0\nf 1 2 3\n")) && Throws<InvalidDataException>(() => Read(head + "vt\nf 1 2 3\n")),
            "OBJ : vt illisible ou vide -> InvalidDataException");
        Check(Throws<InvalidDataException>(() => Read(head + "vt NaN 0\nf 1 2 3\n")) && Throws<InvalidDataException>(() => Read(head + "vt 0 Infinity\nf 1 2 3\n")),
            "OBJ : vt non fini (NaN, Infinity) -> InvalidDataException, pas de refus tardif par MeshData");
        Check(Throws<InvalidDataException>(() => Read(head + "vt 0 0\nf 1/2 2/1 3/1\n")) && Throws<InvalidDataException>(() => Read(head + "vt 0 0\nf 1/0 2/1 3/1\n"))
              && Throws<InvalidDataException>(() => Read(head + "f 1/1 2/1 3/1\n")), "OBJ : indice de vt hors limites, nul, ou sans aucun vt défini -> InvalidDataException");
    }
}
