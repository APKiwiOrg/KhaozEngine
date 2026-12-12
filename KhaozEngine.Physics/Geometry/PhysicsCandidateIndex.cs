using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct PhysicsSelection
{
    readonly ReadOnlyMemory<int> _excludedStaticBodyIds;

    internal PhysicsSelection(long Generation, QueryFilter Filter = default,
        ReadOnlyMemory<int> ExcludedStaticBodyIds = default, int MaximumWork = PhysicsCandidateIndex.MaximumWork,
        IPhysicsWorld? SourceWorld = null, bool ExclusionsAreSorted = false)
    {
        this.Generation = Generation;
        this.Filter = Filter;
        this.MaximumWork = MaximumWork;
        _excludedStaticBodyIds = ExclusionsAreSorted || ExcludedStaticBodyIds.Length < 2
            ? ExcludedStaticBodyIds : SortedCopy(ExcludedStaticBodyIds.Span);
        this.SourceWorld = SourceWorld;
    }

    internal IPhysicsWorld? SourceWorld { get; }
    internal long Generation { get; }
    internal QueryFilter Filter { get; init; }
    internal int MaximumWork { get; }
    internal int? StaticTarget { get; init; }

    internal bool AllowsDynamics => Filter.Mobility != QueryMobility.Statics && StaticTarget is null;
    internal int StaticExclusionCount => _excludedStaticBodyIds.Length;

    internal bool Allows(in AdmittedColliderLeaf leaf) => leaf.Dynamic ? AllowsDynamics : AllowsStatic(leaf.LogicalBodyId);

    internal bool AllowsStatic(int id) =>
        Filter.Mobility != QueryMobility.Dynamics && (StaticTarget is null || StaticTarget == id) &&
            _excludedStaticBodyIds.Span.BinarySearch(id) < 0;

    private static int[] SortedCopy(ReadOnlySpan<int> exclusions)
    {
        int[] sorted = exclusions.ToArray();
        Array.Sort(sorted);
        return sorted;
    }
}

internal readonly ref struct PhysicsCandidateAdmission(PhysicsEvidenceStatus status, int required, ReadOnlySpan<int> ordinals)
{
    internal PhysicsEvidenceStatus Status { get; } = status;
    internal int Required { get; } = required;
    internal ReadOnlySpan<int> Ordinals { get; } = ordinals;
}

internal delegate void CandidateAdmissionAudit(ReadOnlySpan<AdmittedColliderLeaf> installed, bool indexed,
    PhysicsCandidateAdmission actual, PhysicsCandidateAdmission linear);

/// <summary>Spatial selection of installed outward bounds with admission before any caller output.</summary>
internal sealed class PhysicsCandidateIndex(PhysicsEvidenceSnapshot snapshot, bool indexAuthoredBounds)
{
    [ThreadStatic] private static CandidateAdmissionAudit? t_audit;
    private PhysicsLeafBoundsTree? _tree;

    internal const int MaximumWork = 4096;
    internal const int MaximumStaticEvidenceWork = 262_144;
    internal const float MaximumError = 0.001f;

    internal bool IsIndexed => _tree?.Ready == true;
    internal int ReservedLeaves => _tree?.Capacity ?? 0;

    internal static CandidateAdmissionAudit? ExchangeAudit(CandidateAdmissionAudit? next)
    {
        var previous = t_audit;
        t_audit = next;
        return previous;
    }

    internal void Reserve(int count) => (_tree ??= new(indexAuthoredBounds)).Reserve(count);

    internal void Release() => _tree = null;

    internal void Prepare(PhysicsCandidateIndex? prior = null) =>
        (_tree ??= new(indexAuthoredBounds)).Prepare(snapshot.Leaves, prior?._tree);

    internal static bool IsAdmissible(in AdmittedColliderLeaf leaf) =>
        leaf.Certified && leaf.ErrorMetres <= MaximumError;

    internal static PhysicsEvidenceStatus Collect(PhysicsEvidenceSnapshot? snapshot, in PhysicsAabb queryBounds,
        in PhysicsSelection selection, Span<int> leaves, out int required, bool useSweepBounds = false)
    {
        required = 0;
        return snapshot?.Index.Collect(queryBounds, selection, leaves, out required, useSweepBounds) ??
            PhysicsEvidenceStatus.Unresolved;
    }

