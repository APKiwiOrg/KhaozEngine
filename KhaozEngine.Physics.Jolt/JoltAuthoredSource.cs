using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltAuthoredSource(AuthoredHullInventory? Hull, AuthoredMeshInventory? Mesh)
{
    internal static JoltAuthoredSource Capture(PhysicsShape source) => source switch
    {
        ConvexHullShape hull => new(AuthoredHullInventory.Create(hull.Points), null),
        TriangleMeshShape mesh => new(null, AuthoredMeshInventory.TryCreate(mesh)),
        _ => default,
    };
}
