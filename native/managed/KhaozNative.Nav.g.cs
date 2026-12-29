using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_nav_vector
{
    public float x;

    public float y;

    public float z;
}

internal unsafe partial struct khaoz_nav_layer
{
    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    public float cell_size;

    public float origin_x;

    public float origin_z;

    public float yaw_radians;

    public float y_min;

    public float y_max;

    public float cell_yaw_cosine;

    public float cell_yaw_sine;

    public double box_yaw_cosine;

    public double box_yaw_sine;

    [NativeTypeName("const uint16_t *")]
    public ushort* clearance;

    [NativeTypeName("const float *")]
    public float* surface_heights;

    [NativeTypeName("const float *")]
    public float* resting_heights;

    [NativeTypeName("const uint8_t *")]
    public byte* accepted;

    [NativeTypeName("const uint8_t *")]
    public byte* exits;
}

internal enum khaoz_nav_link_kind
{
    KHAOZ_NAV_LINK_STAIR = 0,
    KHAOZ_NAV_LINK_HOP = 1,
    KHAOZ_NAV_LINK_DROP = 2,
}

internal partial struct khaoz_nav_link
{
    [NativeTypeName("int32_t")]
    public int from_layer;

    [NativeTypeName("int32_t")]
    public int from_x;

    [NativeTypeName("int32_t")]
    public int from_z;

    [NativeTypeName("int32_t")]
    public int to_layer;

    [NativeTypeName("int32_t")]
    public int to_x;

    [NativeTypeName("int32_t")]
    public int to_z;

    public float cost;

    [NativeTypeName("uint32_t")]
    public uint areas;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte terrain;

    [NativeTypeName("uint8_t[6]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_nav_surface
{
    public float height;

    public float headroom;

    [NativeTypeName("uint32_t")]
    public uint areas;
}

internal unsafe partial struct khaoz_nav_columns
{
    [NativeTypeName("const uint32_t *")]
    public uint* starts;

    [NativeTypeName("const khaoz_nav_surface *")]
    public khaoz_nav_surface* surfaces;

    [NativeTypeName("int32_t")]
    public int width;

    [NativeTypeName("int32_t")]
    public int height;

    public float min_x;

    public float min_z;

    public float max_x;

    public float max_z;

    public float cell_size;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_nav_body
{
    public double radius;

    public double height;

    public double surface_reach;

    public double step;

    [NativeTypeName("uint32_t")]
    public uint required_areas;

    [NativeTypeName("uint32_t")]
    public uint excluded_areas;

    [NativeTypeName("uint8_t")]
    public byte checks_headroom;

    [NativeTypeName("uint8_t[7]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(7)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal unsafe partial struct khaoz_nav_map_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("const khaoz_nav_layer *")]
    public khaoz_nav_layer* layers;

    [NativeTypeName("const khaoz_nav_link *")]
    public khaoz_nav_link* links;

    public khaoz_nav_columns columns;

    public khaoz_nav_body body;

    [NativeTypeName("uint32_t")]
    public uint layer_count;

    [NativeTypeName("uint32_t")]
    public uint link_count;
}

internal partial struct khaoz_nav_cell
{
    [NativeTypeName("int32_t")]
    public int layer;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    public khaoz_nav_vector feet;
}

internal partial struct khaoz_nav_segment
{
    public khaoz_nav_vector from;

    public khaoz_nav_vector to;
}

internal enum khaoz_nav_segment_rule
{
    KHAOZ_NAV_SEGMENT_FOOTPRINT = 0,
    KHAOZ_NAV_SEGMENT_WALK = 1,
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_create([NativeTypeName("const khaoz_nav_map_desc *")] khaoz_nav_map_desc* desc, [NativeTypeName("khaoz_worldstore_token *")] ulong* map);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_release([NativeTypeName("khaoz_worldstore_token")] ulong map);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_map_exclude([NativeTypeName("khaoz_worldstore_token")] ulong map, [NativeTypeName("uint32_t")] uint areas, [NativeTypeName("khaoz_worldstore_token *")] ulong* view);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_check_segments([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("uint32_t")] uint rule, [NativeTypeName("const khaoz_nav_segment *")] khaoz_nav_segment* segments, [NativeTypeName("uint32_t")] uint count, [NativeTypeName("uint8_t *")] byte* allowed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_list_cells([NativeTypeName("khaoz_worldstore_token")] ulong view, khaoz_nav_vector anchor, float extent, khaoz_nav_cell* cells, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_nav_read_columns([NativeTypeName("khaoz_worldstore_token")] ulong view, [NativeTypeName("int32_t")] int x, [NativeTypeName("int32_t")] int z, [NativeTypeName("int32_t")] int width, [NativeTypeName("int32_t")] int height, [NativeTypeName("uint32_t *")] uint* starts, khaoz_nav_surface* surfaces, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* needed);
}
