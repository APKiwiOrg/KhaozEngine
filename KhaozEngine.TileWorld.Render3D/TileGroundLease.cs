namespace KhaozEngine.TileWorld;

/// <summary>Takes the renderer's share of a document's world, on the thread that owns the document.</summary>
internal static class TileGroundLease
{
    internal static TileRendererLease Take(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        TileNativeWorld native = TileNativeWorld.Of(document);
        // Publish wherever a step allows it: without a shown version a failed step hands the whole world over again,
        // and the document keeps every unloaded region on record.
        if (document.Step is null && native.TryPublishForRenderer(catalogs, out TileRendererLease? lease)) return lease;
        // One expression, since the next Ask retires a hidden version. It also throws for a null catalog entry.
        return native.Ask(catalogs).LeaseForRenderer();
    }
}
