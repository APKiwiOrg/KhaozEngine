using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly ref struct PhysicsProofInput(PhysicsEvidenceSnapshot? snapshot, PhysicsSelection selection)
{
    internal bool IsAvailable => snapshot is not null;
    internal ReadOnlySpan<AdmittedColliderLeaf> Leaves => snapshot is null ? default : snapshot.Leaves;
    internal QueryFilter Filter => selection.Filter;

    internal bool Allows(in AdmittedColliderLeaf leaf) => selection.Allows(leaf);

    internal bool AdmitsStoredSweepDomain(ref CapsuleSweepWork work) =>
        snapshot?.SweepEligibility is { } eligibility && eligibility.AdmitsStoredDomain(selection, ref work);

    internal bool AdmitsSweep(in CapsuleQueryDimensions capsule, Vector3 centre, Vector3 displacement,
        ref CapsuleSweepWork work) =>
        snapshot?.SweepEligibility is { } eligibility && eligibility.AdmitsSweep(selection, capsule, centre, displacement, ref work);

    internal PhysicsProofInput ForStaticTarget(StaticHandle target) =>
        new(snapshot, selection with { StaticTarget = target.Value });

    internal PhysicsProofInput ForStaticSupport() => Filter.Mobility == QueryMobility.All
        ? new(snapshot, selection with { Filter = Filter with { Mobility = QueryMobility.Statics } })
        : this;

    internal PhysicsEvidenceStatus Collect(in PhysicsAabb bounds, Span<int> candidates, out int required) =>
        PhysicsCandidateIndex.Collect(snapshot, bounds, selection, candidates, out required);

    internal PhysicsEvidenceStatus CollectSweep(in PhysicsAabb bounds, Span<int> candidates, out int required) =>
        PhysicsCandidateIndex.Collect(snapshot, bounds, selection, candidates, out required, useSweepBounds: true);

    internal PhysicsEvidenceStatus CollectStaticEvidence(in PhysicsAabb bounds, Span<int> candidates,
        ref int remaining, out int count)
    {
        count = 0;
        return snapshot is null ? PhysicsEvidenceStatus.Unresolved :
            snapshot.Index.CollectStaticEvidence(bounds, selection, candidates, ref remaining, out count);
    }

    internal bool AdmitsStaticEvidence(ref int remaining) =>
        snapshot is not null && snapshot.Index.AdmitsStaticEvidence(selection, ref remaining);
}
