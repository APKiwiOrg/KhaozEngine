using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

internal sealed class TileNativeMirror : IDisposable
{
    private readonly object _writer = new();
    private volatile TileNativeBridge? _bridge;
    private bool _disposed, _failInitialCapture;
    private Handoff? _beforeBorrow, _beforePublish;
    private TaskCompletionSource? _beforeWriter;

    internal static TileNativeRead Read(TileWorldDocument doc, TileWorldCatalogs? catalogs, scoped in TileReadScope scope)
    {
        if (!scope.IsValid) throw new ArgumentException("Inconsistent tile read scope.", nameof(scope));
        var mirror = doc.NativeMirror;
        var bridge = mirror._bridge;
        while (bridge?.Published is { } candidate && candidate.Matches(doc, catalogs, scope))
        {
            if (mirror._beforeBorrow is not null)
                Interlocked.Exchange(ref mirror._beforeBorrow, null)?.Pause();
            bool retained = candidate.TryBorrow(scope, out var read);
            // Another borrow can keep a retired SafeHandle open across the swap.
            if (candidate == bridge.Published)
                return retained ? read : throw new ObjectDisposedException(nameof(TilePublication));
            read.Dispose();
        }
        return mirror.Refresh(doc, catalogs, scope);
    }

    private TileNativeRead Refresh(TileWorldDocument doc, TileWorldCatalogs? catalogs, scoped in TileReadScope scope)
    {
        Interlocked.Exchange(ref _beforeWriter, null)?.SetResult();
        lock (_writer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var bridge = _bridge;
            var current = bridge is { HasPending: true } ? bridge.CapturePending() : bridge?.Published;
            if (current is null || !current.Matches(doc, catalogs, scope))
            {
                var image = TileLiveImage.Capture(doc, catalogs, scope);
                var journal = doc.StartTileTracking(image.Index);
                if (image.Issue != TileLiveIssue.None) return new(image.Issue);
                var batch = journal.CaptureImage(image);
                if (bridge is null)
                {
                    bridge = new(journal);
                    if (_failInitialCapture) bridge.FailNextCaptureForTests();
                    _bridge = bridge;
                }
                Interlocked.Exchange(ref _beforePublish, null)?.Pause();
                current = bridge.Publish(image, batch, current?.Commit.Info.generation ?? 0);
            }
            return current.TryBorrow(scope, out var read) ? read : throw new ObjectDisposedException(nameof(TilePublication));
        }
    }

    internal khaoz_tiles_publication_info PendingForTests => _bridge?.PendingForTests ?? default;
    internal void FailNextCaptureForTests()
    {
        if (_bridge is { } bridge) bridge.FailNextCaptureForTests();
        else _failInitialCapture = true;
    }

    private sealed class Handoff(ManualResetEventSlim release)
    {
        internal readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Pause()
        {
            Reached.SetResult();
            release.Wait();
        }
    }

    internal Task ObserveNextWriterForTests() =>
        (_beforeWriter = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    internal Task HoldNextWriterForTests(ManualResetEventSlim release) =>
        (_beforePublish = new(release)).Reached.Task;

    internal Task HoldNextBorrowForTests(ManualResetEventSlim release) =>
        (_beforeBorrow = new(release)).Reached.Task;

    public void Dispose()
    {
        lock (_writer)
        {
            _disposed = true;
            _bridge?.Dispose();
            _bridge = null;
        }
    }
}
