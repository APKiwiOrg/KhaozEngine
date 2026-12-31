using System;
using System.Diagnostics.CodeAnalysis;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

internal sealed unsafe partial class TileNativeWorld
{
    private volatile TileVersion? _shown;
    private bool _failAfterPublish;

    /// <summary>The version visible to readers, sampled as one reference. A hold on it is taken on the document's thread.</summary>
    internal TileVersion? Shown => _shown;

    /// <summary>Shows the current world with the catalog selection of the previously shown version.</summary>
    internal TileVersion Publish()
    {
        _document.ThrowIfStepRuns();
        var shown = Shown;
        ResetClosedOwner();
        if (Newest is { } newest && newest.Binding != (shown?.Binding ?? 0)) Abandon();

        // When the native document had to go, its shown catalog still describes this request.
        if (Newest is null && shown?.Catalogs is { } image)
        {
            var selection = shown.CatalogSelection;
            return Show(HandOver(_writer ??= new TileNativeWriter(), null, image, true, selection.Catalogs, selection.Stamp));
        }
        return Show(AskCurrent(null));
    }

    /// <summary>Shows the current world with the supplied catalogs.</summary>
    internal TileVersion Publish(TileWorldCatalogs catalogs)
    {
        _document.ThrowIfStepRuns();
        PrepareCatalogSelection(catalogs);
        return Show(AskCurrent(catalogs));
    }

    /// <summary>Shows what a completed step asked for. A failure keeps the step and leaves more for the next hand-over.</summary>
    internal void ShowCompletedStep(TileWorldCatalogs catalogs)
    {
        try { Publish(catalogs); }
        catch (Exception error) when (error is OutOfMemoryException or InvalidOperationException or TileWorldException) { }
    }

    /// <summary>Shows the current world and gives the renderer its own lease, or returns false for a null catalog entry. Bakes may run beside it, no write.</summary>
    internal bool TryPublishForRenderer(TileWorldCatalogs catalogs, [NotNullWhen(true)] out TileRendererLease? lease)
    {
        lock (_asking)
        {
            _document.ThrowIfStepRuns();
            PrepareCatalogSelection(catalogs);
            if (!TryAskCurrent(catalogs, out var version))
            {
                lease = null;
                return false;
            }
            lease = Show(version).LeaseForRenderer();
            return true;
        }
    }

    private void PrepareCatalogSelection(TileWorldCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ResetClosedOwner();
        var shown = Shown;
        if (shown is not null && Newest is { } newest && newest.Binding != shown.Binding)
        {
            long sampled = TileCatalogWrites.Count;
            if (EqualCatalogs(shown, catalogs, sampled))
            {
                Abandon();
                if (Newest == shown)
                    shown.RememberCatalogSelection(catalogs, sampled);
            }
        }
    }

    private TileVersion Show(TileVersion version)
    {
        if (version == Shown) return version;
        var writer = _writer!;
        using var hold = version.Hold();
        ulong lease = hold.ProductLease(out _);
        khaoz_tiles_refusal refusal = default;
        var end = NativeEnd.Unknown;
        try
        {
            int status = khaoz_tiles_publish_version(writer.Token, lease, &refusal);
            if (status != (int)KHAOZ_OK || !EmptyRefusal(refusal))
            {
                var result = refusal;
                refusal = default;
                ThrowNativeFailure((khaoz_status_code)status, result, ref end);
            }
            if (_failAfterPublish)
            {
                _failAfterPublish = false;
                throw new InvalidOperationException("The outcome of the tile publication is unknown.");
            }
            AdoptShown(version);
            end = NativeEnd.Accepted;
            return version;
        }
        finally
        {
            GC.KeepAlive(writer);
            if (refusal.detail != 0) khaoz_tiles_release_refusal(refusal.detail);
            if (end == NativeEnd.Stale) Abandon();
            else if (end == NativeEnd.Unknown) ReconcilePublication(version);
        }
    }

    private void AdoptShown(TileVersion version)
    {
        var previous = Shown;
        if (previous == version) return;
        _shown = version;
        _document.Forget(version.At);
        previous?.Retire();
    }

    /// <summary>Drops hidden versions and resumes from the confirmed shown version.</summary>
    internal void Abandon() => ReconcilePublication(null);

    internal void AbandonAfter(ulong at)
    {
        if (Newest?.At > at) Abandon();
    }

    private void ReconcilePublication(TileVersion? candidate)
    {
        if (_writer is not { } writer) return;
        bool reconciled = false;
        try
        {
            khaoz_tiles_publication_info info;
            if (khaoz_tiles_abandon_versions(writer.Token, &info) != (int)KHAOZ_OK) return;
            if (candidate is not null && Identifies(info, candidate)) AdoptShown(candidate);
            else if (!Identifies(info, Shown)) return;

            var newest = Newest;
            Newest = Shown;
            if (newest != Newest) newest?.Retire();
            reconciled = true;
        }
        finally
        {
            GC.KeepAlive(writer);
            if (!reconciled) End();
        }
    }

    private static bool Identifies(in khaoz_tiles_publication_info info, TileVersion? version) =>
        info.lineage == (version?.Lineage ?? 0) && info.generation == (version?.Generation ?? 0) &&
        info.binding == (version?.Binding ?? 0);

    internal void FailAfterPublishForTests() => _failAfterPublish = true;
}
