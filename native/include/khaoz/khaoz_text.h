#ifndef KHAOZ_TEXT_H
#define KHAOZ_TEXT_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_TEXT_DESCRIPTOR_VERSION 1u
#define KHAOZ_TEXT_MAX_FONT_BYTES 67108864u
#define KHAOZ_TEXT_MAX_UNITS 1048576u
#define KHAOZ_TEXT_MAX_PIECES 4096u
#define KHAOZ_TEXT_MAX_NUMBER 10000000.0f
#define KHAOZ_TEXT_MAX_THICKEN 16.0f
#define KHAOZ_TEXT_END 0xffffffffu
/* The unit of a text that a gap stands for, OBJECT REPLACEMENT CHARACTER. */
#define KHAOZ_TEXT_GAP 0xfffcu

/* A font belongs to no device and no thread. */
typedef uint64_t khaoz_text_font_token;

enum khaoz_text_flags {
    KHAOZ_TEXT_NO_KERNING = 1u,
    KHAOZ_TEXT_EQUAL_FIGURES = 2u,
    KHAOZ_TEXT_COLLAPSE_SPACES = 4u,
    KHAOZ_TEXT_ELLIPSIS = 8u,
    KHAOZ_TEXT_NO_HEIGHT_FIT = 16u
};

enum khaoz_text_break_options {
    KHAOZ_TEXT_BREAK_LONG_WORDS = 1u,
    KHAOZ_TEXT_BREAK_KEEP_SPACES = 2u,
    KHAOZ_TEXT_BREAK_ELLIPSIS = 4u,
    /* Only explicit line breaks end a line. The width still limits the ellipsis. */
    KHAOZ_TEXT_BREAK_NO_WRAP = 8u
};

enum khaoz_text_align { KHAOZ_TEXT_ALIGN_LEFT = 0, KHAOZ_TEXT_ALIGN_CENTER, KHAOZ_TEXT_ALIGN_RIGHT };

enum khaoz_text_reason {
    KHAOZ_TEXT_REASON_NONE = 0,
    KHAOZ_TEXT_REASON_DESCRIPTOR,
    KHAOZ_TEXT_REASON_TOKEN,
    KHAOZ_TEXT_REASON_COUNT,
    KHAOZ_TEXT_REASON_NONFINITE,
    KHAOZ_TEXT_REASON_RANGE,
    KHAOZ_TEXT_REASON_FLAGS,
    KHAOZ_TEXT_REASON_FONT_FORMAT,
    KHAOZ_TEXT_REASON_FONT_TABLE,
    KHAOZ_TEXT_REASON_FONT_DATA,
    KHAOZ_TEXT_REASON_ALLOCATION,
    KHAOZ_TEXT_REASON_GAP
};

typedef struct khaoz_text_refusal {
    uint32_t reason;
    /* The four letters of the font table that FONT_TABLE is about, the first one in the highest byte. */
    uint32_t table;
    khaoz_text_font_token font;
    /* The piece of a paragraph, or KHAOZ_TEXT_END. */
    uint32_t piece;
    uint32_t reserved;
} khaoz_text_refusal;

typedef struct khaoz_text_font_desc {
    uint32_t size;
    uint32_t version;
    const uint8_t* bytes;
    uint64_t byte_count;
} khaoz_text_font_desc;

typedef struct khaoz_text_style {
    /* The size of the em square in pixels, as in a style sheet. */
    float size;
    /* Extra room between two letters, not before the first or after the last one. */
    float spacing;
    /* How many pixels wider each stroke gets in all. No place and no width changes. */
    float thicken;
    uint32_t flags;
} khaoz_text_style;

/* Distances from the baseline up, from the baseline down, and from one baseline to the next. */
typedef struct khaoz_text_metrics {
    float ascent;
    float descent;
    float line_height;
} khaoz_text_metrics;

/* Outline bounds in em units from the baseline origin, with y downwards. */
typedef struct khaoz_text_glyph_bounds {
    float left;
    float top;
    float right;
    float bottom;
} khaoz_text_glyph_bounds;

