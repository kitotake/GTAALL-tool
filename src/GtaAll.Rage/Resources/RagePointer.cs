namespace GtaAll.Rage.Resources;

/// <summary>Page d'une ressource RAGE désignée par un pointeur : <c>0x5…</c> = page système, <c>0x6…</c> = page graphique.</summary>
public enum RagePage { System, Graphics }

/// <summary>
/// Pointeur interne d'une ressource RAGE : valeur 64 bits little-endian dont seuls les 32 bits bas servent ; le quartet haut
/// (<c>0x5</c> ou <c>0x6</c>) désigne la page, les 28 bits restants l'offset dans cette page.
/// Disposition tirée d'une description tierce (<c>GTA6-Asset-Info/formats/07-models.md</c>), <b>non confirmée par le code du jeu</b> :
/// à reconfirmer sur échantillon réel avant de s'y fier.
/// </summary>
public readonly record struct RagePointer(RagePage Page, int Offset)
{
    public const uint SystemSpace = 0x50000000;
    public const uint GraphicsSpace = 0x60000000;
    public const uint OffsetMask = 0x0FFFFFFF;

    /// <summary>Lit une valeur 64 bits comme pointeur ; faux hors de l'espace 0x5… ou 0x6… tenant sur 32 bits (0 inclus).</summary>
    public static bool TryParse(ulong raw, out RagePointer pointer)
    {
        pointer = default;
        if (raw > uint.MaxValue) return false;
        uint value = (uint)raw;
        RagePage page;
        switch (value >> 28)
        {
            case 0x5: page = RagePage.System; break;
            case 0x6: page = RagePage.Graphics; break;
            default: return false;
        }
        pointer = new RagePointer(page, (int)(value & OffsetMask));
        return true;
    }

    /// <summary>Vrai si <see cref="Offset"/> tient sur 28 bits (0 à <see cref="OffsetMask"/>) : seul cas où <see cref="ToRaw"/> redonne un vrai pointeur.</summary>
    public bool IsValid => Offset >= 0 && Offset <= OffsetMask;

    /// <summary>Valeur 32 bits du pointeur. Refuse un offset hors des 28 bits plutôt que de produire une valeur qui changerait de page ou n'en désignerait aucune.</summary>
    public ulong ToRaw()
    {
        if (!IsValid) throw new InvalidOperationException($"Offset {Offset} hors des 28 bits d'un pointeur RAGE (0 à 0x{OffsetMask:X}).");
        return (Page == RagePage.System ? SystemSpace : GraphicsSpace) | (uint)Offset;
    }

    public override string ToString() => IsValid ? $"0x{ToRaw():X8}" : $"{Page}:{Offset} (hors des 28 bits)";
}
