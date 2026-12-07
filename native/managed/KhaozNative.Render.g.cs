using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_render_reason
{
    KHAOZ_RENDER_REASON_NONE = 0,
    KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE = 1,
    KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION = 2,
    KHAOZ_RENDER_REASON_DEVICE_STALE = 3,
    KHAOZ_RENDER_REASON_DEVICE_KIND = 4,
    KHAOZ_RENDER_REASON_RENDERER_STALE = 5,
    KHAOZ_RENDER_REASON_RENDERER_KIND = 6,
    KHAOZ_RENDER_REASON_WRONG_THREAD = 7,
    KHAOZ_RENDER_REASON_DEVICE_IN_USE = 8,
    KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE = 9,
    KHAOZ_RENDER_REASON_OUTPUT_REQUIRED = 10,
}

internal partial struct khaoz_render_renderer_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong device;
}

internal partial struct khaoz_render_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint descriptor_value;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong device;

    [NativeTypeName("khaoz_renderer_token")]
    public ulong renderer;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_renderer_create([NativeTypeName("const khaoz_render_renderer_desc *")] khaoz_render_renderer_desc* desc, [NativeTypeName("khaoz_renderer_token *")] ulong* renderer, khaoz_render_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_render_renderer_destroy([NativeTypeName("khaoz_renderer_token")] ulong renderer, khaoz_render_refusal* refusal);

    [NativeTypeName("#define KHAOZ_RENDER_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_RENDER_DESCRIPTOR_VERSION = 1U;
}
