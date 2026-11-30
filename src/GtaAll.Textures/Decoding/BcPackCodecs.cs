namespace GtaAll.Textures.Decoding;

/// <summary>
/// Décodeur de blocs BCPack (codec matériel de la Xbox Series). Aucune implémentation n'est livrée : les travaux publics
/// (sous-tool/bcpack-rs, SixNG) reposent sur des tables ajustées sur des données réelles et ne sont pas exacts bit à bit
/// (voir docs/TEXTURES-NON-DECODABLES.md). Cette interface est le point d'accroche : brancher un décodeur dans
/// <see cref="BcPackCodecs.Decoder"/> suffit pour que les blocs correspondants soient lus, sans toucher au reste du pipeline.
/// </summary>
public interface IBcPackDecoder
{
    /// <summary>Vrai si ce décodeur traite les blocs de ce codec (0x04 BC1, 0x0C BC3, 0x10 BC4, 0x14 BC5, 0x18 BC6H, 0x1C BC7).</summary>
    bool CanDecode(int codec);

    /// <summary>Décompresse un bloc BCPack en blocs BC standards (<paramref name="virtualLength"/> octets attendus). Null en cas d'échec.</summary>
    byte[]? Decode(int codec, ReadOnlySpan<byte> packed, long virtualLength);
}

/// <summary>Registre du décodeur BCPack (aucun par défaut : les blocs BCPack restent « non décodés »).</summary>
public static class BcPackCodecs
{
    /// <summary>Décodeur utilisé pour les blocs BCPack, ou null. À définir au démarrage, avant tout décodage.</summary>
    public static IBcPackDecoder? Decoder { get; set; }

    /// <summary>Codec BCPack connu (BC1, BC3, BC4, BC5, BC6H, BC7).</summary>
    public static bool IsBcPack(int flags) => flags is 0x04 or 0x0C or 0x10 or 0x14 or 0x18 or 0x1C;

    internal static bool CanDecode(int flags) => IsBcPack(flags) && Decoder?.CanDecode(flags) == true;
}
