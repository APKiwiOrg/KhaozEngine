using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld;

/// <summary>Owns the native counterpart of a mutable tile document.</summary>
internal sealed unsafe partial class TileNativeWorld
{
    private readonly TileWorldDocument _document;
    private readonly Lock _asking = new();
    private readonly TileRowWriter _rows = new();
    private TileNativeWriter? _writer;
    private volatile TileVersion? _newest;
    private TileVersion? Newest { get => _newest; set => _newest = value; }
    private bool _failNextHandover;
    private PrepareFault _prepareFault;

    private enum PrepareFault { None, ThrowAfterSuccess, LoseReply }
    private enum NativeEnd { Unknown, Refused, Stale, Accepted }

    internal TileNativeWorld(TileWorldDocument document) => _document = document;

    internal static TileNativeWorld Of(TileWorldDocument document) => document.NativeCounterpart();

    /// <summary>Holds the document as it stands, inside a running step too. Other calls of this and the renderer's take may run beside it, no write and no save.</summary>
    internal TileVersionHold HoldCurrent(TileWorldCatalogs catalogs)
    {
        lock (_asking) return (_document.Step is null ? Publish(catalogs) : Ask(catalogs)).Hold();
    }

    /// <summary>Holds a hidden version of the current document for a save.</summary>
    internal TileVersionHold HoldForSave()
    {
        lock (_asking) return Ask().Hold();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TileQueryView AcquireQueries(TileWorldCatalogs? catalogs = null)
    {
        var version = Newest;
        if (version is not null && version.At == _document.Now &&
            (catalogs is null || version.CatalogSelection.Matches(catalogs, TileCatalogWrites.Count)) &&
            version.QueryView is { } view && view.TryRetain())
            return view;
        return AcquireCurrentQueries(catalogs);
    }

    private TileQueryView AcquireCurrentQueries(TileWorldCatalogs? catalogs)
    {
        lock (_asking)
        {
            var view = Ask(catalogs).OpenQueryView();
            if (!view.TryRetain())
                throw new ObjectDisposedException(nameof(TileQueryView));
            return view;
        }
    }

    /// <summary>Gets a hidden version of the current document for a question on the writing thread.</summary>
    internal TileVersion Ask(TileWorldCatalogs? catalogs = null)
    {
        ResetClosedOwner();
        return AskCurrent(catalogs);
    }

    private TileVersion AskCurrent(TileWorldCatalogs? catalogs) => TryAskCurrent(catalogs, out var version)
        ? version : throw new InvalidOperationException("The catalog entries cannot be staged.");

    private bool TryAskCurrent(TileWorldCatalogs? catalogs, [NotNullWhen(true)] out TileVersion? version)
    {
        var previous = Newest;
        long sampled = TileCatalogWrites.Count;
        bool replace = catalogs is not null && !EqualCatalogs(previous, catalogs, sampled);
        if (previous is not null && previous.At == _document.Now && !replace)
        {
            if (catalogs is not null)
                previous.RememberCatalogSelection(catalogs, sampled);
            version = previous;
            return true;
        }

        var image = previous?.Catalogs;
        if (replace)
        {
            var staged = TileCatalogRows.Stage(catalogs!);
            if (staged is null)
            {
                version = null;
                return false;
            }
            image = new(staged);
            // Decoding the private image advances the global catalog stamp.
            long checkedAt = TileCatalogWrites.Count;
            if (checkedAt != sampled && image.MatchesValues(catalogs!))
                sampled = checkedAt;
        }
        var selection = previous?.CatalogSelection;
        version = HandOver(_writer ??= new TileNativeWriter(), previous, image, replace, catalogs ?? selection?.Catalogs,
            catalogs is null ? selection?.Stamp ?? 0 : sampled);
        return true;
    }

    private static bool EqualCatalogs(TileVersion? version, TileWorldCatalogs selection, long sampled)
    {
        if (version?.Catalogs is not { } image) return false;
        return version.CatalogSelection.Matches(selection, sampled) || image.MatchesValues(selection);
    }

    private TileVersion HandOver(TileNativeWriter writer, TileVersion? previous, TileCatalogImage? image,
        bool replaceCatalog, TileWorldCatalogs? catalogsOf, long catalogsAt)
    {
        var handover = _document.Collect(previous, Shown, _rows);
        try { return Prepare(writer, handover, previous, image, replaceCatalog, catalogsOf, catalogsAt); }
        finally { handover.ReturnRows(); }
    }

    private TileVersion Prepare(TileNativeWriter writer, TileHandover handover, TileVersion? previous, TileCatalogImage? image,
        bool replaceCatalog, TileWorldCatalogs? catalogsOf, long catalogsAt)
    {
        var input = new TileHandoverInput(_document, handover, Shown, replaceCatalog ? image : null);
        var version = new TileVersion(handover.At, image, catalogsOf, catalogsAt);
        khaoz_tiles_publication_info info = default;
        khaoz_worldstore_lease_info lease = default;
        khaoz_tiles_refusal refusal = default;
        bool invoked = false;
        NativeEnd end = NativeEnd.Unknown;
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

            if (_prepareFault == PrepareFault.LoseReply && lease.lease != 0)
            {
                _prepareFault = PrepareFault.None;
                khaoz_worldstore_release_lease(lease.lease);
                lease = default;
                info = default;
                status = (int)KHAOZ_ERROR_INTERNAL;
            }
            if ((status != (int)KHAOZ_OK || !EmptyRefusal(refusal)) && lease.lease == 0)
            {
                var result = refusal;
                refusal = default;
                ThrowNativeFailure((khaoz_status_code)status, result, ref end);
            }
            if (_prepareFault == PrepareFault.ThrowAfterSuccess)
            {
                _prepareFault = PrepareFault.None;
                throw new InvalidOperationException("The outcome of the tile handover is unknown.");
            }
            if (status != (int)KHAOZ_OK || !EmptyRefusal(refusal) || lease.lease == 0 ||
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
                if (invoked && end != NativeEnd.Refused) Abandon();
            }
        }
    }

