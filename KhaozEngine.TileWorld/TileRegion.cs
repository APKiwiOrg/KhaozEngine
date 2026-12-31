using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>One 64x64 map square: N planes of dense layers plus the objects and markers anchored inside it.
/// The streaming unit on every head and the file unit on disk.</summary>
public sealed partial class TileRegion
{
    /// <summary>Tiles along one edge of a region.</summary>
    public const int Size = 64;
    /// <summary>Tiles in one plane of a region.</summary>
    public const int TileCount = Size * Size;

    private readonly TilePlaneData[] _planes;

    /// <summary>Which region this is.</summary>
    public RegionCoord Coord { get; }
    /// <summary>One entry per plane, lowest first, never null and never resized.</summary>
    public TilePlanes Planes { get; }
    /// <summary>Objects anchored in this region, each held by one list at a time.</summary>
    public TileList<TileObject> Objects => ObjectRows.List;
    /// <summary>Markers in this region, each held by one list at a time.</summary>
    public TileList<TileMarker> Markers => MarkerRows.List;
    /// <summary>Set by the document's editing methods and cleared by a save. Only dirty regions are rewritten.</summary>
    public bool Dirty
    {
        get;
        set
        {
            // Outside of a step nothing takes the flag back, and a save clears it when it must not fail any more.
            if (World?.Step is not null && !IsNoted) BeforeWrite(content: false);
            field = value;
            World?.NoteDirtyWrite();
        }
    }

    /// <summary>The world that holds the region, or null outside of one.</summary>
    internal TileWorldDocument? World { get; private set; }
    internal LinkedListNode<TileRegion>? ChangeNode { get; set; }
    internal TileRegionTable.Entry? OrderEntry { get; set; }
    /// <summary>The time at which the region joined <see cref="World"/>.</summary>
    internal ulong JoinedAt { get; private set; }
    /// <summary>The time of the last change that C++ has to hear about.</summary>
    internal ulong ChangedAt { get; private set; }
    /// <summary>The time of the last change that a file has to get. Zero for a region as it was read.</summary>
    internal ulong EditedAt { get; private set; }

    internal TileObjectRows ObjectRows { get; }
    internal TileMarkerRows MarkerRows { get; }

    /// <summary>Builds an empty region with planeCount planes of unallocated layers.</summary>
    public TileRegion(RegionCoord coord, int planeCount)
    {
        if (planeCount < 1) throw new ArgumentOutOfRangeException(nameof(planeCount));
        Coord = coord;
        _planes = new TilePlaneData[planeCount];
        for (int i = 0; i < planeCount; i++) _planes[i] = new() { Region = this };
        Planes = new(this, _planes);
        ObjectRows = new(this);
        MarkerRows = new(this);
    }

    /// <summary>The layers of plane p, or <see cref="ArgumentOutOfRangeException"/> when p is out of range.</summary>
    public TilePlaneData Plane(int p)
    {
        if ((uint)p >= (uint)_planes.Length) throw new ArgumentOutOfRangeException(nameof(p), $"plane {p} is outside 0..{_planes.Length - 1}");
        return _planes[p];
    }

    /// <summary>Trims every plane using its own index.</summary>
    public void Trim()
    {
        for (int i = 0; i < _planes.Length; i++) _planes[i].Trim(i);
    }

    /// <summary>Counts a change of the region. Outside of a world it does nothing, because joining one counts.</summary>
    internal void Touch()
    {
        _stepMark = null;
        if (World is not { } world) return;
        EditedAt = ChangedAt = world.TickAuthored();
        world.RegionChanged(this);
    }

    /// <summary>The same for a change that leaves the file as it is.</summary>
    internal void TouchKeepingFile()
    {
        _stepMark = null;
        if (World is not { } world) return;
        ChangedAt = world.Tick();
        world.RegionChanged(this);
    }

    /// <summary>The region joins a world, which counts as a change, or leaves it.</summary>
    internal void SetWorld(TileWorldDocument? world, TileArrival arrival)
    {
        World = world;
        if (world is null) return;
        _markedForStep = world.StepMarkVersion;
        JoinedAt = ChangedAt = arrival == TileArrival.Loaded ? world.Tick() : world.TickAuthored();
        EditedAt = arrival == TileArrival.Loaded ? 0 : JoinedAt;
        if (arrival == TileArrival.Loaded)
        {
            foreach (var plane in _planes)
                plane.MarkLayers();
            ObjectRows.Mark();
            MarkerRows.Mark();
        }
    }
}

/// <summary>How a region came into its world.</summary>
internal enum TileArrival
{
    /// <summary>New, or put back after a delete. The file does not have it.</summary>
    Made,
    /// <summary>Read from its file.</summary>
    Loaded,
}
