using GtaAll.Core.Sources;

namespace GtaAll.Core.Settings;

/// <summary>
/// Identifiants de modules. Les valeurs sont enregistrées EN NOMBRE dans settings.json : n'ajouter qu'à la fin,
/// ne jamais réordonner ni renuméroter, sinon les anciens fichiers activeraient un autre module.
/// </summary>
public enum ModuleId { Rpf9, Ttpf, Audio, Video, Models, Structured, Images, Zip }

/// <summary>Un module fonctionnel. <see cref="Implemented"/> ne passe à true que lorsque le code existe réellement.</summary>
public sealed record ModuleInfo(ModuleId Id, string Name, string Description, bool Implemented);

public static class ModuleCatalog
{
    public static readonly IReadOnlyList<ModuleInfo> All = new[]
    {
        new ModuleInfo(ModuleId.Rpf9, "Archives RPF7 / RPF9",
            "RPF7 non protégé : navigation et extraction. RPF9 : récupération partielle par flux zlib, sans noms d'origine. Aucun déchiffrement.", true),
        new ModuleInfo(ModuleId.Ttpf, "Textures TTPF",
            "Magasins TTPF/RDS5 ouverts comme un dossier de textures : aperçu et export DDS/PNG (BC1, BC3, BC4, BC5, BC7, RGBA8…).", true),
        new ModuleInfo(ModuleId.Audio, "Audio", "Lecture et export WAV de WAV, OGG (Vorbis) et Opus. AWC musique : flux Opus ouverts comme un dossier (autres types d'AWC : en-tête seulement).", true),
        new ModuleInfo(ModuleId.Video, "Vidéo", "Inspection des en-têtes vidéo Bink (BIK/KB2). Pas de lecture.", true),
        new ModuleInfo(ModuleId.Models, "Modèles 3D", "OBJ, STL, PLY, glTF/GLB : aperçu 3D (rotation, zoom, parties), informations et conversion entre ces formats. Les formats propres au jeu ne sont pas gérés.", true),
        new ModuleInfo(ModuleId.Structured, "Texte et données", "Texte, XML (mis en forme), JSON ; RBF en arbre de jetons ; PSO : sections, somme de contrôle et blocs (schéma et objets non analysés). Export brut.", true),
        new ModuleInfo(ModuleId.Images, "Images", "PNG, DDS (BC1-BC7 et formats non compressés), BMP, TGA : aperçu, canaux, conversion PNG/BMP/TGA.", true),
        new ModuleInfo(ModuleId.Zip, "Archives ZIP", "Ouverture des fichiers ZIP comme des dossiers, aperçu et export des entrées.", true),
    };

    public static ModuleInfo Get(ModuleId id) => All.First(m => m.Id == id);

    /// <summary>Module qui « possède » un type de fichier source ; null si aucun.</summary>
    public static ModuleId? ForSourceType(SourceType t) => t switch
    {
        SourceType.Rpf7 or SourceType.Rpf9 or SourceType.RpfOther => ModuleId.Rpf9,
        SourceType.Ttpf => ModuleId.Ttpf,
        SourceType.Texture or SourceType.Image => ModuleId.Images,
        SourceType.Zip => ModuleId.Zip,
        SourceType.Model => ModuleId.Models,
        SourceType.Audio => ModuleId.Audio,
        SourceType.Video => ModuleId.Video,
        SourceType.Structured => ModuleId.Structured,
        _ => null
    };
}
