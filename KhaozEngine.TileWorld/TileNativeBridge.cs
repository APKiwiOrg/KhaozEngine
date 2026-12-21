using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

internal sealed unsafe class TileNativeBridge : IDisposable
{
    private readonly record struct Pending(TileLiveImage Image, TileJournalBatch Batch, TileCommit Commit,
        ulong Revision, TilePublication? Previous);

    private readonly TileStoreHandle _document;
    private readonly TileResidencyJournal _journal;
    private readonly ulong _writerToken;
    private volatile TilePublication? _published;
    private Pending? _pending;
    private bool _failCapture;

    internal TilePublication? Published => _published;
    internal bool HasPending => _pending.HasValue;
    internal khaoz_tiles_publication_info PendingForTests => _pending?.Commit.Info ?? default;
    internal void FailNextCaptureForTests() => _failCapture = true;

    internal TileNativeBridge(TileResidencyJournal journal)
    {
        _journal = journal;
        var desc = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong token;
        TileNativeRefusal.ThrowIfFailed(khaoz_worldstore_create_document(&desc, &token), default);
        _document = TileStoreHandle.AdoptDocument(token);
        _writerToken = token;
    }

    internal TilePublication Publish(in TileLiveImage image, in TileJournalBatch batch, ulong expectedBase)
    {
        if (HasPending) throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        ulong revision = _journal.Revision;
        var previous = _published;
        var input = batch with { Previous = previous?.Commit ?? default };
        var commit = TilePatchWriter.Apply(_writerToken, image, input, expectedBase);
        // The native head has advanced. Keep the receipt even if adopting the handle runs out of memory.
        _published = null;
        _pending = new(image, batch, commit, revision, previous);
        return CapturePending();
    }

    internal TilePublication CapturePending()
    {
        var pending = _pending ?? throw new InvalidOperationException();
        var info = pending.Commit.Info;
        if (info.lineage == 0 || info.lineage == _writerToken ||
            (pending.Previous is { } previous && info.lineage != previous.Commit.Info.lineage))
            throw new TileAdmissionException(KHAOZ_TILES_WRONG_LINEAGE);
        var document = _failCapture ? 0UL : _writerToken;
        _failCapture = false;
        khaoz_worldstore_lease_info lease;
        int status = khaoz_worldstore_lease_current(document, &lease);
        GC.KeepAlive(_document);
        TileNativeRefusal.ThrowIfFailed(status, default);
        var owner = TileStoreHandle.AdoptLease(lease.lease);
        TilePublication publication;
        TileResidencyJournal.Adoption adoption;
        try
        {
            if (lease.generation != info.generation)
                throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
            publication = new(pending.Image, pending.Commit, pending.Revision, owner);
            // A failure here must leave the commit pending, so the journal prepares before anything is swapped.
            adoption = _journal.Prepare(pending.Image, pending.Commit.Included.AsSpan());
        }
        catch
        {
            owner.Dispose();
            throw;
        }
        _published = publication;
        _pending = null;
        _journal.Install(adoption);
        pending.Previous?.Retire();
        return publication;
    }

    public void Dispose()
    {
        var current = _published ?? _pending?.Previous;
        _published = null;
        _pending = null;
        current?.Retire();
        _document.Dispose();
    }
}

internal sealed class TilePublication(TileLiveImage image, TileCommit commit, ulong revision, TileStoreHandle lease)
{
    internal TileLiveImage Image { get; } = image;
    internal TileCommit Commit { get; } = commit;
    private readonly TileBorrowSlot _readers = new();

    internal void Retire() => lease.Dispose();

    internal bool Matches(TileWorldDocument doc, TileWorldCatalogs? catalogs, in TileReadScope scope) =>
        Image.CoversRequest(scope) && (!scope.AllResidents || doc.TileTracking!.Revision == revision) &&
        Image.Matches(doc, catalogs, scope);

    internal bool TryBorrow(scoped in TileReadScope scope, out TileNativeRead read)
    {
        var slot = _readers.Acquire(out long stamp);
        bool retained = false;
        try
        {
            lease.DangerousAddRef(ref retained);
            read = new(this, scope, lease, slot, stamp);
            return true;
        }
        catch (ObjectDisposedException)
        {
            read = default;
            return false;
        }
        finally
        {
            if (!retained) slot.TryRelease(stamp);
        }
    }
}
