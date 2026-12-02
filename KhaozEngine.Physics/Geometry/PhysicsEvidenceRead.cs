namespace KhaozEngine.Physics.Geometry;

internal readonly struct PhysicsEvidenceRead(PhysicsEvidenceSnapshot? snapshot, IPhysicsWorld? receiver = null)
{
    internal PhysicsEvidenceSnapshot? Snapshot { get; } = snapshot;
    private long Generation { get; } = snapshot?.Generation ?? -1;

    internal PhysicsEvidenceSnapshot? Match(in PhysicsSelection selection) =>
        Snapshot is { } evidence && Generation == selection.Generation && evidence.Generation == Generation &&
        ReferenceEquals(evidence.SourceWorld, selection.SourceWorld) && ReferenceEquals(receiver, selection.Receiver)
            ? evidence : null;
}

internal readonly struct ProofPublication(IPhysicsWorld sourceWorld, IPhysicsWorld receiver, IPhysicsQueryLease lease)
{
    internal IPhysicsWorld Receiver { get; } = receiver;
    internal IPhysicsQueryLease Lease { get; } = lease;
    private long Generation { get; } = lease.GeometryGeneration;

    internal bool Matches(in PhysicsSelection selection) =>
        Lease is { } current && sourceWorld is not null && ReferenceEquals(sourceWorld, selection.SourceWorld) && ReferenceEquals(Receiver, selection.Receiver) &&
        ReferenceEquals(current.SourceWorld, sourceWorld) && Generation == selection.Generation &&
        current.GeometryGeneration == Generation;
}
