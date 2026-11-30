#ifndef KHAOZ_AUDIO_H
#define KHAOZ_AUDIO_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_AUDIO_DECODER_DESC_VERSION 1u

typedef uint64_t khaoz_audio_decoder;
typedef uint32_t khaoz_audio_decode_reason;
enum khaoz_audio_decode_reason_code {
    KHAOZ_AUDIO_DECODE_NONE = 0,
    KHAOZ_AUDIO_DECODE_MISSING_FILE = 1,
    KHAOZ_AUDIO_DECODE_UNSUPPORTED_FORMAT = 2,
    KHAOZ_AUDIO_DECODE_MALFORMED_DATA = 3,
    KHAOZ_AUDIO_DECODE_IO_FAULT = 4,
    KHAOZ_AUDIO_DECODE_INTERNAL = 5
};

typedef struct khaoz_audio_decoder_desc {
    uint32_t size;
    uint32_t version;
    const char* path_utf8;
} khaoz_audio_decoder_desc;

typedef struct khaoz_audio_decoder_info {
    khaoz_audio_decoder decoder;
    uint32_t channels;
    uint32_t sample_rate;
    khaoz_audio_decode_reason reason;
} khaoz_audio_decoder_info;

typedef struct khaoz_audio_decoder_read_result {
    uint32_t frames_written;
    uint32_t end_of_stream;
    khaoz_audio_decode_reason reason;
} khaoz_audio_decoder_read_result;

