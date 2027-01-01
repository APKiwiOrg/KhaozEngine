using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.TileWorld.Physics;

namespace KhaozEngine.Tests.TileWorld.Physics;

internal static class FrozenTileColliderProvenance
{
    internal static TileColliderProvenance Capture(string owner, TileCollider collider)
    {
        Vector3 min = FrozenTileColliderBounds.EmptyMinimum, max = FrozenTileColliderBounds.EmptyMaximum;
        Pose pose = collider.Pose;
        if (collider.Shape is TriangleMeshShape mesh)
            foreach (Vector3 point in mesh.Vertices)
                FrozenTileColliderBounds.Include(point, pose.Position, pose.Orientation, ref min, ref max);
        else if (collider.Shape is BoxShape box)
            FrozenTileColliderBounds.IncludeBox(box.HalfExtents, pose.Position, pose.Orientation, ref min, ref max);
        else throw new NotSupportedException("Tile installer provenance requires a box or ground mesh.");
        (Vector3 minimum, Vector3 maximum) = FrozenTileColliderBounds.Widened(min, max);
        return new(owner, minimum, maximum);
    }
}
