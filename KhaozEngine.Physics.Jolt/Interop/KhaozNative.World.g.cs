using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_worker_mode
{
    KHAOZ_WORKER_SINGLE = 0,
    KHAOZ_WORKER_POOL = 1,
}

internal enum khaoz_operation_tag
{
    KHAOZ_OP_ADD_STATIC_BOX = 1,
    KHAOZ_OP_REMOVE_STATIC = 2,
}

internal enum khaoz_record_kind
{
    KHAOZ_RECORD_BODY = 1,
    KHAOZ_RECORD_CONTACT = 2,
}

internal partial struct khaoz_vec3
{
    public float x;

    public float y;

    public float z;
}

internal partial struct khaoz_quat
{
    public float x;

    public float y;

    public float z;

    public float w;
}

internal partial struct khaoz_pose
{
    public khaoz_vec3 position;

    public khaoz_quat orientation;
}

internal partial struct khaoz_world_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_vec3 gravity;

    [NativeTypeName("uint32_t")]
    public uint body_capacity;

    [NativeTypeName("uint32_t")]
    public uint pair_capacity;

    [NativeTypeName("uint32_t")]
    public uint contact_capacity;

    [NativeTypeName("uint32_t")]
    public uint scratch_capacity;

    [NativeTypeName("uint32_t")]
    public uint worker_mode;
}

internal partial struct khaoz_operation
{
    [NativeTypeName("uint32_t")]
    public uint tag;

    [NativeTypeName("uint32_t")]
    public uint payload_offset;

    [NativeTypeName("uint32_t")]
    public uint payload_size;
}

internal partial struct khaoz_reference
{
    [NativeTypeName("khaoz_token")]
    public ulong token;

    [NativeTypeName("uint32_t")]
    public uint operation_plus_one;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_static_box
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    public khaoz_vec3 half_extents;

    public khaoz_pose pose;

    public float friction;

    public float restitution;
}

internal partial struct khaoz_remove_static
{
    public khaoz_reference body;

    [NativeTypeName("uint64_t")]
    public ulong logical_id;
}

internal partial struct khaoz_operation_result
{
    [NativeTypeName("khaoz_token")]
    public ulong token;

    [NativeTypeName("uint64_t")]
    public ulong logical_id;
}

internal unsafe partial struct khaoz_batch_view
{
    [NativeTypeName("const khaoz_operation *")]
    public khaoz_operation* operations;

    [NativeTypeName("const void *")]
    public void* payload;

    public khaoz_operation_result* results;

    [NativeTypeName("uint32_t")]
    public uint operation_count;

    [NativeTypeName("uint32_t")]
    public uint payload_size;

    [NativeTypeName("uint32_t")]
    public uint result_capacity;
}

internal partial struct khaoz_operation_error
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    [NativeTypeName("khaoz_token")]
    public ulong token;

    [NativeTypeName("uint32_t")]
    public uint operation_index;

    [NativeTypeName("uint32_t")]
    public uint reason;
}

internal partial struct khaoz_counts
{
    [NativeTypeName("uint32_t")]
    public uint written;

    [NativeTypeName("uint32_t")]
    public uint required;
}

internal partial struct khaoz_body_record
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    public khaoz_pose pose;

    public khaoz_vec3 linear_velocity;

    public khaoz_vec3 angular_velocity;

    [NativeTypeName("uint32_t")]
    public uint sleeping;
}

internal partial struct khaoz_contact_record
{
    [NativeTypeName("uint64_t")]
    public ulong body_a;

    [NativeTypeName("uint64_t")]
    public ulong body_b;

    [NativeTypeName("uint32_t")]
    public uint feature_a;

    [NativeTypeName("uint32_t")]
    public uint feature_b;

    public khaoz_vec3 normal;

    public khaoz_vec3 witness_a;

    public khaoz_vec3 witness_b;

    public float penetration;

    [NativeTypeName("uint32_t")]
    public uint point_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_cost_flag
{
    KHAOZ_COST_DETERMINISTIC = 1,
    KHAOZ_COST_PRECISE = 2,
    KHAOZ_COST_SSE2 = 4,
    KHAOZ_COST_NEON = 8,
    KHAOZ_COST_RELEASE = 16,
    KHAOZ_COST_INSTRUMENTED = 32,
}

internal enum khaoz_cost_metric
{
    KHAOZ_COST_UPDATE_CALLS,
    KHAOZ_COST_CAPTURE_CALLS,
    KHAOZ_COST_COPY_CALLS,
    KHAOZ_COST_PUBLISH_CALLS,
    KHAOZ_COST_UPDATE_NS,
    KHAOZ_COST_CAPTURE_NS,
    KHAOZ_COST_COPY_NS,
    KHAOZ_COST_PUBLISH_NS,
    KHAOZ_COST_WORKER_NS,
    KHAOZ_COST_WORKER_WINDOWS,
    KHAOZ_COST_SOLVER_ALLOCS,
    KHAOZ_COST_SOLVER_BYTES,
    KHAOZ_COST_BRIDGE_ALLOCS,
    KHAOZ_COST_BRIDGE_BYTES,
    KHAOZ_COST_ARENA_REQUESTS,
    KHAOZ_COST_ARENA_BYTES,
    KHAOZ_COST_COOK_CALLS,
    KHAOZ_COST_COOK_NS,
    KHAOZ_COST_CLOTH_MATERIAL,
    KHAOZ_COST_CLOTH_CONTACT,
    KHAOZ_COST_VENDOR_COLLISION,
    KHAOZ_COST_VENDOR_SOLVE,
    KHAOZ_COST_WORKER_COLLISION,
    KHAOZ_COST_WORKER_SOLVE,
    KHAOZ_COST_WORKER_COLLISION_CPU_NS,
    KHAOZ_COST_WORKER_SOLVE_CPU_NS,
    KHAOZ_COST_WORKER_CPU_MISSES,
    KHAOZ_COST_COUNT,
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint khaoz_physics_cost_flags();

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint khaoz_physics_cost_source([NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint cap);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint khaoz_physics_cost_database([NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint cap);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_cost_begin([NativeTypeName("uint32_t")] uint timed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_cost_end([NativeTypeName("uint64_t *")] ulong* values, [NativeTypeName("uint32_t")] uint cap);

#if KHAOZ_MANAGED_COST_PROBES
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void khaoz_physics_cost_cloth_observer([NativeTypeName("khaoz_cloth_cost_observer")] delegate* unmanaged[Cdecl]<int, int> observer);
#endif

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_world_create([NativeTypeName("const khaoz_world_desc *")] khaoz_world_desc* desc, [NativeTypeName("khaoz_token *")] ulong* world);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_world_destroy([NativeTypeName("khaoz_token")] ulong world);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_apply([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_batch_view *")] khaoz_batch_view* batch, khaoz_operation_error* error);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_step_prepare([NativeTypeName("khaoz_token")] ulong world, float dt, [NativeTypeName("uint32_t")] uint collision_steps, [NativeTypeName("uint64_t *")] ulong* pending);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_publish([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("uint64_t")] ulong pending, [NativeTypeName("uint32_t")] uint accept, [NativeTypeName("uint64_t *")] ulong* completed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_read([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("uint64_t")] ulong tick, [NativeTypeName("uint32_t")] uint record_kind, void* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);
}
