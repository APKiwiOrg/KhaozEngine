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

    protected override bool ReleaseHandle()
        => KhaozNative.khaoz_physics_world_destroy(Token) == (int)khaoz_status_code.KHAOZ_OK;
}
