using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltQueryView : IPhysicsCapsuleGeometryQueries, IPhysicsCapsuleFeatures,
    IPhysicsSupportNeighborhood, IPhysicsSupportFootprint, IPhysicsStaticGeometrySource,
    IPhysicsStaticEvidence, IPhysicsStaticEvidenceRaycast
{
    public long StaticGeometryGeneration
    {
        get
        {
            using var read = owner.EnterQuery(this);
            return owner.StaticGeometryGeneration;
        }
    }

    public CapsuleSweepResult SweepCapsuleCertified(CapsuleShape capsule, Pose pose, Vector3 displacement,
        QueryFilter filter = default) => SweepCapsuleCertified(JoltPhysicsWorld.Dimensions(capsule), pose, displacement, filter);

    public CapsuleSweepResult SweepCapsuleCertified(in CapsuleQueryDimensions capsule, Pose pose,
        Vector3 displacement, QueryFilter filter = default) => owner.SweepProof(this, capsule, pose, displacement, filter);

    public CapsuleContactResult QueryCapsuleContacts(CapsuleShape capsule, Pose pose, float maxSeparationMetres,
        Span<CapsuleContact> destination, QueryFilter filter = default) =>
        QueryCapsuleContacts(JoltPhysicsWorld.Dimensions(capsule), pose, maxSeparationMetres, destination, filter);

    public CapsuleContactResult QueryCapsuleContacts(in CapsuleQueryDimensions capsule, Pose pose,
        float maxSeparationMetres, Span<CapsuleContact> destination, QueryFilter filter = default) =>
        owner.ContactProof(this, capsule, pose, maxSeparationMetres, destination, filter);

    public CapsuleFeatureResult QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter = default) => owner.FeatureProof(this, lease, target, capsule, pose, maximumSeparationMetres, faces, filter, out _, default);

    public void AssertFeatureCurrent(in CapsuleFeatureResult result, IPhysicsQueryLease lease) =>
        owner.AssertFeatureProof(this, result, lease);

    public SupportNeighborhoodResult QuerySupportNeighborhood(IPhysicsQueryLease lease, CapsuleShape probe, Pose pose,
        float bandMetres, Span<SupportElement> elements, Span<ulong> joins, QueryFilter filter = default) =>
        owner.NeighborhoodProof(this, lease, probe, pose, bandMetres, elements, joins, filter);

    public void AssertNeighborhoodCurrent(in SupportNeighborhoodResult result, IPhysicsQueryLease lease) =>
        owner.AssertNeighborhoodProof(this, result, lease);

    public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
        owner.FootprintProof(this, lease, request, members, joins, filter);

    public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        owner.AssertFootprintProof(this, result, lease);

    public bool MayDriftFromAuthored => true;

    public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
        int maximumFeatures, PhysicsEvidenceVisitor visitor) =>
        owner.CaptureProof(this, lease, minimum, maximum, maximumFeatures, visitor);

    public PhysicsEvidenceStatus RaycastStaticEvidence(IPhysicsQueryLease lease, Vector3 origin, Vector3 direction,
        float maxDistance, out RayHit? hit, out int leaf) =>
        RaycastStaticEvidence(lease, origin, direction, maxDistance, out hit, out leaf, out _);

    public PhysicsEvidenceStatus RaycastStaticEvidence(IPhysicsQueryLease lease, Vector3 origin, Vector3 direction,
        float maxDistance, out RayHit? hit, out int leaf, out int feature) =>
        owner.RayProof(this, lease, origin, direction, maxDistance, out hit, out leaf, out feature);
}
