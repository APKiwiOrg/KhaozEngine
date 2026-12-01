#ifndef KHAOZ_IMAGE_H
#define KHAOZ_IMAGE_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_IMAGE_RECORD_VERSION 1u
#define KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES 20480u
#define KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES 32u

enum khaoz_image_reason {
    KHAOZ_IMAGE_REASON_NONE = 0,
    KHAOZ_IMAGE_REASON_MALFORMED = 1,
    KHAOZ_IMAGE_REASON_UNSUPPORTED = 2,
    KHAOZ_IMAGE_REASON_CAPACITY = 3,
    KHAOZ_IMAGE_REASON_BUDGET = 4
};

enum khaoz_image_admission { KHAOZ_IMAGE_LEGACY_UNRESTRICTED = 0, KHAOZ_IMAGE_CALLER_BOUNDED = 1 };

typedef struct khaoz_image_info {
    uint32_t struct_size;
    uint32_t version;
    uint32_t reason;
    uint32_t width;
    uint32_t height;
    uint64_t rgba_bytes;
    uint64_t native_peak_bytes;
    uint64_t combined_peak_bytes;
    uint64_t required_peak_bytes;
} khaoz_image_info;

typedef struct khaoz_image_limits {
    uint32_t struct_size;
    uint32_t version;
    uint32_t admission;
    uint32_t expected_width;
    uint32_t expected_height;
    uint64_t max_pixels;
    uint64_t max_peak_bytes;
} khaoz_image_limits;

/* Reads metadata without decoding pixels. Initialize out_info's size and version before calling. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_image_visual_probe(const uint8_t* encoded, uint64_t encoded_bytes,
                                                           khaoz_image_info* out_info);

/* The encoded bytes must stay immutable for the call. The metadata records and caller buffers must not overlap. */
/* Only success writes tightly packed, top-left, straight RGBA8 to rgba. Bounded peak includes its used bytes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_image_visual_decode(const uint8_t* encoded, uint64_t encoded_bytes,
                                                            const khaoz_image_limits* limits, uint8_t* rgba,
                                                            uint64_t rgba_capacity, khaoz_image_info* out_info);

/* Reads the JPEG frame header and reports the dimensions rounded up to one pixel per 8x8 block. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_image_jpeg_thumbnail_probe(const uint8_t* encoded, uint64_t encoded_bytes,
                                                                   khaoz_image_info* out_info);

/* Uses the same record and buffer rules as visual decode. Capacity refusal reports the required RGBA size. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_image_jpeg_thumbnail_decode(const uint8_t* encoded, uint64_t encoded_bytes,
                                                                    uint8_t* rgba, uint64_t rgba_capacity,
                                                                    khaoz_image_info* out_info);

#ifdef __cplusplus
}
#endif

#endif
