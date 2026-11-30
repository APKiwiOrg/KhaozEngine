using System;
using System.Numerics;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct PhysicsAabb(Vector3 Lower, Vector3 Upper)
{
    internal static PhysicsAabb AllFinite => new(new(-float.MaxValue), new(float.MaxValue));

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

/// <summary>Bounded scan of immutable outward bounds with admission before any caller output.</summary>
internal sealed class PhysicsCandidateIndex(PhysicsEvidenceSnapshot snapshot)
{
    internal const int MaximumWork = 4096;
    internal const float MaximumError = 0.001f;

    internal static PhysicsEvidenceStatus Collect(PhysicsEvidenceSnapshot? snapshot, in PhysicsAabb queryBounds,
        in PhysicsSelection selection, Span<int> leaves, out int required)
    {
        required = 0;
        return snapshot?.Index.Collect(queryBounds, selection, leaves, out required) ?? PhysicsEvidenceStatus.Unresolved;
    }

    internal PhysicsEvidenceStatus Collect(in PhysicsAabb queryBounds, in PhysicsSelection selection,
        Span<int> leaves, out int required)
    {
        required = 0;
        if (selection.Generation != snapshot.Generation || !queryBounds.IsValid) return PhysicsEvidenceStatus.Unresolved;
        if (selection.Filter.Layers != 0 || selection.Filter.Mobility is < QueryMobility.All or > QueryMobility.Dynamics)
            return PhysicsEvidenceStatus.Unsupported;
        var installed = snapshot.Leaves;
        if (selection.MaximumWork < installed.Length || installed.Length > MaximumWork) return PhysicsEvidenceStatus.Unresolved;
        using var scan = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedCandidateScan);
        Span<int> selected = stackalloc int[Math.Min(installed.Length, leaves.Length)];
        int count = 0;
        for (int i = 0; i < installed.Length; i++)
        {
            ref readonly var leaf = ref installed[i];
            if (!selection.Allows(leaf)) continue;
            if (!leaf.Certified || leaf.ErrorMetres > MaximumError) return PhysicsEvidenceStatus.Unresolved;
            if (!queryBounds.Intersects(leaf.Bounds)) continue;
            if (count < selected.Length) selected[count] = i;
            count++;
        }
        required = count;
        if (leaves.Length < count) return PhysicsEvidenceStatus.CapacityExceeded;
        selected[..count].CopyTo(leaves);
        return PhysicsEvidenceStatus.Complete;
    }
}
