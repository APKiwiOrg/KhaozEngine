using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

internal sealed record TileWaterCertificationInput(TileWaterTrianglePreparation.Request[] Requests) : TileProfileBuildInput
{
    internal TileWaterCertificationOutput Build(TileWaterProof? proof)
    {
        var outcomes = new TileWaterTriangleOutcome[Requests.Length];
        for (int i = 0; i < outcomes.Length; i++) outcomes[i] = Requests[i].Certify(proof);
        return new(outcomes);
    }
}

internal sealed record TileWaterCertificationOutput(TileWaterTriangleOutcome[] Outcomes) : TileProfileBuildOutput;

// The one path of a change to the screen of an authored view: capture over the drawn ground, prove, publish. A frame
// does at most one of the two scene-thread steps and leaves the proof to the worker.
public sealed partial class TileWorldView
{
    // At most one landed change per region-plane. Newer ground replaces it.
    readonly Dictionary<(RegionCoord Region, int Plane), TileWaterChange> _changes = new();
    bool _usedWaterStep;

    internal Action<TileWaterPublicationPhase, long, int>? WaterPhaseMeasured { get; set; }

    static TileWorldBuildKey ProofKey((RegionCoord Region, int Plane) key) =>
        new(key.Region, key.Plane, TileWorldBuildKind.WaterCertification);

    TileWaterChange NewChange((RegionCoord Region, int Plane) key, TileGroundCpuBuild? ground, TileWaterPreparation water) =>
        new(key.Region, key.Plane, NextProfileGeneration(), ground, water);

    // The next picture of this region-plane is asked for. Until it lands, water is proven over the drawn one.
    bool Waits(RegionCoord region, int plane) =>
        _dirty.Contains((region, plane)) || GroundOnItsWay(region, plane, static (_, _) => true);

    // The first mark replaces ground that the residency asked for. Ground that a mark asked for lands first, so marks
    // in every frame cannot keep a region from its next picture.
    bool MarkedGroundOnItsWay(RegionCoord region, int plane) => GroundOnItsWay(region, plane, static (_, marked) => marked);

    bool GroundOnItsWay(RegionCoord region, int plane, Func<TileWaterPreparation, bool, bool> counts)
    {
        return (_changes.TryGetValue((region, plane), out TileWaterChange? change) && change.Ground is not null &&
            counts(change.Water, change.Marked)) || IsBuilding(TileWorldBuildKind.FullGround) || IsBuilding(TileWorldBuildKind.CoarseGround);

        bool IsBuilding(TileWorldBuildKind kind)
        {
            TileWorldBuildKey key = GroundKey(region, plane, kind);
            return _pendingWater.TryGetValue(key, out var pending) && _profileBuilds.IsTracked(key, pending.Generation) &&
                counts(pending.Water, pending.Marked);
        }
    }

    // Rebuilding a region-plane in a frame needs a proof, or would take the ground away from one that runs.
    bool NeedsWaterProof(RegionCoord region, int plane, TileWaterPreparation water)
    {
        if ((water.Planes.Length > 0 && water.Refusal is null) || _publication.HasDependents((region, plane))) return true;
        foreach (TileWaterChange change in _changes.Values)
            if (change.Job != 0 && change.Observes(region, plane)) return true;
        return false;
    }

    int IdleChangeCount()
    {
        int count = 0;
        foreach (TileWaterChange change in _changes.Values)
            if (change.Job == 0) count++;
        return count;
    }

    long WaitingSurfaceBytes()
    {
        long bytes = 0;
        foreach (TileWaterChange change in _changes.Values)
            bytes = checked(bytes + (change.Ground?.Surface?.RetainedBytes ?? 0));
        return bytes;
    }

    bool IsWaiting(TileWaterChange change) => _loaded.ContainsKey(change.Region) &&
        _changes.TryGetValue(change.Key, out TileWaterChange? present) && ReferenceEquals(present, change);

    void Forget(TileWaterChange change)
    {
        if (_changes.TryGetValue(change.Key, out TileWaterChange? present) && ReferenceEquals(present, change))
            CancelChange(change.Region, change.Plane);
    }

