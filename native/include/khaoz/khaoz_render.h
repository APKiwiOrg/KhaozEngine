#ifndef KHAOZ_RENDER_H
#define KHAOZ_RENDER_H

#include "khaoz_core.h"
#include "khaoz_gpu.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_RENDER_DESCRIPTOR_VERSION 1u

typedef uint64_t khaoz_renderer_token;

enum khaoz_render_reason {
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
    KHAOZ_RENDER_REASON_OUTPUT_REQUIRED = 10
};

typedef struct khaoz_render_renderer_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle device;
} khaoz_render_renderer_desc;

/* Descriptor refusals report the supplied size or version in descriptor_value. */
/* Device refusals set device, renderer token refusals set renderer and wrong-thread refusals set both. */
typedef struct khaoz_render_refusal {
    uint32_t reason;
    uint32_t descriptor_value;
    khaoz_gpu_handle device;
    khaoz_renderer_token renderer;
} khaoz_render_refusal;

/* Keep the GPU device live until its renderer has been destroyed on the creating thread. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_renderer_create(const khaoz_render_renderer_desc* desc,
                                                               khaoz_renderer_token* renderer,
                                                               khaoz_render_refusal* refusal);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_render_renderer_destroy(khaoz_renderer_token renderer,
                                                                khaoz_render_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
