using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_audio_decode_reason_code
{
    KHAOZ_AUDIO_DECODE_NONE = 0,
    KHAOZ_AUDIO_DECODE_MISSING_FILE = 1,
    KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT = 2,
    KHAOZ_AUDIO_DECODE_MALFORMED_DATA = 3,
    KHAOZ_AUDIO_DECODE_IO_FAULT = 4,
    KHAOZ_AUDIO_DECODE_INTERNAL = 5,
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

internal partial struct khaoz_audio_context
{
    [NativeTypeName("uint64_t")]
    public ulong token;
}

internal enum khaoz_audio_reason_code
{
    KHAOZ_AUDIO_REASON_NONE = 0,
    KHAOZ_AUDIO_REASON_EMPTY_ASSET = 1,
    KHAOZ_AUDIO_REASON_CLIP_BUDGET = 2,
    KHAOZ_AUDIO_REASON_DETACH = 3,
    KHAOZ_AUDIO_REASON_NOT_POSITIONAL = 4,
    KHAOZ_AUDIO_REASON_SUPERSEDED = 5,
}

internal enum khaoz_audio_priority_code
{
    KHAOZ_AUDIO_PRIORITY_LOW = 0,
    KHAOZ_AUDIO_PRIORITY_NORMAL = 1,
    KHAOZ_AUDIO_PRIORITY_HIGH = 2,
}

internal enum khaoz_audio_music_state_code
{
    KHAOZ_AUDIO_MUSIC_STOPPED = 0,
    KHAOZ_AUDIO_MUSIC_PLAYING = 1,
    KHAOZ_AUDIO_MUSIC_PAUSED = 2,
    KHAOZ_AUDIO_MUSIC_UNDERRUN = 3,
    KHAOZ_AUDIO_MUSIC_EOF = 4,
    KHAOZ_AUDIO_MUSIC_FAULT = 5,
}

internal partial struct khaoz_audio_context_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;
}

internal partial struct khaoz_audio_vec3
{
    public float x;

    public float y;

    public float z;
}

internal partial struct khaoz_audio_listener
{
    public khaoz_audio_vec3 position;

    public khaoz_audio_vec3 forward;

    public khaoz_audio_vec3 up;
}

internal partial struct khaoz_audio_attenuation
{
    public float reference_distance;

    public float rolloff_factor;

    public float max_distance;
}

internal unsafe partial struct khaoz_audio_music_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const char *")]
    public sbyte* path_utf8;

    public float gain;
}

internal partial struct khaoz_audio_asset_result
{
    [NativeTypeName("khaoz_audio_reason")]
    public uint reason;

    [NativeTypeName("khaoz_audio_decode_reason")]
    public uint decode_reason;
}

internal partial struct khaoz_audio_clip_result
{
    [NativeTypeName("khaoz_audio_clip")]
    public ulong clip;

    public khaoz_audio_asset_result asset;
}

internal partial struct khaoz_audio_play_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_audio_clip")]
    public ulong clip;

    public float gain;

    public float pitch;

    [NativeTypeName("khaoz_audio_priority")]
    public uint priority;

    [NativeTypeName("uint32_t")]
    public uint positional;

    public khaoz_audio_vec3 position;

    public khaoz_audio_attenuation attenuation;
}

internal enum khaoz_audio_update_flag
{
    KHAOZ_AUDIO_UPDATE_MUSIC_GAIN = 1,
    KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE = 2,
    KHAOZ_AUDIO_UPDATE_LISTENER = 4,
}

internal partial struct khaoz_audio_update_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint music_paused;

    public float music_gain;

    public khaoz_audio_listener listener;
}

internal enum khaoz_audio_device_backend_code
{
    KHAOZ_AUDIO_DEVICE_DISABLED = 0,
    KHAOZ_AUDIO_DEVICE_UNAVAILABLE = 1,
    KHAOZ_AUDIO_DEVICE_WASAPI = 2,
    KHAOZ_AUDIO_DEVICE_CORE_AUDIO = 3,
    KHAOZ_AUDIO_DEVICE_PULSE_AUDIO = 4,
    KHAOZ_AUDIO_DEVICE_ALSA = 5,
}

