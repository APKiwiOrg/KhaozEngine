using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_gpu_reason
{
    KHAOZ_GPU_REASON_NONE = 0,
    KHAOZ_GPU_REASON_DESCRIPTOR = 1,
    KHAOZ_GPU_REASON_STALE = 2,
    KHAOZ_GPU_REASON_KIND = 3,
    KHAOZ_GPU_REASON_OWNER = 4,
    KHAOZ_GPU_REASON_LOADER = 5,
    KHAOZ_GPU_REASON_NO_DRIVER = 6,
    KHAOZ_GPU_REASON_ADAPTER = 7,
    KHAOZ_GPU_REASON_UNSUPPORTED = 8,
    KHAOZ_GPU_REASON_RECORDING = 9,
    KHAOZ_GPU_REASON_NOT_RECORDING = 10,
    KHAOZ_GPU_REASON_NOT_SEALED = 11,
    KHAOZ_GPU_REASON_ALREADY_SEALED = 12,
    KHAOZ_GPU_REASON_FENCE_BUSY = 13,
    KHAOZ_GPU_REASON_RANGE = 14,
    KHAOZ_GPU_REASON_ALIGNMENT = 15,
    KHAOZ_GPU_REASON_OVERLAP = 16,
    KHAOZ_GPU_REASON_STAGING = 17,
    KHAOZ_GPU_REASON_MAPPED = 18,
    KHAOZ_GPU_REASON_NOT_MAPPED = 19,
    KHAOZ_GPU_REASON_DEVICE_LOST = 20,
    KHAOZ_GPU_REASON_DRIVER = 21,
    KHAOZ_GPU_REASON_VALIDATION = 22,
    KHAOZ_GPU_REASON_INVALID_ARGUMENT = 23,
}

internal enum khaoz_gpu_kind
{
    KHAOZ_GPU_KIND_DEVICE = 1,
    KHAOZ_GPU_KIND_BUFFER = 2,
    KHAOZ_GPU_KIND_COMMANDS = 3,
    KHAOZ_GPU_KIND_FENCE = 4,
}

internal enum khaoz_gpu_buffer_usage
{
    KHAOZ_GPU_BUFFER_VERTEX = 1,
    KHAOZ_GPU_BUFFER_INDEX = 2,
    KHAOZ_GPU_BUFFER_UNIFORM = 4,
    KHAOZ_GPU_BUFFER_STRUCTURED_READ = 8,
    KHAOZ_GPU_BUFFER_STRUCTURED_WRITE = 16,
    KHAOZ_GPU_BUFFER_INDIRECT = 32,
    KHAOZ_GPU_BUFFER_DYNAMIC = 64,
    KHAOZ_GPU_BUFFER_STAGING = 128,
}

internal enum khaoz_gpu_map_mode
{
    KHAOZ_GPU_MAP_READ = 0,
    KHAOZ_GPU_MAP_WRITE = 1,
    KHAOZ_GPU_MAP_READ_WRITE = 2,
}

internal partial struct khaoz_gpu_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("int32_t")]
    public int driver_result;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong subject;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong expected_owner;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong actual_owner;

    [NativeTypeName("uint32_t")]
    public uint expected_kind;

    [NativeTypeName("uint32_t")]
    public uint actual_kind;
}

internal unsafe partial struct khaoz_gpu_device_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint validation;

    [NativeTypeName("const char *")]
    public sbyte* adapter_name;
}

internal partial struct khaoz_gpu_device_info
{
    [NativeTypeName("char[256]")]
    public _adapter_name_e__FixedBuffer adapter_name;

    [NativeTypeName("uint32_t")]
    public uint validation_armed;

    [NativeTypeName("uint32_t")]
    public uint validation_errors;

    [NativeTypeName("uint32_t")]
    public uint software_adapter;

    [NativeTypeName("uint32_t")]
    public uint device_lost;

    [InlineArray(256)]
    public partial struct _adapter_name_e__FixedBuffer
    {
        public sbyte e0;
    }
}

internal partial struct khaoz_gpu_buffer_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint size_bytes;

    [NativeTypeName("uint32_t")]
    public uint usage;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_create([NativeTypeName("const khaoz_gpu_device_desc *")] khaoz_gpu_device_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_describe([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_device_info* info, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_wait([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("uint64_t")] ulong timeout_ns, [NativeTypeName("uint32_t *")] uint* completed, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_device_destroy([NativeTypeName("khaoz_gpu_handle")] ulong device, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("const khaoz_gpu_buffer_desc *")] khaoz_gpu_buffer_desc* desc, [NativeTypeName("khaoz_gpu_handle *")] ulong* buffer, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle *")] ulong* commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_create([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle *")] ulong* fence, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_resource_destroy([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong resource, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_begin([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_end([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_update_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint offset, [NativeTypeName("const void *")] void* data, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_commands_copy_buffer([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("khaoz_gpu_handle")] ulong source, [NativeTypeName("uint32_t")] uint source_offset, [NativeTypeName("khaoz_gpu_handle")] ulong target, [NativeTypeName("uint32_t")] uint target_offset, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_submit([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong commands, [NativeTypeName("const khaoz_gpu_handle *")] ulong* fences, [NativeTypeName("uint32_t")] uint fence_count, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_signaled([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong fence, [NativeTypeName("uint32_t *")] uint* signaled, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_fence_reset([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong fence, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_update([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint offset, [NativeTypeName("const void *")] void* data, [NativeTypeName("uint32_t")] uint length, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_map([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("uint32_t")] uint mode, void** data, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_unmap([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, khaoz_gpu_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_gpu_buffer_try_read([NativeTypeName("khaoz_gpu_handle")] ulong device, [NativeTypeName("khaoz_gpu_handle")] ulong buffer, [NativeTypeName("khaoz_gpu_handle")] ulong fence, [NativeTypeName("uint32_t")] uint offset, void* data, [NativeTypeName("uint32_t")] uint length, [NativeTypeName("uint32_t *")] uint* completed, khaoz_gpu_refusal* refusal);

    [NativeTypeName("#define KHAOZ_GPU_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_GPU_DESCRIPTOR_VERSION = 1U;
}