    private static void ThrowNativeFailure(khaoz_status_code status, in khaoz_tiles_refusal refusal, ref NativeEnd end)
    {
        if (EmptyRefusal(refusal))
        {
            end = status switch
            {
                KHAOZ_ERROR_INVALID_ARGUMENT or KHAOZ_ERROR_UNSUPPORTED or KHAOZ_ERROR_OUT_OF_MEMORY => NativeEnd.Refused,
                KHAOZ_ERROR_STALE_HANDLE => NativeEnd.Stale,
                _ => NativeEnd.Unknown,
            };
            if (status == KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        }

        try { TileNativeRefusal.ThrowIfFailed((int)status, refusal); }
        catch (TileAdmissionException error) when (HasRefusalEnvelope(refusal))
        {
            end = error.Reason == khaoz_tiles_admission_reason.KHAOZ_TILES_STALE_BASE ? NativeEnd.Stale : NativeEnd.Refused;
            throw;
        }
        catch (TileWorldException) when (HasRefusalEnvelope(refusal))
        {
            end = NativeEnd.Refused;
            throw;
        }
        throw new InvalidOperationException("Native tiles returned a malformed refusal.");
    }

    private static bool EmptyRefusal(in khaoz_tiles_refusal refusal) => refusal is
    {
        present: 0, family: 0, has_reason: 0, reserved: 0, reason: 0, scalar_presence: 0,
        rx: 0, rz: 0, plane: 0, reserved2: 0, object_id: 0, detail: 0,
    };

    private static bool HasRefusalEnvelope(in khaoz_tiles_refusal refusal) => refusal is { reserved: 0, reserved2: 0 } &&
        (refusal.scalar_presence & ~(ulong)(khaoz_tiles_scalar_presence.KHAOZ_TILES_HAS_REGION |
            khaoz_tiles_scalar_presence.KHAOZ_TILES_HAS_PLANE | khaoz_tiles_scalar_presence.KHAOZ_TILES_HAS_OBJECT_ID)) == 0;

    private void ResetClosedOwner()
    {
        if (_writer?.IsClosed == true || Newest?.IsClosed == true || Shown?.IsClosed == true) End();
    }

    /// <summary>Closes the native document while letting existing holds finish their reads.</summary>
    internal void End()
    {
        var newest = Newest;
        var shown = Shown;
        Newest = null;
        _shown = null;
        newest?.Retire();
        if (shown != newest) shown?.Retire();
        var writer = _writer;
        _writer = null;
        writer?.Dispose();
    }

    internal (long Count, int Regions) HandoversForTests { get; private set; }
    internal ulong WriterForTests => _writer?.Token ?? 0;
    internal void FailNextHandoverForTests() => _failNextHandover = true;
    internal void FailAfterPrepareForTests() => _prepareFault = PrepareFault.ThrowAfterSuccess;
    internal void LosePrepareReplyForTests() => _prepareFault = PrepareFault.LoseReply;
}
