using System.Diagnostics;
using System.Reflection;
using GtaAll.Core.Media;
using static T;

/// <summary>
/// Attributs facultatifs de MeshData (fiches M-1 et M-2) : validation à la construction, taille mémoire, et surtout recopie par chaque
/// méthode qui reconstruit un maillage (WithNormals, ExtractPart, Unrolled). Un test par réflexion échoue dès qu'un champ public est
/// ajouté à MeshData sans que ce fichier le couvre, pour qu'aucune méthode de copie ne l'oublie en silence.
/// </summary>
static class MeshAttributesTests
{
    // 5 sommets, 3 triangles, 2 parties qui partagent les sommets 0 et 2 : le remappage de ExtractPart et le déroulement de Unrolled sont réels.
    static readonly int[] Triangles = { 0, 1, 2, 2, 3, 4, 4, 3, 0 };
    const int Vertices = 5;

    static float[] Positions() => Enumerable.Range(0, Vertices * 3).Select(i => i * 0.5f + (i % 3) * 0.25f).ToArray();
    static float[] Series(int count, float start) => Enumerable.Range(0, count).Select(i => start + i).ToArray();

    static IReadOnlyList<MeshPart> TwoParts() => new[] { new MeshPart("A", 0, 3, 0xFF0000, 0), new MeshPart("B", 3, 6, 0x0000FF, 1) };
    static IReadOnlyList<MeshMaterial> Materials() => new[] { new MeshMaterial("Rouge", 0xFF0000), new MeshMaterial("Bleu", 0x0000FF, 0.5f, true) };
    static IReadOnlyList<MeshBone> Bones() => new[]
    {
        new MeshBone("racine", -1, Series(16, 1f)), new MeshBone("enfant", 0, Series(16, 100f)), new MeshBone("petit-enfant", 1, Series(16, 200f))
    };

    /// <summary>Maillage de référence où chaque attribut facultatif est présent, avec des valeurs différentes pour chaque sommet.</summary>
    static MeshData Rich(bool normals = false) => new(Positions(), Triangles, normals ? Series(Vertices * 3, 0.1f) : null, TwoParts(), "riche",
        texCoords: new[] { Series(Vertices * 2, 0.5f), Series(Vertices * 2, 50.5f) }, tangents: Series(Vertices * 4, 7f),
        boneIndices: Enumerable.Range(0, Vertices * 4).Select(i => (ushort)(i % 3)).ToArray(), boneWeights: Series(Vertices * 4, 0.01f),
        materials: Materials(), skeleton: Bones());

    static MeshData Plain() => new(Positions(), Triangles);

    /// <summary>Tout ce qu'un sommet porte, normales exclues (Unrolled les remplace par celles des faces) : sert à comparer avant et après une copie.</summary>
    static string Vertex(MeshData mesh, int v)
    {
        string Floats(float[] values, int stride) => string.Join(",", values.Skip(v * stride).Take(stride));
        return string.Join("|", Floats(mesh.Positions, 3),
            string.Join("/", mesh.TexCoords.Select(uv => Floats(uv, 2))),
            mesh.Tangents == null ? "-" : Floats(mesh.Tangents, 4),
            mesh.BoneIndices == null ? "-" : string.Join(",", mesh.BoneIndices.Skip(v * 4).Take(4)),
            mesh.BoneWeights == null ? "-" : Floats(mesh.BoneWeights, 4));
    }

    static bool Throws<TEx>(Action action) where TEx : Exception
    {
        try { action(); return false; }
        catch (TEx) { return true; }
    }

    static readonly string[] BasicProperties =
    {
        "Name", "Positions", "Normals", "Indices", "Parts", "VertexCount", "TriangleCount", "HasNormals", "Min", "Max", "Size", "Center", "Radius", "ByteCount"
    };
    static readonly string[] AttributeProperties = { "TexCoords", "Tangents", "BoneIndices", "BoneWeights", "Materials", "Skeleton" };
    static readonly string[] AttributeFlags = { "HasTexCoords", "HasTangents", "HasSkinning" };

    static bool IsPresent(object? value) => value switch { null => false, Array a => a.Length > 0, System.Collections.ICollection c => c.Count > 0, _ => true };

