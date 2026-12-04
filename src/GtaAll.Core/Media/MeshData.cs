namespace GtaAll.Core.Media;

/// <summary>Limites communes : un fichier malveillant ou corrompu ne doit pas faire allouer des gigaoctets.</summary>
public static class MeshLimits
{
    public const int MaxVertices = 8_000_000;
    public const int MaxTriangles = 8_000_000;
    /// <summary>Au-delà, l'aperçu 3D est refusé (la fenêtre WPF devient inutilisable) ; la conversion reste possible.</summary>
    public const int MaxPreviewTriangles = 2_000_000;
}

/// <summary>Sous-ensemble contigu d'indices (une primitive glTF, un groupe OBJ…), avec une couleur facultative (0xRRGGBB, sRGB).</summary>
public sealed record MeshPart(string Name, int StartIndex, int IndexCount, uint? Rgb = null);

/// <summary>
/// Maillage triangulaire : positions et normales (xyz entrelacés), indices de triangles. Immuable après construction ;
/// toutes les valeurs sont validées (indices dans les bornes, nombres finis) : un modèle corrompu est refusé ici, jamais au rendu.
/// </summary>
public sealed class MeshData
{
    public MeshData(float[] positions, int[] indices, float[]? normals = null, IReadOnlyList<MeshPart>? parts = null, string? name = null)
    {
        if (positions.Length == 0 || positions.Length % 3 != 0) throw new InvalidDataException("Aucun sommet, ou nombre de coordonnées incohérent.");
        if (indices.Length == 0 || indices.Length % 3 != 0) throw new InvalidDataException("Aucun triangle, ou nombre d'indices incohérent.");
        int vc = positions.Length / 3;
        if (vc > MeshLimits.MaxVertices) throw new NotSupportedException($"Trop de sommets ({vc:N0}, maximum {MeshLimits.MaxVertices:N0}).");
        if (indices.Length / 3 > MeshLimits.MaxTriangles) throw new NotSupportedException($"Trop de triangles ({indices.Length / 3:N0}, maximum {MeshLimits.MaxTriangles:N0}).");
        if (normals != null && normals.Length != positions.Length) throw new InvalidDataException("Nombre de normales différent du nombre de sommets.");

        var min = new float[] { float.MaxValue, float.MaxValue, float.MaxValue };
        var max = new float[] { float.MinValue, float.MinValue, float.MinValue };
        for (int i = 0; i < positions.Length; i += 3)
            for (int k = 0; k < 3; k++)
            {
                float v = positions[i + k];
                if (!float.IsFinite(v)) throw new InvalidDataException("Coordonnée non finie (NaN ou infini) dans le modèle.");
                if (v < min[k]) min[k] = v;
                if (v > max[k]) max[k] = v;
            }
        foreach (var ix in indices)
            if ((uint)ix >= (uint)vc) throw new InvalidDataException($"Indice de sommet hors limites ({ix}, il y a {vc} sommets).");
        if (normals != null) foreach (var n in normals) if (!float.IsFinite(n)) throw new InvalidDataException("Normale non finie dans le modèle.");

        Positions = positions; Indices = indices; Normals = normals; Name = name ?? "";
        Min = min; Max = max;
        if (parts == null || parts.Count == 0) parts = new[] { new MeshPart(Name.Length > 0 ? Name : "Maillage", 0, indices.Length) };
        int expected = 0;
        foreach (var p in parts)
        {
            if (p.StartIndex != expected || p.IndexCount <= 0 || p.IndexCount % 3 != 0) throw new InvalidDataException("Parties du maillage non contiguës.");
            expected += p.IndexCount;
        }
        if (expected != indices.Length) throw new InvalidDataException("Les parties ne couvrent pas tous les triangles.");
        Parts = parts;
    }

    public string Name { get; }
    public float[] Positions { get; }
    public float[]? Normals { get; }
    public int[] Indices { get; }
    public IReadOnlyList<MeshPart> Parts { get; }
    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => Indices.Length / 3;
    public bool HasNormals => Normals != null;
    /// <summary>Coin minimal et maximal de la boîte englobante (x, y, z).</summary>
    public float[] Min { get; }
    public float[] Max { get; }
    public float[] Size => new[] { Max[0] - Min[0], Max[1] - Min[1], Max[2] - Min[2] };
    public float[] Center => new[] { (Min[0] + Max[0]) / 2, (Min[1] + Max[1]) / 2, (Min[2] + Max[2]) / 2 };
    /// <summary>Rayon de la sphère englobante centrée sur la boîte (moitié de la diagonale).</summary>
    public float Radius { get { var s = Size; return 0.5f * MathF.Sqrt(s[0] * s[0] + s[1] * s[1] + s[2] * s[2]); } }
    public long ByteCount => (long)Positions.Length * 4 + (Normals?.Length ?? 0) * 4L + (long)Indices.Length * 4;

