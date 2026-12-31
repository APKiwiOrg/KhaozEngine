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
    ForeignSource = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_FOREIGN_SOURCE,
    RestoredObjectRemoved = (int)khaoz_checkpoint_failure_reason.KHAOZ_CHECKPOINT_RESTORED_OBJECT_REMOVED,
}

public sealed class PhysicsCheckpointException : PhysicsWorldException
{
    internal PhysicsCheckpointException(PhysicsCheckpointFailure reason, PhysicsWorldFailureReason? status = null)
        : base(status ?? ToWorldReason(reason), null, 0, reason == PhysicsCheckpointFailure.WrongBuild
            ? "The physics checkpoint has a different build identity. Development and shipping builds have separate identities."
            : $"The physics checkpoint was refused ({reason}).")
        => Reason = reason;

    public new PhysicsCheckpointFailure Reason { get; }

    private static PhysicsWorldFailureReason ToWorldReason(PhysicsCheckpointFailure reason) => reason switch
    {
        PhysicsCheckpointFailure.WrongBuild or PhysicsCheckpointFailure.WrongSchema => PhysicsWorldFailureReason.Unsupported,
        PhysicsCheckpointFailure.SourceNotCaptured or PhysicsCheckpointFailure.RestoredObjectRemoved =>
            PhysicsWorldFailureReason.StaleHandle,
        PhysicsCheckpointFailure.ForeignSource => PhysicsWorldFailureReason.WrongWorld,
        PhysicsCheckpointFailure.SaveFailed => PhysicsWorldFailureReason.OutOfMemory,
        _ => PhysicsWorldFailureReason.InvalidArgument,
    };
}
