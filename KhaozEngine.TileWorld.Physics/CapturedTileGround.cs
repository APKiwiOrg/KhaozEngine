using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.TileWorld.Physics;

/// <summary>Immutable drawn triangles captured once for analytic support and water.</summary>
internal sealed class CapturedTileGround
{
    readonly Dictionary<(int X, int Z), DrawnGroundTriangle[]> _cells;
    readonly TileGroundSampler _sampler;
    internal TileQueryView HeightView { get; }
    internal float TileSize { get; }
    internal string Fingerprint { get; }

    internal CapturedTileGround(TileWorldDocument document, RegionCoord[] regions, NativeTileGroundSnapshot snapshot)
    {
        TileSize = document.TileSize;
        _cells = snapshot.Cells;
        HeightView = TileNativeWorld.Of(document).AcquireQueries();
        _sampler = new(document, regions, this, HeightView);
        Fingerprint = snapshot.Fingerprint;
    }

    internal ReadOnlySpan<DrawnGroundTriangle> Triangles(int x, int z) =>
        _cells.TryGetValue((x, z), out var triangles) ? triangles : [];
    internal float HeightAt(float x, float z) => _sampler.HeightAt(x, z);
    internal Vector3 NormalAt(float x, float z) => _sampler.NormalAt(x, z);
    internal bool TryDrawnHeight(float x, float z, out float height) => _sampler.TryDrawnHeight(x, z, out height);
    internal bool TryCoordinates(float x, float z, out float tileX, out float tileZ) =>
        _sampler.TryLoadedTile(x, z, out tileX, out tileZ);
}