internal partial struct khaoz_audio_output_status
{
    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("khaoz_audio_device_backend")]
    public uint backend;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_audio_status
{
    [NativeTypeName("uint64_t")]
    public ulong frames_mixed;

    [NativeTypeName("uint64_t")]
    public ulong sink_frames;

    [NativeTypeName("uint64_t")]
    public ulong sink_silence_frames;

    [NativeTypeName("uint64_t")]
    public ulong music_underrun_frames;

    [NativeTypeName("khaoz_audio_music_state")]
    public uint music_state;

    [NativeTypeName("khaoz_audio_decode_reason")]
    public uint music_decode_reason;

    [NativeTypeName("uint32_t")]
    public uint active_one_shots;

    [NativeTypeName("uint32_t")]
    public uint active_loops;

    [NativeTypeName("uint32_t")]
    public uint device_available;

    [NativeTypeName("khaoz_audio_device_backend")]
    public uint device_backend;
}

internal enum khaoz_audio_voice_flag
{
    KHAOZ_AUDIO_VOICE_GAIN = 1,
    KHAOZ_AUDIO_VOICE_POSITION = 2,
}

internal partial struct khaoz_audio_voice_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint flags;

    public float gain;

    public khaoz_audio_vec3 position;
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

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_create([NativeTypeName("const khaoz_audio_context_desc *")] khaoz_audio_context_desc* desc, khaoz_audio_context* context);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_create_default([NativeTypeName("const khaoz_audio_context_desc *")] khaoz_audio_context_desc* desc, khaoz_audio_context* context);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_destroy(khaoz_audio_context context);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_music_start(khaoz_audio_context context, [NativeTypeName("const khaoz_audio_music_desc *")] khaoz_audio_music_desc* desc, khaoz_audio_asset_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_music_stop(khaoz_audio_context context);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_update(khaoz_audio_context context, [NativeTypeName("const khaoz_audio_update_desc *")] khaoz_audio_update_desc* desc, khaoz_audio_status* status);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_query_output(khaoz_audio_context context, khaoz_audio_output_status* status);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_clip_load(khaoz_audio_context context, [NativeTypeName("const khaoz_audio_decoder_desc *")] khaoz_audio_decoder_desc* desc, khaoz_audio_clip_result* result);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_clip_unload(khaoz_audio_context context, [NativeTypeName("khaoz_audio_clip")] ulong clip, [NativeTypeName("khaoz_audio_reason *")] uint* reason);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_one_shot(khaoz_audio_context context, [NativeTypeName("const khaoz_audio_play_desc *")] khaoz_audio_play_desc* desc, [NativeTypeName("khaoz_audio_playback *")] ulong* playback);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_one_shots_stop(khaoz_audio_context context);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_loop_start(khaoz_audio_context context, [NativeTypeName("const khaoz_audio_play_desc *")] khaoz_audio_play_desc* desc, [NativeTypeName("khaoz_audio_playback *")] ulong* playback);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_loop_stop(khaoz_audio_context context, [NativeTypeName("khaoz_audio_playback")] ulong playback, [NativeTypeName("khaoz_audio_reason *")] uint* reason);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_audio_voice_update(khaoz_audio_context context, [NativeTypeName("khaoz_audio_playback")] ulong playback, [NativeTypeName("const khaoz_audio_voice_desc *")] khaoz_audio_voice_desc* desc, [NativeTypeName("khaoz_audio_reason *")] uint* reason);

    [NativeTypeName("#define KHAOZ_AUDIO_DECODER_DESC_VERSION 1u")]
    public const uint KHAOZ_AUDIO_DECODER_DESC_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_AUDIO_MIXER_DESC_VERSION 1u")]
    public const uint KHAOZ_AUDIO_MIXER_DESC_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_AUDIO_MIX_SAMPLE_RATE 48000u")]
    public const uint KHAOZ_AUDIO_MIX_SAMPLE_RATE = 48000U;

    [NativeTypeName("#define KHAOZ_AUDIO_MIX_CHANNELS 2u")]
    public const uint KHAOZ_AUDIO_MIX_CHANNELS = 2U;

    [NativeTypeName("#define KHAOZ_AUDIO_MIX_BLOCK_FRAMES 256u")]
    public const uint KHAOZ_AUDIO_MIX_BLOCK_FRAMES = 256U;

    [NativeTypeName("#define KHAOZ_AUDIO_ONE_SHOT_CAPACITY 16u")]
    public const uint KHAOZ_AUDIO_ONE_SHOT_CAPACITY = 16U;

    [NativeTypeName("#define KHAOZ_AUDIO_LOOP_CAPACITY 4u")]
    public const uint KHAOZ_AUDIO_LOOP_CAPACITY = 4U;
}
