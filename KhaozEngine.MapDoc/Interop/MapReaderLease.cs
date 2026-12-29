using System;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.MapDoc.Interop;

/// <summary>One generation of a map that the native reader holds. It answers the same until it is disposed.</summary>
internal sealed unsafe class MapReaderLease : IDisposable
{
    readonly MapLeaseHandle _lease = new(0);

    internal ulong Generation { get; private set; }

    internal void Receive(khaoz_map_lease_info info)
    {
        _lease.Receive(info.lease);
        Generation = info.generation;
    }

    internal khaoz_map_facts Facts() => _lease.Use(token =>
    {
        khaoz_map_facts facts;
        MapReaderRefusal.Check(khaoz_map_read_facts(token, &facts));
        return facts;
    });

    /// <summary>The tiles that the root names, in the order of Z and then X.</summary>
    internal MapTileEntry[] Tiles() => _lease.Use(token =>
    {
        var buffers = new khaoz_map_tile_buffers
        {
            byte_size = (uint)sizeof(khaoz_map_tile_buffers),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        khaoz_map_tile_counts counts;
        int status = khaoz_map_read_tiles(token, &buffers, &counts);
        if (status == (int)KHAOZ_OK) return [];
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) MapReaderRefusal.Check(status);
        var rows = new khaoz_map_tile_row[counts.rows];
        var text = new byte[counts.text];
        fixed (khaoz_map_tile_row* first = rows)
        fixed (byte* bytes = text)
        {
            buffers.rows = first;
            buffers.text = bytes;
            buffers.row_capacity = counts.rows;
            buffers.text_capacity = counts.text;
            MapReaderRefusal.Check(khaoz_map_read_tiles(token, &buffers, &counts));
        }
        return Array.ConvertAll(rows, row => new MapTileEntry(new MapTileCoord(row.x, row.z),
            Encoding.UTF8.GetString(text, checked((int)row.hash_offset), checked((int)row.hash_bytes)), Loaded: false));
    });

    /// <summary>A digest that needs no more than the map, or null for a root that has none.</summary>
    internal string? Digest(khaoz_map_digest_kind kind) => Digest(kind, "", null);

    /// <summary>The identity of the whole authored content. It reads every file of the map.</summary>
    internal string? Identity(string closure, MapResolveOptions options) =>
        Digest(khaoz_map_digest_kind.KHAOZ_MAP_DIGEST_IDENTITY, closure, options);

    public void Dispose() => _lease.Dispose();

    string? Digest(khaoz_map_digest_kind kind, string closure, MapResolveOptions? options)
    {
        byte[] closureBytes = Encoding.UTF8.GetBytes(closure);
        // An array of one byte keeps an empty text apart from an absent one.
        byte[]? builder = Terminated(options?.BuilderId), hash = Terminated(options?.OptionsHash);
        return _lease.Use(token =>
        {
            khaoz_map_digest_result result;
            khaoz_map_refusal refusal;
            int status;
            fixed (byte* closureText = closureBytes, builderText = builder, hashText = hash)
            {
                var desc = new khaoz_map_digest_desc
                {
                    byte_size = (uint)sizeof(khaoz_map_digest_desc),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    kind = (uint)kind,
                    resolver_version = options?.ResolverVersion ?? 0,
                    closure = new khaoz_map_text { bytes = closureText, count = (ulong)closureBytes.Length },
                    builder_id = View(builderText, builder),
                    options_hash = View(hashText, hash),
                    builder_version = options?.BuilderVersion ?? 0,
                };
                status = khaoz_map_read_digest(token, &desc, &result, &refusal);
            }
            MapReaderRefusal.ThrowIfRefused(status, refusal);
            return result.present == 0 ? null : Convert.ToHexStringLower(result.digest.bytes);
        });
    }

    static byte[]? Terminated(string? text) => text is null ? null : Encoding.UTF8.GetBytes(text + "\0");

    static khaoz_map_text View(byte* bytes, byte[]? terminated) =>
        new() { bytes = bytes, count = terminated is null ? 0 : (ulong)terminated.Length - 1 };
}
