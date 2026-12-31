using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.TileWorld.Physics;

// The colliders read from the tile layers alone: one ground mesh per region and one box per blocked tile. Also the
// two rules every box shares, which corner it stands on and how a world-space span becomes a box.
static partial class TileColliderBuilder
{
    // The one plane this round describes.
    const int Plane = 0;

    internal static void AddGround(TileWorldDocument document, RegionCoord[] regions, List<TileCollider> into) =>
        AddGround(document, regions, into, null);

    internal static void AddGround(TileWorldDocument document, RegionCoord[] regions, List<TileCollider> into,
        List<TileColliderProvenance>? provenance)
    {
        foreach (RegionCoord region in regions)
        {
            var mesh = BuildGroundMesh(document, region);
            if (mesh.Indices.Length == 0) continue;
            Vector3 origin = TileWorldSpace.ToWorld(region.OriginX, 0f, region.OriginZ, document.TileSize);
            into.Add(new TileCollider(TileColliderKind.Ground, new TriangleMeshShape(mesh.Vertices, mesh.Indices),
                                      Pose.At(origin)));
            provenance?.Add(TileColliderProvenance.Capture(FormattableString.Invariant($"ground/{region.Rx}/{region.Rz}/0"), into[^1])
                with { GroundRegion = region });
        }
    }

    internal static (Vector3[] Vertices, int[] Indices) BuildGroundMesh(TileWorldDocument document,
        RegionCoord region, TileQueryView? heightView = null)
    {
        var mesh = TileGroundTriangles.BuildCore(document, region, Plane, heightView);
        // Swap the drawn winding so the front of the one-sided physics mesh faces up.
        var source = mesh.Indices;
        if (source.Length == 0) return (mesh.Positions, []);
        var indices = new int[source.Length];
        for (int t = 0; t < source.Length; t += 3)
        {
            indices[t] = source[t];
            indices[t + 1] = source[t + 2];
            indices[t + 2] = source[t + 1];
        }
        return (mesh.Positions, indices);
    }

    internal static void AddBlocked(TileWorldDocument document, RegionCoord[] regions, float height,
                                    List<TileCollider> into) => AddBlocked(document, regions, height, into, null);

    internal static void AddBlocked(TileWorldDocument document, RegionCoord[] regions, float height,
        List<TileCollider> into, List<TileColliderProvenance>? provenance)
    {
        float tileSize = document.TileSize;
        const int side = TileRegion.Size + 1;
        Span<short> heights = stackalloc short[side * side];
        foreach (RegionCoord region in regions)
        {
            bool read = false;
            for (int z = region.OriginZ; z < region.OriginZ + TileRegion.Size; z++)
                for (int x = region.OriginX; x < region.OriginX + TileRegion.Size; x++)
                {
                    // The collision baker's ground rule.
                    if (document.GetUnderlay(x, z, Plane) != 0
                        && (document.GetSettings(x, z, Plane) & TileSettings.Blocked) == 0) continue;
                    if (!read)
                    {
                        TileWorldRowReader.ReadCorners(document, new TileRect(region.OriginX, region.OriginZ, side, side),
                            Plane, heights);
                        read = true;
                    }
                    // The tile map refuses the whole tile, so the box stands above every point of its ground.
                    int index = (z - region.OriginZ) * side + (x - region.OriginX);
                    short sw = heights[index], se = heights[index + 1], nw = heights[index + side],
                        ne = heights[index + side + 1];
                    float bottom = Math.Min(Math.Min(sw, se), Math.Min(nw, ne)) * 0.01f;
                    float top = Math.Max(Math.Max(sw, se), Math.Max(nw, ne)) * 0.01f + height;
                    into.Add(Box(TileColliderKind.Blocked,
                        TileWorldSpace.WorldX(x + 0.5f, tileSize), TileWorldSpace.WorldZ(z + 0.5f, tileSize),
                        tileSize * 0.5f, tileSize * 0.5f, bottom, top));
                    provenance?.Add(TileColliderProvenance.Capture(FormattableString.Invariant($"blocked/{Plane}/{x}/{z}"), into[^1]));
                }
        }
    }

    static float LowestCorner(TileWorldDocument document, int x0, int z0, int x1, int z1) =>
        TileLiveHeightQueries.LowestCorner(document, Plane, x0, z0, x1, z1) * 0.01f;

    // An axis-aligned box centred on (centreX, centreZ) in world metres, from bottom to top.
    static TileCollider Box(TileColliderKind kind, float centreX, float centreZ, float halfX, float halfZ,
                            float bottom, float top) =>
        new(kind, new BoxShape(new Vector3(halfX, (top - bottom) * 0.5f, halfZ)),
            Pose.At(new Vector3(centreX, (bottom + top) * 0.5f, centreZ)));
}