typedef struct khaoz_text_break_desc {
    uint32_t size;
    uint32_t version;
    khaoz_text_style style;
    float max_width;
    uint32_t align;
    uint32_t options;
    /* Zero, or the unit that an earlier call for the same text returned in next. */
    uint32_t start;
    uint32_t unit_count;
    uint32_t reserved;
    const uint16_t* text;
} khaoz_text_break_desc;

/* A part of the text. Its flags are the style flags that measure and draw the line. */
typedef struct khaoz_text_line {
    uint32_t start;
    uint32_t unit_count;
    uint32_t flags;
    float x;
    float width;
} khaoz_text_line;

typedef struct khaoz_text_break_result {
    uint32_t line_count;
    /* Where the next line starts, or KHAOZ_TEXT_END after the last one. */
    uint32_t next;
    float width;
} khaoz_text_break_result;

/* A text span with its own style, or a gap for a picture. Pieces cover the text in order. */
typedef struct khaoz_text_piece {
    /* Zero for a gap, which stands for the one unit KHAOZ_TEXT_GAP and has no style. */
    khaoz_text_font_token font;
    khaoz_text_style style;
    uint32_t unit_count;
    /* The line height of text, or the height of a gap. */
    float height;
    float gap_width;
    /* Moves a gap down from its place, half as high as the capitals beside it. */
    float gap_shift;
} khaoz_text_piece;

typedef struct khaoz_text_paragraph_desc {
    uint32_t size;
    uint32_t version;
    const khaoz_text_piece* pieces;
    const uint16_t* text;
    uint32_t piece_count;
    uint32_t unit_count;
    /* As in khaoz_text_break_desc. */
    uint32_t start;
    float max_width;
    uint32_t align;
    uint32_t options;
} khaoz_text_paragraph_desc;

/* The part of a line that lies in one piece. Heights count from the top of the first line of the call. */
typedef struct khaoz_text_run {
    uint32_t line;
    uint32_t piece;
    uint32_t start;
    uint32_t unit_count;
    uint32_t flags;
    float x;
    /* The baseline of text, the upper edge of a gap. */
    float y;
    float width;
} khaoz_text_run;

typedef struct khaoz_text_paragraph_line {
    uint32_t first_run;
    /* Zero for an empty line. */
    uint32_t run_count;
    float x;
    float width;
    float baseline;
    float height;
} khaoz_text_paragraph_line;

typedef struct khaoz_text_paragraph_result {
    uint32_t line_count;
    uint32_t run_count;
    uint32_t next;
    float width;
    float height;
} khaoz_text_paragraph_result;

/* Reads only TrueType files that ship with a program, never one from a player or a server. The bytes are copied. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_font_create(const khaoz_text_font_desc* desc, khaoz_text_font_token* font,
                                                         khaoz_text_refusal* refusal);
/* A call that still uses the font on another thread ends normally. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_font_destroy(khaoz_text_font_token font, khaoz_text_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_font_metrics(khaoz_text_font_token font, float size,
                                                          khaoz_text_metrics* metrics, khaoz_text_refusal* refusal);
/* The scalar's own outline bounds. An absent or empty glyph has a zero box. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_font_glyph_bounds(khaoz_text_font_token font, uint32_t scalar,
                                                               khaoz_text_glyph_bounds* bounds,
                                                               khaoz_text_refusal* refusal);

/* Measures UTF-16 text on one line. A line break in it is a control character and has no width. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_measure(khaoz_text_font_token font, const khaoz_text_style* style,
                                                     const uint16_t* text, uint32_t unit_count, float* width,
                                                     khaoz_text_refusal* refusal);
/* Fills at most line_capacity lines. With BREAK_ELLIPSIS the last of them shows when it leaves text out. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_break(khaoz_text_font_token font, const khaoz_text_break_desc* desc,
                                                   khaoz_text_line* lines, uint32_t line_capacity,
                                                   khaoz_text_break_result* result, khaoz_text_refusal* refusal);
/* Breaks the pieces as one text. Reserve one run per piece and two per line. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_text_break_pieces(const khaoz_text_paragraph_desc* desc,
                                                          khaoz_text_paragraph_line* lines, uint32_t line_capacity,
                                                          khaoz_text_run* runs, uint32_t run_capacity,
                                                          khaoz_text_paragraph_result* result,
                                                          khaoz_text_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
