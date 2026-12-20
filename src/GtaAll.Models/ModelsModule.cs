using GtaAll.Core.Formats;
using GtaAll.Core.Media;
using GtaAll.Core.Modules;
using GtaAll.Core.Resources;
using GtaAll.Core.Settings;
using GtaAll.Core.Sources;

namespace GtaAll.Models;

/// <summary>Point d'entrée de lecture et d'écriture pour OBJ, STL, PLY et glTF/GLB.</summary>
public static class ModelFormats
{
    public static readonly IReadOnlyList<string> Extensions = new[] { ".obj", ".stl", ".ply", ".gltf", ".glb" };
    private const long MaxFile = 256L << 20;

    internal static ParseResult Parse(byte[] data, string extension, Func<string, byte[]?>? readSibling = null)
    {
        extension = extension.ToLowerInvariant();
        if (GltfFormat.IsGlb(data) || extension is ".glb" or ".gltf") return GltfFormat.Parse(data, readSibling);
        if (extension == ".obj") return ObjFormat.Parse(data);
        if (extension == ".stl") return StlFormat.Parse(data);
        if (extension == ".ply" || data.AsSpan().StartsWith("ply"u8)) return PlyFormat.Parse(data);
        throw new InvalidDataException("Format de modèle 3D non reconnu.");
    }

    /// <summary>Écrit un maillage dans le format demandé (« obj », « stl », « ply », « glb »).</summary>
    public static void Write(MeshData mesh, string formatId, Stream destination)
    {
        switch (formatId)
        {
            case "obj": ObjFormat.Write(mesh, destination); break;
            case "stl": StlFormat.Write(mesh, destination); break;
            case "ply": PlyFormat.Write(mesh, destination); break;
            case "glb": GltfFormat.WriteGlb(mesh, destination); break;
            default: throw new NotSupportedException($"Format d'export 3D « {formatId} » inconnu.");
        }
    }

    /// <summary>
    /// Comme <see cref="Write(MeshData, string, Stream)"/>, pour un maillage dont on connaît l'axe vertical probable (<paramref name="zUp"/>, voir
    /// <see cref="Read"/>). glTF impose « Y vers le haut » : un modèle « Z vers le haut » est donc tourné à l'écriture GLB (fiche M-5), sans quoi il
    /// s'afficherait couché dans tous les lecteurs glTF. OBJ, STL et PLY n'imposent aucun axe : leurs coordonnées restent celles du maillage.
    /// </summary>
    public static void Write(MeshData mesh, string formatId, Stream destination, bool zUp)
    {
        if (zUp && formatId == "glb") mesh = mesh.ZUpToYUp();
        Write(mesh, formatId, destination);
    }

    /// <summary>
    /// Écrit un OBJ avec ses matériaux : l'OBJ cite <paramref name="materialLibraryName"/> (mtllib) et le matériau de chaque partie (usemtl), et le
    /// fichier .mtl est écrit dans <paramref name="materialLibrary"/> (couleur diffuse et opacité ; ni textures, ni double face). Un maillage sans
    /// matériau ni couleur de partie n'a rien à décrire : seul l'OBJ est écrit, sans référence, et la valeur rendue est false. Le nom du .mtl ne doit
    /// contenir ni espace ni caractère de contrôle : mtllib sépare ses noms par des espaces.
    /// </summary>
    /// <returns>Vrai si un .mtl a été écrit.</returns>
    public static bool WriteObj(MeshData mesh, Stream obj, Stream materialLibrary, string materialLibraryName)
    {
        if (materialLibraryName.Length == 0 || materialLibraryName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("Le nom du fichier de matériaux ne doit contenir ni espace ni caractère de contrôle.", nameof(materialLibraryName));
        var materials = ObjMaterials.Plan(mesh);
        if (materials != null) materials.WriteMtl(materialLibrary);
        ObjFormat.Write(mesh, obj, materials, materials == null ? null : materialLibraryName);
        return materials != null;
    }

    /// <summary>Lit un modèle (pour les tests et les outils) : maillage, nom du format et axe vertical probable.</summary>
    public static (MeshData Mesh, string Format, bool ZUp) Read(byte[] data, string extension, Func<string, byte[]?>? readSibling = null)
    {
        var r = Parse(data, extension, readSibling);
        return (r.Mesh, r.FormatDetail, r.ZUp);
    }

    /// <summary>Lit le sous-ensemble statique documenté d'un drawable ou fragment GTA VI reconstruit.</summary>
    public static (MeshData Mesh, string Format, bool ZUp) ReadRageResource(RageResourcePages pages, CancellationToken ct = default)
    {
        var result = Gta6DrawableFormat.Parse(pages, ct);
        return (result.Mesh, result.FormatDetail, result.ZUp);
    }

    internal static long MaxFileBytes => MaxFile;
}

/// <summary>Aperçu 3D et conversion OBJ ⇄ STL ⇄ PLY ⇄ GLB.</summary>
public sealed class ModelHandler : IResourceHandler
{
    public ModuleId Module => ModuleId.Models;
    public string Name => "Modèles 3D";

