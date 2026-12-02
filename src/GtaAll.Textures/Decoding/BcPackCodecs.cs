using GtaAll.Textures.Decoding.BcPack;

namespace GtaAll.Textures.Decoding;

/// <summary>
/// Décodeur de blocs BCPack (codec matériel de la Xbox Series). Un décodeur livré par défaut (<see cref="BcPackBc1Decoder"/>) traite le seul
/// codec BC1 (0x04), d'après bcpack-rs ; son rendu est APPROCHÉ (tables ajustées, voir docs/TEXTURES-NON-DECODABLES.md). Aucun décodeur public
/// n'existe pour BC3/BC4/BC5/BC6H/BC7 : ces blocs restent « non décodés ». Brancher un autre décodeur dans <see cref="BcPackCodecs.Decoder"/>
/// suffit pour que les blocs correspondants soient lus, sans toucher au reste du pipeline.
/// </summary>
public interface IBcPackDecoder
{
    /// <summary>Vrai si ce décodeur traite les blocs de ce codec (0x04 BC1, 0x0C BC3, 0x10 BC4, 0x14 BC5, 0x18 BC6H, 0x1C BC7).</summary>
    bool CanDecode(int codec);

    /// <summary>Décompresse un bloc BCPack en blocs BC standards (<paramref name="virtualLength"/> octets attendus). Null en cas d'échec.</summary>
    byte[]? Decode(int codec, ReadOnlySpan<byte> packed, long virtualLength);

    /// <summary>Vrai si le résultat de ce codec n'est pas exact bit à bit (à signaler à l'utilisateur). Par défaut : oui, par prudence.</summary>
    bool IsApproximate(int codec) => true;
}

/// <summary>Décodeur BCPack BC1 intégré (codec 0x04). Rendu approché ; refuse (null) tout flux douteux plutôt que de produire une image fausse.</summary>
public sealed class BcPackBc1Decoder : IBcPackDecoder
{
    /// <summary>Tables utilisées (intégrées par défaut ; remplaçables par des fichiers JSON de bcpack-rs plus récents).</summary>
    public BcPackBc1Tables Tables { get; set; } = BcPackBc1Tables.BuiltIn;

    public bool CanDecode(int codec) => codec == 0x04;

    public bool IsApproximate(int codec) => true;

    public byte[]? Decode(int codec, ReadOnlySpan<byte> packed, long virtualLength)
    {
        if (codec != 0x04 || virtualLength <= 0 || virtualLength % 8 != 0 || virtualLength / 8 > (1 << 20)) return null;
        return TryDecodeBc1(packed, (int)(virtualLength / 8), Tables, out var data) ? data : null;
    }

    /// <summary>Décode un flux BC1 sans lever d'exception : faux (et <paramref name="data"/> nul) si le flux est refusé.</summary>
    public static bool TryDecodeBc1(ReadOnlySpan<byte> chunk, int blocks, out byte[]? data) => TryDecodeBc1(chunk, blocks, BcPackBc1Tables.BuiltIn, out data);

    /// <summary>Comme <see cref="TryDecodeBc1(ReadOnlySpan{byte}, int, out byte[])"/> avec un jeu de tables explicite.</summary>
    public static bool TryDecodeBc1(ReadOnlySpan<byte> chunk, int blocks, BcPackBc1Tables tables, out byte[]? data)
    {
        try { data = BcPackBc1.Decode(chunk, blocks, tables); return true; }
        catch (BcPackException) { data = null; return false; }
    }
}

/// <summary>Registre du décodeur BCPack (BC1 intégré par défaut ; les autres codecs restent « non décodés »).</summary>
public static class BcPackCodecs
{
    /// <summary>Décodeur utilisé pour les blocs BCPack, ou null. Par défaut : <see cref="BcPackBc1Decoder"/>.</summary>
    public static IBcPackDecoder? Decoder { get; set; } = CreateDefaultDecoder();

    /// <summary>Message sur les tables BC1 chargées au démarrage depuis GTAALL_BCPACK_TABLES_DIR (null si la variable n'est pas définie ; sinon « chargées » ou la raison de l'échec).</summary>
    public static string? TablesNote { get; private set; }

    private static IBcPackDecoder CreateDefaultDecoder()
    {
        var dec = new BcPackBc1Decoder();
        var dir = Environment.GetEnvironmentVariable("GTAALL_BCPACK_TABLES_DIR");
        if (!string.IsNullOrWhiteSpace(dir))
        {
            try { dec.Tables = BcPackBc1Tables.FromDirectory(dir); TablesNote = $"tables BCPack BC1 chargées depuis {dir} ({dec.Tables.FittedCount}/256 emplacements de fenêtre connus)"; }
            catch (Exception ex) when (ex is BcPackException or IOException or UnauthorizedAccessException)
            { TablesNote = $"GTAALL_BCPACK_TABLES_DIR ignoré, tables intégrées utilisées : {ex.Message}"; }
        }
        return dec;
    }

    /// <summary>Codec BCPack connu (BC1, BC3, BC4, BC5, BC6H, BC7).</summary>
    public static bool IsBcPack(int flags) => flags is 0x04 or 0x0C or 0x10 or 0x14 or 0x18 or 0x1C;

    internal static bool CanDecode(int flags) => IsBcPack(flags) && Decoder?.CanDecode(flags) == true;

    /// <summary>Vrai si ce codec est décodé de façon approchée par le décodeur courant.</summary>
    public static bool IsApproximate(int flags) => CanDecode(flags) && Decoder!.IsApproximate(flags);
}
