using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public enum PhysicsCheckpointFailure
{
    WrongBuild = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_WRONG_BUILD,
    WrongSchema = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_WRONG_SCHEMA,
    Truncated = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_TRUNCATED,
    Corrupt = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_CORRUPT,
    SourceNotCaptured = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_SOURCE_NOT_CAPTURED,
    SaveFailed = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_SAVE_FAILED,
}

public sealed class PhysicsCheckpointException : InvalidOperationException
{
    internal PhysicsCheckpointException(PhysicsCheckpointFailure reason)
        : base($"The physics checkpoint was refused ({reason}).") => Reason = reason;

    public PhysicsCheckpointFailure Reason { get; }
}
