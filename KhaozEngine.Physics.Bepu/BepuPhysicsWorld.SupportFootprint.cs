using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

public sealed partial class BepuPhysicsWorld : IPhysicsSupportFootprint
{
    readonly InstalledSupportGeometryCache _installedSupportGeometry = new();
    long _staticGeometryVersion;

    // Writers advance this version and invalidate published topology inside their exclusive interval.
    void StaticGeometryChanged(StaticHandle? owner = null)
    {
        checked { _staticGeometryVersion++; }
        if (owner is { } changed) _installedSupportGeometry.Remove(changed);
        else _installedSupportGeometry.Clear();
    }

    /// <inheritdoc/>
    public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
        QuerySupportFootprintCore(this, lease, request, members, joins, filter, null);

    /// <inheritdoc/>
    public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        AssertFootprintCurrentCore(this, result, lease);

    void AssertFootprintCurrentCore(IPhysicsWorld receiver, in SupportFootprintResult result, IPhysicsQueryLease lease)
    {
        AuthenticateFeatureLease(lease);
        if (result.Status != CapsuleFeatureStatus.Complete || !ReferenceEquals(result.QueryWorld, receiver) ||
            !ReferenceEquals(result.Lease, lease))
            throw new InvalidOperationException("The footprint belongs to another receiver or read interval.");
        if (!ReferenceEquals(result.SourceWorld, this) || result.Origin != lease.Origin ||
            result.GeometryGeneration != lease.GeometryGeneration)
            throw new InvalidOperationException("The footprint metadata does not describe its original read interval.");
    }

    SupportFootprintResult QuerySupportFootprintCore(IPhysicsWorld receiver, IPhysicsQueryLease lease,
        in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins,
        QueryFilter filter, StaticQueryExclusions? exclusions)
    {
        // Taken first, so a refused or throwing query still consumes the request and no later query inherits it.
        bool certificationJoins = SupportCertificationJoins.Take();
        AuthenticateFeatureLease(lease);
        using QueryOperation scope = EnterQuery();
        ArgumentNullException.ThrowIfNull(request.AxisProposal.Probe);
        ArgumentNullException.ThrowIfNull(request.FootProposal.Probe);
        if (filter.Mobility is < QueryMobility.All or > QueryMobility.Dynamics || filter.Layers != 0)
            throw new ArgumentException("The footprint query does not support this filter value.", nameof(filter));
        if (joins.Length < (long)members.Length * SupportFootprintResult.JoinWordsFor(members.Length))
            throw new ArgumentException("The join span must hold members.Length * JoinWordsFor(members.Length) words.", nameof(joins));
        QueryScratch scratch = scope.Scratch;
        SupportFootprintCollector collector = scratch.Footprints.Take();
        try
        {
            FootprintReuseSession? reuse = FootprintReuse(receiver, lease, exclusions, collector);
            ulong sourceVersion = reuse?.SourceVersion ?? 0;
            SupportFootprintProofKey key = reuse is null ? default :
                SupportFootprintProofKey.Create(request, filter, certificationJoins);
            if (reuse is not null)
            {
                reuse.AssertCurrent(lease);
                if (reuse.Memo.TryCopy(receiver, lease, key, members, joins, out var copied)) return copied;
            }
            SupportFootprintResult result = CollectFootprint(collector, receiver, lease, request, members, joins, filter,
                exclusions, certificationJoins);
            SupportQueryDiagnostics.ObserveCurvedWork(collector.CurvedWork with { FootprintStatus = result.Status });
            SupportQueryDiagnostics.Refusal(result.Status);
            // A diagnostic callback may have reset or closed the source while the full evaluator ran.
            // That cannot seed a later domain or add a failure after the evaluator committed its output.
            if (reuse is not null && result.Status == CapsuleFeatureStatus.Complete &&
                reuse.SourceVersion == sourceVersion && reuse.Matches(lease))
                reuse.Memo.Remember(key, result, members, joins);
            return result;
        }
        finally { scratch.Footprints.Restore(collector); }
    }

