using System;

namespace KhaozEngine.Physics;

internal interface IPhysicsBorrowedQueryLeaseState
{
    long AssertCurrent(long acquisition);
    void Release(long acquisition);
    SupportFootprintResult QueryFootprint(in PhysicsBorrowedQueryLease lease, long acquisition,
        IPhysicsSupportFootprint receiver, in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter);
    void AssertFootprintCurrent(in PhysicsBorrowedQueryLease lease, long acquisition,
        IPhysicsSupportFootprint receiver, in SupportFootprintResult result);
}

internal readonly struct PhysicsBorrowedQueryLease(IPhysicsBorrowedQueryLeaseState state, long acquisition) : IDisposable
{
    private IPhysicsBorrowedQueryLeaseState State { get; } = state;
    private long Acquisition { get; } = acquisition;

    internal bool IsEmpty => State is null;
    internal bool IsSame(in PhysicsBorrowedQueryLease other) =>
        ReferenceEquals(State, other.State) && Acquisition == other.Acquisition;

    internal long GeometryGeneration => State.AssertCurrent(Acquisition);
    internal void AssertCurrent() => State.AssertCurrent(Acquisition);
    internal SupportFootprintResult QueryFootprint(IPhysicsSupportFootprint receiver, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
        State.QueryFootprint(this, Acquisition, receiver, request, members, joins, filter);
    internal void AssertFootprintCurrent(IPhysicsSupportFootprint receiver, in SupportFootprintResult result) =>
        State.AssertFootprintCurrent(this, Acquisition, receiver, result);
    public void Dispose() => State?.Release(Acquisition);
}
