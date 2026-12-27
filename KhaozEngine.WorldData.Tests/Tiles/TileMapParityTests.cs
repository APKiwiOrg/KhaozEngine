using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares native flag maps with the shipping TileCollisionMap, and replays the flag map steps.</summary>
public sealed unsafe class TileMapParityTests
{
    private const int Size = TileRegion.Size, TileCount = TileRegion.TileCount;

    /// <summary>The keys of a map in enumeration order and its flags by key, plane, Z and X.</summary>
    internal sealed record MapRows(int PlaneCount, RegionCoord[] Keys, ushort[] Flags)
    {
        internal bool Stores(RegionCoord region) => Array.IndexOf(Keys, region) >= 0;

        internal ushort At(TileCoord tile)
        {
            int slot = Array.IndexOf(Keys, tile.Region);
            if (slot < 0 || tile.Plane < 0 || tile.Plane >= PlaneCount) return (ushort)TileCollisionFlags.Blocked;
            int x = tile.X - tile.Region.OriginX, z = tile.Z - tile.Region.OriginZ;
            return Flags[(slot * PlaneCount + tile.Plane) * TileCount + z * Size + x];
        }
    }

    [NativeFact]
    public void MapRejectsWorldAndReaderWriterSubstitution()
    {
        using var owner = TileVersionReads.Create(out ulong writer);
        using var otherOwner = TileVersionReads.Create(out ulong other);
        var document = new TileWorldDocument();
        using var worldOwner = TileVersionReads.Open(document);
        var world = TileNativeWorld.Of(document);
        var live = new TileCollisionMap(2);
        live.EnsureRegion(new(-1, 2));
        live.Or(-64, 128, 1, TileCollisionFlags.Blocked);
        var rows = Capture(live);
        var info = Send(writer, rows, [], default);
        var foreign = Send(other, rows, [], default);
        var version = world.Publish();
        using var held = TileVersionReads.Lease(writer, out var map);
        using var worldHeld = version.Hold();
        ulong tiles = worldHeld.ProductLease(out var tileContext);
        Assert.Equal(info.generation, foreign.generation);
        Assert.Equal(info.generation, version.Generation);
        Assert.Equal(0UL, tileContext.expected_binding);
        AssertRows(rows, Copy(map.lease, Context(info)));

        Assert.Equal(KHAOZ_TILES_WRONG_FAMILY, Denied(() => Copy(tiles, tileContext)));
        Assert.Equal(KHAOZ_TILES_WRONG_FAMILY, Denied(() => Copy(tiles, Context(info))));
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Denied(() => Copy(map.lease, Context(foreign))));
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Denied(() => Copy(map.lease, Context(info) with { expected_binding = 1 })));
        Assert.Equal(KHAOZ_TILES_WRONG_FAMILY, Denied(() => TileVersionReads.Check(map.lease,
            TileVersionReads.Request(Context(info), KHAOZ_TILES_RESIDENTS))));

        foreach (ulong reader in (ulong[])[map.lease, info.lineage])
        {
            Assert.Equal((int)KHAOZ_ERROR_WRONG_KIND, TrySend(reader, rows, [], info, out var published, out var refusal));
            Assert.Equal(default, published);
            Assert.Equal(default, refusal);
        }
        var expected = new khaoz_tiles_publication_info { lineage = version.Lineage, generation = version.Generation };
        Assert.Equal(KHAOZ_TILES_WRONG_FAMILY, Denied(() => Send(world.WriterForTests, rows, [], expected)));
        Assert.Equal(KHAOZ_TILES_WRONG_FAMILY, Denied(() => PrepareWorld(writer, document)));
        Assert.Equal(KHAOZ_TILES_WRONG_LINEAGE, Denied(() => Send(writer, rows, [], foreign)));

        live.Or(-1, 191, 0, TileCollisionFlags.Blocked);
        var edited = Capture(live);
        var current = Send(writer, edited, rows.Keys, info);
        Assert.Equal(info.lineage, current.lineage);
        Assert.Equal(info.generation + 1, current.generation);
        Assert.Equal(KHAOZ_TILES_STALE_BASE, Denied(() => Send(writer, rows, rows.Keys, info)));
        using var latest = TileVersionReads.Lease(writer, out var newer);
        AssertRows(edited, Copy(newer.lease, Context(current)));
        AssertRows(rows, Copy(map.lease, Context(info)));
        using var unchanged = TileVersionReads.Lease(world.WriterForTests, out var untouched);
        Assert.Equal(version.Generation, untouched.generation);

        static khaoz_tiles_admission_reason Denied(Action attempt) => Assert.Throws<TileAdmissionException>(attempt).Reason;
    }

    private static void PrepareWorld(ulong writer, TileWorldDocument document)
    {
        var handover = document.Collect(null, null, new TileRowWriter());
        var input = new TileHandoverInput(document, handover, null, null);
        khaoz_tiles_publication_info info;
        khaoz_worldstore_lease_info lease = default;
        khaoz_tiles_refusal refusal;
        bool invoked = false;
        try { TileNativeRefusal.ThrowIfFailed(input.Prepare(writer, &info, &lease, &refusal, ref invoked), refusal); }
        finally
        {
            if (invoked && lease.lease != 0) _ = khaoz_worldstore_release_lease(lease.lease);
            GC.KeepAlive(handover);
        }
    }

    [NativeFact]
    public void CopiesKeepTheLiveKeyOrderAndFlagsAfterLaterPatchesAndTeardown()
    {
        using var owner = TileVersionReads.Create(out ulong writer);
        var live = new TileCollisionMap(2);
        var held = new List<(TileStoreHandle Handle, ulong Lease, khaoz_tiles_read_context Context, MapRows Rows)>();
        khaoz_tiles_publication_info info = default;
        try
        {
            Publish();
            foreach (var region in (RegionCoord[])[new(2, 0), new(-1, 3), new(0, -2)]) live.EnsureRegion(region);
            live.Or(5, -126, 1, (TileCollisionFlags)0x8001);
            Publish();
            live.RemoveRegion(new(2, 0));
            live.RemoveRegion(new(-1, 3));
            foreach (var region in (RegionCoord[])[new(33554431, -33554432), new(-4, 1), new(1, 1)]) live.EnsureRegion(region);
            live.Or(int.MaxValue, int.MinValue, 0, (TileCollisionFlags)0xfffe);
            Publish();
            owner.Dispose();

            foreach (var version in held) AssertRows(version.Rows, Copy(version.Lease, version.Context));
            var last = held[^1];
            var copy = Copy(last.Lease, last.Context);
            Assert.Equal([new(-4, 1), new(33554431, -33554432), new(0, -2), new(1, 1)], copy.Keys);
            Assert.Equal(0xfffe, copy.Flags[1 * 2 * TileCount + 63]);
            Assert.Equal(0x8001, copy.Flags[2 * 2 * TileCount + TileCount + 2 * Size + 5]);
            Assert.Equal(2, copy.Flags.Count(bits => bits != 0));
            AssertShort(last.Lease, last.Context, keyRoom: 3, flagRoom: 4 * 2 * TileCount);
            AssertShort(last.Lease, last.Context, keyRoom: 4, flagRoom: 4 * 2 * TileCount - 1);
        }
        finally
        {
            foreach (var version in held) version.Handle.Dispose();
        }

        void Publish()
        {
            var rows = Capture(live);
            info = Send(writer, rows, held.Count == 0 ? [] : held[^1].Rows.Keys, info);
            held.Add((TileVersionReads.Lease(writer, out var lease), lease.lease, Context(info), rows));
        }
    }

    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation is not (MapOracle.FlagsAt or MapOracle.KeyOrder))
            throw new InvalidDataException($"Unknown Collision operation {operation}.");
        var map = new TileCollisionMap(payload.ReadInt32());
        TileCoord[] tiles = Many(payload, () => new TileCoord(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32()));

        List<TileRow> live = [], copied = [];
        PublishPatches(payload, map,
            () => AddRows(live, map.HasRegion, tile => (ushort)map.Get(tile.X, tile.Z, tile.Plane), map.Regions),
            (lease, context) =>
            {
                var copy = Copy(lease, context);
                AddRows(copied, copy.Stores, copy.At, copy.Keys);
            });
        TileOracleTests.AssertRows(command, [.. live]);
        return TileOracleTests.AssertRows(command, [.. copied]);

        void AddRows(List<TileRow> rows, Func<RegionCoord, bool> stores, Func<TileCoord, ushort> at, IReadOnlyCollection<RegionCoord> order)
        {
            foreach (TileCoord tile in tiles)
            {
                rows.Add(new(1, TileFieldType.Bool, stores(tile.Region) ? 1u : 0u));
                rows.Add(new(2, TileFieldType.U16, at(tile)));
            }
            if (operation != MapOracle.KeyOrder) return;
            rows.Add(new(3, TileFieldType.U32, (uint)order.Count));
            foreach (RegionCoord region in order)
            {
                rows.Add(new(4, TileFieldType.I32, (uint)region.Rx));
                rows.Add(new(5, TileFieldType.I32, (uint)region.Rz));
            }
        }
    }

    /// <summary>Applies and publishes every patch, then reads each version, so an earlier one has to survive the later ones.</summary>
    internal static void PublishPatches(BinaryReader payload, TileCollisionMap map, Action patched, Action<ulong, khaoz_tiles_read_context> read)
    {
        using var owner = TileVersionReads.Create(out ulong writer);
        var held = new List<TileStoreHandle>();
        try
        {
            RegionCoord[] keys = [];
            khaoz_tiles_publication_info info = default;
            while (payload.BaseStream.Position < payload.BaseStream.Length)
            {
                Apply(payload, map);
                patched();
                info = Send(writer, Capture(map), keys, info);
                keys = [.. map.Regions];
                held.Add(TileVersionReads.Lease(writer, out _));
            }
            foreach (var version in held)
                version.Borrow(token =>
                {
                    read(token, Context(info));
                    return true;
                });
        }
        finally
        {
            foreach (var version in held) version.Dispose();
        }
    }

    internal static MapRows Capture(TileCollisionMap map)
    {
        RegionCoord[] keys = [.. map.Regions];
        var flags = new ushort[keys.Length * map.PlaneCount * TileCount];
        int at = 0;
        foreach (var region in keys)
            for (int plane = 0; plane < map.PlaneCount; plane++)
                for (int z = 0; z < Size; z++)
                    for (int x = 0; x < Size; x++)
                        flags[at++] = (ushort)map.Get(region.OriginX + x, region.OriginZ + z, plane);
        return new(map.PlaneCount, keys, flags);
    }

    internal static khaoz_tiles_read_context Context(khaoz_tiles_publication_info info) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_read_context), abi_version = KHAOZ_NATIVE_ABI_VERSION,
        expected_lineage = info.lineage, expected_binding = info.binding,
    };

    internal static khaoz_tiles_publication_info Send(ulong writer, MapRows rows, RegionCoord[] held, khaoz_tiles_publication_info previous)
    {
        int status = TrySend(writer, rows, held, previous, out var info, out var refusal);
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        return info;
    }

    /// <summary>Writes every region of the rows and removes the held ones that they no longer list.</summary>
    private static int TrySend(ulong writer, MapRows rows, RegionCoord[] held, khaoz_tiles_publication_info previous,
        out khaoz_tiles_publication_info info, out khaoz_tiles_refusal refusal)
    {
        RegionCoord[] removed = [.. held.Except(rows.Keys)];
        khaoz_tiles_region_coord[] order = [.. rows.Keys.Select(Key)];
        var changes = new khaoz_tiles_map_region[removed.Length + order.Length];
        int count = rows.PlaneCount * TileCount;
        fixed (ushort* flags = rows.Flags)
        fixed (khaoz_tiles_region_coord* keys = order)
        fixed (khaoz_tiles_map_region* regions = changes)
        {
            for (int i = 0; i < removed.Length; i++)
                changes[i] = new() { key = Key(removed[i]), action = (byte)KHAOZ_TILES_REMOVE };
            for (int i = 0; i < order.Length; i++)
                changes[removed.Length + i] = new()
                {
                    key = order[i], action = (byte)KHAOZ_TILES_UPSERT, flags = flags + i * count, flag_count = (uint)count,
                };
            var patch = new khaoz_tiles_map_patch
            {
                byte_size = (uint)sizeof(khaoz_tiles_map_patch), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                lineage = previous.lineage, expected_base = previous.generation, plane_count = rows.PlaneCount,
                regions = regions, region_count = (uint)changes.Length, order = keys, order_count = (uint)order.Length,
            };
            fixed (khaoz_tiles_publication_info* published = &info)
            fixed (khaoz_tiles_refusal* denial = &refusal)
                return khaoz_tiles_patch_collision_map(writer, &patch, published, denial);
        }
    }

    internal static MapRows Copy(ulong lease, khaoz_tiles_read_context context)
    {
        khaoz_tiles_map_buffers buffers = default;
        khaoz_tiles_map_counts counts;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_map(lease, &context, &buffers, &counts, &refusal);
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var keys = new khaoz_tiles_region_coord[counts.keys_required];
        var flags = new ushort[counts.flags_required];
        TileNativeRefusal.ThrowIfFailed(Fill(lease, context, keys, flags, out counts, out refusal), refusal);
        Assert.Equal(keys.Length, (int)counts.keys_written);
        Assert.Equal(flags.Length, (int)counts.flags_written);
        return new(counts.plane_count, [.. keys.Select(key => new RegionCoord(key.rx, key.rz))], flags);
    }

    private static int Fill(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_region_coord[] keys, ushort[] flags,
        out khaoz_tiles_map_counts counts, out khaoz_tiles_refusal refusal)
    {
        fixed (khaoz_tiles_region_coord* keyRows = keys)
        fixed (ushort* flagRows = flags)
        fixed (khaoz_tiles_map_counts* sizes = &counts)
        fixed (khaoz_tiles_refusal* denial = &refusal)
        {
            var buffers = new khaoz_tiles_map_buffers
            {
                keys = keyRows, key_capacity = (uint)keys.Length, flags = flagRows, flag_capacity = (uint)flags.Length,
            };
            return khaoz_tiles_read_map(lease, &context, &buffers, sizes, denial);
        }
    }

    private static void AssertShort(ulong lease, khaoz_tiles_read_context context, int keyRoom, int flagRoom)
    {
        RegionCoord canary = new(-7777, -7777);
        var keys = new khaoz_tiles_region_coord[keyRoom];
        var flags = new ushort[flagRoom];
        Array.Fill(keys, Key(canary));
        Array.Fill(flags, (ushort)0xa5a5);
        Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, Fill(lease, context, keys, flags, out var counts, out var refusal));
        Assert.Equal((2, 0u, 4u, 0u, 4u * 2 * TileCount),
            (counts.plane_count, counts.keys_written, counts.keys_required, counts.flags_written, counts.flags_required));
        Assert.Equal(default, refusal);
        Assert.Equal(Key(canary), Assert.Single(keys.Distinct()));
        Assert.Equal(0xa5a5, Assert.Single(flags.Distinct()));
    }

    private static khaoz_tiles_region_coord Key(RegionCoord region) => new() { rx = region.Rx, rz = region.Rz };

    internal static void AssertRows(MapRows expected, MapRows actual)
    {
        Assert.Equal(expected.PlaneCount, actual.PlaneCount);
        Assert.Equal(expected.Keys, actual.Keys);
        Assert.Equal(expected.Flags, actual.Flags);
    }

    internal static void Apply(BinaryReader payload, TileCollisionMap map)
    {
        foreach (RegionCoord removed in Many(payload, Region)) map.RemoveRegion(removed);
        for (uint left = payload.ReadUInt32(); left != 0; left--)
        {
            RegionCoord region = Region();
            // Clear needs a far edge, which the region at the signed limit does not have.
            if (map.HasRegion(region))
                for (int plane = 0; plane < map.PlaneCount; plane++) map.Clear(region.Rect, plane);
            else
                map.EnsureRegion(region);
            foreach ((int index, TileCollisionFlags flags) in Many(payload, () => (payload.ReadInt32(), (TileCollisionFlags)payload.ReadUInt32())))
            {
                int tile = index % TileRegion.TileCount;
                map.Or(region.OriginX + tile % TileRegion.Size, region.OriginZ + tile / TileRegion.Size,
                    index / TileRegion.TileCount, flags);
            }
        }
        // A native writer sends the enumeration order of the live map, so the listed order has to be exactly that.
        Assert.Equal(Many(payload, Region), map.Regions);

        RegionCoord Region() => new(payload.ReadInt32(), payload.ReadInt32());
    }

    internal static T[] Many<T>(BinaryReader payload, Func<T> read)
    {
        var values = new T[payload.ReadUInt32()];
        for (int i = 0; i < values.Length; i++) values[i] = read();
        return values;
    }
}
