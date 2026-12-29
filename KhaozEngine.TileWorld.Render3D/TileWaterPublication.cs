using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>A refused optical request. Its preparation stays owned, so an awaited source arrival can retry it
/// within that source's publication, without a remesh.</summary>
internal sealed record TileWaterRefusal(TileWaterPreparation Preparation, TileWaterOpticsFailure Failure,
    TileWaterSourceStamp? Availability, long Age)
{
    /// <summary>The announced change its region was last queued for, so a failed rebuild is not tried in every frame.</summary>
    internal long QueuedAt { get; set; } = -1;
}

/// <summary>Owns resident optical generations, refusals, their diagnostics and dependency metadata. A change of
/// ground carries every dependent field, and all of them are captured, uploaded and swapped as one.</summary>
internal sealed class TileWaterPublication
{
    readonly ITileWorldWaterTriangleOpticsScene? _scene;
    readonly Dictionary<(RegionCoord Region, int Plane), TileWaterOpticsFailure> _failures = new();
    readonly List<(RegionCoord Region, int Plane)> _dependents = new();
    IReadOnlyList<TileWaterOpticsFailure> _failureSnapshot = Array.Empty<TileWaterOpticsFailure>();

    internal TileWaterPublication(ITileWorldWaterTriangleOpticsScene? scene)
    {
        _scene = scene;
        Validation = new TileWaterPublicationValidation(Registry);
    }

    internal TileWaterPublicationValidation Validation { get; }

    internal Dictionary<(RegionCoord Region, int Plane), TileWaterGeneration> Resident { get; } = new();
    internal Dictionary<(RegionCoord Region, int Plane), TileWaterRefusal> Refused { get; } = new();
    internal TileWaterDependencyRegistry Registry { get; } = new();
    internal IReadOnlyList<TileWaterOpticsFailure> Failures => _failureSnapshot;
    internal int FailureCount => _failures.Count;
    internal bool SweepDue { get; set; }

    internal TileWaterPreparation? PreparationOf((RegionCoord Region, int Plane) key) =>
        Resident.TryGetValue(key, out TileWaterGeneration? generation) ? generation.Preparation
        : Refused.TryGetValue(key, out TileWaterRefusal? refusal) ? refusal.Preparation : null;

    /// <summary>How long ago the present field or refusal was decided, the smallest number first.</summary>
    internal long AgeOf((RegionCoord Region, int Plane) key) =>
        Resident.TryGetValue(key, out TileWaterGeneration? generation) ? generation.Age : Refused[key].Age;

    internal bool HasDependents((RegionCoord Region, int Plane) source)
    {
        _dependents.Clear();
        Registry.CollectDependents(source, _dependents);
        return _dependents.Count > 1 || (_dependents.Count == 1 && _dependents[0] != source);
    }

    /// <summary>Reads everything the proof of a change needs. The worker gets only the immutable result.</summary>
    internal void Capture(TileWaterChange change, Func<RegionCoord, TileGroundSurfaceSnapshot?> sources,
        in TileWaterSourceContext context, Func<(RegionCoord Region, int Plane), TileWaterPreparation> prepareDependent)
    {
        change.Members.Clear();
        change.Captured = true;
        SweepDue = true;
        if (_scene is null) return;
        change.Members.Add(new TileWaterChange.Member(change.Key, change.Water));
        if (change.Ground is not null)
        {
            var dependents = new List<(RegionCoord Region, int Plane)>();
            Registry.CollectDependents(change.Key, dependents);
            foreach (var dependent in dependents)
                if (dependent != change.Key)
                    change.Members.Add(new TileWaterChange.Member(dependent, prepareDependent(dependent)));
        }
        foreach (TileWaterChange.Member member in change.Members)
        {
            TileWaterPreparation water = member.Preparation;
            member.Captured = water.Refusal is { } refusal && water.Planes.Length > 0
                ? TileWaterTrianglePreparation.Request.Refused(refusal)
                : TileWaterTrianglePreparation.Capture(water, member.Key.Region, member.Key.Plane, sources, context);
        }
    }

    /// <summary>Uploads the fields of every proven member, drawn in the look of the view.</summary>
    internal void Upload(TileWaterChange change, WaterLook? look)
    {
        foreach (TileWaterChange.Member member in change.Members)
        {
            if (member.Outcome.Failure is not null) continue;
            try
            {
                member.Staged = new TileWaterGeneration(member.Preparation, member.Outcome, _scene) { Age = change.Age };
                member.Staged.SetLook(look);
            }
            catch (TileWaterFieldRefusedException refused)
            {
                // The backend refused a scalar before allocating. That refuses this member, not the change.
                member.Outcome = member.Outcome.Refused(new TileWaterOpticsFailure(member.Key.Region,
                    member.Key.Plane, refused.Field.Level, TileWaterTrianglePreparation.Kind(refused.Reason),
                    Domain: refused.Field.Domain));
            }
        }
    }

    internal void Discard(TileWaterChange change)
    {
        foreach (TileWaterChange.Member member in change.Members)
        {
            member.Staged?.Dispose();
            member.Staged = null;
        }
    }

