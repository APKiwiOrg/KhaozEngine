using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

internal sealed class TileNativeBridge : IDisposable
{
    private readonly record struct Pending(TileLiveImage Image, TileJournalBatch Batch, TileCommit Commit,
        ulong Revision, TilePublication? Previous);

    private readonly TileNativeWriter _writer = new();
    private readonly TileResidencyJournal _journal;
    private readonly TileMirrorGates _gates;
    private volatile TilePublication? _published;
    private Pending? _pending;
    private bool _failCapture;

    internal TilePublication? Published => _published;
    internal bool HasPending => _pending.HasValue;
    internal ulong WriterForTests => _writer.Token;
    internal khaoz_tiles_publication_info PendingForTests => _pending?.Commit.Info ?? default;
    internal void FailNextCaptureForTests() => _failCapture = true;

    internal TileNativeBridge(TileResidencyJournal journal, TileMirrorGates gates) => (_journal, _gates) = (journal, gates);

    /// <summary>Publishes an image and adopts it. What it still shares with the publication before stays as it is there.</summary>
    internal TilePublication Publish(in TileLiveImage image, in TileJournalBatch batch, ulong expectedBase)
    {
        if (HasPending) throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
        ulong revision = _journal.Revision;
        var previous = _published;
        var input = batch with { Previous = previous?.Commit ?? default };
        var basis = _gates.CopiesEverything ? null : previous?.Image;
        var commit = TilePatchWriter.Apply(_writer.Token, image, input, expectedBase, basis, _gates);
        // The native head has advanced. Keep the receipt even if adopting the handle runs out of memory.
        _published = null;
        _pending = new(image, batch, commit, revision, previous);
        return CapturePending();
    }

    internal TilePublication CapturePending()
    {
        var pending = _pending ?? throw new InvalidOperationException();
        var owner = _writer.Capture(pending.Commit.Info, pending.Previous?.Commit.Info.lineage ?? 0, ref _failCapture);
        TilePublication publication;
        TileResidencyJournal.Adoption adoption;
        try
        {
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
        _writer.Dispose();
    }
}

internal sealed class TilePublication(TileLiveImage image, TileCommit commit, ulong revision, TileStoreHandle lease)
{
    internal TileLiveImage Image { get; } = image;
    internal TileCommit Commit { get; } = commit;
    private readonly TileSharedLease _lease = new(lease);

    internal void Retire() => _lease.Retire();

    internal bool Matches(TileWorldDocument doc, TileWorldCatalogs? catalogs, in TileReadScope scope) =>
        Image.CoversRequest(scope) && (!scope.AllResidents || doc.TileTracking!.Revision == revision) &&
        Image.Matches(doc, catalogs, scope);

    internal bool TryBorrow(scoped in TileReadScope scope, out TileNativeRead read)
    {
        bool retained = _lease.TryBorrow(out var borrow);
        read = retained ? new(this, scope, borrow) : default;
        return retained;
    }
}
