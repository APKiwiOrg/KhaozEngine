using System;
using System.Collections.Generic;
using KhaozEngine.Determinism;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>Decides whether a captured change still fits what is on the screen.</summary>
internal sealed class TileWaterPublicationValidation(TileWaterDependencyRegistry registry)
{
    readonly List<(RegionCoord Region, int Plane)> _dependents = new();

    /// <summary>True while the dependents, the drawn ground and the regions a change was captured over are the
    /// present ones. The live values of a source are compared only when asked for, and only when it does not wait.</summary>
    internal bool IsCurrent(TileWaterChange change, Func<RegionCoord, TileGroundSurfaceSnapshot?> sources,
        in TileWaterSourceContext context, bool compareValues)
    {
        if (change.Ground is not null && change.Members.Count > 0 && !DependentsCurrent(change)) return false;
        foreach (TileWaterChange.Member member in change.Members)
            if (!SourcesCurrent(member.Captured, sources, context, compareValues)) return false;
        return true;
    }

    bool DependentsCurrent(TileWaterChange change)
    {
        _dependents.Clear();
        registry.CollectDependents(change.Key, _dependents);
        int member = 1;
        foreach (var dependent in _dependents)
        {
            if (dependent == change.Key) continue;
            if (member == change.Members.Count || change.Members[member++].Key != dependent) return false;
        }
        return member == change.Members.Count;
    }

    internal static bool SourcesCurrent(TileWaterTrianglePreparation.Request request,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context, bool compareValues)
    {
        foreach (var source in request.Observed)
            if (!ReferenceEquals(source.Snapshot, sources(source.Region))) return false;
        foreach (TileWaterTrianglePreparation.CapturedLevel level in request.Levels)
        {
            if (level.Availability?.IsCurrent(context.Document, context.Registry) == false) return false;
            if (compareValues && level.Failure is null && !ValuesCurrent(level, context)) return false;
        }
        return true;
    }

    static bool ValuesCurrent(TileWaterTrianglePreparation.CapturedLevel level, in TileWaterSourceContext context)
    {
        using var fp = DeterministicFpScope.Enter();
        TileGroundReadValidation reads = context.Reads ?? new();
        TileGroundSurfaceSnapshot? source = null;
        bool waits = false;
        foreach (TileWaterTrianglePreparation.Support consumed in level.Support)
        {
            if (!ReferenceEquals(source, consumed.Snapshot))
            {
                source = consumed.Snapshot;
                waits = context.Waits?.Invoke(source.Id.Region, source.Id.Plane) == true;
            }
            if (!waits && !source.SourceWitness.IsRangeCurrent(consumed.Range, context.Document, context.Catalogs,
                context.Options, reads.Visited(source.SourceWitness), reads)) return false;
        }
        return true;
    }
}
