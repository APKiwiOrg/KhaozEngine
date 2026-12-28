using System;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.MapDoc.Interop;

/// <summary>A map that the native reader holds open. One caller at a time reloads it, any thread takes a lease.</summary>
internal sealed unsafe class MapReader : IDisposable
{
    readonly MapDocumentHandle _document;

    MapReader(ulong token) => _document = new MapDocumentHandle(token);

    internal static MapReader OpenFolder(string directory) =>
        Open(khaoz_map_source.KHAOZ_MAP_SOURCE_FOLDER, Encoding.UTF8.GetBytes(directory));

    internal static MapReader OpenFile(string path) =>
        Open(khaoz_map_source.KHAOZ_MAP_SOURCE_FILE, Encoding.UTF8.GetBytes(path));

    /// <summary>Opens a map in one file from its bytes, which are not kept.</summary>
    internal static MapReader OpenBytes(ReadOnlySpan<byte> document) =>
        Open(khaoz_map_source.KHAOZ_MAP_SOURCE_BYTES, document);

    internal MapReaderLease Lease() => _document.Use(token =>
    {
        khaoz_map_lease_info info;
        MapReaderRefusal.Check(khaoz_map_lease_current(token, &info));
        return new MapReaderLease(info);
    });

    /// <summary>Reads the file again. The same bytes keep the generation, and a refusal keeps it too.</summary>
    internal MapReaderLease Reload() => _document.Use(token =>
    {
        khaoz_map_lease_info info;
        khaoz_map_refusal refusal;
        int status = khaoz_map_reload(token, &info, &refusal);
        MapReaderRefusal.ThrowIfRefused(status, refusal);
        return new MapReaderLease(info);
    });

    public void Dispose() => _document.Dispose();

    static MapReader Open(khaoz_map_source source, ReadOnlySpan<byte> content)
    {
        ulong document;
        khaoz_map_refusal refusal;
        int status;
        fixed (byte* bytes = content)
        {
            var desc = new khaoz_map_open_desc
            {
                byte_size = (uint)sizeof(khaoz_map_open_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                content = new khaoz_map_text { bytes = bytes, count = (ulong)content.Length },
                source = (uint)source,
            };
            status = khaoz_map_open(&desc, &document, &refusal);
        }
        MapReaderRefusal.ThrowIfRefused(status, refusal);
        return new MapReader(document);
    }
}
