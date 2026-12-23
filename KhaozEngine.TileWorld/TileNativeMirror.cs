using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>Owns the native copy of one document. Disposing it leaves the published copy to the borrows that still hold it.</summary>
internal sealed class TileNativeMirror(TileWorldDocument document) : IDisposable
{
    private readonly object _writer = new();
    private volatile TileNativeBridge? _bridge;
    private bool _disposed, _failInitialCapture;

    internal TileMirrorGates Gates { get; } = new();

    internal static TileNativeRead Read(TileWorldDocument doc, TileWorldCatalogs? catalogs, scoped in TileReadScope scope)
    {
        if (!scope.IsValid) throw new ArgumentException("Inconsistent tile read scope.", nameof(scope));
        var mirror = doc.NativeMirror ?? throw new InvalidOperationException("Nothing owns a native copy of this document.");
        var bridge = mirror._bridge;
        while (bridge?.Published is { } candidate && candidate.Matches(doc, catalogs, scope))
        {
            mirror.Gates.BeforeBorrow();
            bool retained = candidate.TryBorrow(scope, out var read);
            // Another borrow can keep a retired SafeHandle open across the swap.
            if (candidate == bridge.Published)
                return retained ? read : throw new ObjectDisposedException(nameof(TilePublication));
            read.Dispose();
        }
        return mirror.Refresh(catalogs, scope);
    }

    private TileNativeRead Refresh(TileWorldCatalogs? catalogs, scoped in TileReadScope scope)
    {
        Gates.BeforeWriter();
        lock (_writer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var bridge = _bridge;
            var current = bridge is { HasPending: true } ? bridge.CapturePending() : bridge?.Published;
            if (current is null || !current.Matches(document, catalogs, scope))
            {
                var image = TileLiveImage.Capture(document, catalogs, scope);
                var journal = document.StartTileTracking(image.Index);
                if (image.Issue != TileLiveIssue.None) return new(image.Issue);
                var batch = journal.CaptureImage(image);
                if (bridge is null)
                {
                    bridge = new(journal);
                    if (_failInitialCapture) bridge.FailNextCaptureForTests();
                    _bridge = bridge;
                }
                Gates.BeforePublish();
                current = bridge.Publish(image, batch, current?.Commit.Info.generation ?? 0);
            }
            return current.TryBorrow(scope, out var read) ? read : throw new ObjectDisposedException(nameof(TilePublication));
        }
    }

    internal ulong WriterForTests => _bridge?.WriterForTests ?? 0;
    internal khaoz_tiles_publication_info PendingForTests => _bridge?.PendingForTests ?? default;
    internal void FailNextCaptureForTests()
    {
        if (_bridge is { } bridge) bridge.FailNextCaptureForTests();
        else _failInitialCapture = true;
    }

    public void Dispose()
    {
        lock (_writer)
        {
            _disposed = true;
            document.EndNativeMirror(this);
            _bridge?.Dispose();
            _bridge = null;
        }
    }
}
