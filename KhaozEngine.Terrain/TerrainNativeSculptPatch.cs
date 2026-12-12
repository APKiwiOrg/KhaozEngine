using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal static unsafe class TerrainNativeSculptPatch
{
    internal static void Publish(ulong token, TerrainSculpt? previous, TerrainSculpt? next)
    {
        if (ReferenceEquals(previous, next))
            return;

        var removals = new List<khaoz_terrain_tile_coord>();
        if (previous is not null)
        {
            foreach (long key in previous.Tiles.Keys)
                if (next is null || !next.Tiles.ContainsKey(key))
                    removals.Add(new() { tile_x = TileX(key), tile_z = TileZ(key) });
        }

        var upserts = new List<khaoz_terrain_sculpt_tile>();
        if (next is not null)
        {
            foreach (var (key, deltas) in next.Tiles)
            {
                if (previous is not null && previous.Tiles.TryGetValue(key, out float[]? prior) && ReferenceEquals(prior, deltas))
                    continue;

                ArgumentNullException.ThrowIfNull(deltas);
                var tile = new khaoz_terrain_sculpt_tile { tile_x = TileX(key), tile_z = TileZ(key) };
                deltas.AsSpan().CopyTo(tile.deltas);
                upserts.Add(tile);
            }
        }

        if (upserts.Count == 0 && removals.Count == 0 && previous?.CellSize == next?.CellSize)
            return;

        fixed (khaoz_terrain_tile_coord* removePointer = CollectionsMarshal.AsSpan(removals))
        fixed (khaoz_terrain_sculpt_tile* upsertPointer = CollectionsMarshal.AsSpan(upserts))
        {
            var desc = new khaoz_terrain_sculpt_patch_desc
            {
                byte_size = (uint)sizeof(khaoz_terrain_sculpt_patch_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                cell_size = next?.CellSize ?? 1f,
                removals = removePointer,
                removal_count = (uint)removals.Count,
                upserts = upsertPointer,
                upsert_count = (uint)upserts.Count,
            };
            TerrainNativeView.Check(khaoz_terrain_patch_sculpt(token, &desc));
        }
    }

    private static int TileX(long key) => (int)(key >> 32);

    private static int TileZ(long key) => unchecked((int)key);
}
