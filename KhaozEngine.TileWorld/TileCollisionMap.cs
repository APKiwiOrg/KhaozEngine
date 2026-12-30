using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Per-region-plane collision storage with world-coordinate access. Not persisted: derived at load
/// and after each edit by <see cref="TileCollisionBaker"/>. Reads outside storage answer
/// <see cref="TileCollisionFlags.Blocked"/>, so an unloaded region is a wall rather than a void, and an
/// <see cref="Or"/> outside storage is DROPPED, so a mirrored wall edge or a footprint spilling past the tracked
/// world cannot allocate a region and turn the whole of it walkable. <see cref="EnsureRegion"/> is the only
/// public way to add storage. Several threads may read while one writes.</summary>
public sealed class TileCollisionMap
{
    readonly TileCollisionRegions _regions = new();
    TileWorldDocument? _editingWorld;
    bool _held;
    TileLiveCollisionMap? _live;
    ulong _nextRevision;

    /// <summary>The state of the regions and flags, which an edit that goes back restores.</summary>
    internal ulong Revision { get; private set; }

    internal TileLiveCollisionMap Live =>
        Volatile.Read(ref _live) ?? LazyInitializer.EnsureInitialized(ref _live, () => new(PlaneCount));

    /// <summary>Planes each region of this map carries, fixed at construction.</summary>
    public int PlaneCount { get; }
    /// <summary>Every region that currently has storage. A walk keeps the regions it began with.</summary>
    public IReadOnlyCollection<RegionCoord> Regions { get; }

    /// <summary>Builds an empty map whose regions each hold planeCount planes.</summary>
    public TileCollisionMap(int planeCount)
    {
        if (planeCount < 1) throw new ArgumentOutOfRangeException(nameof(planeCount));
        PlaneCount = planeCount;
        Regions = new RegionView(this);
    }

    internal void BindEditingWorld(TileWorldDocument document) => _editingWorld = document;

    /// <summary>While the history holds a map, every public write to it is refused with <see cref="TileWorldRefusal.StepRunning"/>.</summary>
    internal void Hold(bool held) => _held = held;

    internal void ThrowIfHeld()
    {
        if (_held)
            throw new TileWorldException(TileWorldRefusal.StepRunning,
                "Cannot write into the collision map while an edit step is running.");
        _editingWorld?.ThrowIfStepRuns();
    }

    /// <summary>True when this region has storage (an absent one reads as blocked).</summary>
    public bool HasRegion(RegionCoord c) => Block(c) is not null;

    /// <summary>Allocates zeroed storage for the region, or leaves it alone when it already has some.</summary>
    public void EnsureRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (HasRegion(c)) return;
        var block = NewStorage();
        var change = _regions.Prepare([new(c, block)]);
        using (_regions.Hold())
        {
            Live.SetRegion(c, block);
            _regions.Apply(change);
        }
        RecordWrite();
    }

    unsafe TileNativeBlock NewStorage() => new(TileBlockKind.Shorts, checked(PlaneCount * TileRegion.TileCount), null);

    /// <summary>Drops the region's storage, so its tiles read as blocked again.</summary>
    public void RemoveRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (!HasRegion(c)) return;
        var change = _regions.Prepare([new(c, null)]);
        using (_regions.Hold())
        {
            Live.SetRegion(c, null);
            _regions.Apply(change);
        }
        RecordWrite();
    }

    /// <summary>Takes the baked regions into a new map.</summary>
    internal void Install(TileCollisionChange[] regions)
    {
        if (regions.Length == 0) return;
        var changes = _regions.Prepare(regions);
        using (_regions.Hold())
        {
            Live.SetRegions(regions);
            _regions.Apply(changes);
        }
        RecordWrite();
    }

    /// <summary>Makes what an edit needs to change the regions and to take that back.</summary>
    internal (TileCollisionRegions.Change[] Forward, TileCollisionRegions.Change[] Back) PrepareEdit(
        ReadOnlySpan<TileCollisionChange> changes) => (_regions.Prepare(changes), _regions.PrepareReturn(changes));

    /// <summary>The revision that the map has once a prepared edit is published.</summary>
    internal ulong ReserveEdit() => ++_nextRevision;

    /// <summary>What an exchange takes before C++ makes it, so that following it cannot fail.</summary>
    internal Lock.Scope HoldRegions() => _regions.Hold();

    /// <summary>Follows an exchange that native code has made.</summary>
    internal void ApplyEdit(TileCollisionRegions.Change[] changes, ulong revision)
    {
        _regions.Apply(changes);
        Revision = revision;
    }

    void RecordWrite() => Revision = ++_nextRevision;

    /// <summary>The region's flag storage, or null when the region is absent.</summary>
    internal TileNativeBlock? Block(RegionCoord c) => _regions.Find(c)?.Flags;

    /// <summary>Flags at this world tile, <see cref="TileCollisionFlags.Blocked"/> when the region has no
    /// storage or the plane is out of range.</summary>
    public TileCollisionFlags Get(int x, int z, int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) return TileCollisionFlags.Blocked;
        var region = _regions.Find(RegionCoord.Of(x, z));
        return region is null ? TileCollisionFlags.Blocked : (TileCollisionFlags)region.Read(Index(x, z, plane));
    }

    /// <summary>Adds flags at this world tile, or does nothing when the region has no storage.</summary>
    public void Or(int x, int z, int plane, TileCollisionFlags flags)
    {
        ThrowIfHeld();
        RequirePlane(plane);
        RegionCoord c = RegionCoord.Of(x, z);
        if (Block(c) is not { } block) return;
        int index = Index(x, z, plane);
        ushort stored = TileCollisionFlagsView.Read(block, index);
        ushort combined = (ushort)(stored | (ushort)flags);
        if (combined == stored) return;
        TileCollisionFlagsView.Write(block, index, combined);
        RecordWrite();
    }

    /// <summary>Zeroes every tile of the rect on the plane, in regions that have storage.</summary>
    public void Clear(TileRect rect, int plane)
    {
        ThrowIfHeld();
        RequirePlane(plane);
        bool changed = false;
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++)
            {
                RegionCoord c = RegionCoord.Of(x, z);
                if (Block(c) is not { } block) continue;
                int index = Index(x, z, plane);
                if (TileCollisionFlagsView.Read(block, index) == 0) continue;
                TileCollisionFlagsView.Write(block, index, 0);
                changed = true;
            }
        if (changed) RecordWrite();
    }

    void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane));
    }

    static int Index(int x, int z, int plane) =>
        plane * TileRegion.TileCount + TilePlaneData.Index(x & (TileRegion.Size - 1), z & (TileRegion.Size - 1));

    sealed class RegionView(TileCollisionMap map) : IReadOnlyCollection<RegionCoord>
    {
        public int Count => map._regions.Count;
        public IEnumerator<RegionCoord> GetEnumerator() => ((IEnumerable<RegionCoord>)map._regions.Keys()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
