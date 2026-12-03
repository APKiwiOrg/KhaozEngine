using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_dynamics_operation_tag
{
    KHAOZ_OP_REMOVE_DYNAMIC = 3,
    KHAOZ_OP_SET_DYNAMIC_VELOCITY = 4,
    KHAOZ_OP_ADD_CONSTRAINT = 5,
    KHAOZ_OP_REMOVE_CONSTRAINT = 6,
    KHAOZ_OP_SET_CONSTRAINT_TARGET = 7,
    KHAOZ_OP_SET_BODY_MATERIAL = 8,
}

internal enum khaoz_dynamics_refusal_reason
{
    KHAOZ_DYNAMICS_REFUSAL_VELOCITY_MAGNITUDE_OUT_OF_RANGE = 0x100,
    KHAOZ_DYNAMICS_REFUSAL_UNSUPPORTED_SPRING_TUNING = 0x101,
}

internal enum khaoz_constraint_kind
{
    KHAOZ_CONSTRAINT_BALL_SOCKET = 0,
    KHAOZ_CONSTRAINT_HINGE = 1,
    KHAOZ_CONSTRAINT_SLIDER = 2,
    KHAOZ_CONSTRAINT_DISTANCE = 3,
    KHAOZ_CONSTRAINT_WELD = 4,
}

internal enum khaoz_constraint_drive
{
    KHAOZ_DRIVE_NONE = 0,
    KHAOZ_DRIVE_HINGE_VELOCITY = 1,
    KHAOZ_DRIVE_HINGE_ANGLE = 2,
    KHAOZ_DRIVE_SLIDER_VELOCITY = 3,
    KHAOZ_DRIVE_SLIDER_POSITION = 4,
    KHAOZ_DRIVE_DISTANCE_LENGTH = 5,
}

internal partial struct khaoz_rigid_motion
{
    public khaoz_vec3 linear_velocity;

    public khaoz_vec3 angular_velocity;

    public float sleep_threshold;
}

internal partial struct khaoz_set_dynamic_velocity
{
    [NativeTypeName("khaoz_token")]
    public ulong body;

    public khaoz_vec3 linear;

    public khaoz_vec3 angular;
}

internal partial struct khaoz_set_body_material
{
    public khaoz_reference body;

    public float friction;

    public float restitution;
}

internal partial struct khaoz_constraint_end
{
    [NativeTypeName("khaoz_token")]
    public ulong body;

    public khaoz_pose world_pose;

    public khaoz_vec3 anchor;

    public khaoz_vec3 axis;
}

internal partial struct khaoz_constraint_desc
{
    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    public khaoz_constraint_end a;

    public khaoz_constraint_end b;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint has_angular_limit;

    public float minimum;

    public float maximum;

    public float stiffness;

    public float damping_ratio;

    [NativeTypeName("uint32_t")]
    public uint drive;

    public float target;

    public float max_force;

    public float max_speed;
}

internal partial struct khaoz_constraint_target
{
    public khaoz_reference constraint;

    public float target;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_install_dynamic([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_shape_desc *")] khaoz_shape_desc* shape, [NativeTypeName("const khaoz_body_install *")] khaoz_body_install* body, [NativeTypeName("const khaoz_rigid_motion *")] khaoz_rigid_motion* motion, khaoz_installed_shape* output, khaoz_operation_error* error);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_read_dynamic([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong body, khaoz_body_record* output);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_preview_rebase([NativeTypeName("khaoz_token")] ulong world, khaoz_vec3 new_origin, khaoz_leaf_bounds* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_rebase([NativeTypeName("khaoz_token")] ulong world, khaoz_vec3 new_origin);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_rebase_readback([NativeTypeName("khaoz_token")] ulong world, khaoz_vec3 new_origin, khaoz_body_record* bodies, [NativeTypeName("uint32_t")] uint body_capacity, khaoz_contact_record* contacts, [NativeTypeName("uint32_t")] uint contact_capacity);
}
