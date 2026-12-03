using System;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld : IAuthoredSupportQueries
{
    CapsuleFeatureResult IAuthoredSupportQueries.QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter, out int authoredFeature, Span<int> authoredAddresses) =>
        FeatureProof(null, lease, target, capsule, pose, maximumSeparationMetres, faces, filter,
            out authoredFeature, new(authoredAddresses));

    SupportNeighborhoodResult IAuthoredSupportQueries.QuerySupportNeighborhood(IPhysicsQueryLease lease,
        CapsuleShape probe, Pose pose, float bandMetres, Span<SupportElement> elements, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        NeighborhoodProof(null, lease, probe, pose, bandMetres, elements, joins, filter, new(authoredAddresses));

    SupportFootprintResult IAuthoredSupportQueries.QuerySupportFootprint(IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        FootprintProof(null, lease, request, members, joins, filter, new(authoredAddresses));
}

internal sealed partial class JoltQueryView : IAuthoredSupportQueries
{
    CapsuleFeatureResult IAuthoredSupportQueries.QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter, out int authoredFeature, Span<int> authoredAddresses) =>
        owner.FeatureProof(this, lease, target, capsule, pose, maximumSeparationMetres, faces, filter,
            out authoredFeature, new(authoredAddresses));

    SupportNeighborhoodResult IAuthoredSupportQueries.QuerySupportNeighborhood(IPhysicsQueryLease lease,
        CapsuleShape probe, Pose pose, float bandMetres, Span<SupportElement> elements, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        owner.NeighborhoodProof(this, lease, probe, pose, bandMetres, elements, joins, filter,
            new(authoredAddresses));

    SupportFootprintResult IAuthoredSupportQueries.QuerySupportFootprint(IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        owner.FootprintProof(this, lease, request, members, joins, filter, new(authoredAddresses));
}
