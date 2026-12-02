using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

public enum PhysicsEvidencePublicationFailure
{
    StageRejected,
    CopyCountMismatch,
}

public sealed class PhysicsEvidencePublicationException : InvalidOperationException
{
    internal PhysicsEvidencePublicationException(ulong? pendingTick, long geometryGeneration)
        : base("The proposed physics publication did not provide complete installed geometry.")
    {
        Reason = PhysicsEvidencePublicationFailure.StageRejected;
        PendingTick = pendingTick;
        GeometryGeneration = geometryGeneration;
    }

    internal PhysicsEvidencePublicationException(uint capacity, uint written, uint required)
        : base("The native evidence copy did not return the expected record counts.")
    {
        Reason = PhysicsEvidencePublicationFailure.CopyCountMismatch;
        CopyCapacity = capacity;
        WrittenCount = written;
        RequiredCount = required;
    }

    public PhysicsEvidencePublicationFailure Reason { get; }
    public ulong? PendingTick { get; }
    public long? GeometryGeneration { get; }
    public uint? CopyCapacity { get; }
    public uint? WrittenCount { get; }
    public uint? RequiredCount { get; }
}

public enum PhysicsEvidenceCurrentnessFailure
{
    IncompleteResult,
    WrongReceiver,
    WrongLease,
    WrongSource,
    WrongOrigin,
    WrongGeneration,
}

public sealed class PhysicsEvidenceCurrentnessException : InvalidOperationException
{
    internal PhysicsEvidenceCurrentnessException(PhysicsEvidenceCurrentnessFailure reason, Vector3 resultOrigin,
        long resultGeneration) : base($"The physics evidence is not current ({reason}).")
    {
        Reason = reason;
        ResultOrigin = resultOrigin;
        ResultGeneration = resultGeneration;
    }

    public PhysicsEvidenceCurrentnessFailure Reason { get; }
    public Vector3 ResultOrigin { get; }
    public long ResultGeneration { get; }
}

public enum PhysicsContactCapabilityFailure
{
    UnsupportedLayers,
}

public sealed class PhysicsContactCapabilityException : NotSupportedException
{
    internal PhysicsContactCapabilityException(uint layers)
        : base("Certified contacts do not support nonzero layer masks.")
    {
        Reason = PhysicsContactCapabilityFailure.UnsupportedLayers;
        Layers = layers;
    }

    public PhysicsContactCapabilityFailure Reason { get; }
    public uint Layers { get; }
}
