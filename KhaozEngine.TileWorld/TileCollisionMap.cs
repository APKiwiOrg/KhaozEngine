using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Per-region-plane collision storage with world-coordinate access. Not persisted: derived at load
/// and after each edit by <see cref="TileCollisionBaker"/>. Reads outside storage answer
/// <see cref="TileCollisionFlags.Blocked"/>, so an unloaded region is a wall rather than a void, and an
/// <see cref="Or"/> outside storage is DROPPED, so a mirrored wall edge or a footprint spilling past the tracked
/// world cannot allocate a region and turn the whole of it walkable. <see cref="EnsureRegion"/> is the only
/// public way to add storage.</summary>
public sealed class TileCollisionMap
{
    readonly Dictionary<RegionCoord, ushort[][]> _regions = new();
    readonly TileCollisionMap? _source;
    readonly List<TileCollisionChange>? _structure;
    int _peakCount;
    TileWorldDocument? _editingWorld;
    bool _held;
    int _draftReservation;
    object? _mirrorStart;
    TileMapMirror? _nativeMirror;

    /// <summary>Null until the first comparison read, so until then an edit only tests it.</summary>
    internal TileMapMirror? NativeMirror => _nativeMirror;
    internal TileMapMirror StartNativeMirror()
    {
        lock (LazyInitializer.EnsureInitialized(ref _mirrorStart))
        {
            if (_nativeMirror is { } existing) return existing;
            var mirror = new TileMapMirror(this);
            mirror.ReserveChanges(_draftReservation);
            return _nativeMirror = mirror;
        }
    }

    /// <summary>Planes each region of this map carries, fixed at construction.</summary>
    public int PlaneCount { get; }
    /// <summary>Every region that currently has storage.</summary>
    public IReadOnlyCollection<RegionCoord> Regions => _regions.Keys;

    /// <summary>Builds an empty map whose regions each hold planeCount planes.</summary>
    public TileCollisionMap(int planeCount)
    {
        if (planeCount < 1) throw new ArgumentOutOfRangeException(nameof(planeCount));
        PlaneCount = planeCount;
    }

    internal TileCollisionMap(TileCollisionMap source) : this(source.PlaneCount)
    {
        _source = source;
        _structure = [];
        _regions = new(source._regions);
        _peakCount = _regions.Count;
    }

    internal void BindEditingWorld(TileWorldDocument document) => _editingWorld = document;

    internal void Hold(bool held)
    {
        _held = held;
        if (!held) _draftReservation = 0;
    }

    internal void ThrowIfHeld()
    {
        if (_held)
            throw new TileWorldException(TileWorldRefusal.StepRunning,
                "Cannot write into the collision map while an edit step is running.");
        _editingWorld?.ThrowIfStepRuns();
    }

    /// <summary>True when this region has storage (an absent one reads as blocked).</summary>
    public bool HasRegion(RegionCoord c) => _regions.ContainsKey(c);

