#ifndef KHAOZ_CANVAS_H
#define KHAOZ_CANVAS_H

#include "khaoz_render.h"
#include "khaoz_text.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_CANVAS_DESCRIPTOR_VERSION 1u
#define KHAOZ_CANVAS_NO_ROW 0xffffffffu
#define KHAOZ_CANVAS_MAX_ROWS 65536u
#define KHAOZ_CANVAS_MAX_NESTING 32u
#define KHAOZ_CANVAS_MAX_LETTERS 1048576u
#define KHAOZ_CANVAS_MAX_TEXT_EM 512u
/* The widest outline and the softest shadow of a text, in device pixels. */
#define KHAOZ_CANVAS_MAX_TEXT_EDGE 32u

typedef uint64_t khaoz_canvas_token;

enum khaoz_canvas_kind {
    KHAOZ_CANVAS_BOX = 1,
    KHAOZ_CANVAS_PICTURE,
    KHAOZ_CANVAS_FRAME,
    KHAOZ_CANVAS_ARC,
    KHAOZ_CANVAS_TRIANGLES,
    KHAOZ_CANVAS_CLIP_BEGIN,
    KHAOZ_CANVAS_CLIP_END,
    KHAOZ_CANVAS_TRANSFORM_BEGIN,
    KHAOZ_CANVAS_TRANSFORM_END,
    KHAOZ_CANVAS_SHADOW,
    KHAOZ_CANVAS_LAYER_BEGIN,
    KHAOZ_CANVAS_LAYER_END,
    KHAOZ_CANVAS_TEXT
};

enum khaoz_canvas_flags {
    KHAOZ_CANVAS_ADDITIVE = 1u,
    KHAOZ_CANVAS_SNAP = 2u,
    KHAOZ_CANVAS_REPEAT_EDGES = 8u,
    KHAOZ_CANVAS_REPEAT_CENTER = 16u,
    KHAOZ_CANVAS_SHADOW_INSIDE = 32u,
    KHAOZ_CANVAS_SHADOW_KNOCKOUT = 64u,
    KHAOZ_CANVAS_PICTURE_PAINT = 128u,
    KHAOZ_CANVAS_PICTURE_PREMULTIPLIED = 256u,
    KHAOZ_CANVAS_BOX_MIX = 2048u,
    KHAOZ_CANVAS_BASELINE = 4096u,
    KHAOZ_CANVAS_AT_REST = 8192u
};

enum khaoz_canvas_sampler { KHAOZ_CANVAS_POINT = 0, KHAOZ_CANVAS_LINEAR = 1 };

enum khaoz_canvas_fill_kind {
    KHAOZ_CANVAS_FILL_SOLID = 0,
    KHAOZ_CANVAS_FILL_LINEAR,
    KHAOZ_CANVAS_FILL_RADIAL,
    KHAOZ_CANVAS_FILL_PICTURE_MIX
};

enum khaoz_canvas_reason {
    KHAOZ_CANVAS_REASON_NONE = 0,
    KHAOZ_CANVAS_REASON_DESCRIPTOR,
    KHAOZ_CANVAS_REASON_TOKEN,
    KHAOZ_CANVAS_REASON_THREAD,
    KHAOZ_CANVAS_REASON_COUNT,
    KHAOZ_CANVAS_REASON_KIND,
    KHAOZ_CANVAS_REASON_NONFINITE,
    KHAOZ_CANVAS_REASON_NEGATIVE_SIZE,
    KHAOZ_CANVAS_REASON_TARGET,
    KHAOZ_CANVAS_REASON_PROGRAM,
    KHAOZ_CANVAS_REASON_GPU,
    KHAOZ_CANVAS_REASON_ALLOCATION,
    KHAOZ_CANVAS_REASON_FLAGS,
    KHAOZ_CANVAS_REASON_TABLE,
    KHAOZ_CANVAS_REASON_TEXTURE,
    KHAOZ_CANVAS_REASON_SAMPLER,
    KHAOZ_CANVAS_REASON_FILL,
    KHAOZ_CANVAS_REASON_NESTING,
    KHAOZ_CANVAS_REASON_SCOPE,
    KHAOZ_CANVAS_REASON_TRANSFORM,
    KHAOZ_CANVAS_REASON_OPACITY,
    KHAOZ_CANVAS_REASON_MARGIN,
    KHAOZ_CANVAS_REASON_RANGE,
    KHAOZ_CANVAS_REASON_FONT,
    KHAOZ_CANVAS_REASON_TEXT
};

