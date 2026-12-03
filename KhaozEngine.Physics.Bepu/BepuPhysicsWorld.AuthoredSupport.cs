using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

public sealed partial class BepuPhysicsWorld : IAuthoredSupportQueries
{
    CapsuleFeatureResult IAuthoredSupportQueries.QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter, out int authoredFeature, Span<int> authoredAddresses) =>
        QueryCapsuleFeatureCore(this, lease, target, capsule, pose, maximumSeparationMetres, faces, filter, null,
            out authoredFeature, new(authoredAddresses));

    SupportNeighborhoodResult IAuthoredSupportQueries.QuerySupportNeighborhood(IPhysicsQueryLease lease,
        CapsuleShape probe, Pose pose, float bandMetres, Span<SupportElement> elements, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        QuerySupportNeighborhoodCore(this, lease, probe, pose, bandMetres, elements, joins, filter, null,
            new(authoredAddresses));

    SupportFootprintResult IAuthoredSupportQueries.QuerySupportFootprint(IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, Span<int> authoredAddresses) =>
        QuerySupportFootprintCore(this, lease, request, members, joins, filter, null, new(authoredAddresses));

    private sealed partial class QueryView : IAuthoredSupportQueries
    {
        CapsuleFeatureResult IAuthoredSupportQueries.QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
            CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
            QueryFilter filter, out int authoredFeature, Span<int> authoredAddresses)
        {
            _owner.AuthenticateFeatureLease(lease);
            ThrowIfDisposed();
            return _owner.QueryCapsuleFeatureCore(this, lease, target, capsule, pose, maximumSeparationMetres, faces,
                filter, _exclusions, out authoredFeature, new(authoredAddresses));
        }

        SupportNeighborhoodResult IAuthoredSupportQueries.QuerySupportNeighborhood(IPhysicsQueryLease lease,
            CapsuleShape probe, Pose pose, float bandMetres, Span<SupportElement> elements, Span<ulong> joins,
            QueryFilter filter, Span<int> authoredAddresses)
        {
            _owner.AuthenticateFeatureLease(lease);
            ThrowIfDisposed();
            return _owner.QuerySupportNeighborhoodCore(this, lease, probe, pose, bandMetres, elements, joins, filter,
                _exclusions, new(authoredAddresses));
        }

        SupportFootprintResult IAuthoredSupportQueries.QuerySupportFootprint(IPhysicsQueryLease lease,
            in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
            QueryFilter filter, Span<int> authoredAddresses)
        {
            _owner.AuthenticateFeatureLease(lease);
            ThrowIfDisposed();
            return _owner.QuerySupportFootprintCore(this, lease, request, members, joins, filter, _exclusions,
                new(authoredAddresses));
        }
    }
}
