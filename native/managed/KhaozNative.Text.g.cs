using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_text_flags
{
    KHAOZ_TEXT_NO_KERNING = ((int)(1U)),
    KHAOZ_TEXT_EQUAL_FIGURES = ((int)(2U)),
    KHAOZ_TEXT_COLLAPSE_SPACES = ((int)(4U)),
    KHAOZ_TEXT_ELLIPSIS = ((int)(8U)),
    KHAOZ_TEXT_NO_HEIGHT_FIT = ((int)(16U)),
}

internal enum khaoz_text_break_options
{
    KHAOZ_TEXT_BREAK_LONG_WORDS = ((int)(1U)),
    KHAOZ_TEXT_BREAK_KEEP_SPACES = ((int)(2U)),
    KHAOZ_TEXT_BREAK_ELLIPSIS = ((int)(4U)),
    KHAOZ_TEXT_BREAK_NO_WRAP = ((int)(8U)),
}

internal enum khaoz_text_align
{
    KHAOZ_TEXT_ALIGN_LEFT = 0,
    KHAOZ_TEXT_ALIGN_CENTER,
    KHAOZ_TEXT_ALIGN_RIGHT,
}

internal enum khaoz_text_reason
{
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
    KHAOZ_TEXT_REASON_GAP,
}

internal partial struct khaoz_text_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint table;

    [NativeTypeName("khaoz_text_font_token")]
    public ulong font;

    [NativeTypeName("uint32_t")]
    public uint piece;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal unsafe partial struct khaoz_text_font_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint64_t")]
    public ulong byte_count;
}

internal partial struct khaoz_text_style
{
    public float size;

    public float spacing;

    public float thicken;

    [NativeTypeName("uint32_t")]
    public uint flags;
}

internal partial struct khaoz_text_metrics
{
    public float ascent;

    public float descent;

    public float line_height;
}

internal partial struct khaoz_text_glyph_bounds
{
    public float left;

    public float top;

    public float right;

    public float bottom;
}

internal unsafe partial struct khaoz_text_break_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_text_style style;

    public float max_width;

    [NativeTypeName("uint32_t")]
    public uint align;

    [NativeTypeName("uint32_t")]
    public uint options;

    [NativeTypeName("uint32_t")]
    public uint start;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("const uint16_t *")]
    public ushort* text;
}

internal partial struct khaoz_text_line
{
    [NativeTypeName("uint32_t")]
    public uint start;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    [NativeTypeName("uint32_t")]
    public uint flags;

    public float x;

    public float width;
}

internal partial struct khaoz_text_break_result
{
    [NativeTypeName("uint32_t")]
    public uint line_count;

    [NativeTypeName("uint32_t")]
    public uint next;

    public float width;
}

internal partial struct khaoz_text_piece
{
    [NativeTypeName("khaoz_text_font_token")]
    public ulong font;

    public khaoz_text_style style;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    public float height;

    public float gap_width;

    public float gap_shift;
}

internal unsafe partial struct khaoz_text_paragraph_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("const khaoz_text_piece *")]
    public khaoz_text_piece* pieces;

    [NativeTypeName("const uint16_t *")]
    public ushort* text;

    [NativeTypeName("uint32_t")]
    public uint piece_count;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    [NativeTypeName("uint32_t")]
    public uint start;

    public float max_width;

    [NativeTypeName("uint32_t")]
    public uint align;

    [NativeTypeName("uint32_t")]
    public uint options;
}

internal partial struct khaoz_text_run
{
    [NativeTypeName("uint32_t")]
    public uint line;

    [NativeTypeName("uint32_t")]
    public uint piece;

    [NativeTypeName("uint32_t")]
    public uint start;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    [NativeTypeName("uint32_t")]
    public uint flags;

    public float x;

    public float y;

    public float width;
}

internal partial struct khaoz_text_paragraph_line
{
    [NativeTypeName("uint32_t")]
    public uint first_run;

    [NativeTypeName("uint32_t")]
    public uint run_count;

    public float x;

    public float width;

    public float baseline;

    public float height;
}

internal partial struct khaoz_text_paragraph_result
{
    [NativeTypeName("uint32_t")]
    public uint line_count;

    [NativeTypeName("uint32_t")]
    public uint run_count;

    [NativeTypeName("uint32_t")]
    public uint next;

    public float width;

    public float height;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_font_create([NativeTypeName("const khaoz_text_font_desc *")] khaoz_text_font_desc* desc, [NativeTypeName("khaoz_text_font_token *")] ulong* font, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_font_destroy([NativeTypeName("khaoz_text_font_token")] ulong font, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_font_metrics([NativeTypeName("khaoz_text_font_token")] ulong font, float size, khaoz_text_metrics* metrics, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_font_glyph_bounds([NativeTypeName("khaoz_text_font_token")] ulong font, [NativeTypeName("uint32_t")] uint scalar, khaoz_text_glyph_bounds* bounds, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_measure([NativeTypeName("khaoz_text_font_token")] ulong font, [NativeTypeName("const khaoz_text_style *")] khaoz_text_style* style, [NativeTypeName("const uint16_t *")] ushort* text, [NativeTypeName("uint32_t")] uint unit_count, float* width, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_break([NativeTypeName("khaoz_text_font_token")] ulong font, [NativeTypeName("const khaoz_text_break_desc *")] khaoz_text_break_desc* desc, khaoz_text_line* lines, [NativeTypeName("uint32_t")] uint line_capacity, khaoz_text_break_result* result, khaoz_text_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_text_break_pieces([NativeTypeName("const khaoz_text_paragraph_desc *")] khaoz_text_paragraph_desc* desc, khaoz_text_paragraph_line* lines, [NativeTypeName("uint32_t")] uint line_capacity, khaoz_text_run* runs, [NativeTypeName("uint32_t")] uint run_capacity, khaoz_text_paragraph_result* result, khaoz_text_refusal* refusal);

    [NativeTypeName("#define KHAOZ_TEXT_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_TEXT_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_TEXT_MAX_FONT_BYTES 67108864u")]
    public const uint KHAOZ_TEXT_MAX_FONT_BYTES = 67108864U;

    [NativeTypeName("#define KHAOZ_TEXT_MAX_UNITS 1048576u")]
    public const uint KHAOZ_TEXT_MAX_UNITS = 1048576U;

    [NativeTypeName("#define KHAOZ_TEXT_MAX_PIECES 4096u")]
    public const uint KHAOZ_TEXT_MAX_PIECES = 4096U;

    [NativeTypeName("#define KHAOZ_TEXT_MAX_NUMBER 10000000.0f")]
    public const float KHAOZ_TEXT_MAX_NUMBER = 10000000.0f;

    [NativeTypeName("#define KHAOZ_TEXT_MAX_THICKEN 16.0f")]
    public const float KHAOZ_TEXT_MAX_THICKEN = 16.0f;

    [NativeTypeName("#define KHAOZ_TEXT_END 0xffffffffu")]
    public const uint KHAOZ_TEXT_END = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_TEXT_GAP 0xfffcu")]
    public const uint KHAOZ_TEXT_GAP = 0xfffcU;
}
