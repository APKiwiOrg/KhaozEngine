using System;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.TileWorld.Physics;

// The captured document is private to its sampler and never escapes to an editor or a caller.
internal sealed class TileMovementSnapshot
{
    readonly CapturedTileGround _ground;
    internal CapturedTileGround Ground => _ground;
    readonly TileWorldDocument _captured;
    readonly TileGroundBounds _bounds;
    internal float MinimumY { get; }
    internal float MaximumY { get; }

    internal static TileMovementSnapshot Capture(TileWorldDocument document, RegionCoord[] regions) =>
        new(document, regions, null);

    internal TileMovementSnapshot(TileWorldDocument document, RegionCoord[] regions,
        NativeTileGroundSnapshot? supplied)
    {
        _captured = new() { TileSize = document.TileSize, PlaneCount = document.PlaneCount, PlaneHeight = document.PlaneHeight };
        foreach (RegionCoord coord in regions)
        {
            TilePlaneData from = document.GetRegion(coord)!.Plane(0), to = _captured.GetOrCreateRegion(coord).Plane(0);
            to.Heights = from.Heights?.Copy();
            to.Underlay = from.Underlay?.Copy();
            to.Overlay = from.Overlay?.Copy();
            to.OverlayShape = from.OverlayShape?.Copy();
            to.OverlayRotation = from.OverlayRotation?.Copy();
            to.Settings = from.Settings?.Copy();
        }
        _bounds = new(regions);
        try
        {
            if (supplied is null)
            {
                using var hold = TileNativeWorld.Of(_captured).HoldForSave();
                supplied = TileNativeColliderRows.Capture(hold, regions.Length, contentId: false);
            }
            var snapshot = supplied.Value;
            _ground = new(_captured, regions, snapshot);
            MinimumY = snapshot.MinimumY;
            MaximumY = snapshot.MaximumY;
        }
        finally
        {
            // The ground's retained view supplies height reads after the private writer closes.
            _captured.Native?.End();
        }
    }

    internal float Height(float x, float z) => Resident(x, z) ? _ground.HeightAt(x, z) : float.NaN;
    internal Vector3 Normal(float x, float z) => Resident(x, z) ? _ground.NormalAt(x, z) : new(float.NaN);

    internal TriangleMeshShape WeakGroundMesh(RegionCoord region, Vector3[] vertices, int[] indices)
    {
        var document = _captured;
        var heights = _ground.HeightView;
        return new(vertices, indices, () => TileColliderMesh.Build(document, region, heights));
    }

    bool Resident(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z)) return false;
        if (!_bounds.TryMap(x, z, _captured.TileSize, out float tx, out float tz)) return false;
        if (tx < int.MinValue || tx >= int.MaxValue || tz < int.MinValue || tz >= int.MaxValue) return false;
        return _captured.GetRegion(RegionCoord.Of((int)MathF.Floor(tx), (int)MathF.Floor(tz))) is not null;
    }
}
