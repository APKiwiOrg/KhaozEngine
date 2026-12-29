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
        in TileWaterSourceContext context, bool compareValues)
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
                !SourcesCurrent(member.Request, group.Table, context, compareValues))
                return false;
        return true;
    }

    static bool SourcesCurrent(TileWaterTrianglePreparation.Request request,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context,
        bool compareValues)
    {
        foreach (var source in request.Observed)
            if (!ReferenceEquals(source.Snapshot, sources(source.Region))) return false;
        foreach (TileWaterTrianglePreparation.CapturedLevel level in request.Levels)
            if (!SourcesCurrent(level.Availability, level.Support, sources, context, compareValues))
                return false;
        return true;
    }

    /// <summary>Checks the availability and live source data behind a synchronous field.</summary>
    internal static bool SourcesCurrent(TileWaterTriangleOutcome outcome,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context) =>
        SourcesCurrent(outcome.Availability, outcome.Supporting, sources, context);

    static bool SourcesCurrent(TileWaterSourceStamp? availability, ReadOnlySpan<TileWaterTriangleOutcome.Support> support,
        Func<RegionCoord, TileGroundSurfaceSnapshot?> sources, in TileWaterSourceContext context,
        bool compareValues = true)
    {
        if (availability?.IsCurrent(context.Document, context.Registry) == false) return false;
        if (!compareValues) return true;
        using var fp = DeterministicFpScope.Enter();
        Span<uint> validation = stackalloc uint[TileGroundSurfaceAudit.StackValidationWords];
        scoped Span<uint> visited = default;
        TileGroundSurfaceSnapshot? previous = null;
        foreach (TileWaterTriangleOutcome.Support consumed in support)
        {
            TileGroundSurfaceSnapshot snapshot = consumed.Snapshot;
            if (!ReferenceEquals(snapshot, previous))
            {
                if (!ReferenceEquals(sources(snapshot.Id.Region), snapshot)) return false;
                previous = snapshot;
                int words = snapshot.SourceWitness.ValidationWordCount;
                visited = context.Reads is not null ? context.Reads.Visited(snapshot.SourceWitness)
                    : words <= validation.Length ? validation[..words] : new uint[words];
                if (context.Reads is null) visited.Clear();
            }
            if (!snapshot.SourceWitness.IsRangeCurrent(consumed.Range, context.Document, context.Catalogs,
                context.Options, visited, context.Reads)) return false;
        }
        return true;
    }
}