    public static void Run()
    {
        // ---------------- compatibilité : un maillage sans attribut se comporte comme avant ----------------
        var plain = Plain();
        Check(!plain.HasTexCoords && !plain.HasTangents && !plain.HasSkinning && plain.TexCoords.Count == 0 && plain.Materials.Count == 0 && plain.Skeleton.Count == 0
              && plain.Tangents == null && plain.BoneIndices == null && plain.BoneWeights == null, "MeshData : sans attribut facultatif, listes vides et tableaux null");
        Check(plain.ByteCount == Vertices * 3 * 4L + Triangles.Length * 4L, "MeshData : la taille mémoire d'un maillage sans attribut est inchangée");
        Check(new MeshPart("p", 0, 3, 0x123456) == new MeshPart("p", 0, 3, 0x123456, null) && new MeshPart("p", 0, 3).MaterialIndex == null, "MeshPart : les appels à 3 et 4 arguments existants restent valides");

        // ---------------- taille mémoire : chaque attribut est compté ----------------
        long basePlusNormals = Plain().ByteCount;
        long Bytes(MeshData m) => m.ByteCount - basePlusNormals;
        var uv = new MeshData(Positions(), Triangles, texCoords: new[] { Series(10, 0f), Series(10, 0f) });
        var tangents = new MeshData(Positions(), Triangles, tangents: Series(20, 0f));
        var skin = new MeshData(Positions(), Triangles, boneIndices: new ushort[20], boneWeights: Series(20, 0f));
        var materials = new MeshData(Positions(), Triangles, materials: new[] { new MeshMaterial("abc") });
        var skeleton = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("os", -1, Series(16, 0f)) });
        Check(Bytes(uv) == 2 * 10 * 4 && Bytes(tangents) == 20 * 4 && Bytes(skin) == 20 * 2 + 20 * 4 && Bytes(materials) == 32 + 3 * 2 && Bytes(skeleton) == 80 + 2 * 2,
            "MeshData : ByteCount compte UV, tangentes, influences d'os, matériaux et squelette (le budget du cache d'aperçus en dépend)");

        // ---------------- validation à la construction ----------------
        var cases = new (string Label, Action Build)[]
        {
            ("UV : longueur fausse", () => _ = new MeshData(Positions(), Triangles, texCoords: new[] { Series(9, 0f) })),
            ("UV : valeur non finie", () => _ = new MeshData(Positions(), Triangles, texCoords: new[] { Series(10, float.NaN) })),
            ("UV : jeu absent (null)", () => _ = new MeshData(Positions(), Triangles, texCoords: new float[][] { null! })),
            ("tangentes : longueur fausse", () => _ = new MeshData(Positions(), Triangles, tangents: Series(15, 0f))),
            ("tangentes : valeur non finie", () => _ = new MeshData(Positions(), Triangles, tangents: Series(20, float.PositiveInfinity))),
            ("indices d'os sans poids", () => _ = new MeshData(Positions(), Triangles, boneIndices: new ushort[20])),
            ("poids d'os sans indices", () => _ = new MeshData(Positions(), Triangles, boneWeights: Series(20, 0f))),
            ("indices d'os : longueur fausse", () => _ = new MeshData(Positions(), Triangles, boneIndices: new ushort[16], boneWeights: Series(20, 0f))),
            ("poids d'os : longueur fausse", () => _ = new MeshData(Positions(), Triangles, boneIndices: new ushort[20], boneWeights: Series(16, 0f))),
            ("poids d'os négatif", () => _ = new MeshData(Positions(), Triangles, boneIndices: new ushort[20], boneWeights: Series(20, -1f))),
            ("poids d'os non fini", () => _ = new MeshData(Positions(), Triangles, boneIndices: new ushort[20], boneWeights: Series(20, float.NaN))),
            ("indice d'os hors du squelette", () => _ = new MeshData(Positions(), Triangles, boneIndices: Enumerable.Repeat((ushort)3, 20).ToArray(), boneWeights: Series(20, 0f), skeleton: Bones())),
            ("matériau : opacité non finie", () => _ = new MeshData(Positions(), Triangles, materials: new[] { new MeshMaterial("m", Alpha: float.NaN) })),
            ("matériau : opacité > 1", () => _ = new MeshData(Positions(), Triangles, materials: new[] { new MeshMaterial("m", Alpha: 1.5f) })),
            ("matériau : opacité < 0", () => _ = new MeshData(Positions(), Triangles, materials: new[] { new MeshMaterial("m", Alpha: -0.1f) })),
            ("matériau absent (null)", () => _ = new MeshData(Positions(), Triangles, materials: new MeshMaterial[] { null! })),
            ("partie : matériau inexistant", () => _ = new MeshData(Positions(), Triangles, parts: new[] { new MeshPart("p", 0, 9, null, 2) }, materials: Materials())),
            ("partie : matériau sans liste de matériaux", () => _ = new MeshData(Positions(), Triangles, parts: new[] { new MeshPart("p", 0, 9, null, 0) })),
            ("partie : matériau négatif", () => _ = new MeshData(Positions(), Triangles, parts: new[] { new MeshPart("p", 0, 9, null, -1) }, materials: Materials())),
            ("os : matrice de 15 nombres", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", -1, Series(15, 0f)) })),
            ("os : matrice absente", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", -1, null!) })),
            ("os : matrice non finie", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", -1, Series(16, float.NaN)) })),
            ("os : parent < -1", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", -2, Series(16, 0f)) })),
            ("os : parent hors du squelette", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", 1, Series(16, 0f)) })),
            ("os : son propre parent", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("o", 0, Series(16, 0f)) })),
            ("os : cycle de deux", () => _ = new MeshData(Positions(), Triangles, skeleton: new[] { new MeshBone("a", 1, Series(16, 0f)), new MeshBone("b", 0, Series(16, 0f)) })),
            ("os : cycle de trois derrière une racine", () => _ = new MeshData(Positions(), Triangles, skeleton: new[]
            {
                new MeshBone("racine", -1, Series(16, 0f)), new MeshBone("a", 2, Series(16, 0f)), new MeshBone("b", 3, Series(16, 0f)), new MeshBone("c", 1, Series(16, 0f)), new MeshBone("d", 0, Series(16, 0f))
            })),
            ("os : élément null", () => _ = new MeshData(Positions(), Triangles, skeleton: new MeshBone[] { null! })),
        };
        var rejected = cases.Where(c => !Throws<InvalidDataException>(c.Build)).Select(c => c.Label).ToList();
        Check(rejected.Count == 0, $"MeshData : {cases.Length} attributs invalides refusés par InvalidDataException" + (rejected.Count == 0 ? "" : " ; acceptés à tort : " + string.Join(" ; ", rejected)));
        Check(Throws<NotSupportedException>(() => _ = new MeshData(Positions(), Triangles, texCoords: Enumerable.Range(0, 9).Select(_ => Series(10, 0f)).ToArray())),
            "MeshData : plus de 8 jeux de coordonnées de texture -> NotSupportedException");
        Check(Throws<NotSupportedException>(() => _ = new MeshData(Positions(), Triangles, skeleton: Enumerable.Range(0, MeshLimits.MaxBones + 1).Select(i => new MeshBone("o", -1, new float[16])).ToArray())),
            "MeshData : plus de 65 536 os -> NotSupportedException");

        // cas acceptés à dessein
        bool acceptedOutOfOrder = !Throws<InvalidDataException>(() => _ = new MeshData(Positions(), Triangles, skeleton: new[]
            { new MeshBone("enfant", 1, Series(16, 0f)), new MeshBone("racine", -1, Series(16, 0f)), new MeshBone("autre racine", -1, Series(16, 0f)) }));
        bool acceptedJointsWithoutSkeleton = !Throws<InvalidDataException>(() => _ = new MeshData(Positions(), Triangles, boneIndices: Enumerable.Repeat((ushort)900, 20).ToArray(), boneWeights: Series(20, 0f)));
        Check(acceptedOutOfOrder && acceptedJointsWithoutSkeleton,
            "MeshData : un parent peut suivre son enfant ; des indices d'os sans squelette sont acceptés (le squelette peut être attaché plus tard), poids non renormalisés");
        var chain = Enumerable.Range(0, 60_000).Select(i => new MeshBone("o" + i, i - 1, new float[16])).ToArray();
        var timer = Stopwatch.StartNew();
        _ = new MeshData(Positions(), Triangles, skeleton: chain);
        Check(timer.ElapsedMilliseconds < 2000, $"MeshData : squelette en chaîne de 60 000 os validé en {timer.ElapsedMilliseconds} ms (validation linéaire, pas quadratique)");

        // ---------------- chaque méthode de copie conserve chaque attribut ----------------
        var rich = Rich();
        var refVertices = Enumerable.Range(0, Vertices).Select(v => Vertex(rich, v)).ToArray();

        var normalised = rich.WithNormals();
        Check(normalised.HasNormals && Enumerable.Range(0, Vertices).All(v => Vertex(normalised, v) == refVertices[v]) && ReferenceEquals(normalised.Materials, rich.Materials)
              && ReferenceEquals(normalised.Skeleton, rich.Skeleton) && normalised.Parts.SequenceEqual(rich.Parts) && normalised.TexCoords.Count == 2,
            "WithNormals : normales ajoutées, tous les attributs par sommet, matériaux, squelette et parties conservés");
        var already = Rich(normals: true);
        Check(ReferenceEquals(already.WithNormals(), already), "WithNormals : un maillage qui a déjà des normales est renvoyé tel quel");

        var unrolled = rich.Unrolled();
        bool unrolledOk = unrolled.VertexCount == Triangles.Length && Enumerable.Range(0, Triangles.Length).All(k => Vertex(unrolled, k) == refVertices[Triangles[k]]);
        Check(unrolledOk && unrolled.Materials.SequenceEqual(rich.Materials) && unrolled.Skeleton.SequenceEqual(rich.Skeleton) && unrolled.Parts.SequenceEqual(rich.Parts) && unrolled.TexCoords.Count == 2,
            "Unrolled : le sommet k reprend UV, tangente, os et poids de l'indice k de l'original ; matériaux, squelette et parties conservés");

        bool extractOk = true;
        foreach (var part in rich.Parts)
        {
            var extracted = rich.ExtractPart(part);
            for (int j = 0; j < part.IndexCount; j++)
                extractOk &= Vertex(extracted, extracted.Indices[j]) == refVertices[Triangles[part.StartIndex + j]];
            extractOk &= extracted.Parts.Count == 1 && extracted.Parts[0] == part with { StartIndex = 0 } && extracted.Parts[0].MaterialIndex == part.MaterialIndex
                && extracted.Materials.SequenceEqual(rich.Materials) && extracted.Skeleton.SequenceEqual(rich.Skeleton) && extracted.TexCoords.Count == 2;
        }
        Check(extractOk, "ExtractPart : sommets renumérotés avec leurs UV, tangentes, os et poids ; la partie garde sa couleur et son matériau ; matériaux et squelette conservés");
        Check(rich.ExtractPart(rich.Parts[0]).VertexCount == 3 && rich.ExtractPart(rich.Parts[1]).VertexCount == 4 && rich.ExtractPart(rich.Parts[0]).TexCoords[1].Length == 6,
            "ExtractPart : seuls les sommets utilisés sont copiés, attributs compris (3 et 4 sommets, 2 nombres d'UV par sommet)");

        // ---------------- garde : un champ ajouté sans test de copie fait échouer la suite ----------------
        var known = new HashSet<string>(BasicProperties.Concat(AttributeProperties).Concat(AttributeFlags));
        var unknown = typeof(MeshData).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Where(n => !known.Contains(n)).ToList();
        Check(unknown.Count == 0, "MeshData : tous les champs publics sont couverts par les tests de copie" + (unknown.Count == 0 ? "" : " — NOUVEAU(X) CHAMP(S) NON COUVERT(S) : " + string.Join(", ", unknown)
            + " ; les ajouter à MeshAttributesTests (maillage de référence, Vertex, ByteCount) et à MeshData.Gather"));
        var missingOnReference = AttributeProperties.Where(n => !IsPresent(typeof(MeshData).GetProperty(n)!.GetValue(rich))).ToList();
        Check(missingOnReference.Count == 0, "MeshData : le maillage de référence renseigne chaque attribut facultatif" + (missingOnReference.Count == 0 ? "" : " — vides : " + string.Join(", ", missingOnReference)));
        var copies = new (string Method, MeshData Mesh)[] { ("WithNormals", rich.WithNormals()), ("Unrolled", rich.Unrolled()), ("ExtractPart(A)", rich.ExtractPart(rich.Parts[0])), ("ExtractPart(B)", rich.ExtractPart(rich.Parts[1])), ("ZUpToYUp", rich.ZUpToYUp()) };
        var lost = (from copy in copies from name in AttributeProperties where !IsPresent(typeof(MeshData).GetProperty(name)!.GetValue(copy.Mesh)) select $"{copy.Method} perd {name}").ToList();
        Check(lost.Count == 0, "MeshData : aucune méthode de copie ne perd un attribut facultatif" + (lost.Count == 0 ? "" : " — " + string.Join(" ; ", lost)));
        var wrongLength = (from copy in copies
                           let perVertex = new (string Name, int Have, int Stride)[]
                           {
                               ("Tangents", copy.Mesh.Tangents?.Length ?? -1, 4), ("BoneIndices", copy.Mesh.BoneIndices?.Length ?? -1, 4), ("BoneWeights", copy.Mesh.BoneWeights?.Length ?? -1, 4)
                           }
                           from field in perVertex where field.Have != copy.Mesh.VertexCount * field.Stride select $"{copy.Method} : {field.Name}"
                          ).Concat(from copy in copies from set in copy.Mesh.TexCoords where set.Length != copy.Mesh.VertexCount * 2 select $"{copy.Method} : UV").ToList();
        Check(wrongLength.Count == 0, "MeshData : les attributs par sommet d'une copie ont exactement la longueur de ses sommets" + (wrongLength.Count == 0 ? "" : " — " + string.Join(" ; ", wrongLength)));
    }
}