    void CancelChange(RegionCoord region, int plane)
    {
        if (!_changes.Remove((region, plane))) return;
        _profileBuilds.Cancel(ProofKey((region, plane)));
        _publication.SweepDue = true;
    }

    Func<RegionCoord, TileGroundSurfaceSnapshot?> SourcesOf(TileWaterChange change) => region =>
        change.Ground is not null && region == change.Region ? change.Ground.Surface : AcceptedGroundSurface(region, change.Plane);

    // False when a change of water alone is no longer asked for.
    bool Capture(TileWaterChange change)
    {
        if (change.Ground is null)
        {
            if (!AsksForProof(change.Key)) return false;
            change.Water = _publication.PreparationOf(change.Key)!;
        }
        var reads = new TileGroundReadValidation();
        using var measure = new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Capture, reads);
        if (GroundSurfaceRequested) change.Water = AtPresentLook(change.Key, change.Water);
        change.Padding = _look.ProofPadding;
        _publication.Capture(change, SourcesOf(change), WaterSources with { Reads = reads }, PrepareDependent);
        return true;
    }

    bool IsCurrent(TileWaterChange change, TileGroundReadValidation? reads) => IsWaiting(change) &&
        _publication.Validation.IsCurrent(change, SourcesOf(change), WaterSources with { Reads = reads }, compareValues: reads is not null);

    void SendToWorker(TileWaterChange change)
    {
        var requests = new TileWaterTrianglePreparation.Request[change.Members.Count];
        for (int i = 0; i < requests.Length; i++) requests[i] = change.Members[i].Captured;
        var input = new TileWaterCertificationInput(requests);
        change.Job = NextProfileGeneration();
        if (change.NeedsProof)
            _profileBuilds.Request(new TileWorldBuildRequest<TileProfileBuildInput>(ProofKey(change.Key), change.Job, input));
        else
            _profileBuilds.Ready(new TileWorldBuildResult<TileProfileBuildOutput>(ProofKey(change.Key), change.Job, input.Build(null)));
    }

    // Puts the proven changes on the screen as one. False when one of them has to be captured again.
    bool Publish(ReadOnlySpan<TileWaterChange> changes)
    {
        using var publication = EnterPublication();
        using var releases = _release.Enter();
        try
        {
            if (!Stage(changes)) return false;
            Swap(changes);
            return true;
        }
        catch (Exception failure)
        {
            _release.Fail(failure);
            throw;
        }
        finally
        {
            foreach (TileWaterChange change in changes) Discard(change);
        }
    }

    // Uploads the changes and compares their live sources once. A newer document never turns a change away, it asks for
    // the next one.
    bool Stage(ReadOnlySpan<TileWaterChange> changes)
    {
        foreach (TileWaterChange change in changes)
            if (!IsCurrent(change, reads: null)) return false;
        using (new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Upload))
            foreach (TileWaterChange change in changes)
                if (!Upload(change)) return false;
        var reads = new TileGroundReadValidation();
        using var measure = new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Comparison, reads);
        foreach (TileWaterChange change in changes)
        {
            if (!IsCurrent(change, reads)) return false;
            if (change.Ground is not null && !(change.Water.Stamp.ScaleIsCurrent(_doc) &&
                change.Ground.Surface?.SourceWitness.IsCurrent(_doc, _catalogs, _mesher, reads) != false)) Queue(change.Region, change.Plane);
        }
        return true;
    }

    // False when its refusal says nothing about the waves that are asked for now.
    bool Upload(TileWaterChange change)
    {
        // The look can have lost its envelope since the capture. The ground is as good as before.
        if (!_look.Certified)
            foreach (TileWaterChange.Member member in change.Members)
            {
                member.Preparation = AtPresentLook(member.Key, member.Preparation);
                if (member.Preparation.Refusal is { } refusal) member.Outcome = TileWaterTriangleOutcome.Empty.Refused(refusal);
            }
        _publication.Upload(change, _look.Drawn);
        if (!Decides(change)) return false;
        if (change.Ground?.Prepared is { } prepared) change.Mesh = _scene.LoadGround(prepared, _material);
        return true;
    }

    // Water that is on the screen covers narrower waves by itself. New ground refused for waves that have calmed goes
    // back for one more proof, and only for one, so changing weather cannot keep it off the screen.
    bool Decides(TileWaterChange change)
    {
        if (!_look.Certified || change.Padding == _look.ProofPadding ||
            !change.Members.Exists(static member => member.Outcome.Failure is not null)) return true;
        if (change.Ground is null) return !_publication.Resident.ContainsKey(change.Key);
        if (change.AskedAgain || change.Padding < _look.ProofPadding) return true;
        change.AskedAgain = true;
        return false;
    }

    void Discard(TileWaterChange change)
    {
        if (change.Mesh is { } mesh) _release.Add(_scene.UnloadMesh, mesh);
        change.Mesh = null;
        _publication.Discard(change);
    }

    void Swap(ReadOnlySpan<TileWaterChange> changes)
    {
        foreach (TileWaterChange change in changes)
        {
            if (change.Ground is not null)
            {
                RegionHandles handles = _loaded[change.Region];
                if (handles.Meshes[change.Plane] is { } mesh) _release.Add(_scene.UnloadMesh, mesh);
                handles.Meshes[change.Plane] = change.Mesh;
                handles.Surfaces[change.Plane] = change.Ground.Surface;
                change.Mesh = null;
            }
            _publication.Commit(change);
            _pickInputs.MarkRegionsStale();
        }
        if (_proof is not null) _published.AddRange(changes);
    }

    // A change turned away goes back to its capture and keeps its age. One that throws is dropped.
    void ApplyProof(TileWorldBuildKey key, long job, TileWaterCertificationOutput result)
    {
        if (!_changes.TryGetValue((key.Region, key.Plane), out TileWaterChange? change) || change.Job != job) return;
        _usedWaterStep = true;
        bool ended = true;
        try
        {
            for (int i = 0; i < result.Outcomes.Length; i++) change.Members[i].Outcome = result.Outcomes[i];
            ended = Publish([change]);
        }
        finally
        {
            change.Job = 0;
            change.Captured = false;
            if (ended) Forget(change);
        }
    }

    // Changes that take ground from one another run in the order of their age, so none is overtaken without end.
    bool HasOlderOverlap(TileWaterChange change)
    {
        foreach (TileWaterChange other in _changes.Values)
            if (other.Age < change.Age && other.Overlaps(change)) return true;
        return false;
    }

    // Kept, so an idle frame allocates no delegate for it.
    readonly Func<TileWorldBuildKey, bool> _canApplyProfileBuild;

    bool CanApplyProfileBuild(TileWorldBuildKey key) => key.Kind != TileWorldBuildKind.WaterCertification ||
        (!_usedWaterStep && _changes.TryGetValue((key.Region, key.Plane), out TileWaterChange? change) && !HasOlderOverlap(change));

    void CaptureNextChange()
    {
        while (true)
        {
            TileWaterChange? next = null;
            foreach (TileWaterChange change in _changes.Values)
                if (change.Job == 0 && (next is null || change.Age < next.Age) && !(change.Captured && HasOlderOverlap(change)))
                    next = change;
            if (next is null) return;
            bool ready = next.Captured && next.Padding == _look.ProofPadding && IsCurrent(next, reads: null);
            if (!ready && !Capture(next))
            {
                Forget(next);
                continue;
            }
            if (!HasOlderOverlap(next)) SendToWorker(next);
            return;
        }
    }

    // A proof that failed on the worker is no longer tracked. Its change is dropped, as a failed ground build is.
    void DropFailedProofs()
    {
        _waterReview.Clear();
        foreach (TileWaterChange change in _changes.Values)
            if (change.Job != 0 && !_profileBuilds.IsTracked(ProofKey(change.Key), change.Job)) _waterReview.Add(change.Key);
        foreach (var key in _waterReview) CancelChange(key.Region, key.Plane);
    }
}
