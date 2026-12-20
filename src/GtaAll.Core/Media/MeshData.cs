namespace GtaAll.Core.Media;

/// <summary>Limites communes : un fichier malveillant ou corrompu ne doit pas faire allouer des gigaoctets.</summary>
public static class MeshLimits
{
    public const int MaxVertices = 8_000_000;
    public const int MaxTriangles = 8_000_000;
    /// <summary>Au-delà, l'aperçu 3D est refusé (la fenêtre WPF devient inutilisable) ; la conversion reste possible.</summary>
    public const int MaxPreviewTriangles = 2_000_000;
    /// <summary>Jeux de coordonnées de texture par sommet (TEXCOORD_0…7 en glTF).</summary>
    public const int MaxTexCoordSets = 8;
    /// <summary>Les indices d'os sont des u16 (au-delà de 255 os, un u8 ne suffit plus).</summary>
    public const int MaxBones = 65_536;
    public const int MaxMaterials = 65_536;
}

/// <summary>
/// Sous-ensemble contigu d'indices (une primitive glTF, un groupe OBJ…), avec une couleur facultative (0xRRGGBB, sRGB)
/// et un matériau facultatif (indice dans <see cref="MeshData.Materials"/>).
/// </summary>
public sealed record MeshPart(string Name, int StartIndex, int IndexCount, uint? Rgb = null, int? MaterialIndex = null);

/// <summary>Matériau d'un maillage : couleur de base (0xRRGGBB, sRGB), opacité (0 à 1) et double face. Les textures viendront avec les décodeurs.</summary>
public sealed record MeshMaterial(string Name, uint? BaseColorRgb = null, float Alpha = 1f, bool DoubleSided = false);

/// <summary>
/// Os d'un squelette. <paramref name="Parent"/> : indice d'un autre os, ou -1 pour une racine.
/// <paramref name="InverseBind"/> : matrice 4×4 de repos inverse, 16 nombres, colonne par colonne (comme glTF).
/// </summary>
public sealed record MeshBone(string Name, int Parent, float[] InverseBind);

/// <summary>
/// Maillage triangulaire : positions et normales (xyz entrelacés), indices de triangles. Immuable après construction ;
/// toutes les valeurs sont validées (indices dans les bornes, nombres finis) : un modèle corrompu est refusé ici, jamais au rendu.
/// Attributs facultatifs, tous validés de la même façon : coordonnées de texture (jusqu'à 8 jeux, 2 nombres par sommet), tangentes
/// (4 nombres par sommet : xyz et signe), influences d'os (4 indices u16 et 4 poids par sommet), matériaux et squelette.
/// Un attribut absent est null (tableaux) ou vide (listes). Toute méthode qui reconstruit un maillage doit recopier chacun d'eux :
/// voir <see cref="Gather"/> et le test de copie qui échoue si un champ est ajouté sans être couvert.
/// </summary>
public sealed class MeshData
{
    public MeshData(float[] positions, int[] indices, float[]? normals = null, IReadOnlyList<MeshPart>? parts = null, string? name = null,
        IReadOnlyList<float[]>? texCoords = null, float[]? tangents = null, ushort[]? boneIndices = null, float[]? boneWeights = null,
        IReadOnlyList<MeshMaterial>? materials = null, IReadOnlyList<MeshBone>? skeleton = null)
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

        texCoords ??= Array.Empty<float[]>();
        materials ??= Array.Empty<MeshMaterial>();
        skeleton ??= Array.Empty<MeshBone>();
        ValidateAttributes(vc, texCoords, tangents, boneIndices, boneWeights, materials, skeleton);

