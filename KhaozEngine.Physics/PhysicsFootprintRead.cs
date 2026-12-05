using System;

namespace KhaozEngine.Physics;

internal readonly record struct PhysicsFootprintEvidence(SupportFootprintResult Result,
    PhysicsBorrowedQueryLease BorrowedLease = default)
{
    internal PhysicsFootprintRead ReadInterval => new(Result.Lease, BorrowedLease);
}

internal readonly struct PhysicsFootprintRead(IPhysicsQueryLease? owned, PhysicsBorrowedQueryLease borrowed = default)
{
    internal bool IsEmpty => Owned is null && Borrowed.IsEmpty;
    internal IPhysicsQueryLease? Owned { get; } = owned;

    internal bool IsSame(in PhysicsFootprintRead other) =>
        ReferenceEquals(Owned, other.Owned) && Borrowed.IsSame(other.Borrowed);

    private PhysicsBorrowedQueryLease Borrowed { get; } = borrowed;

    internal void AssertCurrent()
    {
        if (Borrowed.IsEmpty) Owned!.AssertCurrent();
        else Borrowed.AssertCurrent();
    }

    internal PhysicsFootprintEvidence QueryFootprint(IPhysicsSupportFootprint source, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins) =>
        Borrowed.IsEmpty ? new(source.QuerySupportFootprint(Owned!, request, members, joins, QueryFilter.StaticsOnly))
            : Borrowed.QueryFootprint(source, request, members, joins, QueryFilter.StaticsOnly);

    internal void AssertFootprintCurrent(IPhysicsSupportFootprint source, in PhysicsFootprintEvidence evidence)
    {
        if (Borrowed.IsEmpty) source.AssertFootprintCurrent(evidence.Result, Owned!);
        else Borrowed.AssertFootprintCurrent(source, evidence);
    }
}