    public bool CanHandle(ResourceItem item, ReadOnlySpan<byte> head) =>
        item.Tag is IRageResourcePageSource || ModelFormats.Extensions.Contains(item.Extension) || GltfFormat.IsGlb(head) || head.StartsWith("ply\n"u8) || head.StartsWith("ply\r"u8);

    public PreviewContent Preview(PreviewRequest r)
    {
        ParseResult res;
        if (r.Item.Tag is IRageResourcePageSource source)
        {
            try { res = Gta6DrawableFormat.Parse(source.ReadPages(r.Ct), r.Ct); }
            finally { source.ReleasePages(); }
        }
        else
        {
            var data = StreamUtil.ReadAll(r.Content, ModelFormats.MaxFileBytes);
            res = ModelFormats.Parse(data, r.Item.Extension, r.ReadSibling);
        }
        var m = res.Mesh;
        var props = new List<PropertyEntry>
        {
            new("Format", res.FormatDetail),
            new("Sommets", m.VertexCount.ToString("N0")),
            new("Triangles", m.TriangleCount.ToString("N0")),
            new("Normales", m.HasNormals ? "fournies par le fichier" : "calculées (lissées)"),
            new("Parties", m.Parts.Count.ToString()),
            new("Dimensions", $"{m.Size[0]:0.###} × {m.Size[1]:0.###} × {m.Size[2]:0.###} (unités du modèle)"),
            new("Surface", $"{m.SurfaceArea():0.###}"),
            new("Volume (si le modèle est fermé)", $"{Math.Abs(m.SignedVolume()):0.###}")
        };
        if (res.Note != null) props.Add(new("Remarque", res.Note));
        if (res.Unread != null) props.Add(new("Éléments non lus", $"{res.Unread} : présents dans le fichier, ignorés par l'aperçu et par la conversion"));
        if (m.TriangleCount > MeshLimits.MaxPreviewTriangles)
            return new InfoContent($"Modèle trop lourd pour l'aperçu 3D ({m.TriangleCount:N0} triangles, limite {MeshLimits.MaxPreviewTriangles:N0}). La conversion et l'export restent possibles.", props);
        return new ModelContent(m.WithNormals(), res.ZUp, props);
    }

    public IReadOnlyList<ExportFormat> ExportFormats(ResourceItem item) => new ExportFormat[]
    {
        new("obj", "OBJ (Wavefront)", "obj"), new("stl", "STL (binaire)", "stl"), new("ply", "PLY (binaire)", "ply"), new("glb", "glTF binaire (GLB)", "glb")
    }.Where(f => !item.Extension.Equals("." + f.Extension, StringComparison.OrdinalIgnoreCase)).ToArray();

    public void Export(ExportRequest r)
    {
        ParseResult res;
        if (r.Item.Tag is IRageResourcePageSource source)
        {
            try { res = Gta6DrawableFormat.Parse(source.ReadPages(r.Ct), r.Ct); }
            finally { source.ReleasePages(); }
        }
        else
        {
            var data = StreamUtil.ReadAll(r.Content, ModelFormats.MaxFileBytes);
            res = ModelFormats.Parse(data, r.Item.Extension, r.ReadSibling);
        }
        r.Ct.ThrowIfCancellationRequested();
        // OBJ : les matériaux vont dans un .mtl voisin que l'hôte nomme d'après le fichier ; sans voisin possible, l'OBJ ne cite rien (une référence pendante serait pire)
        if (r.Format.Id == "obj" && r.Companions != null && ObjMaterials.Plan(res.Mesh) is { } materials)
        {
            string libraryName;
            using (var library = r.Companions.Create(".mtl", out libraryName)) materials.WriteMtl(library);
            ObjFormat.Write(res.Mesh, r.Destination, materials, libraryName);
            return;
        }
        ModelFormats.Write(res.Mesh, r.Format.Id, r.Destination, res.ZUp);
    }
}

/// <summary>Module Modèles 3D : formats ouverts et sous-ensemble statique GTA VI documenté.</summary>
public sealed class ModelsModule : IResourceModule
{
    private static readonly IResourceHandler[] HandlerList = { new ModelHandler() };
    public ModuleId Id => ModuleId.Models;
    public string DisplayName => "Modèles 3D";
    public IReadOnlyCollection<string> Extensions => ModelFormats.Extensions.ToArray();
    public IReadOnlyList<ResourceTypeInfo> KnownTypes { get; } = new[]
    {
        new ResourceTypeInfo(".obj", "OBJ", ResourceCategory.Model), new ResourceTypeInfo(".stl", "STL", ResourceCategory.Model),
        new ResourceTypeInfo(".ply", "PLY", ResourceCategory.Model), new ResourceTypeInfo(".gltf", "glTF", ResourceCategory.Model),
        new ResourceTypeInfo(".glb", "GLB", ResourceCategory.Model)
    };
    public IReadOnlyList<IResourceHandler> Handlers => HandlerList;
    public SourceClassification Classify(string path, string extension) => new(SourceType.Model, "Modèle 3D : aperçu et conversion disponibles");
    public InspectionResult? Inspect(SourceFile file) => null;
}
