#ifndef KHAOZ_CANVAS_H
#define KHAOZ_CANVAS_H

#include "khaoz_render.h"
#include "khaoz_text.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_CANVAS_DESCRIPTOR_VERSION 1u
#define KHAOZ_CANVAS_RECORD_VERSION 2u
#define KHAOZ_CANVAS_LIST_VERSION 1u
#define KHAOZ_CANVAS_NO_ROW 0xffffffffu
#define KHAOZ_CANVAS_MAX_ROWS 65536u
#define KHAOZ_CANVAS_MAX_NESTING 32u
#define KHAOZ_CANVAS_MAX_LETTERS 1048576u
#define KHAOZ_CANVAS_MAX_TEXT_EM 512u
/* The widest outline and the softest shadow of a text, in device pixels. */
#define KHAOZ_CANVAS_MAX_TEXT_EDGE 32u

typedef uint64_t khaoz_canvas_token;
typedef uint64_t khaoz_canvas_list_token;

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
    KHAOZ_CANVAS_REASON_TEXT,
    KHAOZ_CANVAS_REASON_LIST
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

/* A piece of the UTF-16 text of a list. The style is the one that khaoz_text_measure takes. */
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

/* The arrays of a list. The caller writes entries below the room and then the count. Everything else is for reading. */
typedef struct khaoz_canvas_list {
    uint32_t size;
    uint32_t version;
    khaoz_canvas_row* rows;
    uint32_t row_count;
    uint32_t row_room;
    khaoz_canvas_fill* fills;
    uint32_t fill_count;
    uint32_t fill_room;
    khaoz_canvas_text* texts;
    uint32_t text_count;
    uint32_t text_room;
    uint16_t* units;
    uint32_t unit_count;
    uint32_t unit_room;
    khaoz_canvas_picture* pictures; /* Only khaoz_canvas_list_picture adds to them. */
    uint32_t picture_count;
    uint32_t picture_room;
} khaoz_canvas_list;

typedef struct khaoz_canvas_list_room {
    uint32_t size;
    uint32_t version;
    uint32_t rows;
    uint32_t fills;
    uint32_t texts;
    uint32_t units;
} khaoz_canvas_list_room;

typedef struct khaoz_canvas_record_desc {
    uint32_t size;
    uint32_t version;
    khaoz_gpu_handle commands;
    khaoz_gpu_handle framebuffer;
    khaoz_canvas_list_token list;
    uint32_t width;
    uint32_t height;
    uint32_t exact; /* 0 draws normally, 1 forces whole exact rows for diagnostics. */
    uint32_t reserved;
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
/* What one call of khaoz_canvas_record draws. A list needs no device and belongs to the thread that created it. */
/* The structure stays at its address until the list is destroyed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_list_create(khaoz_canvas_list_token* list, khaoz_canvas_list** arrays,
                                                           khaoz_canvas_refusal* refusal);
/* Makes room for at least so many entries and keeps the written ones. The arrays may move. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_list_reserve(khaoz_canvas_list_token list,
                                                            const khaoz_canvas_list_room* room,
                                                            khaoz_canvas_refusal* refusal);
/* Gives the number of a texture with its sampler for the rows. The list holds the texture until it is cleared. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_list_picture(khaoz_canvas_list_token list,
                                                            const khaoz_canvas_picture* picture, uint32_t* number,
                                                            khaoz_canvas_refusal* refusal);
/* Forgets all entries, lets go of the textures and keeps the room. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_list_clear(khaoz_canvas_list_token list, khaoz_canvas_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_list_destroy(khaoz_canvas_list_token list,
                                                            khaoz_canvas_refusal* refusal);
/* Coordinates use device pixels with a top-left origin. Colors are straight alpha in the target's color space. */
/* Recording leaves the caller's framebuffer bound with a full viewport and scissor. Graphics binds are lost. */
/* The caller submits or discards recorded lists before destroying the canvas. A row list may change or go right after the call. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_record(khaoz_canvas_token canvas, const khaoz_canvas_record_desc* desc,
                                                      khaoz_canvas_result* result, khaoz_canvas_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_canvas_destroy(khaoz_canvas_token canvas, khaoz_canvas_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
