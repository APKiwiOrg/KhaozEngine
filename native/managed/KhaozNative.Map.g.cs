using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal enum khaoz_map_source
{
    KHAOZ_MAP_SOURCE_FOLDER = 0,
    KHAOZ_MAP_SOURCE_FILE = 1,
    KHAOZ_MAP_SOURCE_BYTES = 2,
}

internal unsafe partial struct khaoz_map_text
{
    [NativeTypeName("const uint8_t *")]
    public byte* bytes;

    [NativeTypeName("uint64_t")]
    public ulong count;
}

internal partial struct khaoz_map_open_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_map_text content;

    [NativeTypeName("uint32_t")]
    public uint source;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_map_refusal
{
    [NativeTypeName("uint32_t")]
    public uint reason;

    [NativeTypeName("uint32_t")]
    public uint present;

    [NativeTypeName("uint64_t")]
    public ulong records;

    [NativeTypeName("khaoz_map_token")]
    public ulong detail;
}

internal enum khaoz_map_field_kind
{
    KHAOZ_MAP_FIELD_TEXT = 1,
    KHAOZ_MAP_FIELD_CUT_TEXT = 2,
    KHAOZ_MAP_FIELD_INTEGER = 3,
    KHAOZ_MAP_FIELD_NUMBER = 4,
    KHAOZ_MAP_FIELD_PATCH = 5,
    KHAOZ_MAP_FIELD_CUT_PATCH = 6,
    KHAOZ_MAP_FIELD_ADDRESS = 7,
    KHAOZ_MAP_FIELD_INTEGERS = 8,
    KHAOZ_MAP_FIELD_POSE = 9,
    KHAOZ_MAP_FIELD_TEXTS = 10,
}

internal partial struct khaoz_map_lease_info
{
    [NativeTypeName("khaoz_map_token")]
    public ulong lease;

    [NativeTypeName("uint64_t")]
    public ulong generation;
}

internal partial struct khaoz_map_digest
{
    [NativeTypeName("uint8_t[32]")]
    public _bytes_e__FixedBuffer bytes;

    [InlineArray(32)]
    public partial struct _bytes_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_map_facts
{
    [NativeTypeName("uint64_t")]
    public ulong generation;

    public khaoz_map_digest snapshot;

    [NativeTypeName("uint32_t")]
    public uint tiles;

    [NativeTypeName("uint32_t")]
    public uint directory_pages;

    [NativeTypeName("uint32_t")]
    public uint surfaces;

    [NativeTypeName("uint32_t")]
    public uint patches;

    [NativeTypeName("int32_t")]
    public int version;

    [NativeTypeName("int32_t")]
    public int scheme_version;

    public float tile_size;

    public float sculpt_cell_size;

    [NativeTypeName("uint32_t")]
    public uint one_file;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal enum khaoz_map_digest_kind
{
    KHAOZ_MAP_DIGEST_MANIFEST = 0,
    KHAOZ_MAP_DIGEST_ROOT = 1,
    KHAOZ_MAP_DIGEST_WORLD = 2,
    KHAOZ_MAP_DIGEST_IDENTITY = 3,
}

internal partial struct khaoz_map_digest_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    [NativeTypeName("uint32_t")]
    public uint kind;

    [NativeTypeName("int32_t")]
    public int resolver_version;

    public khaoz_map_text closure;

    public khaoz_map_text builder_id;

    public khaoz_map_text options_hash;

    [NativeTypeName("int32_t")]
    public int builder_version;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_map_digest_result
{
    public khaoz_map_digest digest;

    [NativeTypeName("uint32_t")]
    public uint present;

    [NativeTypeName("uint32_t")]
    public uint reserved;
}

internal partial struct khaoz_map_tile_row
{
    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("uint32_t")]
    public uint hash_offset;

    [NativeTypeName("uint32_t")]
    public uint hash_bytes;
}

internal unsafe partial struct khaoz_map_tile_buffers
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;

    public khaoz_map_tile_row* rows;

    [NativeTypeName("uint8_t *")]
    public byte* text;

    [NativeTypeName("uint32_t")]
    public uint row_capacity;

    [NativeTypeName("uint32_t")]
    public uint text_capacity;
}

internal partial struct khaoz_map_tile_counts
{
    [NativeTypeName("uint32_t")]
    public uint rows;

    [NativeTypeName("uint32_t")]
    public uint text;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_open([NativeTypeName("const khaoz_map_open_desc *")] khaoz_map_open_desc* desc, [NativeTypeName("khaoz_map_token *")] ulong* document, khaoz_map_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_close([NativeTypeName("khaoz_map_token")] ulong document);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_lease_current([NativeTypeName("khaoz_map_token")] ulong document, khaoz_map_lease_info* info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_reload([NativeTypeName("khaoz_map_token")] ulong document, khaoz_map_lease_info* info, khaoz_map_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_release_lease([NativeTypeName("khaoz_map_token")] ulong lease);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_read_facts([NativeTypeName("khaoz_map_token")] ulong lease, khaoz_map_facts* facts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_read_digest([NativeTypeName("khaoz_map_token")] ulong lease, [NativeTypeName("const khaoz_map_digest_desc *")] khaoz_map_digest_desc* desc, khaoz_map_digest_result* result, khaoz_map_refusal* refusal);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_read_tiles([NativeTypeName("khaoz_map_token")] ulong lease, [NativeTypeName("const khaoz_map_tile_buffers *")] khaoz_map_tile_buffers* buffers, khaoz_map_tile_counts* counts);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_read_refusal([NativeTypeName("khaoz_map_token")] ulong detail, [NativeTypeName("uint64_t")] ulong record, [NativeTypeName("uint8_t *")] byte* dst, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* required);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_map_release_refusal([NativeTypeName("khaoz_map_token")] ulong detail);
}
