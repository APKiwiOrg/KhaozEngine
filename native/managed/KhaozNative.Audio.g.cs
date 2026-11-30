using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_audio_decode_reason_code
{
    KHAOZ_AUDIO_DECODE_NONE = 0,
    KHAOZ_AUDIO_DECODE_MISSING_FILE = 1,
    KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT = 2,
    KHAOZ_AUDIO_DECODE_MALFORMED_DATA = 3,
    KHAOZ_AUDIO_DECODE_IO_FAULT = 4,
}

internal unsafe partial struct khaoz_audio_decoder_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const char *")]
    public sbyte* path_utf8;
}

internal partial struct khaoz_audio_decoder_info
{
    [NativeTypeName("khaoz_audio_decoder")]
    public ulong decoder;

    [NativeTypeName("uint32_t")]
    public uint channels;

    [NativeTypeName("uint32_t")]
    public uint sample_rate;

    [NativeTypeName("khaoz_audio_decode_reason")]
    public uint reason;
}

internal partial struct khaoz_audio_decoder_read_result
{
    [NativeTypeName("uint32_t")]
    public uint frames_written;

    [NativeTypeName("uint32_t")]
    public uint end_of_stream;

    [NativeTypeName("khaoz_audio_decode_reason")]
    public uint reason;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_decoder_open([NativeTypeName("const khaoz_audio_decoder_desc *")] khaoz_audio_decoder_desc* desc, khaoz_audio_decoder_info* info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_decoder_read([NativeTypeName("khaoz_audio_decoder")] ulong decoder, [NativeTypeName("int16_t *")] short* destination, [NativeTypeName("uint32_t")] uint capacity_frames, khaoz_audio_decoder_read_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_decoder_close([NativeTypeName("khaoz_audio_decoder")] ulong decoder);

    [NativeTypeName("#define KHAOZ_AUDIO_DECODER_DESC_VERSION 1u")]
    public const uint KHAOZ_AUDIO_DECODER_DESC_VERSION = 1U;
}
