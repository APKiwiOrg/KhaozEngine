using System;
using System.Collections.Generic;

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
    public long NextObjectId { get; set { field = value; Touch(TileWorldPart.Header); } } = 1;

    readonly TileRegionTable _regions = new();
    readonly Dictionary<long, TileRegion> _objectIndex = new();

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
    /// <summary>Null while nothing owns a native copy of this document.</summary>
    internal TileNativeMirror? NativeMirror { get; private set; }
    internal TileResidencyJournal? TileTracking { get; private set; }

    /// <summary>Hands the document's only native copy to the caller, who disposes it.</summary>
    internal TileNativeMirror StartNativeMirror()
    {
        if (NativeMirror is not null) throw new InvalidOperationException("The native copy of this document already has an owner.");
        return NativeMirror = new(this);
    }

    /// <summary>Called by an owner that ends. It leaves a later owner and its tracking alone.</summary>
    internal void EndNativeMirror(TileNativeMirror mirror)
    {
        if (NativeMirror != mirror) return;
        NativeMirror = null;
        TileTracking = null;
    }

    internal TileResidencyJournal StartTileTracking() => TileTracking ??= new(this);
    internal TileResidencyJournal StartTileTracking(TileLiveIndex initial) => TileTracking ??= new(this, initial);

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
        Attach(region, TileArrival.Made, TileTransition.Create);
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
        Attach(region, TileArrival.Loaded, TileTransition.Attach);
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
        Attach(region, TileArrival.Made, TileTransition.Restore);
    }

    private static void RequireFreeRegion(TileRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (region.World is not null) throw new InvalidOperationException("The region already belongs to a world.");
    }

    private void Attach(TileRegion region, TileArrival arrival, TileTransition transition)
    {
        if (_regions.ContainsKey(region.Coord)) throw new ArgumentException("A region already occupies that coordinate.", nameof(region));
        _regions.Reserve();
        if (region.Objects.Count != 0) _objectIndex.EnsureCapacity(checked(_objectIndex.Count + region.Objects.Count));
        var journal = TileTracking;
        var observation = journal?.PrepareJoin(region);
        _regions.Add(region);
        region.SetWorld(this, arrival);
        UnloadedRegionHashes.Arrived(region.Coord);
        foreach (TileObject o in region.Objects) _objectIndex[o.Id] = region;
        if (observation is not null) journal!.RecordJoin(region.Coord, transition, observation);
    }

    /// <summary>Drops the region and its objects from the index. False when it was not there.
    /// <para>For a document opened through <see cref="TileWorldSource"/>, this follows the source's unload path so
    /// its saved hash and marker index remain valid. A dirty source-backed region is refused until it is
    /// saved.</para></summary>
    public bool RemoveRegion(RegionCoord c) => Source is null ? DetachRegion(c) : Source.Unload(c);

    /// <summary>Permanently deletes a loaded or unloaded region. Unlike <see cref="RemoveRegion"/>, this does
    /// not preserve source state for a later reload and does not refuse dirty regions. A source-backed delete
    /// drops the known hash and marker-index rows too, so the next <see cref="TileWorldFile.Save"/> removes the
    /// region file and manifest row.</summary>
    public bool DeleteRegion(RegionCoord c)
    {
        if (Source is not null) return Source.DeleteRegion(c);
        if (DetachRegion(c, deleted: true)) return true;
        if (!UnloadedRegionHashes.ContainsKey(c)) return false;
        TileTracking?.ReserveRecord(c, 1);
        UnloadedRegionHashes.Deleted(c);
        TileTracking?.Record(c, TileTransition.Delete);
        return true;
    }

    // The source's final detach after it has captured the region state. Kept separate from the public path so
    // TileWorldSource.Unload does not recurse through itself.
    internal bool DetachRegion(RegionCoord c, bool deleted = false)
    {
        if (_regions.Find(c) is not { } r) return false;
        // Without a source nothing can bring the region back, so its removal is an edit.
        bool edited = deleted || Source is null;
        UnloadedRegionHashes.ReserveDeparture();
        TileTracking?.ReserveRecord(c, 1);
        _regions.Remove(c, out _);
        if (deleted) UnloadedRegionHashes.Deleted(c);
        else UnloadedRegionHashes.Left(r, edited);
        r.SetWorld(null, default);
        foreach (TileObject o in r.Objects) _objectIndex.Remove(o.Id);
        TileTracking?.Record(c, edited ? TileTransition.Delete : TileTransition.Detach);
        return true;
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

    void RequirePlane(int plane)
    {
        if ((uint)plane >= (uint)PlaneCount) throw new ArgumentOutOfRangeException(nameof(plane), $"plane {plane} is outside 0..{PlaneCount - 1}");
    }

    /// <summary>Every existing region whose rect intersects the given rect.</summary>
    public IEnumerable<TileRegion> RegionsTouching(TileRect rect)
    {
        if (rect.IsEmpty) yield break;
        RegionCoord lo = RegionCoord.Of(rect.X, rect.Z);
        RegionCoord hi = RegionCoord.Of(rect.X1 - 1, rect.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
                if (_regions.TryGetValue(new RegionCoord(rx, rz), out TileRegion? r)) yield return r;
    }
}
