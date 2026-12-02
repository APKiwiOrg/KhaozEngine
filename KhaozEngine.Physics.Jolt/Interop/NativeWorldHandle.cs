using System;
using System.Runtime.InteropServices;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Native.Interop;

internal sealed unsafe class NativeWorldHandle : SafeHandle
{
    private NativeWorldHandle() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;
    internal ulong Token => unchecked((ulong)handle);

    internal static NativeWorldHandle Create(khaoz_world_desc descriptor)
    {
        var owner = new NativeWorldHandle();
        ulong token = 0;
        PhysicsBatch.Check(KhaozNative.khaoz_physics_world_create(&descriptor, &token));
        owner.SetHandle(unchecked((nint)token));
        return owner;
    }

    internal int Apply(khaoz_batch_view* batch, khaoz_operation_error* error)
    {
        int status = KhaozNative.khaoz_physics_apply(Token, batch, error);
        GC.KeepAlive(this);
        return status;
    }

    internal int Prepare(float dt, uint steps, ulong* pending)
    {
        int status = KhaozNative.khaoz_physics_step_prepare(Token, dt, steps, pending);
        GC.KeepAlive(this);
        return status;
    }

    internal int Publish(ulong pending, bool accept, ulong* completed)
    {
        int status = KhaozNative.khaoz_physics_publish(Token, pending, accept ? 1u : 0u, completed);
        GC.KeepAlive(this);
        return status;
    }

    internal int Read(ulong tick, khaoz_record_kind kind, void* destination, uint capacity, khaoz_counts* counts)
    {
        int status = KhaozNative.khaoz_physics_read(Token, tick, (uint)kind, destination, capacity, counts);
        GC.KeepAlive(this);
        return status;
    }

    internal int ReadShapeGeometry(ulong shape, uint kind, void* destination, uint capacity, khaoz_counts* counts)
    {
        int status = KhaozNative.khaoz_physics_shape_geometry(Token, shape, kind, destination, capacity, counts);
        GC.KeepAlive(this);
        return status;
    }

    internal static NativeWorldHandle Restore(ReadOnlySpan<byte> bytes)
    {
        JoltWorldGate.RequireNative();
        var owner = new NativeWorldHandle();
        ulong token = 0;
        fixed (byte* data = bytes)
        {
            int status = KhaozNative.khaoz_physics_checkpoint_restore(data, (uint)bytes.Length, &token);
            ThrowRecordedCheckpointFailure(status);
            PhysicsBatch.Check(status);
        }
        owner.SetHandle(unchecked((nint)token));
        return owner;
    }

    internal int ReadCheckpoint(byte* destination, uint capacity, khaoz_counts* counts)
    {
        int status = KhaozNative.khaoz_physics_checkpoint_read(Token, destination, capacity, counts);
        GC.KeepAlive(this);
        ThrowRecordedCheckpointFailure(status);
        return status;
    }

    internal ulong RebindCheckpoint(ulong source)
    {
        ulong token = 0;
        int status = KhaozNative.khaoz_physics_checkpoint_rebind(Token, source, &token);
        GC.KeepAlive(this);
        ThrowRecordedCheckpointFailure(status);
        if (status != 0)
            throw new PhysicsCheckpointException(PhysicsCheckpointFailure.Corrupt, (PhysicsWorldFailureReason)status);
        return token;
    }

    internal int ValidateCheckpointBody(khaoz_checkpoint_body_binding binding)
    {
        int status = KhaozNative.khaoz_physics_checkpoint_validate_body(Token, &binding);
        GC.KeepAlive(this);
        return status;
    }

    internal int ReadCheckpointShape(ulong shape, khaoz_checkpoint_shape_record kind, void* destination,
        uint capacity, khaoz_counts* counts)
    {
        int status = KhaozNative.khaoz_physics_checkpoint_shape(Token, shape, (uint)kind, destination, capacity, counts);
        GC.KeepAlive(this);
        return status;
    }

    internal int ReadTraceSettings(byte* destination, uint capacity, khaoz_counts* counts)
    {
        int status = KhaozNative.khaoz_physics_trace_settings(Token, destination, capacity, counts);
        GC.KeepAlive(this);
        return status;
    }

    private static void ThrowRecordedCheckpointFailure(int status)
    {
        if (status == 0)
            return;
        var failure = (PhysicsCheckpointFailure)KhaozNative.khaoz_physics_checkpoint_failure();
        if (failure != 0)
            throw new PhysicsCheckpointException(failure, (PhysicsWorldFailureReason)status);
    }

    protected override bool ReleaseHandle()
        => KhaozNative.khaoz_physics_world_destroy(Token) == (int)khaoz_status_code.KHAOZ_OK;
}
