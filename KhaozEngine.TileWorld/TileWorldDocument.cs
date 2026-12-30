using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

/// <summary>The tile world: header fields plus a sparse map of 64x64 regions. Mutable, no undo of its own
/// (undo belongs to the editor kernel), no events: every mutation marks its region dirty, and the tools
/// compute the touched rect themselves.</summary>
public sealed partial class TileWorldDocument
{
    /// <summary>Planes a new document stacks.</summary>
    public const int DefaultPlaneCount = 4;
    /// <summary>Metres per tile in a new document.</summary>
    public const float DefaultTileSize = 1f;
    /// <summary>Metres between planes in a new document.</summary>
    public const float DefaultPlaneHeight = 3f;

    /// <summary>Stable id of this world, used in save paths and references.</summary>
    public string Id { get; set { field = value; Touch(TileWorldPart.Header); } } = "";
    /// <summary>Human-readable name for the editor.</summary>
    public string DisplayName { get; set { field = value; Touch(TileWorldPart.Header); } } = "";
    /// <summary>Metres per tile.</summary>
    public float TileSize { get; set { field = value; Touch(TileWorldPart.Header); } } = DefaultTileSize;
    /// <summary>Planes every region allocates. Fixed once regions exist.</summary>
    public int PlaneCount { get; set { field = value; Touch(TileWorldPart.Header); } } = DefaultPlaneCount;
    /// <summary>Metres a plane with no authored heights sits above the one below it.</summary>
    public float PlaneHeight { get; set { field = value; Touch(TileWorldPart.Header); } } = DefaultPlaneHeight;
    /// <summary>Catalog files this world was authored against, relative to <c>world.json</c>.</summary>
    public TileList<string> CatalogPaths { get; }
    /// <summary>Document-wide object id allocator. Never reused.</summary>
    public long NextObjectId
    {
        get;
        set
        {
            field = Step is null ? value : Math.Max(field, value);
            Touch(TileWorldPart.Header, authored: false);
        }
    } = 1;

    readonly TileRegionTable _regions = new();
    readonly TileObjectIndex _objectIndex = new();
    internal IEqualityComparer<long> ObjectIdComparer => _objectIndex.Comparer;

    /// <summary>Makes an empty document with the default header.</summary>
    public TileWorldDocument()
    {
        CatalogPaths = new(new CatalogPathKeeper(this));
        UnloadedRegionHashes = new(this);
        FoliageLayers = _foliageLayers.AsReadOnly();
    }

    private sealed class CatalogPathKeeper(TileWorldDocument document) : ITileListKeeper<string>
    {
        public void Changed() => document.Touch(TileWorldPart.Header);
    }

    /// <summary>Every loaded region keyed by coordinate, enumerated in arrival order.</summary>
    public IReadOnlyDictionary<RegionCoord, TileRegion> Regions => _regions;

    internal TileRegionTable.Loop LoadedRegions => _regions.InOrder;

    /// <summary>Regions the manifest knows about that are not materialised in memory (a lazily opened world),
    /// with their stored hashes, so a save carries them through untouched.</summary>
    internal TileKnownRegions UnloadedRegionHashes { get; }

    /// <summary>The streaming source this document was opened through, or null for one built in memory. Set by
    /// <see cref="TileWorldSource.Open"/>, which is also what <see cref="TileWorldFile.Load"/> goes through, so a
    /// whole-world load has one too (with every region loaded, which the checks below then never need). It is the
    /// document's only view of the regions it does NOT hold.</summary>
    public TileWorldSource? Source { get; internal set; }

    /// <summary>The region at c, or null when it is not in memory.</summary>
    public TileRegion? GetRegion(RegionCoord c) => _regions.Find(c);

    /// <summary>The region at c, creating an empty one when it does not exist. Throws when the region exists
    /// on disk but has not been loaded, because blanking it here would let the next save overwrite authored
    /// terrain with nothing.</summary>
    public TileRegion GetOrCreateRegion(RegionCoord c)
    {
        if (_regions.Find(c) is { } resident) return resident;
        if (UnloadedRegionHashes.ContainsKey(c))
            throw new TileWorldException(TileWorldRefusal.RegionNotLoaded, UnloadedMessage(c)) { Region = c };
        var region = new TileRegion(c, PlaneCount) { Dirty = true };
        Attach(region, TileArrival.Made);
        return region;
    }

