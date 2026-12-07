using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KhaozEngine.Native.Interop;

internal partial struct khaoz_worldstore_document_desc
{
    [NativeTypeName("uint32_t")]
    public uint byte_size;

    [NativeTypeName("uint32_t")]
    public uint abi_version;
}

internal partial struct khaoz_worldstore_lease_info
{
    [NativeTypeName("khaoz_worldstore_token")]
    public ulong lease;

    [NativeTypeName("uint64_t")]
    public ulong generation;
}

internal partial struct khaoz_worldstore_block_key
{
    [NativeTypeName("uint16_t")]
    public ushort area;

    [NativeTypeName("uint16_t")]
    public ushort kind;

    [NativeTypeName("int32_t")]
    public int x;

    [NativeTypeName("int32_t")]
    public int z;

    [NativeTypeName("uint32_t")]
    public uint index;
}

internal enum khaoz_worldstore_change_kind
{
    KHAOZ_WORLDSTORE_ADDED = 0,
    KHAOZ_WORLDSTORE_CHANGED = 1,
    KHAOZ_WORLDSTORE_REMOVED = 2,
}

internal enum khaoz_worldstore_change_cause
{
    KHAOZ_WORLDSTORE_EDIT = 0,
    KHAOZ_WORLDSTORE_RESIDENCY = 1,
}

internal partial struct khaoz_worldstore_change
{
    public khaoz_worldstore_block_key key;

    [NativeTypeName("uint64_t")]
    public ulong generation;

    [NativeTypeName("uint8_t")]
    public byte kind;

    [NativeTypeName("uint8_t")]
    public byte cause;

    [NativeTypeName("uint8_t[6]")]
    public _reserved_e__FixedBuffer reserved;

    [InlineArray(6)]
    public partial struct _reserved_e__FixedBuffer
    {
        public byte e0;
    }
}

internal partial struct khaoz_worldstore_change_counts
{
    [NativeTypeName("uint32_t")]
    public uint written;

    [NativeTypeName("uint32_t")]
    public uint required;
}

internal static unsafe partial class KhaozNative
{
    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_worldstore_create_document([NativeTypeName("const khaoz_worldstore_document_desc *")] khaoz_worldstore_document_desc* desc, [NativeTypeName("khaoz_worldstore_token *")] ulong* document);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_worldstore_destroy_document([NativeTypeName("khaoz_worldstore_token")] ulong document);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_worldstore_lease_current([NativeTypeName("khaoz_worldstore_token")] ulong document, khaoz_worldstore_lease_info* info);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_worldstore_release_lease([NativeTypeName("khaoz_worldstore_token")] ulong lease);

    [DllImport("khaoz_native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("khaoz_status")]
    public static extern int khaoz_worldstore_read_changes([NativeTypeName("khaoz_worldstore_token")] ulong from_lease, [NativeTypeName("khaoz_worldstore_token")] ulong to_lease, khaoz_worldstore_change* dst, [NativeTypeName("uint32_t")] uint cap, khaoz_worldstore_change_counts* counts);
}
