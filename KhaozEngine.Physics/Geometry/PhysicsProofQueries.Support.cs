using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    internal static CapsuleFeatureResult QueryCapsuleFeature(scoped in PhysicsProofInput input,
        IPhysicsQueryLease lease, StaticHandle target, CapsuleShape capsule,
        Pose pose, float maximumSeparationMetres, Span<CapsuleIncidentFace> faces, Span<int> candidates,
        out int authoredFeature, AuthoredSupportOutput authored = default)
    {
        authoredFeature = -1;
        if (!input.IsAvailable)
            return CapsuleFeatureResult.Refused(CapsuleFeatureStatus.Unresolved);
        var status = input.ForStaticTarget(target).Collect(PhysicsAabb.AllFinite, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete)
            return CapsuleFeatureResult.Refused(FeatureStatus(status));
        if (count == 0) return CapsuleFeatureResult.Refused(CapsuleFeatureStatus.Unavailable);
        if (!UprightProbe(capsule, pose, maximumSeparationMetres) ||
            !RepresentedGeometryTransforms.PosePoint(pose, Vector3.Zero).IsResolved)
            return CapsuleFeatureResult.Refused(CapsuleFeatureStatus.Unsupported);
        if (count > CapsuleFeatureTopology.MaximumLeaves)
            return CapsuleFeatureResult.Refused(CapsuleFeatureStatus.CapacityExceeded);

        var leaves = new CapsuleFeaturePolyhedron[count];
        for (int i = 0; i < count; i++)
        {
            ref readonly var leaf = ref input.Leaves[candidates[i]];
            if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map))
                return CapsuleFeatureResult.Refused(CapsuleFeatureStatus.Unresolved);
            if (leaf.Represented is SnapshotMeshShape mesh && count == 1)
            {
                var capture = PhysicsLeafGeometry.Mesh(leaf, mesh, map, out var installed);
                return capture == CapsuleFeatureStatus.Complete
                    ? CapsuleFeatureMeshQuery.Query(installed!, input.Receiver, lease,
                        target, capsule, pose, maximumSeparationMetres, faces, out authoredFeature, authored)
                    : CapsuleFeatureResult.Refused(capture);
            }
            var captured = PhysicsLeafGeometry.Polyhedron(leaf, map, null, out var polyhedron);
            if (captured != CapsuleFeatureStatus.Complete) return CapsuleFeatureResult.Refused(captured);
            leaves[i] = polyhedron!;
        }
        return CapsuleFeatureGeometryQuery.Query(leaves, input.Receiver, lease, target,
            capsule, pose, maximumSeparationMetres, faces, out authoredFeature, authored);
    }

    internal static SupportNeighborhoodResult QuerySupportNeighborhood(scoped in PhysicsProofInput input,
        IPhysicsQueryLease lease, CapsuleShape probe, Pose pose, float bandMetres,
        Span<SupportElement> elements, Span<ulong> joins, Span<int> candidates,
        SupportNeighborhoodProof scratch, CapsuleFeatureCaptureScratch geometry, AuthoredSupportOutput authored = default)
    {
        if (joins.Length < (long)elements.Length * SupportNeighborhoodResult.JoinWordsFor(elements.Length))
            throw new ArgumentException("The join span does not hold a complete matrix.", nameof(joins));
        if (!UprightProbe(probe, pose, bandMetres)) return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.Unsupported);
        if (!input.IsAvailable)
            return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.Unresolved);
        scratch.Begin(probe, pose, bandMetres);
        if (!scratch.IsResolved) return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.Unsupported);
        PhysicsAabb bounds = SupportNeighborhoodProof.CandidateBounds(probe, pose, bandMetres);
        var status = input.ForStaticSupport().Collect(bounds, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return SupportNeighborhoodResult.Refused(FeatureStatus(status));
        geometry.Reset();
        int work = count;
        foreach (int candidate in candidates[..count])
        {
            ref readonly var leaf = ref input.Leaves[candidate];
            scratch.Polygons.Clear();
            scratch.Curves.Clear();
            var captured = CaptureSupport(leaf, geometry, scratch.PolygonPool, scratch.Polygons, scratch.Curves,
                scratch.Low, scratch.High, scratch.Reach.Upper, footprint: false, ref work);
            if (captured != CapsuleFeatureStatus.Complete) return SupportNeighborhoodResult.Refused(captured);
            var collected = scratch.CollectSource(new(leaf.LogicalBodyId));
            if (collected != CapsuleFeatureStatus.Complete) return SupportNeighborhoodResult.Refused(collected);
        }
        return scratch.Publish(input.Receiver, lease, elements, joins, authored);
    }

    internal static SupportFootprintResult QuerySupportFootprint(scoped in PhysicsProofInput input,
        IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins,
        Span<int> candidates, SupportFootprintProof scratch, CapsuleFeatureCaptureScratch geometry,
        bool certificationJoins = false, AuthoredSupportOutput authored = default)
    {
        ArgumentNullException.ThrowIfNull(request.AxisProposal.Probe);
        ArgumentNullException.ThrowIfNull(request.FootProposal.Probe);
        if (joins.Length < (long)members.Length * SupportFootprintResult.JoinWordsFor(members.Length))
            throw new ArgumentException("The join span does not hold a complete matrix.", nameof(joins));
        if (!input.IsAvailable)
            return SupportFootprintResult.Refused(CapsuleFeatureStatus.Unresolved);
        if (!scratch.Begin(request) || request.Radius > 2 || !FootprintProposalDomain(request.AxisProposal) ||
            !FootprintProposalDomain(request.FootProposal)) return scratch.Refused(CapsuleFeatureStatus.Unsupported);
        var bounds = new PhysicsAabb(scratch.Bounds.Minimum, scratch.Bounds.Maximum);
        var status = input.ForStaticSupport().Collect(bounds, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return scratch.Refused(FeatureStatus(status));
        var retained = candidates[..count];
        scratch.RepresentedWalk.Begin(input.Leaves, retained);
        if (!ReconstructProposals(input.Leaves, retained, request, bounds, scratch, geometry))
            return scratch.Refused(CapsuleFeatureStatus.Unresolved);
        if (!scratch.RepresentedWalk.ReusesGeometry) scratch.PolygonPool.Reset();
        int work = count;
        var evaluated = CollectFootprint(input.Leaves, retained, scratch, geometry, bounds, ref work);
        if (evaluated == CapsuleFeatureStatus.Complete && count > 0 && scratch.BeginBelowBandPass())
            evaluated = CollectFootprint(input.Leaves, retained, scratch, geometry, bounds, ref work);
        return evaluated == CapsuleFeatureStatus.Complete
            ? scratch.Publish(input.Receiver, lease, members, joins, certificationJoins, authored)
            : scratch.Refused(evaluated);
    }

    static CapsuleFeatureStatus CollectFootprint(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates,
        SupportFootprintProof scratch, CapsuleFeatureCaptureScratch geometry, PhysicsAabb bounds, ref int work)
    {
        ReadOnlySpan<double> low = [bounds.Lower.X, bounds.Lower.Y, bounds.Lower.Z];
        ReadOnlySpan<double> high = [bounds.Upper.X, bounds.Upper.Y, bounds.Upper.Z];
        for (int i = 0; i < candidates.Length; i++)
        {
            ref readonly var leaf = ref leaves[candidates[i]];
            if (scratch.WorkFailed) return CapsuleFeatureStatus.Unsupported;
            int firstPolygon = scratch.PolygonPool.RentedCount;
            int firstMember = scratch.MemberCount;
            var captured = ReadFootprintSource(i, leaf, scratch, geometry, low, high, ref work);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
            var collected = scratch.CollectSource(new(leaf.LogicalBodyId));
            if (collected != CapsuleFeatureStatus.Complete) return collected;
            if (!scratch.RepresentedWalk.ReusesGeometry) scratch.KeepMemberPolygons(firstPolygon, firstMember);
        }
        return CapsuleFeatureStatus.Complete;
    }

    static CapsuleFeatureStatus ReadFootprintSource(int index, in AdmittedColliderLeaf leaf,
        SupportFootprintProof scratch, CapsuleFeatureCaptureScratch geometry,
        ReadOnlySpan<double> low, ReadOnlySpan<double> high, ref int work)
    {
        scratch.Polygons.Clear();
        scratch.Curves.Clear();
        var walk = scratch.RepresentedWalk;
        if (walk.ReusesGeometry && walk.TryRead(index, scratch.Polygons, scratch.Curves, ref work))
            return work <= PhysicsCandidateIndex.MaximumWork ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unresolved;
        using var source = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSourceWalk);
        geometry.Reset();
        int before = work;
        var status = CaptureSupport(leaf, geometry, scratch.PolygonPool, scratch.Polygons, scratch.Curves,
            low, high, 0, footprint: true, ref work);
        if (status == CapsuleFeatureStatus.Complete && walk.ReusesGeometry)
            walk.Store(index, scratch.Polygons, scratch.Curves, work - before);
        return status;
    }

    static CapsuleFeatureStatus CaptureSupport(in AdmittedColliderLeaf leaf, CapsuleFeatureCaptureScratch scratch,
        SupportPolygonPool pool, List<SupportPolygon> polygons, List<SupportCurvedLeaf> curves,
        ReadOnlySpan<double> low, ReadOnlySpan<double> high, double reach, bool footprint, ref int work)
    {
        StaticHandle owner = new(leaf.LogicalBodyId);
        if (footprint && !SupportReferenceEvaluation.Active && leaf.SupportForm is { } form)
            return form.Collect(owner, pool, polygons, curves, low, high, ref work);
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map)) return CapsuleFeatureStatus.Unresolved;
        using var capture = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSupportCapture);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var kind, out float radius, out float half))
            return radius <= 64f && half <= 64f
                ? SupportCurvedGeometry.Leaf(kind, radius, half, leaf.Pose.Position, leaf.LeafId, map, curves, leaf.AuthoredFeatureIds.ToArray())
                : CapsuleFeatureStatus.Unsupported;
        if (leaf.Represented is not SnapshotMeshShape mesh)
        {
            var status = PhysicsLeafGeometry.Polyhedron(leaf, map, scratch, out var polyhedron);
            if (status == CapsuleFeatureStatus.Complete)
                SupportPolygons.Polygons(owner, polyhedron!, pool, polygons, footprint);
            return status;
        }
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            if (++work > PhysicsCandidateIndex.MaximumWork) return CapsuleFeatureStatus.Unresolved;
            int face = i / 3;
            int feature = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
            int id = leaf.LeafId * CapsuleFeatureMesh.MaximumTriangles + feature;
            var captured = SupportMeshPolygon.Capture(mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]],
                mesh.Vertices[mesh.Indices[i + 2]], owner, id, map, pool, footprint, out var polygon);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
            if (polygon is null) continue;
            if (SupportGeometry.BoxGap(low, high, polygon.Low, polygon.High) > reach) pool.ReturnLast();
            else polygons.Add(polygon);
        }
        return CapsuleFeatureStatus.Complete;
    }

    static bool FootprintProposalDomain(in SupportFootprintProposal proposal) =>
        UprightProbe(proposal.Probe, proposal.Start, 0) && proposal.Start.Orientation == Quaternion.Identity;

    static CapsuleFeatureStatus FeatureStatus(PhysicsEvidenceStatus status) => status switch
    {
        PhysicsEvidenceStatus.Unsupported => CapsuleFeatureStatus.Unsupported,
        _ => CapsuleFeatureStatus.Unresolved
    };
}
