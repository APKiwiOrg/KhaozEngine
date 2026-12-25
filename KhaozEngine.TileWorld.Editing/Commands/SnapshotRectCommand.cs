using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Runs an arbitrary mutation over a world rect and makes it undoable by capturing the pre-image
/// first: every authored layer and every corner height inside the rect on each listed plane, plus every object
/// and marker ANCHORED inside it there. This is the general answer for an edit whose reach is a rect but whose
/// shape is not one command's worth of writes, and it is what a prefab stamp goes through.
///
/// The capture happens once, on the first apply, so a redo replays the same mutation rather than capturing the
/// state its own previous apply left behind, which would turn the next undo into a no-op.
///
/// A mutation that throws part way is rolled back here and the exception carries on, so an apply either lands
/// whole or leaves the document as it found it.
///
/// Limits worth knowing, stated rather than solved. An object whose ANCHOR is outside the rect but whose
/// footprint reaches into it is NOT captured, so a mutation that moves or deletes one is not undone by this
/// command. The same goes for an object or marker the mutation moves INTO the rect from outside: the revert
/// sweeps the rect clean before re-adding what it captured, so that one is removed and not put back. Both are
/// the same rule, that the snapshot owns what was inside the rect when it looked and nothing else.
///
/// Regions are outside that ownership in both directions. A region the mutation CREATES inside the rect is not
/// removed by the revert (the snapshot restores tiles, not the existence of the region holding them), and a
/// region the mutation DELETES makes the revert throw when it re-adds a captured object there, rather than
/// dropping the object quietly, because a snapshot that cannot restore should say so instead of losing content.
///
/// Finally, the revert is exact but a REDO is not necessarily identity-preserving, because it re-runs the
/// mutation rather than replaying its writes. A mutation that allocates object ids allocates fresh ones every
/// time, which a prefab stamp does: execute then undo leaves the world hashing exactly as it did, but execute,
/// undo, redo leaves the same content wearing different ids, with the document's object id allocator further
/// along than a single execute would have left it. Object ids are part of a region's canonical bytes, so that
/// redone world does not hash the same as the first execute even though it is the same world to play.</summary>
public sealed class SnapshotRectCommand : TileCommandBase
{
    readonly TileRect _rect;
    readonly int[] _planes;
    readonly Action<TileWorldDocument> _mutate;
    PlaneCapture[]? _captured;

    /// <summary>Creates the snapshot of <paramref name="rect"/> on <paramref name="planes"/> around
    /// <paramref name="mutate"/>, which runs on every apply.</summary>
    public SnapshotRectCommand(string label, TileRect rect, IReadOnlyList<int> planes, Action<TileWorldDocument> mutate)
        : base(label)
    {
        ArgumentNullException.ThrowIfNull(planes);
        ArgumentNullException.ThrowIfNull(mutate);
        if (rect.IsEmpty) throw new ArgumentException("a snapshot of an empty rect captures nothing", nameof(rect));
        if (planes.Count == 0) throw new ArgumentException("a snapshot needs at least one plane", nameof(planes));
        _rect = rect;
        _planes = planes.ToArray();
        _mutate = mutate;
        foreach (int plane in _planes) Dirty.Add(new TileDirtyRect(rect, plane));
    }

    /// <summary>The rect this snapshot owns.</summary>
    public TileRect Rect => _rect;

    /// <summary>The planes it owns that rect on, in the order the revert walks them.</summary>
    public IReadOnlyList<int> Planes => _planes;

    /// <summary>Captures the pre-image the first time round, then runs the mutation. A mutation that throws
    /// part way is rolled back through <see cref="Revert"/> before the exception carries on: the pre-image is
    /// already in hand at that point, so there is no reason to leave a half-stamped rect behind and every
    /// reason not to, since the command is about to be discarded rather than pushed onto the undo stack.</summary>
    public override void Apply(TileWorldDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        _captured ??= Capture(doc);
        try
        {
            _mutate(doc);
        }
        catch
        {
            Revert(doc);
            throw;
        }
    }

    /// <summary>Puts the captured rect back: tile layers and corners first, then the objects and markers.</summary>
    public override void Revert(TileWorldDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (_captured is null) return;
        foreach (PlaneCapture capture in _captured) Restore(doc, capture);
    }

    PlaneCapture[] Capture(TileWorldDocument doc)
    {
        var captures = new PlaneCapture[_planes.Length];
        for (int i = 0; i < _planes.Length; i++) captures[i] = CapturePlane(doc, _planes[i]);
        return captures;
    }

