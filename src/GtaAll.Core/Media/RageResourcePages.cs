namespace GtaAll.Core.Media;

/// <summary>RAGE resource pages reconstructed from the resource's ordered zlib streams.</summary>
public sealed class RageResourcePages
{
    public RageResourcePages(byte[] systemPage, byte[] graphicsPage)
    {
        SystemPage = systemPage;
        GraphicsPage = graphicsPage;
    }

    public ReadOnlyMemory<byte> SystemPage { get; }
    public ReadOnlyMemory<byte> GraphicsPage { get; }
}

/// <summary>Provides reconstructed pages for a resource whose archive container understands RAGE paging.</summary>
public interface IRageResourcePageSource
{
    RageResourcePages ReadPages(CancellationToken ct);
    void ReleasePages();
}