    /// <summary>Swaps every member at once and hands over the retired generations. A refusal of water alone counts only
    /// for the wave width that is still asked for, any other leaves the present field in place.</summary>
    internal void Commit(TileWaterChange change, float askedPadding, List<TileWaterGeneration> retired)
    {
        foreach (TileWaterChange.Member member in change.Members)
        {
            (RegionCoord Region, int Plane) key = member.Key;
            if (change.Ground is null && member.Outcome.Failure is not null && change.Padding != askedPadding &&
                Resident.ContainsKey(key)) continue;
            Remove(key, retired);
            Registry.Register(key, member.Outcome.SourceKeys);
            if (member.Staged is { } staged)
            {
                Resident[key] = staged;
                member.Staged = null;
                ForgetFailure(key);
                continue;
            }
            Refuse(key, member.Preparation, member.Outcome.Failure!.Value, member.Outcome.Availability, change.Age);
        }
        SweepDue = true;
    }

    /// <summary>Withdraws water that needs no proof to be refused, and names the reason.</summary>
    internal void Refuse((RegionCoord Region, int Plane) key, TileWaterPreparation water)
    {
        Remove(key, null);
        Refuse(key, water, water.Refusal!.Value, null, age: 0);
    }

    void Refuse((RegionCoord Region, int Plane) key, TileWaterPreparation water, TileWaterOpticsFailure failure,
        TileWaterSourceStamp? availability, long age)
    {
        Refused[key] = new TileWaterRefusal(water, failure, availability, age);
        RecordFailure(key, failure);
    }

    void Remove((RegionCoord Region, int Plane) key, List<TileWaterGeneration>? retired)
    {
        if (Resident.Remove(key, out TileWaterGeneration? old))
        {
            if (retired is null) old.Dispose();
            else retired.Add(old);
        }
        Refused.Remove(key);
        Registry.Unregister(key);
        SweepDue = true;
    }

    /// <summary>Withdraw resident or refused water. The diagnostic remains until the rebuild decides.</summary>
    internal void Withdraw((RegionCoord Region, int Plane) key) => Remove(key, null);

    internal void Release((RegionCoord Region, int Plane) key)
    {
        Remove(key, null);
        ForgetFailure(key);
    }

    /// <summary>An accepted surface left the table. Its resident dependents cannot keep a field over a bed that is
    /// no longer drawn. They become refusals awaiting that source, retaining their registration.</summary>
    internal void SourceRemoved((RegionCoord Region, int Plane) source)
    {
        _dependents.Clear();
        Registry.CollectDependents(source, _dependents);
        foreach ((RegionCoord Region, int Plane) dependent in _dependents)
        {
            if (!Resident.Remove(dependent, out TileWaterGeneration? generation)) continue;
            generation.Dispose();
            TileWaterPreparation preparation = generation.Preparation;
            var failure = new TileWaterOpticsFailure(dependent.Region, dependent.Plane,
                preparation.Planes.Length > 0 ? preparation.Planes[0].SurfaceY : 0f,
                TileWaterOpticsFailureKind.MissingSurfaceData, source.Region);
            Refused[dependent] = new TileWaterRefusal(preparation, failure, generation.Availability, generation.Age);
            RecordFailure(dependent, failure);
        }
    }

    internal void ReleaseAll()
    {
        foreach (TileWaterGeneration generation in Resident.Values) generation.Dispose();
        Resident.Clear();
        Refused.Clear();
        Registry.Clear();
        SweepDue = false;
        if (_failures.Count == 0) return;
        _failures.Clear();
        RebuildFailures();
    }

    /// <summary>Release every epoch not owned by a resident generation, refusal or one of the pending stamps.</summary>
    internal void Sweep(IEnumerable<TileWaterSourceStamp> pending)
    {
        SweepDue = false;
        Registry.Sweep(Live(pending));
    }

    IEnumerable<TileWaterSourceStamp> Live(IEnumerable<TileWaterSourceStamp> pending)
    {
        foreach (TileWaterGeneration generation in Resident.Values)
        {
            yield return generation.Preparation.Stamp;
            if (generation.Availability is { } availability) yield return availability;
        }
        foreach (TileWaterRefusal refusal in Refused.Values)
        {
            yield return refusal.Preparation.Stamp;
            if (refusal.Availability is { } availability) yield return availability;
        }
        foreach (TileWaterSourceStamp stamp in pending) yield return stamp;
    }

    internal void RecordFailure((RegionCoord Region, int Plane) key, TileWaterOpticsFailure failure)
    {
        if (_failures.TryGetValue(key, out TileWaterOpticsFailure old) && old == failure) return;
        _failures[key] = failure;
        RebuildFailures();
    }

    internal void ForgetFailure((RegionCoord Region, int Plane) key)
    {
        if (_failures.Remove(key)) RebuildFailures();
    }

    void RebuildFailures() => _failureSnapshot = Array.AsReadOnly(
        new List<TileWaterOpticsFailure>(_failures.Values).ToArray());
}
