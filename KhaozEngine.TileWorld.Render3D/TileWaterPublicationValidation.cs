using System;
using System.Collections.Generic;
using KhaozEngine.Determinism;

namespace KhaozEngine.TileWorld;

internal sealed class TileWaterPublicationValidation(TileWaterPublication publication)
{
    readonly List<(RegionCoord Region, int Plane)> _dependents = new();

    internal bool IsMemberCurrent(TileWaterPublication.Group group, TileWaterPublication.Member member,
        Func<TileWaterPreparation, bool> inputsCurrent, in TileWaterSourceContext context) =>
        inputsCurrent(member.Preparation) &&
        (member.Own || ReferenceEquals(publication.Previous(member.Key), member.Previous)) &&
        (member.Outcome.Failure is not null || SourcesCurrent(member.Outcome, group.Table, context));

    internal bool IsGroupCurrent(TileWaterPublication.Group group, Func<TileWaterPreparation, bool> inputsCurrent,
        in TileWaterSourceContext context, TileGroundSurfaceSnapshot? validatedCandidate)
    {
        var key = (group.Region, group.Plane);
        _dependents.Clear();
        publication.Registry.CollectDependents(key, _dependents);
        int memberIndex = 1;
        foreach (var dependent in _dependents)
        {
            if (dependent == key) continue;
            if (memberIndex == group.Members.Count || group.Members[memberIndex++].Key != dependent) return false;
        }
        if (memberIndex != group.Members.Count) return false;
        foreach (TileWaterPublication.Member member in group.Members)
            if (!ReferenceEquals(publication.Previous(member.Key), member.Previous) ||
                !inputsCurrent(member.Preparation) ||
                !SourcesCurrent(member.Request, group.Table, context, validatedCandidate))
                return false;
        return true;
    }

    static bool SourcesCurrent(TileWaterTrianglePreparation.Request request,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context,
        TileGroundSurfaceSnapshot? validatedCandidate)
    {
        foreach (var source in request.Observed)
            if (!ReferenceEquals(source.Snapshot, sources(source.Region))) return false;
        foreach (TileWaterTrianglePreparation.CapturedLevel level in request.Levels)
            if (!SourcesCurrent(level.Availability, level.Support, sources, context, validatedCandidate))
                return false;
        return true;
    }

    /// <summary>The second validation before a swap. Availability decisions must still hold, and every consumed
    /// range must still belong to the table's current snapshot and match live source data.</summary>
    internal static bool SourcesCurrent(TileWaterTriangleOutcome outcome,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context) =>
        SourcesCurrent(outcome.Availability, outcome.Supporting, sources, context);

    static bool SourcesCurrent(TileWaterSourceStamp? availability, ReadOnlySpan<TileWaterTriangleOutcome.Support> support,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context,
        TileGroundSurfaceSnapshot? validatedCandidate = null)
    {
        if (availability?.IsCurrent(context.Document, context.Registry) == false) return false;
        using var fp = DeterministicFpScope.Enter();
        Span<uint> validation = stackalloc uint[TileGroundSurfaceAudit.StackValidationWords];
        scoped Span<uint> visited = default;
        TileGroundSurfaceSnapshot? previous = null;
        foreach (TileWaterTriangleOutcome.Support consumed in support)
        {
            TileGroundSurfaceSnapshot snapshot = consumed.Snapshot;
            if (ReferenceEquals(snapshot, validatedCandidate)) continue;
            if (!ReferenceEquals(snapshot, previous))
            {
                if (!ReferenceEquals(sources(snapshot.Id.Region), snapshot)) return false;
                previous = snapshot;
                int words = snapshot.SourceWitness.ValidationWordCount;
                visited = words <= validation.Length ? validation[..words] : new uint[words];
                visited.Clear();
            }
            if (!snapshot.SourceWitness.IsRangeCurrent(consumed.Range, context.Document, context.Catalogs,
                context.Options, visited)) return false;
        }
        return true;
    }
}
