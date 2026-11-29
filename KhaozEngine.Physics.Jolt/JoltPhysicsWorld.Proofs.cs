using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld : IPhysicsCapsuleGeometryQueries, IPhysicsCapsuleFeatures,
    IPhysicsSupportNeighborhood, IPhysicsSupportFootprint, IPhysicsStaticGeometrySource,
    IPhysicsStaticEvidence, IPhysicsStaticEvidenceRaycast
{
    public CapsuleSweepResult SweepCapsuleCertified(CapsuleShape capsule, Pose pose, Vector3 displacement,
        QueryFilter filter = default) => SweepCapsuleCertified(Dimensions(capsule), pose, displacement, filter);

    public CapsuleSweepResult SweepCapsuleCertified(in CapsuleQueryDimensions capsule, Pose pose, Vector3 displacement,
        QueryFilter filter = default) => SweepProof(null, capsule, pose, displacement, filter);

    internal CapsuleSweepResult SweepProof(JoltQueryView? view, in CapsuleQueryDimensions capsule,
        Pose pose, Vector3 displacement, QueryFilter filter)
    {
        using var read = EnterQuery(view);
        if (!ProofFilter(filter)) return default;
        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        if (snapshot is null || !SweepDomain(snapshot, capsule, pose, displacement)) return default;
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        return PhysicsProofQueries.SweepCapsuleCertified(snapshot, Selection(view, filter), capsule,
            pose, displacement, candidates, new());
    }

    private static bool SweepDomain(PhysicsEvidenceSnapshot snapshot, in CapsuleQueryDimensions capsule,
        Pose pose, Vector3 displacement)
    {
        const float limit = CapsuleGeneralSweepPolicy.MaximumStoredCoordinate;
        if (!CapsuleGeneralSweepPolicy.ContainsQuery(pose.Position, capsule.Radius, capsule.Length * 0.5f,
            displacement)) return false;
        foreach (ref readonly var leaf in snapshot.Leaves)
        {
            if (leaf.Basis is null && leaf.Represented is BoxShape box)
            {
                Vector3 p = leaf.Pose.Position, h = box.HalfExtents;
                if (Math.Abs((double)p.X) + h.X > limit || Math.Abs((double)p.Y) + h.Y > limit ||
                    Math.Abs((double)p.Z) + h.Z > limit) return false;
            }
            else if (!InstalledPoseOperator.Within(leaf.Bounds.Lower, limit) ||
                !InstalledPoseOperator.Within(leaf.Bounds.Upper, limit)) return false;
        }
        return true;
    }

    public CapsuleContactResult QueryCapsuleContacts(CapsuleShape capsule, Pose pose, float maxSeparationMetres,
        Span<CapsuleContact> destination, QueryFilter filter = default) =>
        QueryCapsuleContacts(Dimensions(capsule), pose, maxSeparationMetres, destination, filter);

    public CapsuleContactResult QueryCapsuleContacts(in CapsuleQueryDimensions capsule, Pose pose, float maxSeparationMetres,
        Span<CapsuleContact> destination, QueryFilter filter = default) =>
        ContactProof(null, capsule, pose, maxSeparationMetres, destination, filter);

    internal CapsuleContactResult ContactProof(JoltQueryView? view, in CapsuleQueryDimensions capsule, Pose pose,
        float maxSeparationMetres, Span<CapsuleContact> destination, QueryFilter filter)
    {
        using var read = EnterQuery(view);
        if (!float.IsFinite(capsule.Radius) || capsule.Radius <= 0 ||
            !float.IsFinite(capsule.Length) || capsule.Length < 0)
            throw new ArgumentOutOfRangeException(nameof(capsule));
        float norm = pose.Orientation.LengthSquared();
        if (!PhysicsAabb.Finite(pose.Position) || !float.IsFinite(norm) || MathF.Abs(norm - 1f) > 0.0001f)
            throw new ArgumentException("A capsule query needs a finite, unit rigid pose.", nameof(pose));
        if (!float.IsFinite(maxSeparationMetres) || maxSeparationMetres < 0)
            throw new ArgumentOutOfRangeException(nameof(maxSeparationMetres));
        if (filter.Layers != 0)
            throw new NotSupportedException("Certified contacts do not support nonzero layer masks.");
        if (!ProofFilter(filter)) throw new ArgumentOutOfRangeException(nameof(filter));
        return JoltContactEvidence.Query(_proofEvidence.ReadLive(_geometryGeneration), Selection(view, filter),
            capsule, pose, maxSeparationMetres, destination);
    }

    public CapsuleFeatureResult QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter = default) => FeatureProof(null, lease, target, capsule, pose, maximumSeparationMetres, faces, filter);

    internal CapsuleFeatureResult FeatureProof(JoltQueryView? view, IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float separation, Span<CapsuleIncidentFace> faces, QueryFilter filter)
    {
        using var read = EnterProof(view, lease);
        ValidateProbe(capsule, pose, separation, filter);
        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        return PhysicsProofQueries.QueryCapsuleFeature(snapshot, Selection(view, filter),
            new(Receiver(view), lease), target, capsule, pose, separation, faces, candidates);
    }

    public void AssertFeatureCurrent(in CapsuleFeatureResult result, IPhysicsQueryLease lease) =>
        AssertFeatureProof(null, result, lease);

    internal void AssertFeatureProof(JoltQueryView? view, in CapsuleFeatureResult result, IPhysicsQueryLease lease) =>
        AssertEvidence(view, lease, result.Status, result.QueryWorld, result.SourceWorld,
            result.Lease, result.Origin, result.GeometryGeneration);

    public SupportNeighborhoodResult QuerySupportNeighborhood(IPhysicsQueryLease lease, CapsuleShape probe, Pose pose,
        float bandMetres, Span<SupportElement> elements, Span<ulong> joins, QueryFilter filter = default) =>
        NeighborhoodProof(null, lease, probe, pose, bandMetres, elements, joins, filter);

    internal SupportNeighborhoodResult NeighborhoodProof(JoltQueryView? view, IPhysicsQueryLease lease,
        CapsuleShape probe, Pose pose, float band, Span<SupportElement> elements, Span<ulong> joins, QueryFilter filter)
    {
        using var read = EnterProof(view, lease);
        ValidateProbe(probe, pose, band, filter);
        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        return PhysicsProofQueries.QuerySupportNeighborhood(snapshot, Selection(view, filter),
            new(Receiver(view), lease), probe, pose, band, elements, joins, candidates, new(), new());
    }

    public void AssertNeighborhoodCurrent(in SupportNeighborhoodResult result, IPhysicsQueryLease lease) =>
        AssertNeighborhoodProof(null, result, lease);

    internal void AssertNeighborhoodProof(JoltQueryView? view, in SupportNeighborhoodResult result,
        IPhysicsQueryLease lease) => AssertEvidence(view, lease, result.Status, result.QueryWorld, result.SourceWorld,
            result.Lease, result.Origin, result.GeometryGeneration);

    public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
        FootprintProof(null, lease, request, members, joins, filter);

    internal SupportFootprintResult FootprintProof(JoltQueryView? view, IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter)
    {
        bool certificationJoins = SupportCertificationJoins.Take();
        using var read = EnterProof(view, lease);
        ArgumentNullException.ThrowIfNull(request.AxisProposal.Probe);
        ArgumentNullException.ThrowIfNull(request.FootProposal.Probe);
        ValidateProofFilter(filter);
        if (joins.Length < (long)members.Length * SupportFootprintResult.JoinWordsFor(members.Length))
            throw new ArgumentException("The join span does not hold a complete matrix.", nameof(joins));

        if (request.Radius > 2 || !ValidProposal(request.AxisProposal) || !ValidProposal(request.FootProposal) ||
            !SupportFootprintBounds.TryCreate(request, out _))
            return SupportFootprintResult.Refused(CapsuleFeatureStatus.Unsupported);

        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        var proposals = filter.Mobility == QueryMobility.Dynamics ? default :
            new FootprintProposalSources(Proposal(view, request.AxisProposal), Proposal(view, request.FootProposal));
        return PhysicsProofQueries.QuerySupportFootprint(snapshot, Selection(view, filter), new(Receiver(view), lease),
            request, proposals, members, joins, candidates, new(), new(), certificationJoins);
    }

    private static bool ValidProposal(in SupportFootprintProposal proposal) =>
        proposal.Start.Orientation == Quaternion.Identity && PhysicsAabb.Finite(proposal.Start.Position) &&
        float.IsFinite(proposal.Distance) && proposal.Distance >= 0 && PhysicsProofQueries.UprightProbe(proposal.Probe, proposal.Start, 0);

    private SweepHit? Proposal(JoltQueryView? view, in SupportFootprintProposal proposal) =>
        SweepCapsuleCore(proposal.Probe, proposal.Start, -Vector3.UnitY, proposal.Distance, out SweepHit hit,
            QueryFilter.StaticsOnly with { CullBackFaces = true }, view) ? hit : null;

    public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        AssertFootprintProof(null, result, lease);

    internal void AssertFootprintProof(JoltQueryView? view, in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        AssertEvidence(view, lease, result.Status, result.QueryWorld, result.SourceWorld,
            result.Lease, result.Origin, result.GeometryGeneration);

    public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
        int maximumFeatures, PhysicsEvidenceVisitor visitor) =>
        CaptureProof(null, lease, minimum, maximum, maximumFeatures, visitor);

    internal PhysicsEvidenceStatus CaptureProof(JoltQueryView? view, IPhysicsQueryLease lease,
        Vector3 minimum, Vector3 maximum, int maximumFeatures, PhysicsEvidenceVisitor visitor)
    {
        using var read = EnterProof(view, lease);
        ArgumentNullException.ThrowIfNull(visitor);
        var bounds = new PhysicsAabb(minimum, maximum);
        if (!bounds.IsValid)
            throw new ArgumentException("The capture bounds must be finite and ordered.", nameof(minimum));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFeatures);
        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        var status = PhysicsCandidateIndex.Collect(snapshot, bounds, Selection(view, QueryFilter.StaticsOnly),
            candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return status;
        status = JoltStaticEvidence.Capture(snapshot!, candidates[..count], bounds, maximumFeatures, visitor);
        lease.AssertCurrent();
        return status;
    }

    public PhysicsEvidenceStatus RaycastStaticEvidence(IPhysicsQueryLease lease, Vector3 origin, Vector3 direction,
        float maxDistance, out RayHit? hit, out int leaf) =>
        RayProof(null, lease, origin, direction, maxDistance, out hit, out leaf);

    internal PhysicsEvidenceStatus RayProof(JoltQueryView? view, IPhysicsQueryLease lease, Vector3 origin,
        Vector3 direction, float maxDistance, out RayHit? hit, out int leaf)
    {
        using var read = EnterProof(view, lease);
        hit = null;
        leaf = -1;
        var snapshot = _proofEvidence.ReadLive(_geometryGeneration);
        Span<int> candidates = stackalloc int[CandidateCapacity(snapshot)];
        var selection = Selection(view, QueryFilter.StaticsOnly);
        var status = PhysicsCandidateIndex.Collect(snapshot, PhysicsAabb.AllFinite, selection, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return status;
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_RAY,
            pose = PhysicsBatch.Pose(Pose.At(origin)),
            direction = PhysicsBatch.Vector(direction),
            max_distance = maxDistance,
        };
        var ray = QueryUnderRead(request, QueryFilter.StaticsOnly, view);
        if (ray.generation != (ulong)selection.Generation) return PhysicsEvidenceStatus.Unresolved;
        if (ray.fields == 0) return PhysicsEvidenceStatus.Complete;
        if ((ray.fields & (uint)khaoz_hit_field.KHAOZ_HIT_IDENTITY) == 0 ||
            ray.mobility != (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC) return PhysicsEvidenceStatus.Unavailable;
        foreach (int candidate in candidates[..count])
        {
            ref readonly var source = ref snapshot!.Leaves[candidate];
            if ((ulong)source.LogicalBodyId != ray.logical_id || (uint)source.LeafId != ray.leaf_id) continue;
            hit = new(ray.distance, Vector(ray.witness), Vector(ray.normal), new StaticHandle(source.LogicalBodyId));
            leaf = source.LeafId;
            return PhysicsEvidenceStatus.Complete;
        }
        return PhysicsEvidenceStatus.Unavailable;
    }

    private JoltWorldGate.Interval EnterProof(JoltQueryView? view, IPhysicsQueryLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (lease is not QueryLease actual || !ReferenceEquals(actual.SourceWorld, this))
            throw new ArgumentException("The lease was not issued by this physics owner.", nameof(lease));
        actual.AssertCurrent();
        return EnterQuery(view);
    }

    private void AssertEvidence(JoltQueryView? view, IPhysicsQueryLease lease, CapsuleFeatureStatus status,
        IPhysicsWorld? receiver, IPhysicsWorld? source, IPhysicsQueryLease? captured, Vector3 origin, long generation)
    {
        if (status != CapsuleFeatureStatus.Complete || !ReferenceEquals(receiver, Receiver(view)) ||
            !ReferenceEquals(captured, lease))
            throw new InvalidOperationException("The result belongs to another receiver or read interval.");
        using var read = EnterProof(view, lease);
        if (!ReferenceEquals(source, this) || origin != lease.Origin || generation != lease.GeometryGeneration)
            throw new InvalidOperationException("The result metadata does not describe its original read interval.");
    }

    internal static CapsuleQueryDimensions Dimensions(CapsuleShape capsule)
    {
        ArgumentNullException.ThrowIfNull(capsule);
        return new(capsule.Radius, capsule.Length);
    }

    private static bool ProofFilter(QueryFilter filter) =>
        filter.Layers == 0 && filter.Mobility is >= QueryMobility.All and <= QueryMobility.Dynamics;

    private static void ValidateProofFilter(QueryFilter filter)
    {
        if (!ProofFilter(filter)) throw new ArgumentException("The proof query does not support this filter.", nameof(filter));
    }

    private static void ValidateProbe(CapsuleShape probe, Pose pose, float band, QueryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (!PhysicsAabb.Finite(pose.Position) || !float.IsFinite(pose.Orientation.LengthSquared()) || pose.Orientation == default)
            throw new ArgumentException("The probe pose must be finite with a nonzero rotation.", nameof(pose));
        if (!float.IsFinite(probe.Radius) || probe.Radius <= 0 || !float.IsFinite(probe.Length) || probe.Length < 0)
            throw new ArgumentException("The probe dimensions must be finite and valid.", nameof(probe));
        if (!float.IsFinite(band) || band < 0) throw new ArgumentOutOfRangeException(nameof(band));
        ValidateProofFilter(filter);
    }

    private PhysicsSelection Selection(JoltQueryView? view, QueryFilter filter) =>
        new(_geometryGeneration, filter, view?.ProofExclusions ?? default);

    private IPhysicsWorld Receiver(JoltQueryView? view) => view is null ? this : view;

    private static int CandidateCapacity(PhysicsEvidenceSnapshot? snapshot) =>
        Math.Min(snapshot?.Leaves.Length ?? 0, PhysicsCandidateIndex.MaximumWork);
}
