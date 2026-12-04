using System;
using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltRepresentedMeshCount(ulong ShapeToken, int TriangleCount);

public sealed partial class JoltPhysicsWorld
{
    internal JoltFootprintObserver? ObserveFootprintForTests { get; set; }

    internal SupportFootprintResult QueryFootprintWithWorkspaceForTests(JoltQueryView? view, IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, JoltFootprintWorkspace workspace, out JoltFootprintCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        workspace.EnterSuppliedLoan();
        try { return FootprintProof(view, lease, request, members, joins, filter, default, workspace, out completion); }
        finally { workspace.ExitSuppliedLoan(); }
    }

    internal CapsuleSweepResult SweepWithBudgetForTests(JoltQueryView? view, in CapsuleQueryDimensions capsule,
        Pose pose, Vector3 displacement, QueryFilter filter, int descendantBudget, out CapsuleSweepWork work)
    {
        work = new(descendantBudget);
        return SweepProof(view, capsule, pose, displacement, filter, ref work);
    }

    internal bool ReplaceProofPlacementForTests(StaticHandle target, int leafId, Pose pose, in PhysicsAabb bounds)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_statics.TryGetValue(target.Value, out var installed))
            throw new ArgumentException("The placement must belong to a live static.", nameof(target));
        var input = _proofEvidence.ReadLive(Selection(null, QueryFilter.StaticsOnly));
        return input.IsAvailable && _proofEvidence.ReplaceLivePlacementForTests(target, leafId, installed.shape,
            _geometryGeneration, pose, bounds);
    }

    internal JoltRepresentedMeshCount? ReadRepresentedMeshCountForTests(IPhysicsQueryLease lease, StaticHandle target,
        JoltQueryView? view = null)
    {
        using var read = EnterProof(view, lease);
        if (!_statics.TryGetValue(target.Value, out var installed)) return null;
        var input = _proofEvidence.ReadLive(Selection(view, QueryFilter.StaticsOnly));
        foreach (ref readonly var leaf in input.Leaves)
            if (!leaf.Dynamic && leaf.LogicalBodyId == target.Value && input.Allows(leaf) &&
                leaf.Represented is SnapshotMeshShape mesh)
                return new(installed.shape, mesh.Indices.Length / 3);
        return null;
    }

    internal void AdvanceUnhandledGenerationForTests()
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        _geometryGeneration = checked(_geometryGeneration + 1);
    }
}