    /// <summary>Surface totale des triangles.</summary>
    public double SurfaceArea()
    {
        double sum = 0;
        for (int t = 0; t < Indices.Length; t += 3)
        {
            Tri(t, out var a, out var b, out var c);
            var (ux, uy, uz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z); var (vx, vy, vz) = (c.X - a.X, c.Y - a.Y, c.Z - a.Z);
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            sum += 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz);
        }
        return sum;
    }

    /// <summary>Volume signé (théorème de la divergence). Significatif seulement si le maillage est fermé et orienté de façon cohérente.</summary>
    public double SignedVolume()
    {
        double sum = 0;
        for (int t = 0; t < Indices.Length; t += 3)
        {
            Tri(t, out var a, out var b, out var c);
            sum += (a.X * (b.Y * c.Z - b.Z * c.Y) - a.Y * (b.X * c.Z - b.Z * c.X) + a.Z * (b.X * c.Y - b.Y * c.X)) / 6.0;
        }
        return sum;
    }

    private void Tri(int t, out (double X, double Y, double Z) a, out (double X, double Y, double Z) b, out (double X, double Y, double Z) c)
    {
        (double, double, double) P(int i) => (Positions[Indices[i] * 3], Positions[Indices[i] * 3 + 1], Positions[Indices[i] * 3 + 2]);
        a = P(t); b = P(t + 1); c = P(t + 2);
    }

    /// <summary>Retourne ce maillage avec des normales lisses (moyenne des normales de faces pondérée par la surface) s'il n'en avait pas.</summary>
    public MeshData WithNormals() => Normals != null ? this : new MeshData(Positions, Indices, ComputeSmoothNormals(Positions, Indices), Parts, Name);

    public static float[] ComputeSmoothNormals(float[] positions, int[] indices)
    {
        var acc = new double[positions.Length];
        for (int t = 0; t < indices.Length; t += 3)
        {
            int ia = indices[t] * 3, ib = indices[t + 1] * 3, ic = indices[t + 2] * 3;
            double ux = positions[ib] - positions[ia], uy = positions[ib + 1] - positions[ia + 1], uz = positions[ib + 2] - positions[ia + 2];
            double vx = positions[ic] - positions[ia], vy = positions[ic + 1] - positions[ia + 1], vz = positions[ic + 2] - positions[ia + 2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;   // longueur = 2 × surface : la pondération vient gratuitement
            foreach (var i in new[] { ia, ib, ic }) { acc[i] += nx; acc[i + 1] += ny; acc[i + 2] += nz; }
        }
        var res = new float[positions.Length];
        for (int i = 0; i < res.Length; i += 3)
        {
            double len = Math.Sqrt(acc[i] * acc[i] + acc[i + 1] * acc[i + 1] + acc[i + 2] * acc[i + 2]);
            if (len < 1e-30) { res[i] = 0; res[i + 1] = 1; res[i + 2] = 0; }   // sommet isolé ou triangles dégénérés : normale arbitraire mais valide
            else { res[i] = (float)(acc[i] / len); res[i + 1] = (float)(acc[i + 1] / len); res[i + 2] = (float)(acc[i + 2] / len); }
        }
        return res;
    }

    /// <summary>
    /// Extrait une partie sous forme de maillage autonome : seuls les sommets réellement utilisés sont copiés (renumérotés), normales comprises.
    /// Sans cela, dessiner N parties dupliquerait N fois le tableau complet de sommets.
    /// </summary>
    public MeshData ExtractPart(MeshPart part)
    {
        if (part.StartIndex < 0 || part.IndexCount <= 0 || part.StartIndex + part.IndexCount > Indices.Length) throw new ArgumentOutOfRangeException(nameof(part));
        var remap = new Dictionary<int, int>(); var pos = new List<float>(); var nor = Normals != null ? new List<float>() : null; var idx = new int[part.IndexCount];
        for (int k = 0; k < part.IndexCount; k++)
        {
            int old = Indices[part.StartIndex + k];
            if (!remap.TryGetValue(old, out int nw))
            {
                nw = pos.Count / 3; remap[old] = nw;
                pos.Add(Positions[old * 3]); pos.Add(Positions[old * 3 + 1]); pos.Add(Positions[old * 3 + 2]);
                if (nor != null) { nor.Add(Normals![old * 3]); nor.Add(Normals[old * 3 + 1]); nor.Add(Normals[old * 3 + 2]); }
            }
            idx[k] = nw;
        }
        return new MeshData(pos.ToArray(), idx, nor?.ToArray(), new[] { new MeshPart(part.Name, 0, idx.Length, part.Rgb) }, part.Name);
    }

    /// <summary>Ombrage « facettes » : un jeu de sommets par triangle, avec la normale de chaque face. Les parties sont conservées.</summary>
    public MeshData Unrolled()
    {
        int n = Indices.Length;
        var pos = new float[n * 3]; var nor = new float[n * 3]; var idx = new int[n];
        for (int t = 0; t < n; t += 3)
        {
            int ia = Indices[t] * 3, ib = Indices[t + 1] * 3, ic = Indices[t + 2] * 3;
            double ux = Positions[ib] - Positions[ia], uy = Positions[ib + 1] - Positions[ia + 1], uz = Positions[ib + 2] - Positions[ia + 2];
            double vx = Positions[ic] - Positions[ia], vy = Positions[ic + 1] - Positions[ia + 1], vz = Positions[ic + 2] - Positions[ia + 2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len < 1e-30) { nx = 0; ny = 1; nz = 0; len = 1; }
            for (int k = 0; k < 3; k++)
            {
                int src = Indices[t + k] * 3, dst = (t + k) * 3;
                pos[dst] = Positions[src]; pos[dst + 1] = Positions[src + 1]; pos[dst + 2] = Positions[src + 2];
                nor[dst] = (float)(nx / len); nor[dst + 1] = (float)(ny / len); nor[dst + 2] = (float)(nz / len);
                idx[t + k] = t + k;
            }
        }
        return new MeshData(pos, idx, nor, Parts, Name);
    }
}
