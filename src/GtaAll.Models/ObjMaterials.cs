using System.Text;
using GtaAll.Core.Media;

namespace GtaAll.Models;

/// <summary>
/// Matériaux d'un OBJ : ce que le fichier .mtl définit (nom, couleur diffuse, opacité) et le matériau que chaque partie cite par usemtl.
/// Viennent des matériaux du maillage (MeshMaterial), puis d'un matériau « couleur_RRGGBB » par couleur de partie distincte pour les parties qui
/// n'ont que cette couleur, comme l'écriture GLB. Les textures ne sont pas écrites (aucun décodeur ne les fournit encore) et « double face » n'a
/// pas d'équivalent dans MTL. La couleur est écrite telle qu'elle est stockée, en sRGB sur 0 à 1 : MTL ne connaît pas la gestion des couleurs.
/// </summary>
internal sealed class ObjMaterials
{
    public sealed record Entry(string Name, uint? Rgb, float Alpha);

    public IReadOnlyList<Entry> Entries { get; }
    /// <summary>Par partie, le nom que usemtl doit citer ; null si aucune partie n'a de matériau (rien n'est alors cité).</summary>
    public IReadOnlyList<string?> PartMaterials { get; }

    private ObjMaterials(IReadOnlyList<Entry> entries, IReadOnlyList<string?> partMaterials) { Entries = entries; PartMaterials = partMaterials; }

    /// <summary>Le plan des matériaux, ou null quand le maillage n'a ni matériau ni couleur de partie : il n'y a alors aucun .mtl à écrire.</summary>
    public static ObjMaterials? Plan(MeshData mesh)
    {
        if (mesh.Materials.Count == 0 && !mesh.Parts.Any(part => part.Rgb.HasValue && part.MaterialIndex == null)) return null;
        var used = new HashSet<string>(StringComparer.Ordinal);
        string Unique(string wanted)
        {
            var candidate = wanted; int number = 2;
            while (!used.Add(candidate)) candidate = $"{wanted}_{number++}";
            return candidate;
        }
        var entries = new List<Entry>(); var byIndex = new string[mesh.Materials.Count];
        for (int i = 0; i < mesh.Materials.Count; i++)
        {
            var material = mesh.Materials[i];
            byIndex[i] = Unique(Clean(material.Name, $"materiau_{i}"));
            entries.Add(new Entry(byIndex[i], material.BaseColorRgb, material.Alpha));
        }
        var byColor = new Dictionary<uint, string>(); var partMaterials = new string?[mesh.Parts.Count];
        for (int p = 0; p < mesh.Parts.Count; p++)
        {
            var part = mesh.Parts[p];
            if (part.MaterialIndex is int index && (uint)index < (uint)mesh.Materials.Count) partMaterials[p] = byIndex[index];
            else if (part.Rgb is uint rgb)
            {
                rgb &= 0xFFFFFF;
                if (!byColor.TryGetValue(rgb, out var name)) { name = Unique($"couleur_{rgb:X6}"); byColor[rgb] = name; entries.Add(new Entry(name, rgb, 1f)); }
                partMaterials[p] = name;
            }
        }
        // En OBJ, usemtl reste actif jusqu'au suivant : une partie sans matériau placée après une partie qui en a un hériterait du sien. Quand les deux
        // cas se mêlent, les parties sans matériau citent donc explicitement un matériau par défaut (gris clair, 0,8 : le diffus par défaut de MTL).
        if (partMaterials.Any(name => name == null) && partMaterials.Any(name => name != null))
        {
            var fallback = Unique("sans_materiau");
            entries.Add(new Entry(fallback, 0xCCCCCC, 1f));
            for (int p = 0; p < partMaterials.Length; p++) partMaterials[p] ??= fallback;
        }
        return new ObjMaterials(entries, partMaterials);
    }

    /// <summary>Un nom que les lecteurs OBJ lisent d'un bloc : sans espace ni caractère de contrôle, de longueur raisonnable ; <paramref name="fallback"/> s'il ne reste rien.</summary>
    private static string Clean(string? name, string fallback)
    {
        var cleaned = new string((name ?? "").Trim().Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c).ToArray());
        if (cleaned.Length > 100) cleaned = cleaned[..100];
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    /// <summary>Le fichier .mtl : un bloc newmtl par matériau, avec sa couleur diffuse (Kd), son opacité (d) quand elle n'est pas totale, et un modèle d'éclairage diffus (illum 1).</summary>
    public void WriteMtl(Stream dst)
    {
        using var w = new StreamWriter(dst, new UTF8Encoding(false), 1 << 12, leaveOpen: true) { NewLine = "\n" };
        w.WriteLine("# matériaux exportés par GTAALL-tool");
        foreach (var entry in Entries)
        {
            uint rgb = entry.Rgb ?? 0xFFFFFF;                                      // sans couleur, le blanc, comme la couleur de base par défaut de glTF
            w.WriteLine();
            w.WriteLine("newmtl " + entry.Name);
            w.WriteLine($"Kd {Fmt.F(((rgb >> 16) & 255) / 255f)} {Fmt.F(((rgb >> 8) & 255) / 255f)} {Fmt.F((rgb & 255) / 255f)}");
            if (entry.Alpha < 1f) w.WriteLine($"d {Fmt.F(entry.Alpha)}");
            w.WriteLine("illum 1");
        }
    }
}