typedef struct khaoz_canvas_picture {
    khaoz_gpu_handle texture;
    uint32_t sampler;
    uint32_t reserved;
} khaoz_canvas_picture;

typedef struct khaoz_canvas_fill {
    uint32_t kind;
    uint32_t stop_count;
    uint32_t picture;
    uint32_t reserved;
    float geometry[4];
    float tile[4];
    float offsets[8];
    float colors[32];
} khaoz_canvas_fill;

/* A piece of the UTF-16 text of a call. The style is the one that khaoz_text_measure takes. */
typedef struct khaoz_canvas_text {
    khaoz_text_font_token font;
    khaoz_text_style style;
    uint32_t start;
    uint32_t unit_count;
} khaoz_canvas_text;

/* The Canvas area in native/README.md defines the row fields, flags and tables. */
typedef struct khaoz_canvas_row {
    uint32_t kind;
    uint32_t flags;
    uint32_t fill;
    uint32_t data;
    float bounds[4];
    float radii[4];
    float color[4];
    float parameters[4];
    float extra[12];
} khaoz_canvas_row;

typedef struct khaoz_canvas_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle device;
    uint32_t backend;
} khaoz_canvas_desc;

typedef struct khaoz_canvas_record_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle commands;
    khaoz_gpu_handle framebuffer;
    uint32_t width;
    uint32_t height;
    const khaoz_canvas_row* rows;
    uint32_t row_count;
    uint32_t fill_count;
    const khaoz_canvas_fill* fills;
    const khaoz_canvas_picture* pictures;
    uint32_t picture_count;
    uint32_t text_count;
    const khaoz_canvas_text* texts;
    const uint16_t* units;
    uint32_t unit_count;
    uint32_t exact; /* 0 draws normally, 1 forces whole exact rows for diagnostics. */
} khaoz_canvas_record_desc;

typedef struct khaoz_canvas_result {
    uint32_t draws;
    uint32_t layers;
    uint64_t layer_pool_bytes;
    uint64_t letter_page_bytes;
    uint32_t letter_pages;
    /* Pages above the limit of the pool, because the frames of the moment need them. */
    uint32_t letter_pages_over_limit;
} khaoz_canvas_result;

typedef struct khaoz_canvas_refusal {
    uint32_t reason;
    uint32_t row;
    khaoz_canvas_token canvas;
    khaoz_gpu_refusal gpu;
} khaoz_canvas_refusal;

/* The device and command lists remain caller-owned. Canvas calls use the thread that created the canvas. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_create(const khaoz_canvas_desc* desc, khaoz_canvas_token* canvas,
                                                      khaoz_canvas_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_register_programs(khaoz_canvas_token canvas,
                                                                 const khaoz_render_program_table* table,
                                                                 khaoz_render_program_refusal* refusal);
/* Coordinates use device pixels with a top-left origin. Colors are straight alpha in the target's color space. */
/* Recording leaves the caller's framebuffer bound with a full viewport and scissor. Graphics binds are lost. */
/* The caller submits or discards recorded lists before destroying the canvas. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_record(khaoz_canvas_token canvas, const khaoz_canvas_record_desc* desc,
                                                      khaoz_canvas_result* result, khaoz_canvas_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_destroy(khaoz_canvas_token canvas, khaoz_canvas_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
