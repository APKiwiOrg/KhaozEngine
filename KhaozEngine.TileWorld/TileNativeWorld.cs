using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

/// <summary>Owns the native counterpart of a mutable tile document.</summary>
internal sealed unsafe class TileNativeWorld
{
    private readonly TileWorldDocument _document;
    private readonly TileRowWriter _rows = new();
    private TileNativeWriter? _writer;
    private TileVersion? Newest { get; set; }
    private bool _failNextHandover, _failAfterPrepare;

    private TileNativeWorld(TileWorldDocument document) => _document = document;

    internal static TileNativeWorld Of(TileWorldDocument document) => document.Native ??= new(document);

    internal TileVersion? Shown => null;

    /// <summary>Gets a hidden version of the current document for a question on the writing thread.</summary>
    internal TileVersion Ask(TileWorldCatalogs? catalogs = null)
    {
        var writer = _writer ??= new TileNativeWriter();
        var previous = Newest;
        long sampled = TileCatalogWrites.Count;
        bool replace = catalogs is not null && !EqualCatalogs(previous, catalogs, sampled);
        if (previous is not null && previous.At == _document.Now && !replace)
        {
            if (catalogs is not null)
            {
                previous.CatalogsOf = catalogs;
                previous.CatalogsAt = sampled;
            }
            return previous;
        }

        var image = replace ? CaptureCatalogs(catalogs!) : previous?.Catalogs;
        return HandOver(writer, previous, image, replace, catalogs ?? previous?.CatalogsOf,
            catalogs is null ? previous?.CatalogsAt ?? 0 : sampled);
    }

    private static bool EqualCatalogs(TileVersion? version, TileWorldCatalogs selection, long sampled)
    {
        if (version?.Catalogs is not { } image) return false;
        return (version.CatalogsOf == selection && version.CatalogsAt == sampled) || image.MatchesValues(selection);
    }

    private static TileCatalogImage CaptureCatalogs(TileWorldCatalogs catalogs) => new(catalogs,
        TileCatalogRows.Stage(catalogs) ?? throw new InvalidOperationException("The catalog entries cannot be staged."));

    private TileVersion HandOver(TileNativeWriter writer, TileVersion? previous, TileCatalogImage? image,
        bool replaceCatalog, TileWorldCatalogs? catalogsOf, long catalogsAt)
    {
        var handover = _document.Collect(previous, Shown, _rows);
        var input = new TileHandoverInput(_document, handover, Shown, replaceCatalog ? image : null);
        var version = new TileVersion(handover.At, image, catalogsOf, catalogsAt);
        khaoz_tiles_publication_info info = default;
        khaoz_worldstore_lease_info lease = default;
        khaoz_tiles_refusal refusal = default;
        bool invoked = false;
        bool knownEnd = false;
        bool installed = false;
        try
        {
            int status;
            if (_failNextHandover)
            {
                _failNextHandover = false;
                status = (int)KHAOZ_ERROR_OUT_OF_MEMORY;
            }
            else status = input.Prepare(writer.Token, &info, &lease, &refusal, ref invoked);

            if ((status != (int)KHAOZ_OK || refusal.present != 0) && lease.lease == 0)
            {
                knownEnd = true;
                var result = refusal;
                refusal = default;
                if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY && result.detail == 0) throw new OutOfMemoryException();
                TileNativeRefusal.ThrowIfFailed(status, result);
            }
            if (_failAfterPrepare)
            {
                _failAfterPrepare = false;
                throw new InvalidOperationException("The outcome of the tile handover is unknown.");
            }
            if (status != (int)KHAOZ_OK || refusal.present != 0 || refusal.detail != 0 || lease.lease == 0 ||
                info.generation == 0 || info.generation != lease.generation || info.lineage == 0 ||
                (previous is not null && info.lineage != previous.Lineage) || (image is null) != (info.binding == 0))
                throw new InvalidOperationException("Native tiles returned an inconsistent version.");

            version.ReceiveLease(lease.lease);
            version.SetPublication(info);
            Newest = version;
            installed = true;
            if (previous != Shown) previous?.Retire();
            return version;
        }
        finally
        {
            GC.KeepAlive(handover);
            GC.KeepAlive(writer);
            if (invoked) HandoversForTests = (HandoversForTests.Count + 1, handover.Loaded.Count + handover.Departed.Count);
            if (!installed)
            {
                version.ReceiveLease(lease.lease);
                version.Retire();
                if (refusal.detail != 0) khaoz_tiles_release_refusal(refusal.detail);
                if (invoked && !knownEnd) End();
            }
        }
    }

    /// <summary>Closes the native document while letting existing holds finish their reads.</summary>
    internal void End()
    {
        var version = Newest;
        Newest = null;
        version?.Retire();
        var writer = _writer;
        _writer = null;
        writer?.Dispose();
    }

    internal (long Count, int Regions) HandoversForTests { get; private set; }
    internal void FailNextHandoverForTests() => _failNextHandover = true;
    internal void FailAfterPrepareForTests() => _failAfterPrepare = true;
}
