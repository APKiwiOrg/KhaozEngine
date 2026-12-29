using System;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Fills the specified subset of a plane's authored tile layers over a rectangle.</summary>
public sealed class SetTilesCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileRect _rect;
    readonly int _plane;
    readonly ushort? _underlay;
    readonly ushort? _overlay;
    readonly TileOverlayShape? _shape;
    readonly int? _rotation;
    readonly TileSettings? _settings;

    /// <summary>Creates a fill of the layers whose argument is non-null over every tile of the rect.</summary>
    public SetTilesCommand(TileRect rect, int plane, ushort? underlay, ushort? overlay, TileOverlayShape? shape,
        int? rotation, TileSettings? settings)
        : base("Set tiles")
    {
        _runner = new(this);
        _rect = rect;
        _plane = plane;
        _underlay = underlay;
        _overlay = overlay;
        _shape = shape;
        _rotation = rotation;
        _settings = settings;
        // A degenerate rect touches nothing, so it reports nothing. The document skips an empty rect when it
        // rebakes, but a renderer reading PendingRebuilds should not have to know that, and the plane of a
        // command that covers no tiles at all is not worth failing an execute over.
        if (!rect.IsEmpty) Dirty.Add(new TileDirtyRect(rect, plane));
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Fill);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Fill(TileWorldDocument doc)
    {
        RequireRegions(doc);
        if (_rect.IsEmpty) return;
        for (int z = _rect.Z; z < _rect.Z1; z++)
            for (int x = _rect.X; x < _rect.X1; x++)
            {
                if (_underlay is ushort u) doc.SetUnderlay(x, z, _plane, u);
                if (_overlay is ushort o) doc.SetOverlay(x, z, _plane, o);
                if (_shape is TileOverlayShape s) doc.SetOverlayShape(x, z, _plane, s);
                if (_rotation is int r) doc.SetOverlayRotation(x, z, _plane, r);
                if (_settings is TileSettings f) doc.SetSettings(x, z, _plane, f);
            }
    }

    // Walks the region coordinates the rect spans rather than its tiles, which is the same check 4096 times
    // cheaper per region, and reports the first gap in reading order (south row first, west to east).
    void RequireRegions(TileWorldDocument doc)
    {
        if (_rect.IsEmpty) return;
        RegionCoord lo = RegionCoord.Of(_rect.X, _rect.Z), hi = RegionCoord.Of(_rect.X1 - 1, _rect.Z1 - 1);
        for (int rz = lo.Rz; rz <= hi.Rz; rz++)
            for (int rx = lo.Rx; rx <= hi.Rx; rx++)
            {
                var c = new RegionCoord(rx, rz);
                if (doc.GetRegion(c) is not null) continue;
                // Always throws, the region is absent by the line above. Routing it through the document keeps
                // refusal that tells a never-created region apart from one that is merely unloaded, and the
                // clamp names a tile this fill actually covers rather than the region's own corner.
                doc.RequireRegion(Math.Max(_rect.X, c.OriginX), Math.Max(_rect.Z, c.OriginZ));
            }
    }
}