    internal PhysicsEvidenceStatus Collect(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required, bool useSweepBounds = false)
    {
        using var scan = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedCandidateScan);
        bool indexed = IsIndexed && !queryBounds.IsUnbounded;
        var status = Collect(queryBounds, selection, leaves, out required, indexed, useSweepBounds);
        if (t_audit is { } audit)
        {
            Span<int> linear = stackalloc int[Math.Min(snapshot.Leaves.Length, Math.Min(leaves.Length, MaximumWork))];
            var expected = Collect(queryBounds, selection, linear, out int linearRequired, indexed: false, useSweepBounds);
            audit(snapshot.Leaves, indexed,
                new(status, required, leaves[..(status == PhysicsEvidenceStatus.Complete ? required : 0)]),
                new(expected, linearRequired, linear[..(expected == PhysicsEvidenceStatus.Complete ? linearRequired : 0)]));
        }
        return status;
    }

    internal PhysicsEvidenceStatus CollectLinear(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required) =>
        Collect(queryBounds, selection, leaves, out required, indexed: false, useSweepBounds: false);

    internal PhysicsEvidenceStatus CollectStaticEvidence(in PhysicsAabb bounds, in PhysicsSelection selection,
        Span<int> candidates, ref int remaining, out int count)
    {
        using var scan = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedCandidateScan);
        count = 0;
        if (!bounds.IsValid || !AdmitsStaticEvidence(selection, ref remaining) ||
            !_tree!.TrySelectStaticEvidence(snapshot.Leaves, bounds, selection, candidates, ref remaining, out int found))
            return PhysicsEvidenceStatus.Unresolved;
        count = found;
        candidates[..count].Sort();
        return PhysicsEvidenceStatus.Complete;
    }

    internal bool AdmitsStaticEvidence(in PhysicsSelection selection, ref int remaining) =>
        selection.Generation == snapshot.Generation && ReferenceEquals(selection.SourceWorld, snapshot.SourceWorld) &&
        selection.Filter == QueryFilter.StaticsOnly && IsIndexed &&
        _tree!.AdmitsStaticEvidence(snapshot.Leaves, selection, ref remaining);

    private PhysicsEvidenceStatus Collect(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required, bool indexed, bool useSweepBounds)
    {
        required = 0;
        if (selection.Generation != snapshot.Generation ||
            !ReferenceEquals(selection.SourceWorld, snapshot.SourceWorld) || !queryBounds.IsValid) return PhysicsEvidenceStatus.Unresolved;
        if (selection.Filter.Layers != 0 || selection.Filter.Mobility is < QueryMobility.All or > QueryMobility.Dynamics)
            return PhysicsEvidenceStatus.Unsupported;
        var installed = snapshot.Leaves;
        int limit = Math.Min(selection.MaximumWork, MaximumWork);
        if (limit < 0 || (!indexed && installed.Length > limit)) return PhysicsEvidenceStatus.Unresolved;

        Span<int> selected = stackalloc int[Math.Min(installed.Length, Math.Min(leaves.Length, limit))];
        int count;
        if (indexed)
        {
            if (!_tree!.Admits(installed, selection) ||
                !_tree.TrySelect(installed, queryBounds, selection, selected, limit, out count, useSweepBounds))
                return PhysicsEvidenceStatus.Unresolved;
        }
        else
        {
            count = 0;
            for (int i = 0; i < installed.Length; i++)
            {
                ref readonly var leaf = ref installed[i];
                if (!selection.Allows(leaf)) continue;
                if (!IsAdmissible(leaf)) return PhysicsEvidenceStatus.Unresolved;
                if (!queryBounds.Intersects(useSweepBounds ? CapsuleSweepAperture.LeafBounds(leaf) : leaf.Bounds))
                    continue;
                if (count < selected.Length) selected[count] = i;
                count++;
            }
        }

        required = count;
        if (leaves.Length < count) return PhysicsEvidenceStatus.CapacityExceeded;
        var result = selected[..count];
        if (indexed) result.Sort();
        result.CopyTo(leaves);
        return PhysicsEvidenceStatus.Complete;
    }
}
