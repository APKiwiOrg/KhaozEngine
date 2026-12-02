namespace KhaozEngine.Physics.Geometry;

internal interface IProofQueryLease : IPhysicsQueryLease
{
    bool AuthorizesProofReceiver(IPhysicsWorld receiver);
}

internal readonly struct PhysicsEvidenceRead(PhysicsEvidenceSnapshot? snapshot, PhysicsSelection selection)
{
    internal PhysicsEvidenceSnapshot? Snapshot { get; } = snapshot;
    private readonly PhysicsSelection _selection = selection;
    internal IPhysicsWorld? Receiver => _selection.Receiver;
    private long Generation { get; } = snapshot?.Generation ?? -1;

    internal PhysicsEvidenceSnapshot? Match(in PhysicsSelection expected) =>
        Snapshot is { } evidence && Generation == expected.Generation && evidence.Generation == Generation &&
        ReferenceEquals(evidence.SourceWorld, expected.SourceWorld) && ReferenceEquals(Receiver, expected.Receiver) &&
        _selection.Equals(expected) &&
        (Receiver is not IPhysicsWorldQueryView view || ReferenceEquals(view.SourceWorld, evidence.SourceWorld))
            ? evidence : null;

    internal bool HasSameBinding(in PhysicsEvidenceRead other) =>
        ReferenceEquals(Snapshot, other.Snapshot) && ReferenceEquals(Receiver, other.Receiver) &&
        Generation == other.Generation && _selection.Equals(other._selection);

    internal bool Authorizes(IPhysicsQueryLease lease) =>
        Snapshot?.SourceWorld is { } source && Receiver is { } target &&
        ReferenceEquals(lease.SourceWorld, source) && lease.GeometryGeneration == Generation &&
        (lease is IProofQueryLease scoped ? scoped.AuthorizesProofReceiver(target) : ReferenceEquals(source, target));
}

internal readonly struct ProofPublication(PhysicsEvidenceRead boundRead, IPhysicsQueryLease lease)
{
    internal IPhysicsWorld Receiver => boundRead.Receiver!;
    internal IPhysicsQueryLease Lease { get; } = lease;

    internal bool Matches(in PhysicsEvidenceRead read) =>
        Lease is { } current && boundRead.HasSameBinding(read) && read.Authorizes(current);
}
