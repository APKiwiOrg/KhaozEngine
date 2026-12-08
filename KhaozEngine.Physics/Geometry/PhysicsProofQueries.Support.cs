using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static partial class PhysicsProofQueries
{
    internal static CapsuleFeatureEvaluation QueryCapsuleFeature(scoped in PhysicsProofInput input,
        StaticHandle target, CapsuleShape capsule,
        Pose pose, float maximumSeparationMetres, int faceCapacity, Span<int> candidates,
        AuthoredSupportOutput authored = default, CapsuleFeatureWorkspace? workspace = null)
    {
        if (!input.IsAvailable)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
        var status = input.ForStaticTarget(target).Collect(PhysicsAabb.AllFinite, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete)
            return CapsuleFeatureEvaluation.Refused(FeatureStatus(status));
        if (count == 0) return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unavailable);
        if (!UprightProbe(capsule, pose, maximumSeparationMetres) ||
            !RepresentedGeometryTransforms.PosePoint(pose, Vector3.Zero).IsResolved)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unsupported);
        if (count > CapsuleFeatureTopology.MaximumLeaves)
            return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.CapacityExceeded);

        var leaves = workspace?.Leaves ?? new CapsuleFeaturePolyhedron[count];
        workspace?.Geometry.Reset();
        for (int i = 0; i < count; i++)
        {
            ref readonly var leaf = ref input.Leaves[candidates[i]];
            if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map))
                return CapsuleFeatureEvaluation.Refused(CapsuleFeatureStatus.Unresolved);
            if (leaf.Represented is SnapshotMeshShape mesh && count == 1)
            {
                var capture = !SupportReferenceEvaluation.Active && leaf.ContactMesh is { } cache
                    ? cache.GetFeature(leaf, mesh, map, out var installed)
                    : PhysicsLeafGeometry.Mesh(leaf, mesh, map, out installed);
                return capture == CapsuleFeatureStatus.Complete
                    ? CapsuleFeatureMeshQuery.Evaluate(installed!, target, capsule, pose, maximumSeparationMetres,
                        faceCapacity, authored, workspace)
                    : CapsuleFeatureEvaluation.Refused(capture);
            }
            var captured = PhysicsLeafGeometry.Polyhedron(leaf, map, workspace?.Geometry, out var polyhedron,
                publishIncidence: true);
            if (captured != CapsuleFeatureStatus.Complete) return CapsuleFeatureEvaluation.Refused(captured);
            leaves[i] = polyhedron!;
        }
        return CapsuleFeatureGeometryQuery.Evaluate(leaves.AsSpan(0, count), target, capsule, pose,
            maximumSeparationMetres, faceCapacity, authored, workspace);
    }

    internal static SupportNeighborhoodResult QuerySupportNeighborhood(scoped in PhysicsProofInput input,
        CapsuleShape probe, Pose pose, float bandMetres,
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
        var selected = candidates[..count];
        if (!SupportNeighborhoodMeshCapture.FitsIndexBudget(input.Leaves, selected))
            return SupportNeighborhoodResult.Refused(CapsuleFeatureStatus.Unresolved);

        int work = count, remainingMeshNodes = SupportNeighborhoodMeshCapture.MaximumTraversalNodes;
        foreach (int candidate in selected)
        {
            ref readonly var leaf = ref input.Leaves[candidate];
            scratch.Polygons.Clear();
            scratch.Curves.Clear();
            geometry.Reset();
            var captured = leaf.Represented is SnapshotMeshShape mesh
                ? SupportNeighborhoodMeshCapture.Collect(leaf, mesh, scratch, ref remainingMeshNodes, ref work)
                : CaptureSupport(leaf, geometry, scratch.PolygonPool, scratch.Polygons, scratch.Curves,
                    scratch.Low, scratch.High, scratch.Reach.Upper, footprint: false, ref work);
            if (captured != CapsuleFeatureStatus.Complete) return SupportNeighborhoodResult.Refused(captured);
            var collected = scratch.CollectSource(new(leaf.LogicalBodyId));
            if (collected != CapsuleFeatureStatus.Complete) return SupportNeighborhoodResult.Refused(collected);
        }
        return scratch.Evaluate(elements.Length, joins.Length, authored);
    }

    internal static CapsuleFeatureStatus CollectSupportFootprint(scoped in PhysicsProofInput input,
        in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins,
        Span<int> candidates, SupportFootprintProof scratch, CapsuleFeatureCaptureScratch geometry)
    {
        ArgumentNullException.ThrowIfNull(request.AxisProposal.Probe);
        ArgumentNullException.ThrowIfNull(request.FootProposal.Probe);
        if (joins.Length < (long)members.Length * SupportFootprintResult.JoinWordsFor(members.Length))
            throw new ArgumentException("The join span does not hold a complete matrix.", nameof(joins));
        if (!input.IsAvailable)
            return CapsuleFeatureStatus.Unresolved;
        if (!scratch.Begin(request) || request.Radius > 2 || !FootprintProposalDomain(request.AxisProposal) ||
            !FootprintProposalDomain(request.FootProposal)) return CapsuleFeatureStatus.Unsupported;
        var bounds = new PhysicsAabb(scratch.Bounds.Minimum, scratch.Bounds.Maximum);
        SupportQueryDiagnostics.Record(SupportQueryCounter.Volumes);
        var status = input.ForStaticSupport().Collect(bounds, candidates, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return FeatureStatus(status);
        var retained = candidates[..count];
        scratch.RepresentedWalk.Begin(input.Leaves, retained);
        if (!ReconstructProposals(input.Leaves, retained, request, bounds, scratch, geometry))
            return CapsuleFeatureStatus.Unresolved;
        if (!scratch.RepresentedWalk.ReusesGeometry) scratch.PolygonPool.Reset();
        int work = count;
        int meshRemaining = UncachedFootprintFaces.MaximumMeshWork;
        var evaluated = CollectFootprint(input.Leaves, retained, scratch, geometry, bounds, ref work, ref meshRemaining);
        if (evaluated == CapsuleFeatureStatus.Complete && count > 0 && scratch.BeginBelowBandPass())
            evaluated = CollectFootprint(input.Leaves, retained, scratch, geometry, bounds, ref work, ref meshRemaining);
        return evaluated;
    }

    static CapsuleFeatureStatus CollectFootprint(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates,
        SupportFootprintProof scratch, CapsuleFeatureCaptureScratch geometry, PhysicsAabb bounds, ref int work,
        ref int meshRemaining)
    {
        ReadOnlySpan<double> low = [bounds.Lower.X, bounds.Lower.Y, bounds.Lower.Z];
        ReadOnlySpan<double> high = [bounds.Upper.X, bounds.Upper.Y, bounds.Upper.Z];
        for (int i = 0; i < candidates.Length; i++)
        {
            ref readonly var leaf = ref leaves[candidates[i]];
            if (scratch.WorkFailed) return CapsuleFeatureStatus.Unsupported;
            var owner = new StaticHandle(leaf.LogicalBodyId);
            var form = StreamedFootprintForm(leaf, scratch);
            if (form is { UsesIndexedMesh: false })
            {
                var admitted = form.Charge(ref work);
                if (admitted != CapsuleFeatureStatus.Complete) return admitted;
                var streamed = scratch.CollectRepresentedSource(owner, form, low, high);
                if (streamed != CapsuleFeatureStatus.Complete) return streamed;
                continue;
            }
            if (form is not null || StreamsUncachedFaces(leaf, scratch))
            {
                var admitted = UncachedFootprintFaces.Prepare(leaf, scratch, geometry, bounds, ref meshRemaining,
                    out var faces);
                if (admitted != CapsuleFeatureStatus.Complete) return admitted;
                var streamed = scratch.CollectUncachedFaces(faces);
                if (streamed != CapsuleFeatureStatus.Complete) return streamed;
                continue;
            }
            int firstPolygon = scratch.PolygonPool.RentedCount;
            int firstMember = scratch.MemberCount;
            var captured = ReadFootprintSource(i, leaf, scratch, geometry, low, high, ref work);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
            var collected = scratch.CollectSource(owner);
            if (collected != CapsuleFeatureStatus.Complete) return collected;
            if (!scratch.RepresentedWalk.ReusesGeometry) scratch.KeepMemberPolygons(firstPolygon, firstMember);
        }
        return CapsuleFeatureStatus.Complete;
    }

    static RepresentedSupportForm? StreamedFootprintForm(in AdmittedColliderLeaf leaf, SupportFootprintProof scratch) =>
        scratch.RepresentedWalk.ReusesGeometry || SupportReferenceEvaluation.Active
            ? null : scratch.RepresentedWalk.AcquireForm(leaf);

    static bool StreamsUncachedFaces(in AdmittedColliderLeaf leaf, SupportFootprintProof scratch)
    {
        // Large meshes use indexed admission even when evaluating each retained face without shortcuts.
        if (SupportReferenceEvaluation.Active)
            return leaf.Represented is SnapshotMeshShape mesh && mesh.Indices.Length / 3 > SupportFootprintResult.MaximumElements;
        return !scratch.RepresentedWalk.ReusesGeometry &&
            !PhysicsLeafGeometry.TryCurved(leaf.Represented, out _, out _, out _);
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
        var status = !SupportReferenceEvaluation.Active && walk.AcquireForm(leaf) is { } form
            ? form.Collect(new(leaf.LogicalBodyId), scratch.PolygonPool, scratch.Polygons, scratch.Curves, low, high, ref work)
            : CaptureSupport(leaf, geometry, scratch.PolygonPool, scratch.Polygons, scratch.Curves,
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
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map)) return CapsuleFeatureStatus.Unresolved;
        using var capture = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSupportCapture);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var kind, out float radius, out float half))
            return radius <= 64f && half <= 64f
                ? SupportCurvedGeometry.Leaf(kind, radius, half, leaf.Pose.Position, leaf.LeafId, map, curves, leaf.OwnedFeatureIds)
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
            var captured = SupportMeshPolygon.Capture(leaf, mesh, i / 3, map, pool, footprint, out var polygon);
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
