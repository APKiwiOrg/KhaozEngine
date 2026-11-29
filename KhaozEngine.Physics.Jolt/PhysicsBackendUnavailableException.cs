using System;

namespace KhaozEngine.Physics.Jolt;

public enum PhysicsBackendUnavailableReason
{
    UnsupportedRid,
    LoadFailed,
    AbiMismatch,
}

public sealed class PhysicsBackendUnavailableException : InvalidOperationException
{
    internal PhysicsBackendUnavailableException(
        PhysicsBackendUnavailableReason reason, string runtimeIdentifier, uint expectedAbi, uint? actualAbi)
        : base($"The native physics backend is unavailable for {runtimeIdentifier} ({reason}).")
    {
        Reason = reason;
        RuntimeIdentifier = runtimeIdentifier;
        ExpectedAbi = expectedAbi;
        ActualAbi = actualAbi;
    }

    public PhysicsBackendUnavailableReason Reason { get; }

    public string RuntimeIdentifier { get; }

    public uint ExpectedAbi { get; }

    public uint? ActualAbi { get; }
}
