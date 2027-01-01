using System.Numerics;

namespace KhaozEngine.TileWorld.Physics;

internal static class TileColliderMesh
{
    internal static (Vector3[] Vertices, int[] Indices) Build(TileWorldDocument document,
        RegionCoord region, TileQueryView heightView)
    {
        var mesh = TileGroundTriangles.BuildCore(document, region, 0, heightView);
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
}
