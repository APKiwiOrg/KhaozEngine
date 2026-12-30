using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

// The dirty-queue drain. A profile-managed region submits detached ground and cover requests to the shared queue,
// and only an explicit prime or capture waits for them. A directly loaded region rebuilds here, except that a frame
// submits it too when its rebuild needs a water proof.
public sealed partial class TileWorldView
{
    // Regions whose cover this drain already requested, so one region's planes share one cover build.
    readonly HashSet<RegionCoord> _flushCover = new();
    // This drain's ground snapshots by region, so a region's planes and its cover share one capture.
    readonly Dictionary<RegionCoord, TileWorldDocument> _flushSnapshots = new();
    TileWorldCatalogs? _flushMaterials;
    // The regions a profile prime settles on the calling thread. Reused across primes.
    readonly HashSet<RegionCoord> _primeSettle = new();

    /// <summary>Rebuilds queued region-planes oldest first, up to
    /// <see cref="TileWorldViewOptions.MaxRebuildsPerFlush"/> of them. With an authored bed this proves the water it
    /// touches before it returns, which may take long.</summary>
    public void Flush() => Flush(_options.MaxRebuildsPerFlush);

    /// <summary>The same drain against a budget of its own, where <see cref="int.MaxValue"/> settles every mark of a
    /// directly loaded region now. With an authored bed it proves the water it touches and every waiting change that
    /// overlaps with it before it returns, which may take long. A region of a residency profile is only submitted to
    /// the background queue. With an authored bed its next mark waits for that ground, so no number of flushes drains
    /// it, only <see cref="Draw"/> does over some frames, or <see cref="SettleForCapture"/> offline.</summary>
    /// <param name="maxRebuilds">Mesh-producing rebuilds this call may perform, treated as 1 when below 1.</param>
    public void Flush(int maxRebuilds)
    {
        RequireOutsidePublication();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var call = EnterExplicitCall();
        using var releases = _release.Enter();
        RecallDirectRebuilds(Math.Max(1, maxRebuilds));
        DrainDirty(maxRebuilds);
        FinishOverlapping();
    }

    void DrainDirty(int maxRebuilds)
    {
        // One settings lookup a frame, which is what it costs to stay right when the tile UNDER a stationary
        // observer is edited: the setter alone only sees the observer moving. A flip refills the interior, and
        // so does any MarkDirty, which is the only edit channel there is (the document raises no events).
        bool indoors = IndoorsAt(_observer);
        if (indoors != ObserverIndoors) _interiorStale = true;
        ObserverIndoors = indoors;
        EnsureInterior();
        _interiorInputsDirty |= _dirtyOrder.Count > 0;
        ReviewWater();
        if (_dirtyOrder.Count == 0)
        {
            SweepWaterMetadata();
            return;
        }

        AskForWorld();
        // A frame of an authored view hands over what needs a proof. What goes to the worker leaves its mark queued while
        // the ground of the last one is still on its way, so a stroke shows in steps instead of starting over each time.
        bool handsOver = GroundSurfaceRequested && _proof is null;
        int budget = Math.Max(1, maxRebuilds);
        int taken = 0, kept = 0, next = 0;
        int end = handsOver ? _dirtyOrder.Count : int.MaxValue;
        try
        {
            while (next < _dirtyOrder.Count && next < end && taken < budget)
            {
                using var releases = _release.Enter();
                RequireSettling(_dirtyOrder[next]);
                (RegionCoord region, int plane) = _dirtyOrder[next++];
                _loaded.TryGetValue(region, out RegionHandles? handles);
                if ((handsOver || (GroundSurfaceRequested && handles is { ProfileManaged: true })) && MarkedGroundOnItsWay(region, plane))
                {
                    _dirtyOrder[kept++] = (region, plane);
                    continue;
                }
                _dirty.Remove((region, plane));
                // A mark on a region that is not loaded costs nothing to drop, so it must not spend the budget:
                // the residency marks eight neighbours per streamed region and most of them are never loaded.
                if (handles is null) continue;
                if (handles.ProfileManaged)
                {
                    SubmitRebuild(region, handles, plane);
                    taken++;
                    continue;
                }
                TileWaterPreparation water = CaptureWater(region, plane);
                if (handsOver && NeedsWaterProof(region, plane, water))
                {
                    SubmitRebuild(region, handles, plane);
                    taken++;
                    continue;
                }
                // Build BEFORE freeing. A mesher that throws must leave the old handle live and drawable rather
                // than a freed one in the slot, which would be a use-after-free on the next frame.
                InvalidateGround(region, handles, plane);
                TileGroundCpuBuild rebuilt = BuildGroundCpu(region, plane);
                PublishGround(region, plane, rebuilt, water);
                handles.Props[plane] = _propClusters.Build(_doc, region, plane, OverrideLookup());
                _propClusters.Request(handles.Props[plane]);
                CancelCover(region);
                ReplaceCover(handles, BuildCover(region));
                ReleaseAnimatedFoliage(handles, plane);
                // Only a mesh that was actually built counts. The budget exists to bound uploads and handle
                // churn, and an empty region-plane produces neither.
                if (rebuilt.Mesh is not null) taken++;
            }
        }
        finally
        {
            // In a finally so a throwing mesher cannot leave the set and the list disagreeing, which would let a
            // later MarkDirty push a duplicate of an entry the list still holds.
            _dirtyOrder.RemoveRange(kept, next - kept);
            _flushCover.Clear();
            _flushSnapshots.Clear();
            _flushMaterials = null;
            SweepWaterMetadata();
        }
    }

