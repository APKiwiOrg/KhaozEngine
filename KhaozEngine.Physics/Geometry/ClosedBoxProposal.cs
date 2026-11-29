using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class ClosedBoxProposal
{
    internal static GeometrySign Classify(in SupportFootprintProposal proposal, Vector3 position,
        Vector3 halfExtents, float distance)
    {
        var start = proposal.Start.Position;
        var y = FeatureNumber.Exact(start.Y).Subtract(FeatureNumber.Exact(distance));
        return y.IsExact ? CapsuleBoxPointWitnessProof.Classify(position, halfExtents,
            [start.X, y.Value, start.Z], proposal.Probe.Radius, proposal.Probe.Length * 0.5f)
            : GeometrySign.Unresolved;
    }

    internal static bool ApproachesTop(in SupportFootprintProposal proposal, Vector3 position,
        Vector3 halfExtents, float distance)
    {
        var y = FeatureNumber.Exact(proposal.Start.Position.Y).Subtract(FeatureNumber.Exact(distance));
        var halfLength = FeatureNumber.Exact(proposal.Probe.Length * 0.5);
        var top = FeatureNumber.Exact(position.Y).Add(FeatureNumber.Exact(halfExtents.Y));
        return y.Subtract(halfLength).Compare(top) == GeometrySign.Positive &&
            Classify(proposal, position, halfExtents, distance) == GeometrySign.Zero;
    }
}