    /// <summary>Allocates zeroed storage for the region, or leaves it alone when it already has some.</summary>
    public void EnsureRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (_regions.ContainsKey(c)) return;
        ushort[][] planes = NewStorage();
        _nativeMirror?.Record(c);
        _regions.Add(c, planes);
        if (_structure is not null)
        {
            _structure.Add(new(c, planes));
            _peakCount = Math.Max(_peakCount, _regions.Count);
        }
    }

    /// <summary>Zeroed flags for one region of this map, not stored yet.</summary>
    internal ushort[][] NewStorage()
    {
        var planes = new ushort[PlaneCount][];
        for (int p = 0; p < PlaneCount; p++) planes[p] = new ushort[TileRegion.TileCount];
        return planes;
    }

    /// <summary>Drops the region's storage, so its tiles read as blocked again.</summary>
    public void RemoveRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (_nativeMirror is { } mirror && _regions.ContainsKey(c)) mirror.Record(c);
        if (_regions.Remove(c)) _structure?.Add(new(c, null));
    }

    /// <summary>Applies a batch that was prepared on this map, or throws before any region or mark changes.</summary>
    internal void Install(TileCollisionBatch batch)
    {
        _nativeMirror?.Reserve(batch);
        _regions.EnsureCapacity(batch.PeakCount);
        InstallReserved(batch.Changes);
    }

    internal TileCollisionBatch DraftChanges()
    {
        var changes = new List<TileCollisionChange>(_structure!);
        foreach (var (region, copy) in _regions)
            if (_source!.Planes(region) is { } original && !ReferenceEquals(copy, original))
                changes.Add(new(region, copy));
        return new([.. changes], _peakCount, 0);
    }

    internal void ReserveDraft(TileCollisionBatch batch)
    {
        _regions.EnsureCapacity(batch.PeakCount);
        lock (LazyInitializer.EnsureInitialized(ref _mirrorStart))
        {
            _nativeMirror?.ReserveChanges(batch.Changes.Length);
            _draftReservation = batch.Changes.Length;
        }
    }

    internal void InstallReserved(TileCollisionChange[] changes)
    {
        foreach (TileCollisionChange change in changes) _nativeMirror?.Record(change.Region);
        foreach ((RegionCoord region, ushort[][]? planes) in changes)
            if (planes is null) _regions.Remove(region);
            else _regions[region] = planes;
    }

    /// <summary>The flags of a stored region by plane and tile index, or null. The mirror does not see a write to them.</summary>
    internal ushort[][]? Planes(RegionCoord c) => _regions.GetValueOrDefault(c);

    /// <summary>Flags at this world tile, <see cref="TileCollisionFlags.Blocked"/> when the region has no
    /// storage or the plane is out of range.</summary>
    public TileCollisionFlags Get(int x, int z, int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) return TileCollisionFlags.Blocked;
        if (!_regions.TryGetValue(RegionCoord.Of(x, z), out ushort[][]? planes)) return TileCollisionFlags.Blocked;
        return (TileCollisionFlags)planes[plane][Index(x, z)];
    }

    /// <summary>Adds flags at this world tile, or does nothing when the region has no storage.</summary>
    public void Or(int x, int z, int plane, TileCollisionFlags flags)
    {
        ThrowIfHeld();
        RequirePlane(plane);
        RegionCoord c = RegionCoord.Of(x, z);
        if (!_regions.TryGetValue(c, out ushort[][]? planes)) return;
        int index = Index(x, z);
        ushort stored = planes[plane][index];
        ushort combined = (ushort)(stored | (ushort)flags);
        if (combined == stored) return;
        _nativeMirror?.Record(c);
        WritablePlane(c, planes, plane)[index] = combined;
    }

    /// <summary>Zeroes every tile of the rect on the plane, in regions that have storage.</summary>
    public void Clear(TileRect rect, int plane)
    {
        ThrowIfHeld();
        RequirePlane(plane);
        TileMapMirror? mirror = _nativeMirror;
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++)
            {
                RegionCoord c = RegionCoord.Of(x, z);
                if (!_regions.TryGetValue(c, out ushort[][]? planes)) continue;
                int index = Index(x, z);
                if (planes[plane][index] == 0) continue;
                mirror?.Record(c);
                WritablePlane(c, planes, plane)[index] = 0;
            }
    }

    /// <summary>Puts the ground of a stored region back under one mask of tiles for each row, from row z on.</summary>
    internal void WriteGround(TileRegion region, int plane, int z, ReadOnlySpan<ulong> rows)
    {
        ushort[][] planes = _regions[region.Coord];
        ushort[] flags = planes[plane];
        bool writable = false;
        TilePlaneData ground = region.Plane(plane);
        TileLayer<ushort>? underlay = ground.Underlay;
        TileLayer<byte>? settings = ground.Settings;
        using var materials = underlay is null ? default : underlay.Read();
        using var authored = settings is null ? default : settings.Read();
        ReadOnlySpan<ushort> materialValues = materials.Values;
        ReadOnlySpan<byte> settingValues = authored.Values;
        for (int row = 0; row < rows.Length; row++)
            for (ulong tiles = rows[row]; tiles != 0; tiles &= tiles - 1)
            {
                int i = TilePlaneData.Index(BitOperations.TrailingZeroCount(tiles), z + row);
                bool blocked = underlay is null || materialValues[i] == 0 ||
                    (settings is not null && (settingValues[i] & (byte)TileSettings.Blocked) != 0);
                ushort baked = blocked ? (ushort)TileCollisionFlags.Blocked : (ushort)0;
                if (flags[i] == baked) continue;
                if (!writable)
                {
                    _nativeMirror?.Record(region.Coord);
                    flags = WritablePlane(region.Coord, planes, plane);
                    writable = true;
                }
                flags[i] = baked;
            }
    }

    ushort[] WritablePlane(RegionCoord region, ushort[][] planes, int plane)
    {
        if (_source?.Planes(region) is not { } original) return planes[plane];
        if (ReferenceEquals(planes, original)) _regions[region] = planes = (ushort[][])original.Clone();
        if (ReferenceEquals(planes[plane], original[plane])) planes[plane] = (ushort[])original[plane].Clone();
        return planes[plane];
    }

    internal void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane));
    }

    static int Index(int x, int z) =>
        TilePlaneData.Index(RegionCoord.FloorMod(x, TileRegion.Size), RegionCoord.FloorMod(z, TileRegion.Size));
}
