using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.TileWorld;

internal readonly record struct TileHashGeometry(float TileSize, int PlaneCount, float PlaneHeight);

internal static unsafe class TileIdentityDigest
{
    internal static string Bytes(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* source = bytes)
        {
            var input = new khaoz_tiles_byte_view
            {
                byte_size = (uint)sizeof(khaoz_tiles_byte_view), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                bytes = source, count = (uint)bytes.Length,
            };
            khaoz_tiles_digest256 digest;
            int status = khaoz_tiles_hash_bytes(&input, &digest);
            TileNativeRefusal.ThrowIfFailed(status, default);
            return Convert.ToHexStringLower(digest.bytes);
        }
    }

    internal static string Read(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_identity_kind kind,
        TileManifestRows? header, ReadOnlySpan<bool> loaded)
    {
        if (header is null || kind == KHAOZ_TILES_IDENTITY_CATALOGS)
            return Hash(lease, context, kind, default, default);
        var regions = header.Manifest.Regions;
        if (!loaded.IsEmpty && loaded.Length != regions.Count) throw new InvalidDataException();
        var rows = new List<(RegionCoord, string)>(regions.Count);
        for (int i = 0; i < regions.Count; i++)
        {
            if (!loaded.IsEmpty && loaded[i]) continue;
            var row = regions[i];
            rows.Add((new(row.Rx, row.Rz), row.Hash));
        }
        return Hash(lease, context, kind, default, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(rows));
    }

    internal static string Live(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_identity_kind kind,
        IEnumerable<(RegionCoord Coord, string Hash)> regions) => Hash(lease, context, kind, default, regions.ToArray());

    internal static string Manifest(TileHashGeometry geometry, IEnumerable<(RegionCoord Coord, string Hash)> regions,
        ulong lease = 0, khaoz_tiles_read_context context = default) => Hash(lease, context, default, geometry, regions.ToArray());

    private static string Hash(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_identity_kind kind,
        TileHashGeometry? manifest, ReadOnlySpan<(RegionCoord Coord, string Hash)> regions)
    {
        int length = 0;
        foreach (var row in regions) length = checked(length + (row.Hash?.Length ?? 0));
        khaoz_tiles_hash_case[] cases = regions.IsEmpty ? [] : new khaoz_tiles_hash_case[regions.Length];
        char[] text = length == 0 ? [] : new char[checked(length * 2)];
        fixed (char* chars = text)
        fixed (khaoz_tiles_hash_case* pairs = cases)
        {
            int offset = 0;
            for (int i = 0; i < regions.Length; i++)
            {
                var row = regions[i];
                ref var pair = ref cases[i];
                pair.key = new() { rx = row.Coord.Rx, rz = row.Coord.Rz };
                if (row.Hash is not { } raw) continue;
                string lower = raw.ToLowerInvariant();
                if (lower.Length != raw.Length) throw new InvalidDataException();
                pair.present = 1;
                pair.count = (uint)raw.Length;
                pair.raw = (ushort*)(chars + offset);
                pair.lower = (ushort*)(chars + length + offset);
                raw.CopyTo(text.AsSpan(offset, raw.Length));
                lower.CopyTo(text.AsSpan(length + offset, raw.Length));
                offset += raw.Length;
            }
            khaoz_tiles_digest256 digest;
            khaoz_tiles_refusal error;
            int status = manifest is { } geometry
                ? khaoz_tiles_hash_manifest_regions(lease, lease == 0 ? null : &context,
                    geometry.TileSize, geometry.PlaneCount, geometry.PlaneHeight, pairs, (uint)cases.Length, &digest, &error)
                : khaoz_tiles_read_identity(lease, &context, (uint)kind, pairs, (uint)cases.Length, &digest, &error);
            TileNativeRefusal.ThrowIfFailed(status, error);
            return Convert.ToHexStringLower(digest.bytes);
        }
    }
}
