using GtaAll.Core.Media;
using GtaAll.Core.Resources;
using GtaAll.Models;
using static T;

/// <summary>
/// Axe vertical à l'export GLB (fiche M-5). glTF impose « Y vers le haut » ; STL, PLY et les drawables GTA VI sont « Z vers le haut ». Sans rotation,
/// un modèle converti en GLB s'affichait couché. <see cref="MeshData.ZUpToYUp"/> tourne positions, normales, tangentes et matrices de peau ;
/// <see cref="ModelFormats.Write(MeshData, string, Stream, bool)"/> l'applique à l'écriture GLB seulement ; l'export par ModelHandler lui passe l'axe lu.
/// </summary>
static class ModelAxisTests
{
    static bool Near(double a, double b, double tolerance = 1e-5) => Math.Abs(a - b) <= tolerance;
    static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    /// <summary>Boîte de 1 × 2 × 5 (x, y, z), fermée, orientée vers l'extérieur : volume 10, et chaque axe a une longueur différente.</summary>
    static MeshData Tower(bool tangents = false)
    {
        var pos = new float[] { 0, 0, 0, 1, 0, 0, 1, 2, 0, 0, 2, 0, 0, 0, 5, 1, 0, 5, 1, 2, 5, 0, 2, 5 };
        var idx = new[] { 0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5 };
        var uv = new float[16]; for (int i = 0; i < 16; i++) uv[i] = i / 16f;
        float[]? tan = null;
        if (tangents)
        {
            tan = new float[32];
            for (int v = 0; v < 8; v++)
            {
                if (v % 2 == 0) { tan[v * 4] = 1; tan[v * 4 + 3] = 1; }           // (1, 0, 0, +1)
                else { tan[v * 4 + 2] = 1; tan[v * 4 + 3] = -1; }                 // (0, 0, 1, −1)
            }
        }
        return new MeshData(pos, idx, MeshData.ComputeSmoothNormals(pos, idx), null, "tour", new[] { uv }, tan);
    }

