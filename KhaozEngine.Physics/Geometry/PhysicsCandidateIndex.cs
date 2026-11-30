using System;
using System.Numerics;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct PhysicsAabb(Vector3 Lower, Vector3 Upper)
{
    internal static PhysicsAabb AllFinite => new(new(-float.MaxValue), new(float.MaxValue));

    internal bool IsUnbounded => Lower == AllFinite.Lower && Upper == AllFinite.Upper;

    internal bool IsValid => Finite(Lower) && Finite(Upper) &&
        Lower.X <= Upper.X && Lower.Y <= Upper.Y && Lower.Z <= Upper.Z;

    internal bool Intersects(in PhysicsAabb other) =>
        Lower.X <= other.Upper.X && Upper.X >= other.Lower.X &&
        Lower.Y <= other.Upper.Y && Upper.Y >= other.Lower.Y &&
        Lower.Z <= other.Upper.Z && Upper.Z >= other.Lower.Z;

    internal static bool Finite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

internal readonly record struct PhysicsSelection
{
    readonly HashSet<int>? _excludedStaticBodyIds;

    internal PhysicsSelection(long Generation, QueryFilter Filter = default,
        ReadOnlyMemory<int> ExcludedStaticBodyIds = default, int MaximumWork = PhysicsCandidateIndex.MaximumWork)
    {
        this.Generation = Generation;
        this.Filter = Filter;
        this.MaximumWork = MaximumWork;
        _excludedStaticBodyIds = ExcludedStaticBodyIds.IsEmpty ? null : new(ExcludedStaticBodyIds.ToArray());
    }

    internal long Generation { get; }
    internal QueryFilter Filter { get; init; }
    internal int MaximumWork { get; }
    internal int? StaticTarget { get; init; }

    internal bool Allows(in AdmittedColliderLeaf leaf) => leaf.Dynamic
        ? Filter.Mobility != QueryMobility.Statics && StaticTarget is null
        : Filter.Mobility != QueryMobility.Dynamics && (StaticTarget is null || StaticTarget == leaf.LogicalBodyId) &&
            !(_excludedStaticBodyIds?.Contains(leaf.LogicalBodyId) ?? false);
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
internal sealed class PhysicsCandidateIndex(PhysicsEvidenceSnapshot snapshot)
{
    [ThreadStatic] private static int? t_leafVisits;
    [ThreadStatic] private static CandidateAdmissionAudit? t_audit;
    private PhysicsLeafBoundsTree? _tree;

    internal const int MaximumWork = 4096;
    internal const float MaximumError = 0.001f;

    internal bool IsIndexed => _tree?.Ready == true;
    internal int ReservedLeaves => _tree?.Capacity ?? 0;

    internal static CandidateAdmissionAudit? ExchangeAudit(CandidateAdmissionAudit? next)
    {
        var previous = t_audit;
        t_audit = next;
        return previous;
    }

    internal static int? ExchangeLeafVisits(int? next)
    {
        int? previous = t_leafVisits;
        t_leafVisits = next;
        return previous;
    }

    internal static int LeafVisits => t_leafVisits.GetValueOrDefault();

    internal void Reserve(int count) => (_tree ??= new()).Reserve(count);

    internal void Release() => _tree = null;

    internal void Prepare(PhysicsCandidateIndex? prior = null) =>
        (_tree ??= new()).Prepare(snapshot.Leaves, prior?._tree);

    internal static bool IsAdmissible(in AdmittedColliderLeaf leaf) =>
        leaf.Certified && leaf.ErrorMetres <= MaximumError;

    internal static PhysicsEvidenceStatus Collect(PhysicsEvidenceSnapshot? snapshot, in PhysicsAabb queryBounds,
        in PhysicsSelection selection, Span<int> leaves, out int required)
    {
        required = 0;
        return snapshot?.Index.Collect(queryBounds, selection, leaves, out required) ?? PhysicsEvidenceStatus.Unresolved;
    }

    internal PhysicsEvidenceStatus Collect(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required)
    {
        using var scan = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedCandidateScan);
        bool indexed = IsIndexed && !queryBounds.IsUnbounded;
        var status = Collect(queryBounds, selection, leaves, out required, indexed);
        if (t_audit is { } audit)
        {
            Span<int> linear = stackalloc int[Math.Min(snapshot.Leaves.Length, leaves.Length)];
            int? visits = ExchangeLeafVisits(null);
            PhysicsEvidenceStatus expected;
            int linearRequired;
            try { expected = CollectLinear(queryBounds, selection, linear, out linearRequired); }
            finally { ExchangeLeafVisits(visits); }
            audit(snapshot.Leaves, indexed,
                new(status, required, leaves[..(status == PhysicsEvidenceStatus.Complete ? required : 0)]),
                new(expected, linearRequired, linear[..(expected == PhysicsEvidenceStatus.Complete ? linearRequired : 0)]));
        }
        return status;
    }

    internal PhysicsEvidenceStatus CollectLinear(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required) => Collect(queryBounds, selection, leaves, out required, indexed: false);

    private PhysicsEvidenceStatus Collect(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required, bool indexed)
    {
        required = 0;
        if (selection.Generation != snapshot.Generation || !queryBounds.IsValid) return PhysicsEvidenceStatus.Unresolved;
        if (selection.Filter.Layers != 0 || selection.Filter.Mobility is < QueryMobility.All or > QueryMobility.Dynamics)
            return PhysicsEvidenceStatus.Unsupported;
        var installed = snapshot.Leaves;
        if (selection.MaximumWork < installed.Length || installed.Length > MaximumWork) return PhysicsEvidenceStatus.Unresolved;

        Span<int> selected = stackalloc int[Math.Min(installed.Length, leaves.Length)];
        int count;
        if (indexed)
        {
            if (!_tree!.Admits(installed, selection)) return PhysicsEvidenceStatus.Unresolved;
            count = _tree.Select(installed, queryBounds, selection, selected, out int visits);
            if (t_leafVisits.HasValue) t_leafVisits += visits;
        }
        else
        {
            count = 0;
            for (int i = 0; i < installed.Length; i++)
            {
                if (t_leafVisits.HasValue) t_leafVisits++;
                ref readonly var leaf = ref installed[i];
                if (!selection.Allows(leaf)) continue;
                if (!IsAdmissible(leaf)) return PhysicsEvidenceStatus.Unresolved;
                if (!queryBounds.Intersects(leaf.Bounds)) continue;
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
