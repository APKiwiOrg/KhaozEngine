using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldDocument
{
    /// <summary>Takes the current value of the allocator, which a file can have left at a used id, and advances it.</summary>
    public long AllocateObjectId()
    {
        long id = NextObjectId;
        NextObjectId = IdAfter(id);
        return id;
    }

    private long IdAfter(long id) => Step is null ? unchecked(id + 1) : checked(id + 1);

    /// <summary>Places a new object in the region holding (x, z). It takes the next id, and an id in use is refused and passed over.</summary>
    public TileObject AddObject(string archetypeId, int x, int z, int plane, int rotation, IEnumerable<string>? tags = null) =>
        AddObjectCore(null, archetypeId, x, z, plane, rotation, tags);

    /// <summary>Inserts an object at a GIVEN id, the re-add half of an undoable place or delete: an object has
    /// to come back with the id it left with, or every reference to it (a marker's tag, a quest hook, a saved
    /// region file) points at nothing after one undo. Throws when the id is already in use, and pulls
    /// <see cref="NextObjectId"/> past the id so a later fresh allocation cannot collide with it. The allocator
    /// is never pulled BACK, which is why a redo can re-add the same id safely.</summary>
    /// <exception cref="TileWorldException"><see cref="TileWorldRefusal.ObjectIdDuplicate"/> with
    /// <see cref="TileWorldException.ObjectId"/> when the id is already in use.</exception>
    internal TileObject AddObjectWithId(long id, string archetypeId, int x, int z, int plane, int rotation, IEnumerable<string>? tags) =>
        AddObjectCore(id, archetypeId, x, z, plane, rotation, tags);

    private TileObject AddObjectCore(long? requestedId, string archetypeId, int x, int z, int plane, int rotation, IEnumerable<string>? tags)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archetypeId);
        RequirePlane(plane);
        long id = requestedId ?? NextObjectId;
        if (requestedId.HasValue) RequireFreeObjectId(id, allocated: false);
        TileRegion region = RequireRegion(x, z);
        if (!requestedId.HasValue) RequireFreeObjectId(id, allocated: true);
        TileList<string>? copiedTags = null;
        if (tags is not null)
        {
            copiedTags = new(tags);
            // The caller's sequence can change the destination or take an id while it runs.
            RequirePlane(plane);
            id = requestedId ?? NextObjectId;
            RequireFreeObjectId(id, allocated: !requestedId.HasValue);
            region = RequireRegion(x, z);
        }
        var o = new TileObject
        {
            Id = id,
            ArchetypeId = archetypeId,
            X = x,
            Z = z,
            Plane = plane,
            Rotation = rotation & 3,
            Tags = copiedTags,
        };
        region.Objects.ReserveForAdd();
        _objectIndex.Reserve(1);
        if (id >= NextObjectId) NextObjectId = IdAfter(id);
        using (IndexingObjects()) region.Objects.Add(o);
        _objectIndex.Set(o, region, added: true);
        region.Dirty = true;
        return o;
    }

    internal void ReserveStampedObjectIds(int count) => _objectIndex.Reserve(count);

    internal void RequireFreeObjectId(long id, bool allocated)
    {
        _ = ReadObjectIndex(id, resolve: false, out var indexedRegion, out _);
        if (indexedRegion is null) return;
        var refusal = new TileWorldException(TileWorldRefusal.ObjectIdDuplicate, $"object {id} already exists") { ObjectId = id };
        // A file can carry an allocator that stands behind its ids. It has to move on, or it refuses for ever.
        if (allocated && (Step is null || id < long.MaxValue)) NextObjectId = IdAfter(id);
        throw refusal;
    }

    internal void RequireFreeReplayObjectId(long id)
    {
        if (TryReadCompleteObjectIndex(id, out var indexed))
        {
            if (indexed is { } entry) throw TileEditConflicts.Object(entry.Region.Coord, id);
        }
        else
            foreach (var region in LoadedRegions)
                foreach (var item in region.Objects.Items)
                    if (item.Id == id) throw TileEditConflicts.Object(region.Coord, id);
        if (EditMemory?.Unloaded(id) is { Count: > 0 } unloaded)
            throw TileEditConflicts.Object(unloaded.Region, id);
    }

    /// <summary>The object with this id, or null when no such object is indexed.</summary>
    public TileObject? FindObject(long id) => ReadObjectIndex(id, resolve: true, out _, out _)?.Item;

    /// <summary>Deletes the object. False when no such object is indexed.</summary>
    public bool RemoveObject(long id)
    {
        _ = ReadObjectIndex(id, resolve: false, out var region, out _);
        if (region is null) return false;
        _objectIndex.ReserveNotes(1);
        if (region.World == this)
        {
            using (IndexingObjects()) region.Objects.RemoveAll(o => o.Id == id);
            region.Dirty = true;
        }
        _objectIndex.Remove(id);
        return true;
    }

    /// <summary>Moves an object, re-homing it when the anchor crosses into another region (which must exist).</summary>
    /// <exception cref="TileWorldException"><see cref="TileWorldRefusal.ObjectMissing"/> carries
    /// <see cref="TileWorldException.ObjectId"/> for an absent id. After checking the destination region,
    /// <see cref="TileWorldRefusal.ObjectIndexStale"/> carries that id and the indexed
    /// <see cref="TileWorldException.Region"/> when the region no longer holds the object.</exception>
    public void MoveObject(long id, int x, int z, int plane)
    {
        RequirePlane(plane);
        var entry = ReadObjectIndex(id, resolve: true, out var indexedRegion, out _);
        if (indexedRegion is null)
            throw new TileWorldException(TileWorldRefusal.ObjectMissing, $"object {id} does not exist") { ObjectId = id };
        TileRegion to = RequireRegion(x, z);
        TileObject o = entry?.Item
            ?? throw new TileWorldException(TileWorldRefusal.ObjectIndexStale,
                $"object {id} is indexed to region {indexedRegion.Coord} but is not in it, the object index is stale. Call RebuildObjectIndex.")
            { ObjectId = id, Region = indexedRegion.Coord };
        TileRegion from = entry!.Value.Region;
        bool movedRegion = !ReferenceEquals(from, to);
        if (movedRegion)
        {
            to.Objects.ReserveForAdd();
            _objectIndex.ReserveNotes(1);
            using (IndexingObjects()) from.Objects.RemoveAt(o.Slot);
        }
        o.X = x;
        o.Z = z;
        o.Plane = plane;
        if (movedRegion)
        {
            using (IndexingObjects()) to.Objects.Add(o);
            to.Dirty = true;
            _objectIndex.Set(o, to, added: false);
        }
        from.Dirty = true;
    }

    /// <summary>Objects whose ANCHOR tile lies in the rect (footprints are the caller's business).</summary>
    public IEnumerable<TileObject> ObjectsIn(TileRect rect, int? plane = null)
    {
        foreach (TileRegion r in RegionsTouching(rect))
            foreach (TileObject o in r.Objects)
                if (rect.Contains(o.X, o.Z) && (plane is null || o.Plane == plane.Value)) yield return o;
    }

    /// <summary>Every object in every loaded region, in no particular order.</summary>
    public IEnumerable<TileObject> AllObjects() => _regions.Values.SelectMany(r => r.Objects);

    /// <summary>Places (or re-homes) the uniquely named marker. Validates the destination BEFORE dropping the
    /// old one, so a throw leaves the existing marker where it was rather than deleting it.
    /// <para>Marker names are unique across the WHOLE world, not just the part of it in memory. When this
    /// document came from a <see cref="TileWorldSource"/>, a name an unloaded region already carries is refused
    /// rather than authored into a second region that would collide the moment both were loaded (#788). A
    /// document with no source has no view of anything it does not hold, so it checks the loaded set alone.</para></summary>
    /// <exception cref="TileWorldException"><see cref="TileWorldRefusal.MarkerNameInUnloadedRegion"/>
    /// carries <see cref="TileWorldException.MarkerName"/>, <see cref="TileWorldException.Region"/> and the
    /// existing marker's full <see cref="TileWorldException.Tile"/> when its region is not loaded.
    /// The destination region must also exist and be loaded.</exception>
    public TileMarker SetMarker(string name, int x, int z, int plane, IEnumerable<string>? tags = null)
    {
        TileRegion region = RequireMarkerDestination(name, x, z, plane);
        var m = new TileMarker { Name = name, X = x, Z = z, Plane = plane, Tags = tags is null ? null : new TileList<string>(tags) };
        if (tags is not null)
        {
            RequirePlane(plane);
            region = RequireRegion(x, z);
            RequireNameFreeInUnloadedRegions(name);
        }
        region.Markers.ReserveForAdd();
        RemoveMarker(name);
        region.Markers.Add(m);
        region.Dirty = true;
        return m;
    }

    internal TileRegion RequireMarkerDestination(string name, int x, int z, int plane)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequirePlane(plane);
        TileRegion region = RequireRegion(x, z);
        RequireNameFreeInUnloadedRegions(name);
        return region;
    }

    // The manifest's marker index covers every region, loaded or not, and a LOADED region outranks its row
    // there (the region in memory is the live truth, the row is a copy of what a file said). So a row only
    // blocks the name when the region holding it is one this document cannot see: that marker is real, it is
    // just not in memory, and RemoveMarker below would walk straight past it and author the duplicate.
    void RequireNameFreeInUnloadedRegions(string name)
    {
        if (Source is not TileWorldSource source) return;
        if (source.FindMarker(name) is not TileMarker carried) return;
        RegionCoord home = RegionCoord.Of(carried.X, carried.Z);
        if (GetRegion(home) is not null) return;
        throw new TileWorldException(TileWorldRefusal.MarkerNameInUnloadedRegion,
            $"marker '{name}' already exists at ({carried.X}, {carried.Z}) in region {home}, which is not loaded. " +
            "Marker names are unique across the whole world. Load that region to move it, or pick another name.")
        { MarkerName = name, Region = home, Tile = new TileCoord(carried.X, carried.Z, carried.Plane) };
    }

    internal TileMarkerDirectory MarkerDirectory { get; } = new();

    /// <summary>The marker with this name, or null when there is none. Looks in LOADED regions only, so a
    /// streaming client asking before it has streamed anything wants <see cref="TileWorldSource.FindMarker"/>,
    /// which reads the manifest's index instead.</summary>
    public TileMarker? FindMarker(string name) =>
        name is null ? AllMarkers().FirstOrDefault(m => m.Name == name) : MarkerDirectory.First(this, name);

    /// <summary>Deletes the named marker. False when there was none.</summary>
    public bool RemoveMarker(string name)
    {
        // A list that runs code of the caller refuses a removal, matched or not, so then each list is asked.
        if (name is not null && !TileMarkerRows.AnyCalling)
        {
            if (FindMarker(name)?.Place?.Region is not { } holder) return false;
            holder.Markers.RemoveAll(m => m.Name == name);
            holder.Dirty = true;
            return true;
        }
        foreach (TileRegion r in LoadedRegions)
        {
            int n = r.Markers.RemoveAll(m => m.Name == name);
            if (n > 0) { r.Dirty = true; return true; }
        }
        return false;
    }

    /// <summary>Every marker in every loaded region, in no particular order.</summary>
    public IEnumerable<TileMarker> AllMarkers() => _regions.Values.SelectMany(r => r.Markers);

    /// <summary>Recomputes the id index from the regions (after a bulk load or an external edit of the lists).</summary>
    public void RebuildObjectIndex()
    {
        _objectIndex.Rebuild(LoadedRegions);
        _unindexedObjects = false;
    }

    private bool _unindexedObjects;
    private int _indexingObjects;

    internal void ObjectIndexMayBeStale()
    {
        if (_indexingObjects == 0) _unindexedObjects = true;
    }

    internal bool CanTrustObjectIndex(long id) => TryReadCompleteObjectIndex(id, out _);

    internal bool TryReadCompleteObjectIndex(long id, out TileObjectIndex.Entry? entry)
    {
        entry = ReadObjectIndex(id, resolve: false, out _, out bool complete);
        return complete;
    }

    private TileObjectIndex.Entry? ReadObjectIndex(long id, bool resolve, out TileRegion? indexedRegion, out bool complete)
    {
        complete = !_unindexedObjects && !_objectIndex.MayHaveCopies(id);
        if (_objectIndex.Find(id) is not { } entry)
        {
            indexedRegion = null;
            return null;
        }
        indexedRegion = entry.Region;
        bool valid = entry.Item.Id == id && entry.Item.Place?.Region == entry.Region && entry.Region.World == this;
        complete &= valid;
        if (complete || (!resolve && valid)) return entry;
        if (!resolve) return null;

        return entry.Region.World == this && FindIn(entry.Region, id) is { } local
            ? new(entry.Region, local)
            : null;
    }

    private static TileObject? FindIn(TileRegion region, long id)
    {
        foreach (var item in region.Objects.Items)
            if (item.Id == id) return item;
        return null;
    }
    internal void ReserveObjectIndex(int count) => _objectIndex.Reserve(count);
    internal void DropObjectIndex(long id)
    {
        _objectIndex.ReserveNotes(1);
        _objectIndex.Remove(id);
    }

    internal void SetObjectIndex(TileRegion region, TileObject item)
    {
        _objectIndex.ReserveNotes(1);
        _objectIndex.Set(item, region, added: true);
    }

    internal void SetObjectIndexRows(TileRegion region, TileObject[] items)
    {
        _objectIndex.ReserveNotes(items.Length);
        foreach (var item in items) _objectIndex.Set(item, region, added: true);
    }

    internal ObjectIndexScope IndexingObjects()
    {
        _indexingObjects++;
        return new(this);
    }

    internal readonly struct ObjectIndexScope(TileWorldDocument world) : IDisposable
    {
        public void Dispose() => world._indexingObjects--;
    }
}