    static string UnloadedMessage(RegionCoord c) =>
        $"region {c} exists on disk but is not loaded, load it through TileWorldSource first.";

    /// <summary>Adds an already-built region (the file loader's path). Throws when the coordinate is taken.</summary>
    internal void AttachRegion(TileRegion region)
    {
        RequireFreeRegion(region);
        if (region.Planes.Length != PlaneCount)
            throw new TileWorldException(TileWorldRefusal.RegionPlaneCountMismatch, $"region {region.Coord}: has {region.Planes.Length} planes, the document has {PlaneCount}")
            { Region = region.Coord, ActualPlaneCount = region.Planes.Length, ExpectedPlaneCount = PlaneCount };
        Attach(region, TileArrival.Loaded);
    }

    /// <summary>Puts a region this document previously held back where it was, the undo of a region delete.
    /// Same semantics as <see cref="AttachRegion"/> (the coordinate must be free). A plane-count mismatch
    /// carries <see cref="TileWorldRefusal.RegionPlaneCountMismatch"/>, <see cref="TileWorldException.Region"/>,
    /// <see cref="TileWorldException.ActualPlaneCount"/> and <see cref="TileWorldException.ExpectedPlaneCount"/>.
    /// Here the document's plane count moved under a command rather than a file disagreeing with its manifest.</summary>
    internal void RestoreRegion(TileRegion region)
    {
        RequireFreeRegion(region);
        if (region.Planes.Length != PlaneCount)
            throw new TileWorldException(TileWorldRefusal.RegionPlaneCountMismatch, $"region {region.Coord}: cannot restore a region with {region.Planes.Length} planes into a document with {PlaneCount}")
            { Region = region.Coord, ActualPlaneCount = region.Planes.Length, ExpectedPlaneCount = PlaneCount };
        Attach(region, TileArrival.Made);
    }

    private static void RequireFreeRegion(TileRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (region.World is not null) throw new InvalidOperationException("The region already belongs to a world.");
    }

    private void Attach(TileRegion region, TileArrival arrival)
    {
        if (_regions.ContainsKey(region.Coord)) throw new ArgumentException("A region already occupies that coordinate.", nameof(region));
        _regions.Reserve();
        _regionChanges.ReserveMembership();
        var change = new LinkedListNode<TileRegion>(region);
        if (region.Objects.Count != 0) _objectIndex.Reserve(region.Objects.Count);
        var known = UnloadedRegionHashes.PrepareArrival(region.Coord);
        var memory = EditMemory?.PrepareArrival(region, arrival);
        if (region.Markers.Count != 0) MarkerDirectory.Reserve(checked((Step?.NotedRegions ?? 0) + 1));
        NoteJoining(region, arrival);
        _regions.AddReserved(region);
        region.SetWorld(this, arrival);
        if (region.Markers.Count != 0) MarkerDirectory.Stale(region.Coord);
        _regionChanges.Add(change);
        UnloadedRegionHashes.Arrived(region.Coord, known);
        if (memory is not null) EditMemory!.Apply(memory);
        foreach (TileObject o in region.Objects) _objectIndex.Set(o, region, added: true);
    }

    /// <summary>Drops the region and its objects from the index. False when it was not there.
    /// <para>For a document opened through <see cref="TileWorldSource"/>, this follows the source's unload path so
    /// its saved hash and marker index remain valid. A dirty source-backed region is refused until it is
    /// saved.</para></summary>
    public bool RemoveRegion(RegionCoord c) => Source is null ? DetachRegion(c) : Source.Unload(c);

    /// <summary>Permanently deletes a loaded or unloaded region. Unlike <see cref="RemoveRegion"/>, this does
    /// not preserve source state for a later reload and does not refuse dirty regions. A source-backed delete
    /// drops the known hash and marker-index rows too, so the next <see cref="TileWorldFile.Save(TileWorldDocument, string, bool)"/> removes the
    /// region file and manifest row.</summary>
    public bool DeleteRegion(RegionCoord c)
    {
        if (Source is not null) return Source.DeleteRegion(c);
        if (DetachRegion(c, deleted: true)) return true;
        if (!UnloadedRegionHashes.ContainsKey(c)) return false;
        DeleteUnloadedRegion(c);
        return true;
    }