    // ---- matrices 4×4, colonne par colonne (comme glTF) ----
    static float[] Mul(float[] a, float[] b)
    {
        var r = new float[16];
        for (int c = 0; c < 4; c++)
            for (int row = 0; row < 4; row++)
            {
                float sum = 0;
                for (int k = 0; k < 4; k++) sum += a[k * 4 + row] * b[c * 4 + k];
                r[c * 4 + row] = sum;
            }
        return r;
    }
    static float[] Point(float[] m, float[] p) => new[]
    {
        m[0] * p[0] + m[4] * p[1] + m[8] * p[2] + m[12],
        m[1] * p[0] + m[5] * p[1] + m[9] * p[2] + m[13],
        m[2] * p[0] + m[6] * p[1] + m[10] * p[2] + m[14],
    };
    static float[] Translation(float x, float y, float z) => new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1 };
    static float[] RotX(double a) { float c = (float)Math.Cos(a), s = (float)Math.Sin(a); return new float[] { 1, 0, 0, 0, 0, c, s, 0, 0, -s, c, 0, 0, 0, 0, 1 }; }
    static float[] RotZ(double a) { float c = (float)Math.Cos(a), s = (float)Math.Sin(a); return new float[] { c, s, 0, 0, -s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }; }
    /// <summary>(x, y, z) → (x, z, −y), colonne par colonne.</summary>
    static readonly float[] R = { 1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1 };

    static byte[] Write(MeshData mesh, string format) { using var ms = new MemoryStream(); ModelFormats.Write(mesh, format, ms); return ms.ToArray(); }
    static byte[] Write(MeshData mesh, string format, bool zUp) { using var ms = new MemoryStream(); ModelFormats.Write(mesh, format, ms, zUp); return ms.ToArray(); }

    /// <summary>L'export tel que le fait l'application : élément d'archive, contenu, format demandé.</summary>
    static byte[] Export(string name, byte[] content, string format)
    {
        using var destination = new MemoryStream();
        new ModelHandler().Export(new ExportRequest(new ResourceItem(name, name, false), new MemoryStream(content), new ExportFormat(format, format, format), destination, default));
        return destination.ToArray();
    }

    public static void Run()
    {
        // ---------------- la rotation ----------------
        var tower = Tower(tangents: true);
        var up = tower.ZUpToYUp();
        bool positions = true;
        for (int v = 0; v < tower.VertexCount; v++)
            positions &= Near(up.Positions[v * 3], tower.Positions[v * 3]) && Near(up.Positions[v * 3 + 1], tower.Positions[v * 3 + 2]) && Near(up.Positions[v * 3 + 2], -tower.Positions[v * 3 + 1]);
        Check(positions, "M-5 : chaque sommet (x, y, z) devient (x, z, −y)");
        Check(Near(up.Size[0], 1) && Near(up.Size[1], 5) && Near(up.Size[2], 2) && Near(up.Min[1], 0) && Near(up.Max[1], 5) && Near(up.Min[2], -2) && Near(up.Max[2], 0),
            "M-5 : la hauteur de 5 (axe Z) devient la hauteur selon Y ; la profondeur de 2 (axe Y) passe sur −Z");
        var recomputed = MeshData.ComputeSmoothNormals(up.Positions, up.Indices);
        Check(up.Normals != null && up.Normals.Zip(recomputed).All(p => Near(p.First, p.Second, 1e-5)),
            "M-5 : les normales tournées sont celles qu'on recalcule sur la géométrie tournée (face du dessus : +Z devient +Y)");
        Check(Near(up.SignedVolume(), 10) && Near(tower.SignedVolume(), 10) && up.Indices.SequenceEqual(tower.Indices),
            "M-5 : une rotation propre garde l'orientation des triangles (volume signé 10 avant et après, mêmes indices)");

        bool tangentsOk = up.Tangents != null && up.Tangents.Length == 32;
        for (int v = 0; tangentsOk && v < 8; v++)
        {
            var t = up.Tangents!.AsSpan(v * 4, 4);
            tangentsOk &= v % 2 == 0 ? Near(t[0], 1) && Near(t[1], 0) && Near(t[2], 0) && Near(t[3], 1)      // (1, 0, 0, +1) reste (1, 0, 0, +1)
                                     : Near(t[0], 0) && Near(t[1], 1) && Near(t[2], 0) && Near(t[3], -1);     // (0, 0, 1, −1) devient (0, 1, 0, −1)
        }
        Check(tangentsOk, "M-5 : les tangentes sont tournées (xyz) et leur signe w est conservé");
        Check(ReferenceEquals(up.TexCoords[0], tower.TexCoords[0]) && up.Parts == tower.Parts && up.Name == "tour", "M-5 : UV, parties et nom sont repris tels quels");
        bool noNegativeZero = up.Positions.Concat(up.Normals!).Concat(up.Tangents!).All(v => v != 0 || !float.IsNegative(v));
        Check(noNegativeZero, "M-5 : aucune coordonnée −0 (les octets d'une coordonnée nulle ne changent pas)");

        var back = tower.ZUpToYUp().ZUpToYUp().ZUpToYUp().ZUpToYUp();
        Check(back.Positions.Zip(tower.Positions).All(p => Near(p.First, p.Second)) && back.Tangents!.Zip(tower.Tangents!).All(p => Near(p.First, p.Second)),
            "M-5 : quatre quarts de tour redonnent le maillage d'origine");

        // ---------------- la peau : le résultat du skinning tourne avec le maillage ----------------
        var ibm0 = Translation(-1, -2, -3);
        var ibm1 = Mul(RotZ(Math.PI / 5), Translation(0.5f, -1f, 2f));
        var bones = new[] { new MeshBone("racine", -1, ibm0), new MeshBone("enfant", 0, ibm1) };
        var indices = new ushort[32]; var weights = new float[32];
        for (int v = 0; v < 8; v++) { indices[v * 4] = 0; indices[v * 4 + 1] = 1; weights[v * 4] = 0.7f; weights[v * 4 + 1] = 0.3f; }
        var tpos = tower.Positions;
        var skinned = new MeshData(tpos, tower.Indices, tower.Normals, null, "peau", null, null, indices, weights, null, bones);
        var skinnedUp = skinned.ZUpToYUp();
        var pose0 = Mul(Translation(2, -1, 0.5f), RotX(Math.PI / 6));        // positions mondiales arbitraires des deux os
        var pose1 = Mul(Translation(-0.5f, 3, 1), RotZ(-Math.PI / 4));
        var poses = new[] { pose0, pose1 };
        bool skin = skinnedUp.Skeleton.Count == 2 && skinnedUp.BoneIndices!.SequenceEqual(indices) && skinnedUp.BoneWeights!.SequenceEqual(weights);
        for (int v = 0; skin && v < 8; v++)
        {
            float[] Skin(MeshData m, float[][] pose)
            {
                var p = new[] { m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2] };
                var sum = new float[3];
                for (int k = 0; k < 4; k++)
                {
                    float w = m.BoneWeights![v * 4 + k]; if (w == 0) continue;
                    int bone = m.BoneIndices![v * 4 + k];
                    var q = Point(Mul(pose[bone], m.Skeleton[bone].InverseBind), p);
                    for (int c = 0; c < 3; c++) sum[c] += w * q[c];
                }
                return sum;
            }
            var before = Skin(skinned, poses);
            var after = Skin(skinnedUp, poses.Select(pose => Mul(R, pose)).ToArray());   // les os sont posés dans le repère tourné : R·pose
            var expected = Point(R, before);
            skin &= Near(after[0], expected[0], 1e-4) && Near(after[1], expected[1], 1e-4) && Near(after[2], expected[2], 1e-4);
        }
        Check(skin, "M-5 : peau : le résultat du skinning dans le repère tourné est le résultat d'origine tourné (matrices de repos inverses IBM·R⁻¹)");
        Check(skinnedUp.Skeleton[0].Name == "racine" && skinnedUp.Skeleton[1].Parent == 0 && skinned.Skeleton[1].InverseBind.SequenceEqual(ibm1),
            "M-5 : noms et parents des os conservés ; le squelette d'origine n'est pas modifié");

        // ---------------- l'écriture ----------------
        Check(Same(Write(tower, "glb", false), Write(tower, "glb")), "M-5 : Write(..., zUp: false) écrit les mêmes octets que l'ancienne signature");
        Check(Same(Write(tower, "glb", true), Write(tower.ZUpToYUp(), "glb")) && !Same(Write(tower, "glb", true), Write(tower, "glb")),
            "M-5 : Write(..., zUp: true) écrit le maillage tourné en GLB");
        Check(new[] { "obj", "stl", "ply" }.All(format => Same(Write(tower, format, true), Write(tower, format))),
            "M-5 : OBJ, STL et PLY n'imposent pas d'axe : coordonnées inchangées même pour un modèle Z haut");
        var glb = ModelFormats.Read(Write(tower, "glb", true), ".glb");
        Check(Near(glb.Mesh.Size[1], 5) && Near(glb.Mesh.Min[1], 0) && !glb.ZUp, "M-5 : le GLB relu a ses 5 unités de hauteur selon Y");

        // ---------------- l'export tel que l'application le fait ----------------
        var stl = Write(tower, "stl");
        var fromStl = ModelFormats.Read(Export("tour.stl", stl, "glb"), ".glb").Mesh;
        Check(Near(fromStl.Size[0], 1) && Near(fromStl.Size[1], 5) && Near(fromStl.Size[2], 2), "M-5 : STL (Z haut) exporté en GLB : debout (hauteur 5 selon Y)");
        var fromPly = ModelFormats.Read(Export("tour.ply", Write(tower, "ply"), "glb"), ".glb").Mesh;
        Check(Near(fromPly.Size[1], 5) && Near(fromPly.Size[2], 2), "M-5 : PLY (Z haut) exporté en GLB : debout");
        var fromObj = ModelFormats.Read(Export("tour.obj", Write(tower, "obj"), "glb"), ".glb").Mesh;
        Check(Near(fromObj.Size[1], 2) && Near(fromObj.Size[2], 5), "M-5 : OBJ (Y haut) exporté en GLB : coordonnées inchangées");
        var toObj = ModelFormats.Read(Export("tour.stl", stl, "obj"), ".obj").Mesh;
        Check(Near(toObj.Size[1], 2) && Near(toObj.Size[2], 5), "M-5 : STL exporté en OBJ : coordonnées inchangées (la rotation ne concerne que GLB)");
        var glbToStl = ModelFormats.Read(Export("tour.glb", Write(tower, "glb"), "stl"), ".stl").Mesh;
        Check(Near(glbToStl.Size[1], 2) && Near(glbToStl.Size[2], 5), "M-5 : GLB exporté en STL : coordonnées inchangées");
    }
}
