using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileIdentityDigest
{
    internal static string Read(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_identity_kind kind,
        TileManifestRows? header, ReadOnlySpan<bool> loaded)
    {
        int count = 0, length = 0;
        if (kind != KHAOZ_TILES_IDENTITY_CATALOGS && header is not null)
        {
            var regions = header.Manifest.Regions;
            if (!loaded.IsEmpty && loaded.Length != regions.Count) throw new InvalidDataException();
            for (int i = 0; i < regions.Count; i++)
            {
                if (!loaded.IsEmpty && loaded[i]) continue;
                count++;
                length = checked(length + (regions[i].Hash?.Length ?? 0));
            }
        }
        var cases = new khaoz_tiles_hash_case[count];
        var text = new char[checked(length * 2)];
        fixed (char* chars = text)
        fixed (khaoz_tiles_hash_case* pairs = cases)
        {
            if (count != 0)
            {
                var regions = header!.Manifest.Regions;
                int offset = 0, index = 0;
                for (int i = 0; i < regions.Count; i++)
                {
                    if (!loaded.IsEmpty && loaded[i]) continue;
                    var row = regions[i];
                    ref var pair = ref cases[index++];
                    pair.key = new() { rx = row.Rx, rz = row.Rz };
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
            }
            khaoz_tiles_digest256 digest;
            khaoz_tiles_refusal error;
            int status = khaoz_tiles_read_identity(lease, &context, (uint)kind, pairs, (uint)count, &digest, &error);
            TileNativeRefusal.ThrowIfFailed(status, error);
            return Convert.ToHexStringLower(digest.bytes);
        }
    }
}