    PlaneCapture CapturePlane(TileWorldDocument doc, int plane)
    {
        TileRect corners = CornerRect();
        var c = new PlaneCapture(plane, _rect.Width * _rect.Height, corners.Width * corners.Height);
        int t = 0;
        for (int z = _rect.Z; z < _rect.Z1; z++)
            for (int x = _rect.X; x < _rect.X1; x++, t++)
            {
                if (doc.RegionAt(x, z) is null) continue;
                c.Underlay[t] = doc.GetUnderlay(x, z, plane);
                c.Overlay[t] = doc.GetOverlay(x, z, plane);
                c.Shape[t] = (byte)doc.GetOverlayShape(x, z, plane);
                c.Rotation[t] = (byte)doc.GetOverlayRotation(x, z, plane);
                c.Settings[t] = (byte)doc.GetSettings(x, z, plane);
            }
        // Corners run one past the tiles on both axes: the rect's tiles are bounded by corners X..X1 and
        // Z..Z1 inclusive, and the far row and column belong to the rect's own tiles as much as the near ones.
        int k = 0;
        for (int z = _rect.Z; z <= _rect.Z1; z++)
            for (int x = _rect.X; x <= _rect.X1; x++, k++)
            {
                if (doc.RegionAt(x, z) is null) continue;
                c.Corners[k] = doc.CornerHeightCm(x, z, plane);
            }
        // Only a region in these two lists is restored, so one that the mutation creates keeps what it was given.
        foreach (TileRegion region in doc.RegionsTouching(_rect))
            c.TileLayers.Add(NullTileLayers.Of(region, plane));
        foreach (TileRegion region in doc.RegionsTouching(corners))
            c.Heights.Add((region.Coord, region.Plane(plane).Heights is null));
        foreach (TileObject o in doc.ObjectsIn(_rect, plane))
            c.Objects.Add(new ObjectState(o.Id, o.ArchetypeId, o.X, o.Z, o.Plane, o.Rotation, o.Tags?.ToList()));
        foreach (TileMarker m in doc.AllMarkers())
            if (m.Plane == plane && _rect.Contains(m.X, m.Z))
                c.Markers.Add(new MarkerState(m.Name, m.X, m.Z, m.Plane, m.Tags?.ToList()));
        return c;
    }

    void Restore(TileWorldDocument doc, PlaneCapture c)
    {
        foreach (NullTileLayers layers in c.TileLayers)
            if (doc.GetRegion(layers.Coord) is TileRegion region) RestoreTiles(doc, region, layers, c);
        foreach ((RegionCoord coord, bool derived) in c.Heights)
            if (doc.GetRegion(coord) is TileRegion region) RestoreHeights(doc, region, derived, c);
        RestoreObjects(doc, c);
        RestoreMarkers(doc, c);
    }

    // A layer that was null goes back to null and is never written on the way. A write would make a native buffer, which
    // fails without the library and would leave the objects and markers below unrestored.
    void RestoreTiles(TileWorldDocument doc, TileRegion region, NullTileLayers absent, PlaneCapture c)
    {
        absent.Reapply(region, c.Plane);
        TileRect tiles = Within(region.Coord, _rect.X, _rect.Z, _rect.Width, _rect.Height);
        for (int z = tiles.Z; z < tiles.Z1; z++)
            for (int x = tiles.X; x < tiles.X1; x++)
            {
                int t = (z - _rect.Z) * _rect.Width + x - _rect.X;
                if (!absent.Underlay) doc.SetUnderlay(x, z, c.Plane, c.Underlay[t]);
                if (!absent.Overlay) doc.SetOverlay(x, z, c.Plane, c.Overlay[t]);
                if (!absent.Shape) doc.SetOverlayShape(x, z, c.Plane, (TileOverlayShape)c.Shape[t]);
                if (!absent.Rotation) doc.SetOverlayRotation(x, z, c.Plane, c.Rotation[t]);
                if (!absent.Settings) doc.SetSettings(x, z, c.Plane, (TileSettings)c.Settings[t]);
            }
    }

    // Above plane 0 null means "derive from plane 0", and no write of a corner can bring that back.
    void RestoreHeights(TileWorldDocument doc, TileRegion region, bool derived, PlaneCapture c)
    {
        if (derived)
        {
            region.Plane(c.Plane).Heights = null;
            region.Dirty = true;
            return;
        }
        TileRect corners = Within(region.Coord, _rect.X, _rect.Z, _rect.Width + 1, _rect.Height + 1);
        for (int z = corners.Z; z < corners.Z1; z++)
            for (int x = corners.X; x < corners.X1; x++)
                doc.SetCornerHeightCm(x, z, c.Plane, c.Corners[(z - _rect.Z) * (_rect.Width + 1) + x - _rect.X]);
    }

