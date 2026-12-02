using System;

namespace KhaozEngine.Physics;

internal interface IAuthoredSupportQueries
{
    CapsuleFeatureResult QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target, CapsuleShape capsule,
        Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces, QueryFilter filter,
        out int authoredFeature, Span<int> authoredAddresses);

    SupportNeighborhoodResult QuerySupportNeighborhood(IPhysicsQueryLease lease, CapsuleShape probe, Pose pose,
        float bandMetres, Span<SupportElement> elements, Span<ulong> joins, QueryFilter filter,
        Span<int> authoredAddresses);

    SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter, Span<int> authoredAddresses);
}

internal readonly ref struct AuthoredSupportOutput(Span<int> addresses)
{
    private readonly Span<int> _addresses = addresses;

    internal bool Requested { get; } = true;

    internal bool Fits(int count) => !Requested || _addresses.Length >= count;

    internal void Write(int index, int address)
    {
        if (Requested) _addresses[index] = address;
    }
}
