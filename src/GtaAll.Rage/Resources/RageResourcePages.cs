namespace GtaAll.Rage.Resources;

/// <summary>Comment le découpage a été décidé : par la règle des pointeurs, ou imposé par l'appelant.</summary>
public enum RageSplitMode { Heuristic, Explicit }

/// <summary>
/// Rôle d'un flux décompressé dans la ressource.
/// <paramref name="ReachingPointers"/> : nombre de pointeurs <c>0x5…</c> alignés sur 4 octets qui visaient ce flux au moment de décider
/// de l'ajouter à la page système (0 pour le flux de base, pour les flux graphiques et en mode imposé).
/// </summary>
public sealed record RageStreamRole(int Index, int Length, RagePage Page, int ReachingPointers);

/// <summary>
/// Ressource RAGE lue en deux pages : la page système (flux de base + flux système supplémentaires, concaténés dans l'ordre)
/// puis la page graphique (flux restants). Voir <see cref="RageResourceSplitter.SpecificationStatus"/> : rien ici n'est confirmé par le jeu.
/// </summary>
public sealed class RageResourcePages
{
    private readonly byte[] _system;
    private readonly byte[] _graphics;

    internal RageResourcePages(byte[] system, byte[] graphics, IReadOnlyList<RageStreamRole> streams,
        int? pageMapOffset, RageSplitMode mode, IReadOnlyList<string> notes)
    {
        _system = system;
        _graphics = graphics;
        Streams = streams;
        PageMapOffset = pageMapOffset;
        Mode = mode;
        Notes = notes;
    }

    // Les propriétés ne s'appellent pas « System » : elles masqueraient l'espace de noms System dans cette classe.
    public ReadOnlyMemory<byte> SystemPage => _system;
    public ReadOnlyMemory<byte> GraphicsPage => _graphics;

    public IReadOnlyList<RageStreamRole> Streams { get; }
    public int SystemStreamCount => Streams.Count(stream => stream.Page == RagePage.System);
    public int GraphicsStreamCount => Streams.Count - SystemStreamCount;

    /// <summary>Offset, dans la page système, de la carte de pages visée par le pointeur u64 à +0x08 ; null s'il est absent ou invalide (voir <see cref="Notes"/>).</summary>
    public int? PageMapOffset { get; }

    public RageSplitMode Mode { get; }

    /// <summary>Incohérences relevées (pointeurs hors page, en-tête trop court…) : elles n'empêchent pas la lecture mais demandent une confirmation sur échantillon réel.</summary>
    public IReadOnlyList<string> Notes { get; }

    public ReadOnlyMemory<byte> Page(RagePage page) => page == RagePage.System ? _system : _graphics;

    /// <summary>Lit <paramref name="length"/> octets à l'adresse du pointeur ; faux si la plage sort de la page.</summary>
    public bool TryRead(RagePointer pointer, int length, out ReadOnlyMemory<byte> data)
    {
        var page = Page(pointer.Page);
        if (length < 0 || pointer.Offset < 0 || (long)pointer.Offset + length > page.Length)
        {
            data = default;
            return false;
        }
        data = page.Slice(pointer.Offset, length);
        return true;
    }

    public bool TryRead(ulong rawPointer, int length, out ReadOnlyMemory<byte> data)
    {
        if (RagePointer.TryParse(rawPointer, out var pointer)) return TryRead(pointer, length, out data);
        data = default;
        return false;
    }
}
