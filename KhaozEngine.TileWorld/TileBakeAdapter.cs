using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_collision_mode;

namespace KhaozEngine.TileWorld;

/// <summary>One native bake result, copied but not checked yet.</summary>
internal readonly record struct TileBakedRows(int PlaneCount, khaoz_tiles_collision_region[] Regions, ushort[] Flags,
    khaoz_tiles_collision_operation[] Operations);

/// <summary>A region with all of its new flags, or with null when it is removed.</summary>
internal readonly record struct TileCollisionChange(RegionCoord Region, ushort[][]? Planes);

/// <summary>The checked changes from one revision of a map to a bake result, in order and with every array they store.</summary>
internal sealed record TileCollisionBatch(TileCollisionChange[] Changes, int PeakCount, ulong Revision)
{
    /// <summary>Checks a complete result against the map. The map keeps its regions and flags either way.</summary>
    internal static TileCollisionBatch Prepare(TileCollisionMap map, in TileBakedRows baked, ulong revision)
    {
        long stride = (long)map.PlaneCount * TileRegion.TileCount;
        Require(baked.PlaneCount == map.PlaneCount && baked.Flags.Length == baked.Regions.Length * stride);

        // The native order starts from the published keys alone, so this dictionary must not have the free slots of the map.
        var order = new Dictionary<RegionCoord, ushort[][]?>();
        foreach (var region in map.Regions) order.Add(region, null);
        int peak = order.Count;
        var changes = new List<TileCollisionChange>(baked.Operations.Length);
        foreach (var operation in baked.Operations)
        {
            RegionCoord region = new(operation.key.rx, operation.key.rz);
            var planes = operation.action == (byte)KHAOZ_TILES_UPSERT ? map.NewStorage() : null;
            Require(planes is not null ? order.TryAdd(region, planes)
                : operation.action == (byte)KHAOZ_TILES_REMOVE && order.Remove(region));
            changes.Add(new(region, planes));
            peak = Math.Max(peak, order.Count);
        }

        Require(order.Count == baked.Regions.Length);
        int slot = 0;
        foreach (var (region, added) in order)
        {
            var row = baked.Regions[slot];
            long offset = slot++ * stride;
            Require(row.key.rx == region.Rx && row.key.rz == region.Rz && row.flag_offset == offset && row.flag_count == stride);
            var flags = baked.Flags.AsSpan((int)offset, (int)stride);
            if (added is null && Holds(map.Planes(region)!, flags)) continue;
            var planes = added ?? map.NewStorage();
            for (int plane = 0; plane < planes.Length; plane++) PlaneOf(flags, plane).CopyTo(planes[plane]);
            if (added is null) changes.Add(new(region, planes));
        }
        return new([.. changes], peak, revision);
    }

    private static bool Holds(ushort[][] planes, ReadOnlySpan<ushort> flags)
    {
        for (int plane = 0; plane < planes.Length; plane++)
            if (!PlaneOf(flags, plane).SequenceEqual(planes[plane])) return false;
        return true;
    }

    private static ReadOnlySpan<ushort> PlaneOf(ReadOnlySpan<ushort> flags, int plane) =>
        flags.Slice(plane * TileRegion.TileCount, TileRegion.TileCount);

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid native collision result.");
    }
}

/// <summary>Bakes collision natively into managed maps. <see cref="NotSupportedException"/> means that only the managed bake takes the input.</summary>
internal static unsafe class TileBakeAdapter
{
    /// <summary>The native answer to <see cref="TileCollisionBaker.Bake(TileWorldDocument, TileWorldCatalogs)"/> for a world with this many planes.</summary>
    internal static TileCollisionMap Bake(in TileVersionHold world, int planes)
    {
        ulong lease = world.ProductLease(out var context);
        var baked = Run(lease, context, Request(KHAOZ_TILES_COLLISION_FULL));
        if (baked.PlaneCount != planes) throw new ArgumentException("The world has another plane count.", nameof(planes));
        var map = new TileCollisionMap(planes);
        map.Install(TileCollisionBatch.Prepare(map, baked, revision: 0));
        return map;
    }

    /// <summary>The native answer to <see cref="TileCollisionBaker.Rebake"/>, except that a failure leaves the map as it was.</summary>
    internal static void Rebake(in TileVersionHold world, TileCollisionMap map, TileRect dirty, int plane)
    {
        if (Prepare(world, map, dirty, plane) is { } batch) map.Install(batch);
    }

    /// <summary>Everything of a rebake before its first change to the map. Null for an empty rectangle, on any plane.</summary>
    internal static TileCollisionBatch? Prepare(in TileVersionHold world, TileCollisionMap map, TileRect dirty, int plane)
    {
        ulong lease = world.ProductLease(out var context);
        if (dirty.IsEmpty) return null;
        using var prior = TileMapMirror.Read(map);
        var request = Request(KHAOZ_TILES_COLLISION_INCREMENTAL);
        request.prior_map = prior.Borrow(out request.prior_context);
        request.dirty = new() { x = dirty.X, z = dirty.Z, width = dirty.Width, height = dirty.Height };
        request.plane = plane;
        return TileCollisionBatch.Prepare(map, Run(lease, context, request), prior.Revision);
    }

    private static khaoz_tiles_collision_request Request(khaoz_tiles_collision_mode mode) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_collision_request), abi_version = KHAOZ_NATIVE_ABI_VERSION, mode = (byte)mode,
    };

    private static TileBakedRows Run(ulong lease, khaoz_tiles_read_context context, khaoz_tiles_collision_request request)
    {
        ulong token;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_bake_collision(lease, &context, &request, &token, &outcome, &refusal);
        if (status == (int)KHAOZ_ERROR_UNSUPPORTED)
            throw new NotSupportedException("The native bake does not take this world and map.");
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
        using var result = TileStoreHandle.AdoptCollision(token);
        return result.Borrow(Copy);
    }

    private static TileBakedRows Copy(ulong result)
    {
        khaoz_tiles_collision_buffers buffers = default;
        khaoz_tiles_collision_counts counts;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_read_collision(result, &buffers, &counts, &refusal);
        // A result without regions and operations has nothing to size, so its first call already succeeds.
        if (status != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) TileNativeRefusal.ThrowIfFailed(status, refusal);
        var regions = new khaoz_tiles_collision_region[counts.regions_required];
        var flags = new ushort[counts.flags_required];
        var operations = new khaoz_tiles_collision_operation[counts.operations_required];
        fixed (khaoz_tiles_collision_region* regionRows = regions)
        fixed (ushort* flagRows = flags)
        fixed (khaoz_tiles_collision_operation* operationRows = operations)
        {
            buffers = new()
            {
                regions = regionRows, region_capacity = (uint)regions.Length, flags = flagRows, flag_capacity = (uint)flags.Length,
                operations = operationRows, operation_capacity = (uint)operations.Length,
            };
            status = khaoz_tiles_read_collision(result, &buffers, &counts, &refusal);
            TileNativeRefusal.ThrowIfFailed(status, refusal);
        }
        if (counts.regions_written != regions.Length || counts.flags_written != flags.Length ||
            counts.operations_written != operations.Length)
            throw new InvalidDataException();
        return new(counts.plane_count, regions, flags, operations);
    }
}
