namespace KhaozEngine.TileWorld;

/// <summary>A region as it stood at the start of a step. The next write to any part of it copies that part first.</summary>
internal sealed class TileRegionMark
{
    /// <summary>The planes, lowest first, with the layers that stood in them and the block of each layer.</summary>
    internal required TilePlaneMark[] Planes { get; init; }
    internal required TileListMark<TileObject, TileObjectValues> Objects { get; init; }
    internal required TileListMark<TileMarker, TileMarkerValues> Markers { get; init; }
}

/// <summary>One plane of a mark. The six slots are in the order of <see cref="TilePlaneData.MarkLayers"/>.</summary>
internal readonly record struct TilePlaneMark(TilePlaneData Plane, object?[] Layers, TileNativeBlock?[] Blocks);

/// <summary>The values of an object at one moment. Never changes, and the object keeps it until one of its setters runs.</summary>
internal sealed record TileObjectValues(long Id, string ArchetypeId, int X, int Z, int Plane, int Rotation, TileTagValues? Tags);

/// <summary>The values of a marker at one moment.</summary>
internal sealed record TileMarkerValues(string Name, int X, int Z, int Plane, TileTagValues? Tags);

/// <summary>The list that held the tags and what it held. Null tags and an empty list stay two things.</summary>
internal sealed record TileTagValues(TileList<string> List, string[] Items)
{
    internal static TileTagValues? Mark(TileList<string>? tags) => tags is null ? null : new(tags, tags.ToArray());
}

/// <summary>A region of the world with what a step has to put back beside its content.</summary>
internal readonly record struct TileRegionStart(TileRegion Region, TileRegionMark Mark, ulong JoinedAt, ulong ChangedAt, ulong EditedAt, bool Dirty);

public sealed partial class TileRegion
{
    private TileRegionMark? _stepMark;
    private ulong _markedForStep;

    /// <summary>Whether the running step has this region already, or none has to have it.</summary>
    internal bool IsNoted => World is not { } world || _markedForStep == world.StepMarkVersion;

    internal void BeforeWrite(bool content = true)
    {
        if (World is not { } world) return;
        world.ReserveRegionWrite(this);
        if (content) world.NoteSavedRegion(Coord);
        if (_markedForStep == world.StepMarkVersion) return;
        world.Step?.NoteWriting(this);
        // A completed step still leaves its first subsequent write on a marked block.
        Mark();
        _markedForStep = world.StepMarkVersion;
    }

    /// <summary>The mark of this state, made once. The first write after it drops it, in <see cref="TileRegion.Touch"/>.</summary>
    internal TileRegionMark Mark()
    {
        if (_stepMark is { } mark) return mark;
        var planes = new TilePlaneMark[_planes.Length];
        for (int i = 0; i < planes.Length; i++) planes[i] = _planes[i].Mark();
        return _stepMark = new()
        {
            Planes = planes,
            Objects = ObjectRows.MarkForStep(static item => item.MarkValues()),
            Markers = MarkerRows.MarkForStep(static item => item.MarkValues()),
        };
    }

    internal TileRegionStart CaptureStart() => new(this, Mark(), JoinedAt, ChangedAt, EditedAt, Dirty);

    internal bool NeedsRollback(TileRegionStart start) =>
        !ReferenceEquals(_stepMark, start.Mark) || ChangedAt != start.ChangedAt || JoinedAt != start.JoinedAt;

    internal void ReleasePlacements(TileRegionMark mark)
    {
        foreach (var plane in _planes) plane.Region = null;
        if (!ObjectRows.KeptStepMark(mark.Objects)) ObjectRows.ClearForRollback();
        if (!MarkerRows.KeptStepMark(mark.Markers)) MarkerRows.ClearForRollback();
    }

    internal void PutBack(TileRegionMark mark, TileRollbackItems items)
    {
        for (int i = 0; i < _planes.Length; i++)
        {
            var plane = items.Get(mark.Planes[i].Plane);
            plane.PutBack(mark.Planes[i], items);
            plane.Region = this;
            _planes[i] = plane;
        }
        if (!ObjectRows.KeptStepMark(mark.Objects)) RestoreObjects(mark.Objects, items);
        if (!MarkerRows.KeptStepMark(mark.Markers)) RestoreMarkers(mark.Markers, items);
        _stepMark = null;
    }

    private void RestoreObjects(TileListMark<TileObject, TileObjectValues> mark, TileRollbackItems items)
    {
        for (int i = 0; i < mark.Count; i++)
        {
            var item = items.Get(mark[i].Item);
            var values = mark[i].Value;
            item.PutBack(values, items.PutBackTags(values.Tags));
            ObjectRows.PutBack(item);
        }
        ObjectRows.PutBackBlock(mark.Rows);
    }

    private void RestoreMarkers(TileListMark<TileMarker, TileMarkerValues> mark, TileRollbackItems items)
    {
        for (int i = 0; i < mark.Count; i++)
        {
            var item = items.Get(mark[i].Item);
            var values = mark[i].Value;
            item.PutBack(values, items.PutBackTags(values.Tags));
            MarkerRows.PutBack(item);
        }
        MarkerRows.PutBackBlock(mark.Rows);
    }

    internal void PutBackTimes(TileRegionStart start, TileWorldDocument? world)
    {
        World = null;
        Dirty = start.Dirty;
        (World, JoinedAt, ChangedAt, EditedAt) = (world, start.JoinedAt, start.ChangedAt, start.EditedAt);
        _markedForStep = world?.StepMarkVersion ?? 0;
    }
}
