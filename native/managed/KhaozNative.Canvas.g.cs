using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_canvas_kind
{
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
    KHAOZ_CANVAS_TEXT,
}

internal enum khaoz_canvas_flags
{
    KHAOZ_CANVAS_ADDITIVE = ((int)(1U)),
    KHAOZ_CANVAS_SNAP = ((int)(2U)),
    KHAOZ_CANVAS_REPEAT_EDGES = ((int)(8U)),
    KHAOZ_CANVAS_REPEAT_CENTER = ((int)(16U)),
    KHAOZ_CANVAS_SHADOW_INSIDE = ((int)(32U)),
    KHAOZ_CANVAS_SHADOW_KNOCKOUT = ((int)(64U)),
    KHAOZ_CANVAS_PICTURE_PAINT = ((int)(128U)),
    KHAOZ_CANVAS_PICTURE_PREMULTIPLIED = ((int)(256U)),
    KHAOZ_CANVAS_BOX_MIX = ((int)(2048U)),
    KHAOZ_CANVAS_BASELINE = ((int)(4096U)),
    KHAOZ_CANVAS_AT_REST = ((int)(8192U)),
}

internal enum khaoz_canvas_sampler
{
    KHAOZ_CANVAS_POINT = 0,
    KHAOZ_CANVAS_LINEAR = 1,
}

internal enum khaoz_canvas_fill_kind
{
    KHAOZ_CANVAS_FILL_SOLID = 0,
    KHAOZ_CANVAS_FILL_LINEAR,
    KHAOZ_CANVAS_FILL_RADIAL,
    KHAOZ_CANVAS_FILL_PICTURE_MIX,
}

internal enum khaoz_canvas_reason
{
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
    KHAOZ_CANVAS_REASON_LIST,
}

internal partial struct khaoz_canvas_picture
{
    [NativeTypeName("khaoz_gpu_handle")]
    public ulong texture;

    [NativeTypeName("uint32_t")]
    public uint sampler;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_canvas_fill
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint stop_count;

    [NativeTypeName("uint32_t")]
    public uint picture;

    [NativeTypeName("uint32_t")]
    public uint reserved;

    [NativeTypeName("float[4]")]
    public _geometry_e__FixedBuffer geometry;

    [NativeTypeName("float[4]")]
    public _tile_e__FixedBuffer tile;

    [NativeTypeName("float[8]")]
    public _offsets_e__FixedBuffer offsets;

    [NativeTypeName("float[32]")]
    public _colors_e__FixedBuffer colors;

    [InlineArray(4)]
    public partial struct _geometry_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _tile_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(8)]
    public partial struct _offsets_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(32)]
    public partial struct _colors_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_canvas_text
{
    [NativeTypeName("khaoz_text_font_token")]
    public ulong font;

    public khaoz_text_style style;

    [NativeTypeName("uint32_t")]
    public uint start;

    [NativeTypeName("uint32_t")]
    public uint unit_count;
}

internal partial struct khaoz_canvas_row
{
    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("uint32_t")]
    public uint flags;

    [NativeTypeName("uint32_t")]
    public uint fill;

    [NativeTypeName("uint32_t")]
    public uint data;

    [NativeTypeName("float[4]")]
    public _bounds_e__FixedBuffer bounds;

    [NativeTypeName("float[4]")]
    public _radii_e__FixedBuffer radii;

    [NativeTypeName("float[4]")]
    public _color_e__FixedBuffer color;

    [NativeTypeName("float[4]")]
    public _parameters_e__FixedBuffer parameters;

    [NativeTypeName("float[12]")]
    public _extra_e__FixedBuffer extra;

    [InlineArray(4)]
    public partial struct _bounds_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _radii_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _color_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(4)]
    public partial struct _parameters_e__FixedBuffer
    {
        public float e0;
    }

    [InlineArray(12)]
    public partial struct _extra_e__FixedBuffer
    {
        public float e0;
    }
}

internal partial struct khaoz_canvas_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong device;

    [NativeTypeName("uint32_t")]
    public uint backend;
}

internal unsafe partial struct khaoz_canvas_list
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    public khaoz_canvas_row* rows;

    [NativeTypeName("uint32_t")]
    public uint row_count;

    [NativeTypeName("uint32_t")]
    public uint row_room;

    public khaoz_canvas_fill* fills;

    [NativeTypeName("uint32_t")]
    public uint fill_count;

    [NativeTypeName("uint32_t")]
    public uint fill_room;

    public khaoz_canvas_text* texts;

    [NativeTypeName("uint32_t")]
    public uint text_count;

    [NativeTypeName("uint32_t")]
    public uint text_room;

    [NativeTypeName("uint16_t *")]
    public ushort* units;

    [NativeTypeName("uint32_t")]
    public uint unit_count;

    [NativeTypeName("uint32_t")]
    public uint unit_room;

    public khaoz_canvas_picture* pictures;

    [NativeTypeName("uint32_t")]
    public uint picture_count;

    [NativeTypeName("uint32_t")]
    public uint picture_room;
}

