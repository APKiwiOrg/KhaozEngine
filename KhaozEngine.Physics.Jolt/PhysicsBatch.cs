using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

public enum PhysicsWorldFailureReason
{
    InvalidArgument = (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT,
    StaleHandle = (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE,
    WrongKind = (int)khaoz_status_code.KHAOZ_ERROR_WRONG_KIND,
    WrongWorld = (int)khaoz_status_code.KHAOZ_ERROR_WRONG_OWNER,
    Unsupported = (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED,
    InsufficientCapacity = (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY,
    Faulted = (int)khaoz_status_code.KHAOZ_ERROR_FAULTED,
    OutOfMemory = (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY,
    Internal = (int)khaoz_status_code.KHAOZ_ERROR_INTERNAL,
    UnsupportedShape,
    InvalidMeshInput,
    MeshCookingTriangleLoss,
    ShapeGeometryAuditFailed,
    HullPartitionUnavailable,
    VelocityMagnitudeOutOfRange,
    UnsupportedSpringTuning,
}

public class PhysicsWorldException : InvalidOperationException
{
    internal PhysicsWorldException(PhysicsWorldFailureReason reason, uint? operationIndex, ulong logicalId,
        string? message = null)
        : base(message ?? $"Native physics refused the operation ({reason}).")
    {
        Reason = reason;
        OperationIndex = operationIndex;
        LogicalId = logicalId;
    }

    public PhysicsWorldFailureReason Reason { get; }
    public uint? OperationIndex { get; }
    public ulong LogicalId { get; }
}

internal static unsafe class PhysicsBatch
{
    internal static khaoz_operation_result Apply<T>(NativeWorldHandle world, khaoz_operation_tag tag, T payload)
        where T : unmanaged
    {
        var operation = new khaoz_operation { tag = (uint)tag, payload_size = (uint)sizeof(T) };
        khaoz_operation_result result = default;
        Apply(world, new ReadOnlySpan<khaoz_operation>(&operation, 1),
              new ReadOnlySpan<byte>(&payload, sizeof(T)), new Span<khaoz_operation_result>(&result, 1));
        return result;
    }

    internal static void Apply(NativeWorldHandle world, ReadOnlySpan<khaoz_operation> operations,
        ReadOnlySpan<byte> payload, Span<khaoz_operation_result> results)
    {
        fixed (khaoz_operation* commands = operations)
        fixed (byte* bytes = payload)
        fixed (khaoz_operation_result* output = results)
        {
            var batch = new khaoz_batch_view
            {
                operations = commands,
                payload = bytes,
                results = output,
                operation_count = (uint)operations.Length,
                payload_size = (uint)payload.Length,
                result_capacity = (uint)results.Length,
            };
            khaoz_operation_error error = default;
            Check(world.Apply(&batch, &error), error);
        }
    }

    internal static khaoz_vec3 Vector(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    internal static khaoz_pose Pose(Pose value) => new()
    {
        position = Vector(value.Position),
        orientation = new()
        {
            x = value.Orientation.X,
            y = value.Orientation.Y,
            z = value.Orientation.Z,
            w = value.Orientation.W,
        },
    };

    internal static void Check(int status, in khaoz_operation_error error)
        => Check(status, error.operation_index, error.logical_id, error.reason);

    internal static void Check(int status, uint operationIndex = uint.MaxValue, ulong logicalId = 0,
        uint operationReason = 0)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK)
            return;

        PhysicsWorldFailureReason reason = operationReason switch
        {
            (uint)khaoz_shape_refusal_reason.KHAOZ_SHAPE_REFUSAL_UNSUPPORTED_SHAPE => PhysicsWorldFailureReason.UnsupportedShape,
            (uint)khaoz_shape_refusal_reason.KHAOZ_SHAPE_REFUSAL_INVALID_MESH_INPUT => PhysicsWorldFailureReason.InvalidMeshInput,
            (uint)khaoz_shape_refusal_reason.KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS => PhysicsWorldFailureReason.MeshCookingTriangleLoss,
            (uint)khaoz_shape_refusal_reason.KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED => PhysicsWorldFailureReason.ShapeGeometryAuditFailed,
            (uint)khaoz_shape_refusal_reason.KHAOZ_SHAPE_REFUSAL_HULL_PARTITION_UNAVAILABLE => PhysicsWorldFailureReason.HullPartitionUnavailable,
            (uint)khaoz_dynamics_refusal_reason.KHAOZ_DYNAMICS_REFUSAL_VELOCITY_MAGNITUDE_OUT_OF_RANGE =>
                PhysicsWorldFailureReason.VelocityMagnitudeOutOfRange,
            (uint)khaoz_dynamics_refusal_reason.KHAOZ_DYNAMICS_REFUSAL_UNSUPPORTED_SPRING_TUNING =>
                PhysicsWorldFailureReason.UnsupportedSpringTuning,
            _ => (PhysicsWorldFailureReason)status,
        };
        throw new PhysicsWorldException(reason, operationIndex == uint.MaxValue ? null : operationIndex, logicalId);
    }
}
