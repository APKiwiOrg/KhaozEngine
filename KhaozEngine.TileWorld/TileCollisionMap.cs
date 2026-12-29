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
    readonly Dictionary<RegionCoord, TileNativeBlock?> _regions = new();
    readonly TileCollisionMap? _source;
    readonly List<TileCollisionChange>? _structure;
    int _draftCount, _peakCount;
    TileWorldDocument? _editingWorld;
    bool _held;
    int _draftReservation, _bakeReservations;
    object? _mirrorStart;
    TileMapMirror? _nativeMirror;
    TileLiveCollisionMap? _live;
    ulong _bakeRevision, _nextBakeRevision;

    internal ulong BakeRevision => _bakeRevision;

    internal TileLiveCollisionMap Live
    {
        get
        {
            if (_source is not null) throw new InvalidOperationException("A collision draft has no live view.");
            return Volatile.Read(ref _live) ?? LazyInitializer.EnsureInitialized(ref _live, () => new(PlaneCount));
        }
    }

    /// <summary>Null until the first comparison read, so until then an edit only tests it.</summary>
    internal TileMapMirror? NativeMirror => _nativeMirror;
    internal TileMapMirror StartNativeMirror()
    {
        lock (LazyInitializer.EnsureInitialized(ref _mirrorStart))
        {
            if (_nativeMirror is { } existing) return existing;
            var mirror = new TileMapMirror(this);
            mirror.ReserveChanges(checked(_draftReservation + _bakeReservations));
            return _nativeMirror = mirror;
        }
    }

    /// <summary>Planes each region of this map carries, fixed at construction.</summary>
    public int PlaneCount { get; }
    /// <summary>Every region that currently has storage.</summary>
    public IReadOnlyCollection<RegionCoord> Regions => _source is null ? _regions.Keys : DraftRegionKeys();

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
        _peakCount = _draftCount = source.Regions.Count;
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
    public bool HasRegion(RegionCoord c) => Block(c) is not null;

    /// <summary>Allocates zeroed storage for the region, or leaves it alone when it already has some.</summary>
    public void EnsureRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (HasRegion(c)) return;
        if (_structure is not null)
        {
            var flags = NewStorage();
            _structure.Add(new(c, flags));
            _regions[c] = flags;
            _peakCount = Math.Max(_peakCount, ++_draftCount);
            return;
        }

        _regions.EnsureCapacity(checked(_regions.Count + 1));
        TileMapMirror? mirror = _nativeMirror;
        mirror?.ReserveRecord();
        var block = NewStorage();
        Live.SetRegion(c, block);
        mirror?.Record(c);
        _regions.Add(c, block);
        RecordBakeWrite();
    }

    /// <summary>Zeroed flags for one region of this map, not stored yet.</summary>
    internal unsafe TileNativeBlock NewStorage() =>
        new(TileBlockKind.Shorts, checked(PlaneCount * TileRegion.TileCount), null);

    /// <summary>Drops the region's storage, so its tiles read as blocked again.</summary>
    public void RemoveRegion(RegionCoord c)
    {
        ThrowIfHeld();
        if (!HasRegion(c)) return;
        if (_structure is not null)
        {
            _structure.Add(new(c, null));
            _regions[c] = null;
            _draftCount--;
            return;
        }

        TileMapMirror? mirror = _nativeMirror;
        mirror?.ReserveRecord();
        Live.SetRegion(c, null);
        mirror?.Record(c);
        _regions.Remove(c);
        RecordBakeWrite();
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
        foreach (var (region, flags) in _regions)
            if (flags is not null && _source!.HasRegion(region))
                changes.Add(new(region, flags));
        return new([.. changes], _peakCount, 0);
    }

    IReadOnlyCollection<RegionCoord> DraftRegionKeys()
    {
        var ordered = new Dictionary<RegionCoord, byte>();
        foreach (var region in _source!.Regions) ordered.Add(region, 0);
        foreach (var change in _structure!)
            if (change.Flags is null) ordered.Remove(change.Region);
            else ordered.Add(change.Region, 0);
        return ordered.Keys;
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
        if (changes.Length == 0) return;
        Live.SetRegions(changes);
        foreach (TileCollisionChange change in changes) _nativeMirror?.Record(change.Region);
        foreach ((RegionCoord region, TileNativeBlock? flags) in changes)
            if (flags is null) _regions.Remove(region);
            else _regions[region] = flags;
        RecordBakeWrite();
    }

    internal ulong ReserveNativeBake(int peakCount, int marks)
    {
        _regions.EnsureCapacity(peakCount);
        lock (LazyInitializer.EnsureInitialized(ref _mirrorStart))
        {
            int reserved = checked(_bakeReservations + marks);
            _nativeMirror?.ReserveChanges(reserved);
            _bakeReservations = reserved;
        }
        return ++_nextBakeRevision;
    }

    internal void ReleaseNativeBake(int marks)
    {
        lock (_mirrorStart!) _bakeReservations -= marks;
    }

    internal void ApplyNativeBake(ReadOnlySpan<TileCollisionChange> changes, ReadOnlySpan<RegionCoord> marks, ulong revision)
    {
        foreach ((RegionCoord region, TileNativeBlock? flags) in changes)
            if (flags is null) _regions.Remove(region);
            else _regions[region] = flags;
        foreach (RegionCoord region in marks) _nativeMirror?.Record(region);
        _bakeRevision = revision;
    }

    private void RecordBakeWrite() => _bakeRevision = ++_nextBakeRevision;

    /// <summary>The region's flag storage, or null when the region is absent.</summary>
    internal TileNativeBlock? Block(RegionCoord c)
    {
        if (_regions.TryGetValue(c, out var flags)) return flags;
        return _source?.Block(c);
    }

    /// <summary>Flags at this world tile, <see cref="TileCollisionFlags.Blocked"/> when the region has no
    /// storage or the plane is out of range.</summary>
    public TileCollisionFlags Get(int x, int z, int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) return TileCollisionFlags.Blocked;
        var flags = Block(RegionCoord.Of(x, z));
        return flags is null ? TileCollisionFlags.Blocked
            : (TileCollisionFlags)TileCollisionFlagsView.Read(flags, Index(x, z, plane));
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
        _nativeMirror?.Record(c);
        TileCollisionFlagsView.Write(WritableBlock(c, block), index, combined);
        RecordBakeWrite();
    }

    /// <summary>Zeroes every tile of the rect on the plane, in regions that have storage.</summary>
    public void Clear(TileRect rect, int plane)
    {
        ThrowIfHeld();
        RequirePlane(plane);
        TileMapMirror? mirror = _nativeMirror;
        bool changed = false;
        for (int z = rect.Z; z < rect.Z1; z++)
            for (int x = rect.X; x < rect.X1; x++)
            {
                RegionCoord c = RegionCoord.Of(x, z);
                if (Block(c) is not { } block) continue;
                int index = Index(x, z, plane);
                if (TileCollisionFlagsView.Read(block, index) == 0) continue;
                mirror?.Record(c);
                TileCollisionFlagsView.Write(WritableBlock(c, block), index, 0);
                changed = true;
            }
        if (changed) RecordBakeWrite();
    }

    /// <summary>Puts the ground of a stored region back under one mask of tiles for each row, from row z on.</summary>
    internal void WriteGround(TileRegion region, int plane, int z, ReadOnlySpan<ulong> rows)
    {
        var block = Block(region.Coord) ?? throw new KeyNotFoundException();
        using var held = new TileCollisionFlagsView(block);
        Span<ushort> flags = held.Plane(plane);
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
                    block = WritableBlock(region.Coord, block);
                    flags = new TileCollisionFlagsView(block).Plane(plane);
                    writable = true;
                    RecordBakeWrite();
                }
                Volatile.Write(ref flags[i], baked);
            }
        GC.KeepAlive(block);
    }

    TileNativeBlock WritableBlock(RegionCoord region, TileNativeBlock block)
    {
        if (_source is null || _regions.ContainsKey(region)) return block;
        return _regions[region] = block.Copy();
    }

    internal void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane));
    }

    static int Index(int x, int z, int plane) =>
        plane * TileRegion.TileCount + TilePlaneData.Index(x & (TileRegion.Size - 1), z & (TileRegion.Size - 1));
}