    // The last region ends behind the largest coordinate, so its own rect has no far edge to clip with.
    static TileRect Within(RegionCoord region, int x, int z, int width, int height)
    {
        int x0 = Math.Max(region.OriginX, x), z0 = Math.Max(region.OriginZ, z);
        long x1 = Math.Min((long)region.OriginX + TileRegion.Size, (long)x + width);
        long z1 = Math.Min((long)region.OriginZ + TileRegion.Size, (long)z + height);
        return new TileRect(x0, z0, (int)Math.Max(0, x1 - x0), (int)Math.Max(0, z1 - z0));
    }

    // One wider and one taller than the tiles, so the far corner column and row can lie in the next region.
    TileRect CornerRect() => new(_rect.X, _rect.Z, _rect.Width + 1, _rect.Height + 1);

    void RestoreObjects(TileWorldDocument doc, PlaneCapture c)
    {
        // ToList first: removing an object edits the very region list ObjectsIn walks.
        foreach (TileObject o in doc.ObjectsIn(_rect, c.Plane).ToList()) doc.RemoveObject(o.Id);
        foreach (ObjectState s in c.Objects)
        {
            // A captured object the mutation MOVED out of the rect survived the sweep above and still holds
            // this id, so it is dropped before the re-add rather than colliding with it.
            doc.RemoveObject(s.Id);
            doc.AddObjectWithId(s.Id, s.ArchetypeId, s.X, s.Z, s.Plane, s.Rotation, s.Tags);
        }
    }

    void RestoreMarkers(TileWorldDocument doc, PlaneCapture c)
    {
        foreach (TileMarker m in doc.AllMarkers().Where(m => m.Plane == c.Plane && _rect.Contains(m.X, m.Z)).ToList())
            doc.RemoveMarker(m.Name);
        // SetMarker is document-unique by name, so a captured marker the mutation moved elsewhere is re-homed
        // rather than duplicated.
        foreach (MarkerState s in c.Markers) doc.SetMarker(s.Name, s.X, s.Z, s.Plane, s.Tags);
    }

    // One plane's pre-image over the rect. The two lists of regions are kept apart because the heights can reach one
    // region further than the tiles, and a tile layer out there is not this command's to clear.
    sealed class PlaneCapture
    {
        public PlaneCapture(int plane, int tiles, int corners)
        {
            Plane = plane;
            Underlay = new ushort[tiles];
            Overlay = new ushort[tiles];
            Shape = new byte[tiles];
            Rotation = new byte[tiles];
            Settings = new byte[tiles];
            Corners = new short[corners];
        }

        public int Plane { get; }
        public ushort[] Underlay { get; }
        public ushort[] Overlay { get; }
        public byte[] Shape { get; }
        public byte[] Rotation { get; }
        public byte[] Settings { get; }
        public short[] Corners { get; }
        public List<NullTileLayers> TileLayers { get; } = new();
        public List<(RegionCoord Coord, bool Derived)> Heights { get; } = new();
        public List<ObjectState> Objects { get; } = new();
        public List<MarkerState> Markers { get; } = new();
    }

    // Which of one region-plane's five authored TILE layers were unallocated when the snapshot looked. The
    // height layer is tracked separately, over the wider corner span, by PlaneCapture.Heights.
    readonly record struct NullTileLayers(RegionCoord Coord, bool Underlay, bool Overlay, bool Shape,
        bool Rotation, bool Settings)
    {
        public static NullTileLayers Of(TileRegion region, int plane)
        {
            TilePlaneData p = region.Plane(plane);
            return new NullTileLayers(region.Coord, p.Underlay is null, p.Overlay is null,
                p.OverlayShape is null, p.OverlayRotation is null, p.Settings is null);
        }

        public void Reapply(TileRegion region, int plane)
        {
            TilePlaneData p = region.Plane(plane);
            if (Underlay) p.Underlay = null;
            if (Overlay) p.Overlay = null;
            if (Shape) p.OverlayShape = null;
            if (Rotation) p.OverlayRotation = null;
            if (Settings) p.Settings = null;
            region.Dirty = true;
        }
    }

    readonly record struct ObjectState(long Id, string ArchetypeId, int X, int Z, int Plane, int Rotation,
        List<string>? Tags);

    readonly record struct MarkerState(string Name, int X, int Z, int Plane, List<string>? Tags);
}
