using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld : IPhysicsCapsuleGeometryQueries, IPhysicsCapsuleFeatures,
    IPhysicsSupportNeighborhood, IPhysicsSupportFootprint, IPhysicsStaticGeometrySource,
    IPhysicsStaticEvidence, IPhysicsStaticEvidenceRaycast
{
    internal Action<object, bool>? ObserveSweepScratchForTests { get; set; }

    public CapsuleSweepResult SweepCapsuleCertified(CapsuleShape capsule, Pose pose, Vector3 displacement,
        QueryFilter filter = default) => SweepCapsuleCertified(Dimensions(capsule), pose, displacement, filter);

    public CapsuleSweepResult SweepCapsuleCertified(in CapsuleQueryDimensions capsule, Pose pose, Vector3 displacement,
        QueryFilter filter = default) => SweepProof(null, capsule, pose, displacement, filter);

    internal CapsuleSweepResult SweepProof(JoltQueryView? view, in CapsuleQueryDimensions capsule,
        Pose pose, Vector3 displacement, QueryFilter filter)
    {
        var work = new CapsuleSweepWork();
        return SweepProof(view, capsule, pose, displacement, filter, ref work);
    }

    private CapsuleSweepResult SweepProof(JoltQueryView? view, in CapsuleQueryDimensions capsule,
        Pose pose, Vector3 displacement, QueryFilter filter, ref CapsuleSweepWork work)
    {
        using var read = EnterQuery(view);
        if (!ProofFilter(filter)) return default;
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        if (!input.IsAvailable || !SweepLeafDomain(input)) return default;
        Span<int> candidates = stackalloc int[CandidateCapacity(input)];
        var scratch = _sweepWorkspaces.Rent();
        var observer = ObserveSweepScratchForTests;
        try
        {
            observer?.Invoke(scratch, true);
            return PhysicsProofQueries.SweepCapsuleCertified(input, capsule, pose, displacement, candidates, scratch, ref work);
        }
        finally
        {
            try { observer?.Invoke(scratch, false); }
            finally { _sweepWorkspaces.Return(scratch); }
        }
    }

    private static bool SweepLeafDomain(scoped in PhysicsProofInput input)
    {
        const float limit = CapsuleGeneralSweepPolicy.MaximumStoredCoordinate;
        foreach (ref readonly var leaf in input.Leaves)
        {
            if (!input.Allows(leaf)) continue;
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
            throw new PhysicsContactCapabilityException(filter.Layers);
        if (!ProofFilter(filter)) throw new ArgumentOutOfRangeException(nameof(filter));
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        var workspace = _contactWorkspaces.Rent();
        try
        {
            using var contacts = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportContacts);
            return JoltContactEvidence.Query(input, capsule, pose, maxSeparationMetres, destination, workspace);
        }
        finally { _contactWorkspaces.Return(workspace); }
    }

    public CapsuleFeatureResult QueryCapsuleFeature(IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces,
        QueryFilter filter = default) => FeatureProof(null, lease, target, capsule, pose, maximumSeparationMetres, faces, filter, out _, default);

    internal CapsuleFeatureResult FeatureProof(JoltQueryView? view, IPhysicsQueryLease lease, StaticHandle target,
        CapsuleShape capsule, Pose pose, float separation, Span<CapsuleIncidentFace> faces, QueryFilter filter, out int authoredFeature,
        AuthoredSupportOutput authored)
    {
        using var read = EnterProof(view, lease);
        ValidateProbe(capsule, pose, separation, filter);
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        Span<int> candidates = stackalloc int[CandidateCapacity(input)];
        authoredFeature = -1;
        var workspace = _featureWorkspaces.Rent();
        try
        {
            var evaluation = PhysicsProofQueries.QueryCapsuleFeature(input, target, capsule, pose, separation,
                faces.Length, candidates, authored, workspace);
            var payload = evaluation.Result;
            if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
            var result = CapsuleFeatureResult.Completed(Receiver(view), lease, payload.Target, payload.LeafId,
                payload.FeatureId, payload.Kind, payload.AxisPoint, payload.GeometryPoint, payload.SeparationNormal,
                payload.SeparationLower, payload.SeparationUpper, payload.PositionErrorMetres, payload.NormalError,
                evaluation.Faces);
            evaluation.CopyTo(faces, out authoredFeature, authored);
            return result;
        }
        finally
        {
            workspace.Clear();
            _featureWorkspaces.Return(workspace);
        }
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
        CapsuleShape probe, Pose pose, float band, Span<SupportElement> elements, Span<ulong> joins, QueryFilter filter,
        AuthoredSupportOutput authored = default)
    {
        using var read = EnterProof(view, lease);
        ValidateProbe(probe, pose, band, filter);
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        Span<int> candidates = stackalloc int[CandidateCapacity(input)];
        var workspace = _neighborhoodWorkspaces.Rent();
        try
        {
            var proof = workspace.Proof;
            var payload = PhysicsProofQueries.QuerySupportNeighborhood(input, probe, pose, band, elements, joins,
                candidates, proof, workspace.Geometry, authored);
            if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
            var result = SupportNeighborhoodResult.Completed(Receiver(view), lease, payload.Elements);
            proof.CopyTo(elements, joins, authored);
            return result;
        }
        finally
        {
            workspace.Proof.Clear();
            _neighborhoodWorkspaces.Return(workspace);
        }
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
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter,
        AuthoredSupportOutput authored = default) =>
        FootprintProof(view, lease, request, members, joins, filter, authored, null, out _);

    private SupportFootprintResult FootprintProof(JoltQueryView? view, IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter,
        AuthoredSupportOutput authored, JoltFootprintWorkspace? supplied, out JoltFootprintCompletion completion)
    {
        completion = default;
        bool certificationJoins = SupportCertificationJoins.Take();
        using var read = EnterProof(view, lease);
        ValidateProofFilter(filter);
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        Span<int> candidates = stackalloc int[CandidateCapacity(input)];
        var workspace = supplied ?? _footprintWorkspaces.Rent();
        var observer = ObserveFootprintForTests;
        JoltFootprintCompletion? observed = null;
        RepresentedFootprintWalk? observedWalk = null;
        try
        {
            if (observer is { Target: { } target })
            {
                observedWalk = workspace.Proof.RepresentedWalk;
                observedWalk.BeginObservation(target, observer.LeafId);
            }
            observer?.Observe(workspace.Identity, true, null);
            var status = PhysicsProofQueries.CollectSupportFootprint(input, request, members, joins, candidates,
                workspace.Proof, workspace.Geometry);
            var result = status == CapsuleFeatureStatus.Complete
                ? workspace.Proof.Commit(Receiver(view), lease, members, joins, certificationJoins, authored)
                : workspace.Proof.Refused(status);
            SupportQueryDiagnostics.Refusal(result.Status);
            if (supplied is not null || observer is not null)
            {
                var publication = observedWalk?.Acquisition is { } acquired
                    ? new JoltFootprintPublication(lease.GeometryGeneration, acquired.PlacementVersion, acquired.FormIdentity)
                    : (JoltFootprintPublication?)null;
                completion = CopyFootprintCompletion(input.IsAvailable, workspace.Proof, result.Status, publication);
                observed = completion;
            }
            return result;
        }
        finally
        {
            try { observer?.Observe(workspace.Identity, false, observed); }
            finally
            {
                observedWalk?.EndObservation();
                if (supplied is null) _footprintWorkspaces.Return(workspace);
            }
        }
    }

    private static JoltFootprintCompletion CopyFootprintCompletion(bool available,
        SupportFootprintProof proof, CapsuleFeatureStatus status, JoltFootprintPublication? publication)
    {
        if (!available)
            return new(default, default(SupportCurvedWorkObservation) with
            {
                Limit = proof.CurvedWork.Limit, FootprintStatus = status,
            }, 0, null);
        return new(proof.TiltedObservationForTests, proof.CurvedWork with { FootprintStatus = status },
            Math.Min(proof.MemberCount, SupportFootprintResult.MaximumElements), publication);
    }

    public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        AssertFootprintProof(null, result, lease);

    internal void AssertFootprintProof(JoltQueryView? view, in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        AssertEvidence(view, lease, result.Status, result.QueryWorld, result.SourceWorld,
            result.Lease, result.Origin, result.GeometryGeneration);

    public bool MayDriftFromAuthored => true;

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
        var input = _proofEvidence.ReadLive(Selection(view, QueryFilter.StaticsOnly));
        var workspace = _evidenceWorkspaces.Rent();
        try
        {
            var status = workspace.Capture(input, bounds, maximumFeatures, visitor);
            lease.AssertCurrent();
            return status;
        }
        finally
        {
            try { workspace.Clear(); }
            finally { _evidenceWorkspaces.Return(workspace); }
        }
    }

    public PhysicsEvidenceStatus RaycastStaticEvidence(IPhysicsQueryLease lease, Vector3 origin, Vector3 direction,
        float maxDistance, out RayHit? hit, out int leaf) =>
        RaycastStaticEvidence(lease, origin, direction, maxDistance, out hit, out leaf, out _);

    public PhysicsEvidenceStatus RaycastStaticEvidence(IPhysicsQueryLease lease, Vector3 origin, Vector3 direction,
        float maxDistance, out RayHit? hit, out int leaf, out int feature) =>
        RayProof(null, lease, origin, direction, maxDistance, out hit, out leaf, out feature);

    internal PhysicsEvidenceStatus RayProof(JoltQueryView? view, IPhysicsQueryLease lease, Vector3 origin,
        Vector3 direction, float maxDistance, out RayHit? hit, out int leaf, out int feature)
    {
        using var read = EnterProof(view, lease);
        hit = null;
        leaf = -1;
        feature = -1;
        var selection = Selection(view, QueryFilter.StaticsOnly);
        var input = _proofEvidence.ReadLive(selection);
        int remaining = JoltStaticEvidence.MaximumWork;
        if (!input.AdmitsStaticEvidence(ref remaining)) return PhysicsEvidenceStatus.Unresolved;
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
        int match = FindEvidenceLeaf(input.Leaves, ray.logical_id, ray.leaf_id);
        if (match < 0) return PhysicsEvidenceStatus.Unavailable;
        ref readonly var source = ref input.Leaves[match];
        if (!input.Allows(source)) return PhysicsEvidenceStatus.Unavailable;
        if (source.Represented is SnapshotMeshShape mesh && (ray.fields & (uint)khaoz_hit_field.KHAOZ_HIT_FEATURE) != 0)
        {
            int authoredId = (int)ray.feature_id;
            // The publisher validates mesh rows in ascending authored ID order.
            var authoredIds = source.AuthoredFeatureIds;
            bool represented = authoredIds.IsEmpty
                ? ray.feature_id < (uint)(mesh.Indices.Length / 3)
                : authoredIds.BinarySearch(authoredId) >= 0;
            if (!represented) return PhysicsEvidenceStatus.Unavailable;
            feature = authoredId;
        }
        hit = new(ray.distance, Vector(ray.witness), Vector(ray.normal), new StaticHandle(source.LogicalBodyId));
        leaf = source.LeafId;
        return PhysicsEvidenceStatus.Complete;
    }

    private static int FindEvidenceLeaf(ReadOnlySpan<AdmittedColliderLeaf> leaves, ulong body, uint leaf)
    {
        // The live publisher orders leaves by body and leaf before preparing the index.
        int first = 0, end = leaves.Length;
        while (first < end)
        {
            int middle = first + (end - first) / 2;
            ref readonly var candidate = ref leaves[middle];
            int order = ((ulong)candidate.LogicalBodyId).CompareTo(body);
            if (order == 0) order = ((uint)candidate.LeafId).CompareTo(leaf);
            if (order == 0) return middle;
            if (order < 0) first = middle + 1;
            else end = middle;
        }
        return -1;
    }

    internal int RetainedFootprintPolygons => _footprintWorkspaces.RetainedPolygons;

    internal int ReservedProofIndexLeaves => _proofEvidence.ReservedIndexLeaves;

    internal PhysicsEvidenceStatus CollectLiveCandidatesForTests(IPhysicsQueryLease lease, in PhysicsAabb bounds,
        QueryFilter filter, Span<int> candidates, out int required, JoltQueryView? view = null)
    {
        using var read = EnterProof(view, lease);
        var input = _proofEvidence.ReadLive(Selection(view, filter));
        var status = input.Collect(bounds, candidates, out required);
        if (status == PhysicsEvidenceStatus.Complete)
            for (int i = 0; i < required; i++) candidates[i] = input.Leaves[candidates[i]].LogicalBodyId;
        return status;
    }

    internal int[] ReadAuthoredBoundary(IPhysicsQueryLease lease, StaticHandle owner)
    {
        using var read = EnterProof(null, lease);
        var input = _proofEvidence.ReadLive(Selection(null, QueryFilter.StaticsOnly));
        foreach (ref readonly var leaf in input.Leaves)
        {
            if (leaf.Dynamic || leaf.LogicalBodyId != owner.Value || leaf.HullAddresses is not { } source) continue;
            var faces = new int[source.FaceCount];
            for (int i = 0; i < faces.Length; i++) faces[i] = source.Feature(i);
            return faces;
        }
        return [];
    }

    private JoltWorldGate.Interval EnterProof(JoltQueryView? view, IPhysicsQueryLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (lease is not QueryLease actual || !ReferenceEquals(actual.SourceWorld, this))
            throw new ArgumentException("The lease was not issued by this physics owner.", nameof(lease));
        if (!actual.AuthorizesProofReceiver(Receiver(view)))
            throw new ArgumentException("The lease was issued through another physics view.", nameof(lease));
        actual.AssertCurrent();
        return EnterQuery(view);
    }

    private void AssertEvidence(JoltQueryView? view, IPhysicsQueryLease lease, CapsuleFeatureStatus status,
        IPhysicsWorld? receiver, IPhysicsWorld? source, IPhysicsQueryLease? captured, Vector3 origin, long generation)
    {
        ArgumentNullException.ThrowIfNull(lease);
        if (status != CapsuleFeatureStatus.Complete) throw Refused(PhysicsEvidenceCurrentnessFailure.IncompleteResult);
        if (!ReferenceEquals(receiver, Receiver(view))) throw Refused(PhysicsEvidenceCurrentnessFailure.WrongReceiver);
        if (!ReferenceEquals(captured, lease)) throw Refused(PhysicsEvidenceCurrentnessFailure.WrongLease);
        if (!ReferenceEquals(source, this)) throw Refused(PhysicsEvidenceCurrentnessFailure.WrongSource);
        using var read = EnterProof(view, lease);
        if (origin != lease.Origin) throw Refused(PhysicsEvidenceCurrentnessFailure.WrongOrigin);
        if (generation != lease.GeometryGeneration) throw Refused(PhysicsEvidenceCurrentnessFailure.WrongGeneration);

        PhysicsEvidenceCurrentnessException Refused(PhysicsEvidenceCurrentnessFailure reason) =>
            new(reason, origin, generation);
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
        new(_geometryGeneration, filter, view?.ProofExclusions ?? default, SourceWorld: this, ExclusionsAreSorted: true);

    private IPhysicsWorld Receiver(JoltQueryView? view) => view is null ? this : view;

    private static int CandidateCapacity(scoped in PhysicsProofInput input) =>
        Math.Min(input.Leaves.Length, PhysicsCandidateIndex.MaximumWork);
}
