namespace KhaozEngine.Physics.Geometry;

internal static class ClosedCylinderProposal
{
    internal static bool IsRadiallyTangent(in SupportFootprintProposal proposal, in AdmittedColliderLeaf leaf,
        CylinderShape cylinder)
    {
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map) ||
            !SupportCurvedGeometry.RepresentedColumn(map.Y, map.RepresentedY, out var axis) ||
            axis.X != 0 || axis.Y == 0 || axis.Z != 0) return false;

        var probe = proposal.Start.Position;
        var centre = leaf.Pose.Position;
        return BoundedGeometryArithmetic.CompareSquaredDistances([probe.X, probe.Z], [centre.X, centre.Z],
            [cylinder.Radius], [-proposal.Probe.Radius]) == GeometrySign.Zero;
    }
}
