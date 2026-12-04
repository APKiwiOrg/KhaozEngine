using System;
using System.Numerics;
using System.Threading;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct JoltRepresentedMeshCount(ulong ShapeToken, int TriangleCount);

public sealed partial class JoltPhysicsWorld
{
    internal JoltFootprintObserver? ObserveFootprintForTests { get; set; }

    internal SupportFootprintResult QueryFootprintWithWorkspaceForTests(JoltQueryView? view, IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, FootprintLoanIdentity loan, out JoltFootprintCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(loan);
        return loan.Query(this, view, lease, request, members, joins, filter, out completion);
    }

    internal sealed class FootprintLoanIdentity
    {
        private readonly JoltFootprintWorkspace? _supplied;
        private int _active;

        internal FootprintLoanIdentity() { }

        internal FootprintLoanIdentity(int curvedWorkLimit) => _supplied = new(curvedWorkLimit, this);

        internal SupportFootprintResult Query(JoltPhysicsWorld owner, JoltQueryView? view, IPhysicsQueryLease lease,
            in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
            QueryFilter filter, out JoltFootprintCompletion completion)
        {
            var workspace = _supplied ?? throw new JoltFootprintLoanException(JoltFootprintLoanRefusal.PooledWorkspace);
            if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
                throw new JoltFootprintLoanException(JoltFootprintLoanRefusal.AlreadyBorrowed);
            try { return owner.FootprintProof(view, lease, request, members, joins, filter, default, workspace, out completion); }
            finally
            {
                try { workspace.Proof.TrimOversizedGeometry(); }
                finally { Volatile.Write(ref _active, 0); }
            }
        }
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
