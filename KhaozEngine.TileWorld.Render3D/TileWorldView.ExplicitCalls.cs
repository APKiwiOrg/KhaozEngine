using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

// The public calls that promise completeness prove in place and also finish every waiting change that overlaps with
// what they published, so no wait outlives them. Draw and the residency updates open no such scope.
public sealed partial class TileWorldView
{
    const int MaxAttempts = 4;

    readonly TileWaterProof.Gate _proofs = new();
    int _publicationDepth;
    // Set while an explicit call of an authored view runs.
    TileWaterProof? _proof;
    // What the running explicit call has put on the screen.
    readonly List<TileWaterChange> _published = new();
    // How many publications of the running call marked a region-plane, and the last one that did.
    readonly Dictionary<(RegionCoord Region, int Plane), (int Count, long Last)> _markedWhilePublishing = new();
    long _publications;

    internal Action? OnWaterProof { set => _proofs.Observed = value; }

    internal void RequireOutsidePublication()
    {
        if (_publicationDepth != 0)
            throw new InvalidOperationException("A TileWorld publication is already being applied.");
    }

    PublicationScope EnterPublication() => new(this);

    FrameScope EnterFrame() => new(this);

    ExplicitScope EnterExplicitCall() => new(this);

    readonly struct PublicationScope : IDisposable
    {
        readonly TileWorldView _view;

        internal PublicationScope(TileWorldView view)
        {
            _view = view;
            _view._publicationDepth++;
            _view._publications++;
        }

        public void Dispose() => _view._publicationDepth--;
    }

    // A frame of an authored view is one publication, so no scene callback can start an explicit call inside it.
    readonly struct FrameScope : IDisposable
    {
        readonly TileWorldView? _view;

        internal FrameScope(TileWorldView view)
        {
            if (!view.GroundSurfaceRequested) return;
            _view = view;
            _view._publicationDepth++;
            _view._proofs.EnterDraw();
        }

        public void Dispose()
        {
            if (_view is null) return;
            _view._proofs.LeaveDraw();
            _view._publicationDepth--;
        }
    }

    readonly struct ExplicitScope : IDisposable
    {
        readonly TileWorldView? _view;

        internal ExplicitScope(TileWorldView view)
        {
            if (!view.GroundSurfaceRequested || view._proof is not null) return;
            view._proof = view._proofs.Permit();
            _view = view;
        }

        public void Dispose()
        {
            if (_view is null) return;
            _view._proof = null;
            _view._published.Clear();
            _view._markedWhilePublishing.Clear();
        }
    }

    // The oldest rebuilds that Draw handed to the worker for directly loaded regions come back to the front of the
    // queue, as many as this call does in place. The others keep their place on the worker.
    void RecallDirectRebuilds(int count)
    {
        if (_pendingWater.Count == 0 && _changes.Count == 0) return;
        var handedOver = new List<(long Age, RegionCoord Region, int Plane)>();
        foreach (var (region, handles) in _loaded)
            for (int plane = 0; plane < _planes && !handles.ProfileManaged; plane++)
                if (GroundOnItsWay(region, plane, static (_, _) => true))
                    handedOver.Add((handles.FullGroundGenerations[plane], region, plane));
        if (handedOver.Count == 0) return;
        AskForWorld();
        handedOver.Sort(static (a, b) => a.Age.CompareTo(b.Age));
        for (int i = Math.Min(count, handedOver.Count) - 1; i >= 0; i--)
        {
            (_, RegionCoord region, int plane) = handedOver[i];
            InvalidateGround(region, _loaded[region], plane);
            if (!_dirty.Add((region, plane))) _dirtyOrder.Remove((region, plane));
            _dirtyOrder.Insert(0, (region, plane));
        }
    }

    // Runs changes to their end on the calling thread and publishes them as one. A change that waited before keeps
    // waiting when this throws before the swap, any other is dropped.
    void Finish(ReadOnlySpan<TileWaterChange> changes)
    {
        bool waited = _changes.TryGetValue(changes[0].Key, out TileWaterChange? present) && ReferenceEquals(present, changes[0]);
        try
        {
            foreach (TileWaterChange change in changes)
            {
                _profileBuilds.Cancel(ProofKey(change.Key));
                change.Job = 0;
                _changes[change.Key] = change;
            }
            for (int attempt = 1; ; attempt++)
            {
                foreach (TileWaterChange change in changes)
                {
                    if (!Capture(change))
                    {
                        waited = false;
                        return;
                    }
                    if (change.NeedsProof && _proof is null)
                    {
                        SendToWorker(change);
                        waited = true;
                        return;
                    }
                    foreach (TileWaterChange.Member member in change.Members) member.Outcome = member.Captured.Certify(_proof);
                }
                if (Publish(changes))
                {
                    waited = false;
                    return;
                }
                if (!IsWaiting(changes[0])) return;
                if (attempt == MaxAttempts) throw Unsettled(changes[0].Key);
            }
        }
        finally
        {
            foreach (TileWaterChange change in changes)
                if (!waited) Forget(change);
                else if (change.Job == 0) change.Captured = false;
        }
    }

