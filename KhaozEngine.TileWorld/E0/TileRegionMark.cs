using System;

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

/// <summary>A list of a mark: the items in their order and the values that each of them had.</summary>
internal sealed class TileListMark<TItem, TValues>(TItem[] items, TValues[] values) where TItem : class where TValues : class
{
    internal TItem[] Items { get; } = items;
    internal TValues[] Values { get; } = values;
}

/// <summary>The values of an object at one moment. Never changes, and the object keeps it until one of its setters runs.</summary>
internal sealed record TileObjectValues(long Id, string ArchetypeId, int X, int Z, int Plane, int Rotation, TileTagValues? Tags);

/// <summary>The values of a marker at one moment.</summary>
internal sealed record TileMarkerValues(string Name, int X, int Z, int Plane, TileTagValues? Tags);

/// <summary>The list that held the tags and what it held. Null tags and an empty list stay two things.</summary>
internal sealed record TileTagValues(TileList<string> List, string[] Items);

/// <summary>A region of the world with what a step has to put back beside its content.</summary>
internal readonly record struct TileRegionStart(TileRegion Region, TileRegionMark Mark, ulong JoinedAt, ulong ChangedAt, ulong EditedAt, bool Dirty);

public sealed partial class TileRegionPart
{
    /// <summary>The mark of this state, made once. The first write after it drops it, in <see cref="TileRegion.Touch"/>.</summary>
    internal TileRegionMark Mark() => throw null!;

    /// <summary>Takes the content of a mark over. The same instances stand where they stood, with the values that they had.</summary>
    internal void PutBack(TileRegionMark mark) => throw null!;
}