    // The source's final detach after it has captured the region state. Kept separate from the public path so
    // TileWorldSource.Unload does not recurse through itself.
    internal bool DetachRegion(RegionCoord c, bool deleted = false, string? savedHash = null)
    {
        if (_regions.Find(c) is not { } r) return false;
        // Without a source nothing can bring the region back, so its removal is an edit.
        bool edited = deleted || Source is null;
        var known = UnloadedRegionHashes.PrepareDeparture(c, r.EditedAt, edited, deleted, savedHash);
        _objectIndex.ReserveNotes(r.Objects.Count);
        var memory = edited ? EditMemory?.PrepareDelete(c) : EditMemory?.PrepareDeparture(r);
        NoteLeaving(r);
        _regionChanges.ReserveMembership();
        _regions.Remove(c, out _);
        MarkerDirectory.Forget(c);
        _regionChanges.Remove(r);
        UnloadedRegionHashes.Departed(c, known, edited, becomesKnown: savedHash is not null);
        if (memory is not null) EditMemory!.Apply(memory);
        r.SetWorld(null, default);
        foreach (TileObject o in r.Objects) _objectIndex.Remove(o.Id);
        return true;
    }

    internal void DeleteUnloadedRegion(RegionCoord key)
    {
        var memory = EditMemory?.PrepareDelete(key);
        UnloadedRegionHashes.Deleted(key);
        if (memory is not null) EditMemory!.Apply(memory);
    }

    /// <summary>The region holding world tile (x, z), or null when it is not in memory.</summary>
    public TileRegion? RegionAt(int x, int z) => GetRegion(RegionCoord.Of(x, z));

    /// <summary>The region holding world tile (x, z), or a <see cref="TileWorldException"/> carrying
    /// <see cref="TileWorldException.Region"/>, <see cref="TileWorldException.TileX"/> and
    /// <see cref="TileWorldException.TileZ"/>. Its reason distinguishes <see cref="TileWorldRefusal.RegionMissing"/>
    /// from <see cref="TileWorldRefusal.RegionNotLoaded"/> without implying a tile plane.</summary>
    public TileRegion RequireRegion(int x, int z)
    {
        RegionCoord c = RegionCoord.Of(x, z);
        TileRegion? r = GetRegion(c);
        if (r is not null) return r;
        bool unloaded = UnloadedRegionHashes.ContainsKey(c);
        string why = unloaded ? UnloadedMessage(c) : $"region {c} does not exist. Create it first.";
        throw new TileWorldException(unloaded ? TileWorldRefusal.RegionNotLoaded : TileWorldRefusal.RegionMissing,
            $"tile ({x}, {z}): {why}")
        { Region = c, TileX = x, TileZ = z };
    }

    internal void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane), $"plane {plane} is outside 0..{PlaneCount - 1}");
    }

    /// <summary>Every loaded region intersecting the rect, ordered by region z and then x.</summary>
    public IEnumerable<TileRegion> RegionsTouching(TileRect rect)
    {
        if (rect.IsEmpty) yield break;
        RegionCoord lo = RegionCoord.Of(rect.X, rect.Z);
        RegionCoord hi = RegionCoord.Of(rect.X1 - 1, rect.Z1 - 1);
        long regionCount = (hi.Rx - lo.Rx + 1L) * (hi.Rz - lo.Rz + 1L);
        if (regionCount > _regions.Count)
        {
            foreach (TileRegion region in LoadedRegionsTouching(lo, hi)) yield return region;
            yield break;
        }
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
                if (_regions.TryGetValue(new RegionCoord(rx, rz), out TileRegion? r)) yield return r;
    }

    private IEnumerable<TileRegion> LoadedRegionsTouching(RegionCoord lo, RegionCoord hi) =>
        LoadedRegions.Where(r => r.Coord.Rx >= lo.Rx && r.Coord.Rx <= hi.Rx
            && r.Coord.Rz >= lo.Rz && r.Coord.Rz <= hi.Rz)
            .OrderBy(static r => r.Coord.Rz).ThenBy(static r => r.Coord.Rx);
}
