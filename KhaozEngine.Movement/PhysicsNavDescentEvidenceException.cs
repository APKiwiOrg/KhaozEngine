using System;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

public enum PhysicsNavDescentEvidenceReason { CapabilityUnavailable, BackendRefused, IdentityUnavailable, RawAssociationAmbiguous, CapacityExceeded, IndexStorageExceeded, DependencyMissing }
public sealed class PhysicsNavDescentEvidenceException : InvalidOperationException
{
    public PhysicsNavDescentEvidenceException(PhysicsNavDescentEvidenceReason reason, PhysicsEvidenceStatus status)
        : this(reason, status, null, null, null) { }

    private PhysicsNavDescentEvidenceException(PhysicsNavDescentEvidenceReason reason, PhysicsEvidenceStatus status,
        int? columnX, int? columnZ, Exception? inner)
        : base(columnX.HasValue
            ? $"Complete authenticated descent evidence is unavailable at column ({columnX}, {columnZ}). Reason {reason}, status {status}."
            : $"Complete authenticated descent evidence is unavailable. Reason {reason}, status {status}.", inner)
    {
        Reason = reason;
        Status = status;
        ColumnX = columnX;
        ColumnZ = columnZ;
    }

    internal PhysicsNavDescentEvidenceException(long requestedBytes, long maximumBytes)
        : this(PhysicsNavDescentEvidenceReason.IndexStorageExceeded, PhysicsEvidenceStatus.CapacityExceeded)
    { RequestedIndexBytes = requestedBytes; MaximumIndexBytes = maximumBytes; }

    public PhysicsNavDescentEvidenceReason Reason { get; }
    public PhysicsEvidenceStatus Status { get; }
    public int? ColumnX { get; }
    public int? ColumnZ { get; }
    public long? RequestedIndexBytes { get; private init; }
    public long? MaximumIndexBytes { get; private init; }

    internal PhysicsNavDescentEvidenceException AtColumn(int x, int z) =>
        new(Reason, Status, x, z, this)
        {
            RequestedIndexBytes = RequestedIndexBytes,
            MaximumIndexBytes = MaximumIndexBytes,
        };
}
