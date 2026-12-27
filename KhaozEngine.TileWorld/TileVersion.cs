using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>One native version and the world time and catalog image it holds.</summary>
internal sealed class TileVersion(ulong at)
{
    private readonly TileStoreHandle? _handle;
    private readonly TileSharedLease? _lease;
    private khaoz_tiles_publication_info _info;

    internal TileVersion(ulong at, TileCatalogImage? catalogs, TileWorldCatalogs? catalogsOf, long catalogsAt) : this(at)
    {
        _handle = TileStoreHandle.ReserveLease();
        _lease = new(_handle);
        (Catalogs, CatalogsOf, CatalogsAt) = (catalogs, catalogsOf, catalogsAt);
    }

    internal ulong At { get; } = at;
    internal ulong Lineage => _info.lineage;
    internal ulong Generation => _info.generation;
    internal ulong Binding => _info.binding;
    internal bool IsClosed => _handle?.IsClosed == true;
    internal TileCatalogImage? Catalogs { get; }
    internal TileWorldCatalogs? CatalogsOf { get; set; }
    internal long CatalogsAt { get; set; }

    internal void ReceiveLease(ulong token) => _handle!.ReceiveLease(token);

    internal void SetPublication(in khaoz_tiles_publication_info info) => _info = info;

    internal void Retire() => _lease?.Retire();

    /// <summary>Takes an independent hold of this version for native reads.</summary>
    internal TileVersionHold Hold() => _lease is not null && _lease.TryBorrow(out var borrow)
        ? new(this, borrow, TileNativeWriter.ContextOf(_info))
        : throw new ObjectDisposedException(nameof(TileVersion));

    internal TileRendererLease LeaseForRenderer() => _lease is not null && _lease.TryBorrow(out var borrow)
        ? TileRendererLease.Take(borrow, _info)
        : throw new ObjectDisposedException(nameof(TileVersion));
}

/// <summary>A stack-only hold that keeps a version readable after its owner retires it.</summary>
internal readonly ref struct TileVersionHold(TileVersion version, TileBorrow borrow, khaoz_tiles_read_context context)
{
    internal TileVersion Version => borrow.Active ? version : throw new ObjectDisposedException(nameof(TileVersionHold));

    internal ulong ProductLease(out khaoz_tiles_read_context readContext)
    {
        _ = Version;
        readContext = context;
        return borrow.Token;
    }

    public void Dispose() => borrow.Release();
}
