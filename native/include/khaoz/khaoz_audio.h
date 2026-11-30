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
    KHAOZ_AUDIO_DECODE_IO_FAULT = 4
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

#ifdef __cplusplus
}
#endif

#endif
