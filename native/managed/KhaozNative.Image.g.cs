using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_image_reason
{
    KHAOZ_IMAGE_REASON_NONE = 0,
    KHAOZ_IMAGE_REASON_MALFORMED = 1,
    KHAOZ_IMAGE_REASON_UNSUPPORTED = 2,
    KHAOZ_IMAGE_REASON_CAPACITY = 3,
    KHAOZ_IMAGE_REASON_BUDGET = 4,
}

internal enum khaoz_image_admission
{
    KHAOZ_IMAGE_LEGACY_UNRESTRICTED = 0,
    KHAOZ_IMAGE_CALLER_BOUNDED = 1,
}

internal partial struct khaoz_image_info
{
    [NativeTypeName("uint32_t")]
    public uint struct_size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint64_t")]
    public ulong rgba_bytes;

    [NativeTypeName("uint64_t")]
    public ulong native_peak_bytes;

    [NativeTypeName("uint64_t")]
    public ulong combined_peak_bytes;

    [NativeTypeName("uint64_t")]
    public ulong required_peak_bytes;
}

internal partial struct khaoz_image_limits
{
    [NativeTypeName("uint32_t")]
    public uint struct_size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint admission;

    [NativeTypeName("uint32_t")]
    public uint expected_width;

    [NativeTypeName("uint32_t")]
    public uint expected_height;

    [NativeTypeName("uint64_t")]
    public ulong max_pixels;

    [NativeTypeName("uint64_t")]
    public ulong max_peak_bytes;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_image_visual_probe([NativeTypeName("const uint8_t *")] byte* encoded, [NativeTypeName("uint64_t")] ulong encoded_bytes, khaoz_image_info* out_info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_image_visual_decode([NativeTypeName("const uint8_t *")] byte* encoded, [NativeTypeName("uint64_t")] ulong encoded_bytes, [NativeTypeName("const khaoz_image_limits *")] khaoz_image_limits* limits, [NativeTypeName("uint8_t *")] byte* rgba, [NativeTypeName("uint64_t")] ulong rgba_capacity, khaoz_image_info* out_info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_image_jpeg_thumbnail_probe([NativeTypeName("const uint8_t *")] byte* encoded, [NativeTypeName("uint64_t")] ulong encoded_bytes, khaoz_image_info* out_info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_image_jpeg_thumbnail_decode([NativeTypeName("const uint8_t *")] byte* encoded, [NativeTypeName("uint64_t")] ulong encoded_bytes, [NativeTypeName("uint8_t *")] byte* rgba, [NativeTypeName("uint64_t")] ulong rgba_capacity, khaoz_image_info* out_info);

    [NativeTypeName("#define KHAOZ_IMAGE_RECORD_VERSION 1u")]
    public const uint KHAOZ_IMAGE_RECORD_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES 20480u")]
    public const uint KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES = 20480U;

    [NativeTypeName("#define KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES 32u")]
    public const uint KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES = 32U;
}