        Positions = positions; Indices = indices; Normals = normals; Name = name ?? "";
        TexCoords = texCoords; Tangents = tangents; BoneIndices = boneIndices; BoneWeights = boneWeights; Materials = materials; Skeleton = skeleton;
        Min = min; Max = max;
        if (parts == null || parts.Count == 0) parts = new[] { new MeshPart(Name.Length > 0 ? Name : "Maillage", 0, indices.Length) };
        int expected = 0;
        foreach (var p in parts)
        {
            if (p.StartIndex != expected || p.IndexCount <= 0 || p.IndexCount % 3 != 0) throw new InvalidDataException("Parties du maillage non contiguës.");
            if (p.MaterialIndex is { } material && (material < 0 || material >= materials.Count))
                throw new InvalidDataException($"Matériau {material} de la partie « {p.Name} » inexistant ({materials.Count} matériau(x)).");
            expected += p.IndexCount;
        }
        if (expected != indices.Length) throw new InvalidDataException("Les parties ne couvrent pas tous les triangles.");
        Parts = parts;
    }

    private static void ValidateAttributes(int vertexCount, IReadOnlyList<float[]> texCoords, float[]? tangents, ushort[]? boneIndices, float[]? boneWeights,
        IReadOnlyList<MeshMaterial> materials, IReadOnlyList<MeshBone> skeleton)
    {
        if (texCoords.Count > MeshLimits.MaxTexCoordSets) throw new NotSupportedException($"Trop de jeux de coordonnées de texture ({texCoords.Count}, maximum {MeshLimits.MaxTexCoordSets}).");
        for (int set = 0; set < texCoords.Count; set++)
        {
            var uv = texCoords[set] ?? throw new InvalidDataException($"Jeu de coordonnées de texture {set} absent.");
            if (uv.Length != vertexCount * 2L) throw new InvalidDataException($"Jeu de coordonnées de texture {set} : {uv.Length} nombres pour {vertexCount} sommets (2 par sommet attendus).");
            foreach (var v in uv) if (!float.IsFinite(v)) throw new InvalidDataException($"Coordonnée de texture non finie dans le jeu {set}.");
        }
        if (tangents != null)
        {
            if (tangents.Length != vertexCount * 4L) throw new InvalidDataException($"{tangents.Length} nombres de tangentes pour {vertexCount} sommets (4 par sommet attendus).");
            foreach (var v in tangents) if (!float.IsFinite(v)) throw new InvalidDataException("Tangente non finie dans le modèle.");
        }
        if ((boneIndices == null) != (boneWeights == null)) throw new InvalidDataException("Indices d'os et poids d'os vont ensemble : l'un des deux manque.");
        if (skeleton.Count > MeshLimits.MaxBones) throw new NotSupportedException($"Trop d'os ({skeleton.Count:N0}, maximum {MeshLimits.MaxBones:N0}).");
        if (materials.Count > MeshLimits.MaxMaterials) throw new NotSupportedException($"Trop de matériaux ({materials.Count:N0}, maximum {MeshLimits.MaxMaterials:N0}).");
        if (boneIndices != null && boneWeights != null)
        {
            if (boneIndices.Length != vertexCount * 4L || boneWeights.Length != vertexCount * 4L)
                throw new InvalidDataException($"Influences d'os : {boneIndices.Length} indices et {boneWeights.Length} poids pour {vertexCount} sommets (4 de chaque par sommet attendus).");
            foreach (var w in boneWeights) if (!float.IsFinite(w) || w < 0) throw new InvalidDataException("Poids d'os négatif ou non fini.");
            if (skeleton.Count > 0)
                foreach (var b in boneIndices) if (b >= skeleton.Count) throw new InvalidDataException($"Indice d'os hors limites ({b}, il y a {skeleton.Count} os).");
        }
        foreach (var material in materials)
        {
            if (material == null) throw new InvalidDataException("Matériau absent.");
            if (!float.IsFinite(material.Alpha) || material.Alpha < 0 || material.Alpha > 1) throw new InvalidDataException($"Opacité du matériau « {material.Name} » hors de 0 à 1.");
        }

        // squelette : parents valides et sans cycle (parcours en O(n) : chaque os est visité une seule fois)
        var state = new byte[skeleton.Count];                     // 0 = pas vu, 1 = chaîne en cours, 2 = vérifié
        for (int i = 0; i < skeleton.Count; i++)
        {
            var bone = skeleton[i] ?? throw new InvalidDataException($"Os {i} absent.");
            if (bone.InverseBind is not { Length: 16 }) throw new InvalidDataException($"Os « {bone.Name} » : la matrice de repos inverse doit avoir 16 nombres.");
            foreach (var v in bone.InverseBind) if (!float.IsFinite(v)) throw new InvalidDataException($"Os « {bone.Name} » : matrice de repos inverse non finie.");
            if (bone.Parent < -1 || bone.Parent >= skeleton.Count || bone.Parent == i) throw new InvalidDataException($"Os « {bone.Name} » : parent {bone.Parent} invalide.");
        }
        for (int i = 0; i < skeleton.Count; i++)
        {
            int cursor = i;
            while (cursor != -1 && state[cursor] == 0) { state[cursor] = 1; cursor = skeleton[cursor].Parent; }
            if (cursor != -1 && state[cursor] == 1) throw new InvalidDataException("Le squelette contient un cycle de parents.");
            for (int walk = i; walk != -1 && state[walk] == 1; walk = skeleton[walk].Parent) state[walk] = 2;
        }
    }

    public string Name { get; }
    public float[] Positions { get; }
    public float[]? Normals { get; }
    public int[] Indices { get; }
    public IReadOnlyList<MeshPart> Parts { get; }
    /// <summary>Jeux de coordonnées de texture (2 nombres par sommet chacun) ; vide s'il n'y en a pas.</summary>
    public IReadOnlyList<float[]> TexCoords { get; }
    /// <summary>Tangentes (xyz et signe, 4 nombres par sommet) ou null.</summary>
    public float[]? Tangents { get; }
    /// <summary>Indices des 4 os qui influencent chaque sommet (u16) ou null ; va avec <see cref="BoneWeights"/>.</summary>
    public ushort[]? BoneIndices { get; }
    /// <summary>Poids des 4 influences de chaque sommet, conservés tels que lus (non renormalisés) ou null.</summary>
    public float[]? BoneWeights { get; }
    public IReadOnlyList<MeshMaterial> Materials { get; }
    public IReadOnlyList<MeshBone> Skeleton { get; }
    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => Indices.Length / 3;
    public bool HasNormals => Normals != null;
    public bool HasTexCoords => TexCoords.Count > 0;
    public bool HasTangents => Tangents != null;
    public bool HasSkinning => BoneIndices != null;
    /// <summary>Coin minimal et maximal de la boîte englobante (x, y, z).</summary>
    public float[] Min { get; }
    public float[] Max { get; }
    public float[] Size => new[] { Max[0] - Min[0], Max[1] - Min[1], Max[2] - Min[2] };
    public float[] Center => new[] { (Min[0] + Max[0]) / 2, (Min[1] + Max[1]) / 2, (Min[2] + Max[2]) / 2 };
    /// <summary>Rayon de la sphère englobante centrée sur la boîte (moitié de la diagonale).</summary>
    public float Radius { get { var s = Size; return 0.5f * MathF.Sqrt(s[0] * s[0] + s[1] * s[1] + s[2] * s[2]); } }
    /// <summary>Taille approximative en mémoire (budget du cache d'aperçus) : géométrie, attributs facultatifs, matériaux et os.</summary>
    public long ByteCount => (long)Positions.Length * 4 + (Normals?.Length ?? 0) * 4L + (long)Indices.Length * 4
        + TexCoords.Sum(uv => (long)uv.Length * 4) + (Tangents?.Length ?? 0) * 4L
        + (BoneIndices?.Length ?? 0) * 2L + (BoneWeights?.Length ?? 0) * 4L
        + Materials.Sum(m => 32L + m.Name.Length * 2L) + Skeleton.Sum(b => 80L + b.Name.Length * 2L);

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
    public MeshData WithNormals() => Normals != null ? this
        : new MeshData(Positions, Indices, ComputeSmoothNormals(Positions, Indices), Parts, Name, TexCoords, Tangents, BoneIndices, BoneWeights, Materials, Skeleton);

    /// <summary>
    /// Ce maillage tourné de « Z vers le haut » (STL, PLY, drawables GTA VI) à « Y vers le haut » (glTF l'impose) : rotation de −90° autour de X,
    /// (x, y, z) → (x, z, −y). Positions, normales et tangentes (xyz ; le signe w est conservé) sont tournées. Pour une peau, chaque matrice de repos
    /// inverse devient IBM·R⁻¹ : les coordonnées locales aux os, donc le résultat du skinning, restent celles du fichier. Une rotation propre garde
    /// l'orientation des triangles et le volume signé. Tout le reste (parties, UV, matériaux, indices et poids d'os) est repris tel quel.
    /// </summary>
    public MeshData ZUpToYUp()
    {
        static float Neg(float v) => v == 0 ? 0f : -v;        // jamais de −0 : les octets écrits ne changent pas pour une coordonnée nulle
        static float[] Rotate(float[] values, int stride)
        {
            var result = new float[values.Length];
            for (int i = 0; i < values.Length; i += stride)
            {
                result[i] = values[i]; result[i + 1] = values[i + 2]; result[i + 2] = Neg(values[i + 1]);
                if (stride == 4) result[i + 3] = values[i + 3];
            }
            return result;
        }
        IReadOnlyList<MeshBone> bones = Skeleton.Count == 0 ? Skeleton : Skeleton.Select(bone => bone with { InverseBind = InverseBindToYUp(bone.InverseBind) }).ToArray();
        return new MeshData(Rotate(Positions, 3), Indices, Normals == null ? null : Rotate(Normals, 3), Parts, Name, TexCoords,
            Tangents == null ? null : Rotate(Tangents, 4), BoneIndices, BoneWeights, Materials, bones);
    }

    /// <summary>IBM·R⁻¹ pour R : (x, y, z) → (x, z, −y), colonne par colonne : colonnes 0 et 3 inchangées, colonne 1 ← colonne 2, colonne 2 ← −colonne 1.</summary>
    private static float[] InverseBindToYUp(float[] m)
    {
        var r = new float[16];
        for (int k = 0; k < 4; k++)
        {
            r[k] = m[k]; r[4 + k] = m[8 + k]; r[8 + k] = m[4 + k] == 0 ? 0f : -m[4 + k]; r[12 + k] = m[12 + k];
        }
        return r;
    }

    /// <summary>
    /// Recopie des attributs par sommet pour un maillage reconstruit : le sommet i du nouveau maillage reprend les attributs du sommet
    /// <paramref name="source"/>[i] de celui-ci. C'est l'unique endroit où ExtractPart et Unrolled copient les attributs facultatifs : ajouter
    /// un attribut par sommet se fait ici, et nulle part ailleurs. Matériaux et squelette ne dépendent pas des sommets : ils sont repris tels quels.
    /// </summary>
    private (IReadOnlyList<float[]> TexCoords, float[]? Tangents, ushort[]? BoneIndices, float[]? BoneWeights) Gather(int[] source)
    {
        static T[] Pick<T>(T[] values, int[] source, int stride)
        {
            var result = new T[source.Length * stride];          // au plus 24 M indices × 4 : tient dans un int
            for (int i = 0; i < source.Length; i++)
                values.AsSpan(source[i] * stride, stride).CopyTo(result.AsSpan(i * stride, stride));
            return result;
        }
        return (TexCoords.Count == 0 ? TexCoords : TexCoords.Select(uv => Pick(uv, source, 2)).ToArray(),
            Tangents == null ? null : Pick(Tangents, source, 4),
            BoneIndices == null ? null : Pick(BoneIndices, source, 4),
            BoneWeights == null ? null : Pick(BoneWeights, source, 4));
    }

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
        var source = new List<int>();                  // ancien indice de chaque nouveau sommet, dans l'ordre de création
        for (int k = 0; k < part.IndexCount; k++)
        {
            int old = Indices[part.StartIndex + k];
            if (!remap.TryGetValue(old, out int nw))
            {
                nw = pos.Count / 3; remap[old] = nw; source.Add(old);
                pos.Add(Positions[old * 3]); pos.Add(Positions[old * 3 + 1]); pos.Add(Positions[old * 3 + 2]);
                if (nor != null) { nor.Add(Normals![old * 3]); nor.Add(Normals[old * 3 + 1]); nor.Add(Normals[old * 3 + 2]); }
            }
            idx[k] = nw;
        }
        var extras = Gather(source.ToArray());
        // « with » reprend tous les champs de la partie (couleur, matériau, et ceux qu'on ajoutera) ; seul le début change.
        return new MeshData(pos.ToArray(), idx, nor?.ToArray(), new[] { part with { StartIndex = 0 } }, part.Name,
            extras.TexCoords, extras.Tangents, extras.BoneIndices, extras.BoneWeights, Materials, Skeleton);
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
        var extras = Gather(Indices);                  // le sommet k du maillage déroulé est le sommet Indices[k] de l'original
        return new MeshData(pos, idx, nor, Parts, Name, extras.TexCoords, extras.Tangents, extras.BoneIndices, extras.BoneWeights, Materials, Skeleton);
    }
}