internal partial struct khaoz_canvas_list_room
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("uint32_t")]
    public uint rows;

    [NativeTypeName("uint32_t")]
    public uint fills;

    [NativeTypeName("uint32_t")]
    public uint texts;

    [NativeTypeName("uint32_t")]
    public uint units;
}

internal partial struct khaoz_canvas_record_desc
{
    [NativeTypeName("uint32_t")]
    public uint size;

    [NativeTypeName("uint32_t")]
    public uint version;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong commands;

    [NativeTypeName("khaoz_gpu_handle")]
    public ulong framebuffer;

    [NativeTypeName("khaoz_canvas_list_token")]
    public ulong list;

    [NativeTypeName("uint32_t")]
    public uint width;

    [NativeTypeName("uint32_t")]
    public uint height;

    [NativeTypeName("uint32_t")]
    public uint exact;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_canvas_result
{
    [NativeTypeName("uint32_t")]
    public uint draws;

    [NativeTypeName("uint32_t")]
    public uint layers;

    [NativeTypeName("uint64_t")]
    public ulong layer_pool_bytes;

    [NativeTypeName("uint64_t")]
    public ulong letter_page_bytes;

    [NativeTypeName("uint32_t")]
    public uint letter_pages;

    [NativeTypeName("uint32_t")]
    public uint letter_pages_over_limit;
}

internal partial struct khaoz_canvas_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint row;

    [NativeTypeName("khaoz_canvas_token")]
    public ulong canvas;

    public khaoz_gpu_refusal gpu;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_create([NativeTypeName("const khaoz_canvas_desc *")] khaoz_canvas_desc* desc, [NativeTypeName("khaoz_canvas_token *")] ulong* canvas, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_register_programs([NativeTypeName("khaoz_canvas_token")] ulong canvas, [NativeTypeName("const khaoz_render_program_table *")] khaoz_render_program_table* table, khaoz_render_program_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_list_create([NativeTypeName("khaoz_canvas_list_token *")] ulong* list, khaoz_canvas_list** arrays, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_list_reserve([NativeTypeName("khaoz_canvas_list_token")] ulong list, [NativeTypeName("const khaoz_canvas_list_room *")] khaoz_canvas_list_room* room, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_list_picture([NativeTypeName("khaoz_canvas_list_token")] ulong list, [NativeTypeName("const khaoz_canvas_picture *")] khaoz_canvas_picture* picture, [NativeTypeName("uint32_t *")] uint* number, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_list_clear([NativeTypeName("khaoz_canvas_list_token")] ulong list, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_list_destroy([NativeTypeName("khaoz_canvas_list_token")] ulong list, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_record([NativeTypeName("khaoz_canvas_token")] ulong canvas, [NativeTypeName("const khaoz_canvas_record_desc *")] khaoz_canvas_record_desc* desc, khaoz_canvas_result* result, khaoz_canvas_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_canvas_destroy([NativeTypeName("khaoz_canvas_token")] ulong canvas, khaoz_canvas_refusal* refusal);

    [NativeTypeName("#define KHAOZ_CANVAS_DESCRIPTOR_VERSION 1u")]
    public const uint KHAOZ_CANVAS_DESCRIPTOR_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_CANVAS_RECORD_VERSION 2u")]
    public const uint KHAOZ_CANVAS_RECORD_VERSION = 2U;

    [NativeTypeName("#define KHAOZ_CANVAS_LIST_VERSION 1u")]
    public const uint KHAOZ_CANVAS_LIST_VERSION = 1U;

    [NativeTypeName("#define KHAOZ_CANVAS_NO_ROW 0xffffffffu")]
    public const uint KHAOZ_CANVAS_NO_ROW = 0xffffffffU;

    [NativeTypeName("#define KHAOZ_CANVAS_MAX_ROWS 65536u")]
    public const uint KHAOZ_CANVAS_MAX_ROWS = 65536U;

    [NativeTypeName("#define KHAOZ_CANVAS_MAX_NESTING 32u")]
    public const uint KHAOZ_CANVAS_MAX_NESTING = 32U;

    [NativeTypeName("#define KHAOZ_CANVAS_MAX_LETTERS 1048576u")]
    public const uint KHAOZ_CANVAS_MAX_LETTERS = 1048576U;

    [NativeTypeName("#define KHAOZ_CANVAS_MAX_TEXT_EM 512u")]
    public const uint KHAOZ_CANVAS_MAX_TEXT_EM = 512U;

    [NativeTypeName("#define KHAOZ_CANVAS_MAX_TEXT_EDGE 32u")]
    public const uint KHAOZ_CANVAS_MAX_TEXT_EDGE = 32U;
}
