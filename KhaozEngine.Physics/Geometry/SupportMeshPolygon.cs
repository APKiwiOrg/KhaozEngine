using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportMeshPolygon
{
    internal static CapsuleFeatureStatus Capture(Vector3 a, Vector3 b, Vector3 c, StaticHandle owner, int id,
        in InstalledPoseOperator transform, SupportPolygonPool pool, bool exactZeroProducts, out SupportPolygon? polygon)
    {
        polygon = null;
        if (CapsuleFeatureTopology.TransformVertex(a, transform, out FeaturePoint worldA, exactZeroProducts) !=
                CapsuleFeatureStatus.Complete ||
            CapsuleFeatureTopology.TransformVertex(b, transform, out FeaturePoint worldB, exactZeroProducts) !=
                CapsuleFeatureStatus.Complete ||
            CapsuleFeatureTopology.TransformVertex(c, transform, out FeaturePoint worldC, exactZeroProducts) !=
                CapsuleFeatureStatus.Complete)
            return CapsuleFeatureStatus.Unsupported;
        if (Degenerate(a, b, c)) return CapsuleFeatureStatus.Complete;
        // Edges and normal come from the common installed operator. Bepu 2.4 Triangle.RayTest defines the front
        // as Cross(ac, ab), as CapsuleFeatureMesh does. Wound A, C, B, the polygon's inside convention carries it.
        FeaturePoint ac = transform.Edge(a, c, exactZeroProducts), ab = transform.Edge(a, b, exactZeroProducts);
        FeaturePoint normal = FeaturePoint.Cross(ac, ab, exactZeroProducts);
        polygon = pool.Rent();
        polygon.Begin(owner, id, 3);
        polygon.BeginSource(transform);
        polygon.SetSource(0, a);
        polygon.SetSource(1, c);
        polygon.SetSource(2, b);
        polygon.Set(0, worldA, ac);
        polygon.Set(1, worldC, transform.Edge(c, b, exactZeroProducts));
        polygon.Set(2, worldB, transform.Edge(b, a, exactZeroProducts));
        polygon.Finish(normal);
        // A sliver keeps its bounded normal. A triangle whose normal cannot be bounded away from zero has no
        // certifiable surface and no area to stand on, and its edges belong to its neighbours, so like an exactly
        // degenerate one it is not a member.
        if (!polygon.NormalLength.IsResolved || !(polygon.NormalLength.Lower > 0))
        {
            pool.ReturnLast();
            polygon = null;
            return CapsuleFeatureStatus.Complete;
        }
        return CapsuleFeatureStatus.Complete;
    }

    // Local coordinates are M^-1 (world - translation). The rows of M^-1 are the columns of its inverse transpose,
    // and interval evaluation encloses the preimage for the represented point map, without assuming transpose is inverse.

    // The local cross product is zero exactly when the triangle's orientation is zero in all three coordinate
    // projections, decided by the exact predicate on the float vertices. An undecided projection is not degenerate.
    // The installed operator is invertible, so the world triangle is degenerate exactly when the local one is.
    static bool Degenerate(Vector3 a, Vector3 b, Vector3 c) =>
        BoundedGeometryArithmetic.Orient2D(a.X, a.Y, b.X, b.Y, c.X, c.Y) == GeometrySign.Zero &&
        BoundedGeometryArithmetic.Orient2D(a.Y, a.Z, b.Y, b.Z, c.Y, c.Z) == GeometrySign.Zero &&
        BoundedGeometryArithmetic.Orient2D(a.Z, a.X, b.Z, b.X, c.Z, c.X) == GeometrySign.Zero;
}