/* The resolved UTF-8 path is borrowed for this call. A successful open returns a decoder owned by the caller. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_decoder_open(const khaoz_audio_decoder_desc* desc,
                                                           khaoz_audio_decoder_info* info);
/* Reads interleaved PCM16 into capacity_frames times channels samples. A fault can accompany valid frames. */
/* EOF and faults release the file. Close the handle to release its remaining state. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_decoder_read(khaoz_audio_decoder decoder, int16_t* destination,
                                                           uint32_t capacity_frames,
                                                           khaoz_audio_decoder_read_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_decoder_close(khaoz_audio_decoder decoder);

#define KHAOZ_AUDIO_MIXER_DESC_VERSION 1u
#define KHAOZ_AUDIO_MIX_SAMPLE_RATE 48000u
#define KHAOZ_AUDIO_MIX_CHANNELS 2u
#define KHAOZ_AUDIO_MIX_BLOCK_FRAMES 256u
#define KHAOZ_AUDIO_ONE_SHOT_CAPACITY 16u
#define KHAOZ_AUDIO_LOOP_CAPACITY 4u

typedef struct khaoz_audio_context {
    uint64_t token;
} khaoz_audio_context;
typedef uint64_t khaoz_audio_clip;
typedef uint64_t khaoz_audio_playback;
typedef uint32_t khaoz_audio_reason;
enum khaoz_audio_reason_code {
    KHAOZ_AUDIO_REASON_NONE = 0,
    KHAOZ_AUDIO_REASON_EMPTY_ASSET = 1,
    KHAOZ_AUDIO_REASON_CLIP_BUDGET = 2,
    KHAOZ_AUDIO_REASON_DETACH = 3,
    KHAOZ_AUDIO_REASON_NOT_POSITIONAL = 4,
    KHAOZ_AUDIO_REASON_SUPERSEDED = 5
};

typedef uint32_t khaoz_audio_priority;
enum khaoz_audio_priority_code {
    KHAOZ_AUDIO_PRIORITY_LOW = 0,
    KHAOZ_AUDIO_PRIORITY_NORMAL = 1,
    KHAOZ_AUDIO_PRIORITY_HIGH = 2
};

typedef uint32_t khaoz_audio_music_state;
enum khaoz_audio_music_state_code {
    KHAOZ_AUDIO_MUSIC_STOPPED = 0,
    KHAOZ_AUDIO_MUSIC_PLAYING = 1,
    KHAOZ_AUDIO_MUSIC_PAUSED = 2,
    KHAOZ_AUDIO_MUSIC_UNDERRUN = 3,
    KHAOZ_AUDIO_MUSIC_EOF = 4,
    KHAOZ_AUDIO_MUSIC_FAULT = 5
};

typedef struct khaoz_audio_context_desc {
    uint32_t size;
    uint32_t version;
} khaoz_audio_context_desc;

typedef struct khaoz_audio_vec3 {
    float x;
    float y;
    float z;
} khaoz_audio_vec3;

typedef struct khaoz_audio_listener {
    khaoz_audio_vec3 position;
    khaoz_audio_vec3 forward;
    khaoz_audio_vec3 up;
} khaoz_audio_listener;

typedef struct khaoz_audio_attenuation {
    float reference_distance;
    float rolloff_factor;
    float max_distance;
} khaoz_audio_attenuation;

typedef struct khaoz_audio_music_desc {
    uint32_t size;
    uint32_t version;
    const char* path_utf8;
    float gain;
} khaoz_audio_music_desc;

typedef struct khaoz_audio_asset_result {
    khaoz_audio_reason reason;
    khaoz_audio_decode_reason decode_reason;
} khaoz_audio_asset_result;

typedef struct khaoz_audio_clip_result {
    khaoz_audio_clip clip;
    khaoz_audio_asset_result asset;
} khaoz_audio_clip_result;

typedef struct khaoz_audio_play_desc {
    uint32_t size;
    uint32_t version;
    khaoz_audio_clip clip;
    float gain;
    float pitch;
    khaoz_audio_priority priority;
    uint32_t positional;
    khaoz_audio_vec3 position;
    khaoz_audio_attenuation attenuation;
} khaoz_audio_play_desc;

enum khaoz_audio_update_flag {
    KHAOZ_AUDIO_UPDATE_MUSIC_GAIN = 1,
    KHAOZ_AUDIO_UPDATE_MUSIC_PAUSE = 2,
    KHAOZ_AUDIO_UPDATE_LISTENER = 4
};

typedef struct khaoz_audio_update_desc {
    uint32_t size;
    uint32_t version;
    uint32_t flags;
    uint32_t music_paused;
    float music_gain;
    khaoz_audio_listener listener;
} khaoz_audio_update_desc;

typedef uint32_t khaoz_audio_device_backend;
enum khaoz_audio_device_backend_code {
    KHAOZ_AUDIO_DEVICE_DISABLED = 0,
    KHAOZ_AUDIO_DEVICE_UNAVAILABLE = 1,
    KHAOZ_AUDIO_DEVICE_WASAPI = 2,
    KHAOZ_AUDIO_DEVICE_CORE_AUDIO = 3,
    KHAOZ_AUDIO_DEVICE_PULSE_AUDIO = 4,
    KHAOZ_AUDIO_DEVICE_ALSA = 5
};

typedef struct khaoz_audio_output_status {
    uint64_t generation;
    khaoz_audio_device_backend backend;
    uint32_t reserved;
} khaoz_audio_output_status;

typedef struct khaoz_audio_status {
    uint64_t frames_mixed;
    uint64_t sink_frames;
    uint64_t sink_silence_frames;
    uint64_t music_underrun_frames;
    khaoz_audio_music_state music_state;
    khaoz_audio_decode_reason music_decode_reason;
    uint32_t active_one_shots;
    uint32_t active_loops;
    uint32_t device_available;
    khaoz_audio_device_backend device_backend;
} khaoz_audio_status;

enum khaoz_audio_voice_flag { KHAOZ_AUDIO_VOICE_GAIN = 1, KHAOZ_AUDIO_VOICE_POSITION = 2 };

typedef struct khaoz_audio_voice_desc {
    uint32_t size;
    uint32_t version;
    uint32_t flags;
    float gain;
    khaoz_audio_vec3 position;
} khaoz_audio_voice_desc;

/* Destroy each successful context before unloading the library. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_create(const khaoz_audio_context_desc* desc,
                                                     khaoz_audio_context* context);
/* Starts following the default output. Query update to distinguish an open output from device absence. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_create_default(const khaoz_audio_context_desc* desc,
                                                             khaoz_audio_context* context);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_destroy(khaoz_audio_context context);
/* Replaces the incumbent before opening the borrowed path and priming a bounded music block. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_music_start(khaoz_audio_context context,
                                                          const khaoz_audio_music_desc* desc,
                                                          khaoz_audio_asset_result* result);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_music_stop(khaoz_audio_context context);
/* Pass a null descriptor for a status query. Output loss does not reset playback state or PCM counters. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_update(khaoz_audio_context context, const khaoz_audio_update_desc* desc,
                                                     khaoz_audio_status* status);
/* The generation advances once per successful output start and stays current during device loss. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_query_output(khaoz_audio_context context,
                                                           khaoz_audio_output_status* status);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_clip_load(khaoz_audio_context context,
                                                        const khaoz_audio_decoder_desc* desc,
                                                        khaoz_audio_clip_result* result);
/* A detach refusal keeps the clip and all associated playback tokens alive for retry. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_clip_unload(khaoz_audio_context context, khaoz_audio_clip clip,
                                                          khaoz_audio_reason* reason);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_one_shot(khaoz_audio_context context, const khaoz_audio_play_desc* desc,
                                                       khaoz_audio_playback* playback);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_one_shots_stop(khaoz_audio_context context);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_loop_start(khaoz_audio_context context, const khaoz_audio_play_desc* desc,
                                                         khaoz_audio_playback* playback);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_loop_stop(khaoz_audio_context context, khaoz_audio_playback playback,
                                                        khaoz_audio_reason* reason);
/* Pass flags zero to check whether a playback token is still active. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_audio_voice_update(khaoz_audio_context context, khaoz_audio_playback playback,
                                                           const khaoz_audio_voice_desc* desc,
                                                           khaoz_audio_reason* reason);

#ifdef __cplusplus
}
#endif

#endif
