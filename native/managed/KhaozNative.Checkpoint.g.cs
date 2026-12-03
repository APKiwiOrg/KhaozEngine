using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_checkpoint_failure_reason
{
    KHAOZ_CHECKPOINT_NONE = 0,
    KHAOZ_CHECKPOINT_WRONG_BUILD = 1,
    KHAOZ_CHECKPOINT_WRONG_SCHEMA = 2,
    KHAOZ_CHECKPOINT_TRUNCATED = 3,
    KHAOZ_CHECKPOINT_CORRUPT = 4,
    KHAOZ_CHECKPOINT_SOURCE_NOT_CAPTURED = 5,
    KHAOZ_CHECKPOINT_SAVE_FAILED = 6,
    KHAOZ_CHECKPOINT_FOREIGN_SOURCE = 7,
    KHAOZ_CHECKPOINT_RESTORED_OBJECT_REMOVED = 8,
}

internal partial struct khaoz_checkpoint_body_binding
{
    [NativeTypeName("khaoz_token")]
    public ulong body;

    [NativeTypeName("khaoz_token")]
    public ulong shape;

    [NativeTypeName("uint64_t")]
    public ulong logical_id;

    [NativeTypeName("uint32_t")]
    public uint mobility;
}

internal enum khaoz_checkpoint_shape_record
{
    KHAOZ_CHECKPOINT_SHAPE_LEAF = 1,
    KHAOZ_CHECKPOINT_SHAPE_VERTEX = 2,
    KHAOZ_CHECKPOINT_SHAPE_INDEX = 3,
}

internal partial struct khaoz_trace_scalar_header
{
    [NativeTypeName("uint64_t")]
    public ulong value_bits;

    [NativeTypeName("uint32_t")]
    public uint name_bytes;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_checkpoint_read([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_checkpoint_restore([NativeTypeName("const uint8_t *")] byte* data, [NativeTypeName("uint32_t")] uint len, [NativeTypeName("khaoz_token *")] ulong* restored_world);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint khaoz_physics_checkpoint_failure();

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_checkpoint_rebind([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong source, [NativeTypeName("khaoz_token *")] ulong* rebound);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_checkpoint_validate_body([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("const khaoz_checkpoint_body_binding *")] khaoz_checkpoint_body_binding* binding);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_checkpoint_shape([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("khaoz_token")] ulong shape, [NativeTypeName("uint32_t")] uint kind, void* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_physics_trace_settings([NativeTypeName("khaoz_token")] ulong world, [NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_counts* counts);

    [NativeTypeName("#define KHAOZ_TRACE_SCHEMA_VERSION 2u")]
    public const uint KHAOZ_TRACE_SCHEMA_VERSION = 2U;
}