    // Ends a call whose own uploads mark the region-plane it rebuilds again and again. The mark stays queued.
    void RequireSettling((RegionCoord Region, int Plane) key)
    {
        if (_markedWhilePublishing.GetValueOrDefault(key).Count >= MaxAttempts) throw Unsettled(key);
    }

    void CountMark((RegionCoord Region, int Plane) key)
    {
        if (_publicationDepth == 0 || _proof is null) return;
        (int count, long last) = _markedWhilePublishing.GetValueOrDefault(key);
        if (last != _publications) _markedWhilePublishing[key] = (count + 1, _publications);
    }

    static InvalidOperationException Unsettled((RegionCoord Region, int Plane) key) => new(
        $"TileWorld region {key.Region}, plane {key.Plane}, could not settle because its sources changed during publication.");

    // Oldest first. Whatever one of them publishes can overlap with the next.
    void FinishOverlapping()
    {
        while (true)
        {
            TileWaterChange? next = null;
            foreach (TileWaterChange change in _changes.Values)
                if ((next is null || change.Age < next.Age) && (change.Captured || Capture(change)) && OverlapsPublished(change))
                    next = change;
            if (next is null) return;
            Finish([next]);
        }
    }

    bool OverlapsPublished(TileWaterChange change)
    {
        foreach (TileWaterChange published in _published)
            if (published.Overlaps(change)) return true;
        return false;
    }

    void FinishWaiting(Func<TileWaterChange, bool> selected)
    {
        while (true)
        {
            TileWaterChange? next = null;
            foreach (TileWaterChange change in _changes.Values)
                if ((next is null || change.Age < next.Age) && selected(change)) next = change;
            if (next is null) return;
            Finish([next]);
        }
    }

    // A running proof for new ground at a narrower width would hold the look back, so it is finished as well.
    void FinishLook()
    {
        foreach (var key in _waterReview)
            if (_changes.TryGetValue(key, out TileWaterChange? waiting)) Finish([waiting]);
            else if (_publication.PreparationOf(key) is { } water) Finish([NewChange(key, null, water)]);
        if (_look.Target is null) return;
        FinishWaiting(change => change.Job != 0 && change.Ground is not null && change.Padding < _look.ProofPadding);
        _look.Update(_options.WaterLook, NarrowestProof(), retarget: true);
    }

    void PrimeProfileGround(RegionCoord focus, IReadOnlySet<RegionCoord>? regions)
    {
        SubmitDirtyPrimeRebuilds(regions);
        do
        {
            if (regions is null) _profileBuilds.PrimeForCapture(focus);
            else _profileBuilds.PrimeGameplay(focus, regions);
            FinishWaiting(change => regions is null || regions.Contains(change.Region));
            ReviewWater();
        }
        while (SubmitDirtyPrimeRebuilds(regions));
        FinishOverlapping();
    }

    // Ground that is still marked goes to the queue in place of what is on its way, so the next pass builds the newest
    // document. False when none is.
    bool SubmitDirtyPrimeRebuilds(IReadOnlySet<RegionCoord>? regions)
    {
        if (_dirtyOrder.Count == 0) return false;
        if (regions is null) Flush(int.MaxValue);

        var selected = new List<(RegionCoord Region, int Plane)>();
        foreach (var mark in _dirtyOrder)
            if (_loaded.TryGetValue(mark.Region, out RegionHandles? handles) && handles.ProfileManaged &&
                (regions is null || (regions.Contains(mark.Region) && handles.Residency == TileRegionResidencyState.Gameplay)))
                selected.Add(mark);
        if (selected.Count == 0) return regions is null;

        try
        {
            foreach (var mark in selected)
            {
                using var releases = _release.Enter();
                RequireSettling(mark);
                _dirty.Remove(mark);
                _dirtyOrder.Remove(mark);
                SubmitRebuild(mark.Region, _loaded[mark.Region], mark.Plane);
            }
        }
        finally
        {
            _flushCover.Clear();
            _flushSnapshots.Clear();
            _flushMaterials = null;
        }
        return true;
    }
}