    SupportFootprintResult CollectFootprint(SupportFootprintCollector collector, IPhysicsWorld receiver,
        IPhysicsQueryLease lease, in SupportFootprintRequest request, Span<SupportFootprintMember> members,
        Span<ulong> joins, QueryFilter filter, StaticQueryExclusions? exclusions, bool certificationJoins)
    {
        if (!collector.Begin(request) || request.Radius > 2 || !FootprintProposalDomain(request.AxisProposal) ||
            !FootprintProposalDomain(request.FootProposal)) return collector.Refused(CapsuleFeatureStatus.Unsupported);
        QueryFilter proposals = QueryFilter.StaticsOnly with { CullBackFaces = true };
        Span<bool> missing = stackalloc bool[2];
        for (int index = 0; index < 2; index++)
        {
            using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportProposals);
            SupportQueryDiagnostics.Record(SupportQueryCounter.Proposals);
            SupportFootprintProposal proposal = index == 0 ? request.AxisProposal : request.FootProposal;
            SweepHit hit = default;
            bool found = filter.Mobility != QueryMobility.Dynamics && SweepCapsuleCore(proposal.Probe, proposal.Start,
                -Vector3.UnitY, proposal.Distance, out hit, proposals, exclusions);
            missing[index] = !found && filter.Mobility != QueryMobility.Dynamics;
            collector.Proposal(index, found ? hit : null);
        }
        // Selection and live pose proofs run under the original lease. Only admitted local topology is retained.
        System.Collections.Generic.List<(StaticHandle Seam, BepuPhysics.StaticHandle Installed)> candidates;
        using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportTraversal))
            candidates = collector.Candidates(_sim, _reverseHandles, exclusions);
        for (int index = 0; index < missing.Length; index++)
        {
            if (!missing[index]) continue;
            var proposal = index == 0 ? request.AxisProposal : request.FootProposal;
            foreach (var (_, installed) in candidates)
            {
                _sim.Statics.GetDescription(installed, out var description);
                if (description.Pose.Orientation != Quaternion.Identity ||
                    description.Shape.Type != default(BepuPhysics.Collidables.Box).TypeId) continue;
                ref var box = ref _sim.Shapes.GetShape<BepuPhysics.Collidables.Box>(description.Shape.Index);
                var half = new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength);
                if (!ClosedBoxProposal.ApproachesTop(proposal, description.Pose.Position, half, proposal.Distance))
                    continue;
                collector.BeginProposalContact(index, proposal.Distance, authenticated: true);
                break;
            }
        }
        foreach (var (seam, installed) in candidates)
        {
            if (filter.Mobility == QueryMobility.Dynamics) break;
            _sim.Statics.GetDescription(installed, out var description);
            CapsuleFeatureStatus captured = collector.Collect(_sim, seam, description, _installedSupportGeometry,
                _staticGeometryVersion, _authoredStatics.GetValueOrDefault(seam.Value));
            if (captured != CapsuleFeatureStatus.Complete) return collector.Refused(captured);
        }
        if (filter.Mobility != QueryMobility.Dynamics && collector.BeginBelowBandPass())
            foreach (var (seam, installed) in candidates)
            {
                _sim.Statics.GetDescription(installed, out var description);
                CapsuleFeatureStatus captured = collector.Collect(_sim, seam, description, _installedSupportGeometry,
                    _staticGeometryVersion, _authoredStatics.GetValueOrDefault(seam.Value));
                if (captured != CapsuleFeatureStatus.Complete) return collector.Refused(captured);
            }
        return collector.Publish(receiver, lease, members, joins, certificationJoins);
    }

    static bool FootprintProposalDomain(in SupportFootprintProposal proposal) =>
        proposal.Probe.Radius is >= 0.01f and <= 2f && proposal.Probe.Length <= 8 &&
        SupportProposalAdmission.Admits(proposal.Start);
}