    // Hands one region-plane to the background queue. A decor region only
    // refreshes its coarse ground. A gameplay region also refreshes the props snapshot it draws and requests
    // its cover once for this drain.
    void SubmitRebuild(RegionCoord region, RegionHandles handles, int plane)
    {
        TileWorldDocument? snapshot = null;
        bool needsSnapshot = GroundSurfaceRequested || handles.Residency != TileRegionResidencyState.Decor;
        if (needsSnapshot && !_flushSnapshots.TryGetValue(region, out snapshot))
        {
            snapshot = CaptureGround(region);
            _flushSnapshots.Add(region, snapshot);
        }
        _flushMaterials ??= CaptureMaterials();
        if (handles.Residency == TileRegionResidencyState.Decor)
        {
            RequestGroundPlane(region, handles, plane, TileGroundLod.Coarse4, snapshot, _flushMaterials, marked: true);
            return;
        }
        RequestGroundPlane(region, handles, plane, TileGroundLod.Full, snapshot, _flushMaterials, marked: true);
        handles.Props[plane] = _propClusters.Build(_doc, region, plane, OverrideLookup());
        _propClusters.Request(handles.Props[plane]);
        if (_flushCover.Add(region)) RequestCover(region, handles, snapshot!, _flushMaterials);
        ReleaseAnimatedFoliage(handles, plane);
    }

    /// <summary>Finishes a profile prime once every source load is complete. Every dirty mark is submitted
    /// against its final snapshot, then full ground is built and applied on this thread for the gameplay
    /// arrivals and for the gameplay neighbours whose borders they change, the ground reach of
    /// <see cref="DirtyRegionMargin"/> tiles. A neighbour promoted by the same prime is excluded, as is every
    /// promotion, every cover build and every other dependency: those stream through the queue, and nothing
    /// here waits for them. A prime with no arrivals builds nothing on this thread.</summary>
    /// <param name="focus">The region the queue settles nearest first.</param>
    /// <param name="arrivals">Regions newly loaded by this prime.</param>
    /// <param name="promotions">Regions this prime moved from decor to gameplay.</param>
    internal void FlushProfilePrime(RegionCoord focus, IReadOnlySet<RegionCoord> arrivals,
                                    IReadOnlySet<RegionCoord> promotions)
    {
        RequireOutsidePublication();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(arrivals);
        ArgumentNullException.ThrowIfNull(promotions);
        using var call = EnterExplicitCall();
        using var releases = _release.Enter();
        _primeSettle.Clear();
        foreach (RegionCoord arrival in arrivals)
        {
            if (!_loaded.TryGetValue(arrival, out RegionHandles? handles)) continue;
            if (handles.ProfileManaged && handles.Residency == TileRegionResidencyState.Gameplay)
                _primeSettle.Add(arrival);
            AddSettledBorders(arrival, arrivals, promotions);
        }
        Flush(int.MaxValue);
        PrimeProfileGround(focus, _primeSettle);
    }

    void AddSettledBorders(RegionCoord arrival, IReadOnlySet<RegionCoord> arrivals,
                           IReadOnlySet<RegionCoord> promotions)
    {
        TileRect reach = arrival.Rect.Expand(DirtyRegionMargin);
        RegionCoord min = RegionCoord.Of(reach.X, reach.Z);
        RegionCoord max = RegionCoord.Of(reach.X1 - 1, reach.Z1 - 1);
        for (int rz = min.Rz; rz <= max.Rz; rz++)
            for (int rx = min.Rx; rx <= max.Rx; rx++)
            {
                var neighbour = new RegionCoord(rx, rz);
                if (arrivals.Contains(neighbour) || promotions.Contains(neighbour)) continue;
                if (_loaded.TryGetValue(neighbour, out RegionHandles? handles) && handles.ProfileManaged &&
                    handles.Residency == TileRegionResidencyState.Gameplay)
                    _primeSettle.Add(neighbour);
            }
    }
}
