using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;
using static KhaozEngine.Native.Interop.khaoz_tiles_collision_mode;

namespace KhaozEngine.TileWorld;

/// <summary>One native bake result, copied but not checked yet.</summary>
internal readonly record struct TileBakedRows(int PlaneCount, khaoz_tiles_collision_region[] Regions, ushort[] Flags,
    khaoz_tiles_collision_operation[] Operations);

/// <summary>A region with all of its new flags, or with null when it is removed.</summary>
internal readonly record struct TileCollisionChange(RegionCoord Region, TileNativeBlock? Flags);

/// <summary>The checked changes from one revision of a map to a bake result, in order and with every array they store.</summary>
internal sealed record TileCollisionBatch(TileCollisionChange[] Changes, int PeakCount, ulong Revision)
{
    /// <summary>Checks a complete result against the map. The map keeps its regions and flags either way.</summary>
    internal static TileCollisionBatch Prepare(TileCollisionMap map, in TileBakedRows baked, ulong revision)
    {
        long stride = (long)map.PlaneCount * TileRegion.TileCount;
        Require(baked.PlaneCount == map.PlaneCount && baked.Flags.Length == baked.Regions.Length * stride);

        // The native order starts from the published keys alone, so this dictionary must not have the free slots of the map.
        var order = new Dictionary<RegionCoord, TileNativeBlock?>();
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
            using var existing = new TileCollisionFlagsView(map.Block(region));
            if (added is null && flags.SequenceEqual(existing.Values)) continue;
            var block = added ?? map.NewStorage();
            using var target = new TileCollisionFlagsView(block);
            flags.CopyTo(target.Values);
            if (added is null) changes.Add(new(region, block));
        }
        return new([.. changes], peak, revision);
    }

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
        => Bake(world, planes, default);

    /// <summary>Captures a game's ground rule before handing the authored world and the masks to the native bake.</summary>
    internal static TileCollisionMap Bake(TileWorldDocument document, TileWorldCatalogs catalogs,
        Func<int, int, int, bool> groundBlocked)
    {
        const int side = TileRegion.Size;
        int planes = document.PlaneCount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(planes, "planeCount");
        var masks = new ulong[checked(document.Regions.Count * planes * side)];
        int row = 0;
        foreach (TileRegion region in document.Regions.Values)
        {
            TileRect rect = region.Coord.Rect;
            for (int plane = 0; plane < planes; plane++)
                for (int z = rect.Z; z < rect.Z1; z++)
                {
                    ulong bits = 0;
                    for (int x = rect.X; x < rect.X1; x++)
                        if (groundBlocked(x, z, plane)) bits |= 1UL << (x - rect.X);
                    masks[row++] = bits;
                }
        }
        using var world = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        return Bake(world, planes, masks);
    }

    private static TileCollisionMap Bake(in TileVersionHold world, int planes, ReadOnlySpan<ulong> masks)
    {
        ulong lease = world.ProductLease(out var context);
        Span<khaoz_tiles_map_baked_region> rows = stackalloc khaoz_tiles_map_baked_region[64];
        if (!BakeBlocks(lease, context, masks, rows, out var counts))
        {
            rows = new khaoz_tiles_map_baked_region[counts.regions];
            if (!BakeBlocks(lease, context, masks, rows, out counts))
                throw new InvalidDataException("The immutable bake changed its region count.");
        }
        rows = rows[..checked((int)counts.regions)];
        TileCollisionChange[]? changes = null;
        try
        {
            if (counts.plane_count != planes)
                throw new ArgumentException("The world has another plane count.", nameof(planes));
            var map = new TileCollisionMap(planes);
            changes = new TileCollisionChange[rows.Length];
            int slots = checked(planes * TileRegion.TileCount);
            for (int i = 0; i < rows.Length; i++)
            {
                ref var row = ref rows[i];
                ref var block = ref row.flags;
                if (block.kind != (uint)TileBlockKind.Shorts || block.slots != slots || block.text_units != 0)
                    throw new InvalidDataException("Invalid native collision block.");
                ulong token = block.block;
                block.block = 0;
                var flags = TileNativeBlock.Adopt(token, (nint)block.address, TileBlockKind.Shorts, slots, 0);
                changes[i] = new(new(row.key.rx, row.key.rz), flags);
            }
            map.Install(new(changes, changes.Length, 0));
            return map;
        }
        catch
        {
            if (changes is not null)
                foreach (var change in changes) change.Flags?.ReleaseUnpublishedShare();
            throw;
        }
        finally
        {
            foreach (ref var row in rows) TileNativeBlock.ReleaseToken(row.flags.block);
        }
    }

    private static bool BakeBlocks(ulong lease, khaoz_tiles_read_context context, ReadOnlySpan<ulong> masks,
        Span<khaoz_tiles_map_baked_region> rows, out khaoz_tiles_map_bake_counts counts)
    {
        khaoz_tiles_map_bake_counts written;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status;
        fixed (ulong* ground = masks)
        fixed (khaoz_tiles_map_baked_region* output = rows)
            status = khaoz_tiles_map_bake(lease, &context, ground, (uint)masks.Length, output, (uint)rows.Length,
                &written, &outcome, &refusal);
        counts = written;
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return false;
        ThrowIfFailed(status, outcome, refusal);
        return true;
    }

    /// <summary>The native answer to <see cref="TileCollisionBaker.Rebake"/>, except that a failure leaves the map as it was.</summary>
    internal static void Rebake(in TileVersionHold world, TileCollisionMap map, TileRect dirty, int plane)
    {
        Span<(TileRect, int)> areas = stackalloc (TileRect, int)[1] { (dirty, plane) };
        using var edit = Stage(world, map, areas);
        edit?.Exchange();
    }

    /// <summary>Prepares the rebake of these areas from the document as it stands, inside a running step too.</summary>
    internal static Edit? Stage(TileWorldDocument document, TileWorldCatalogs catalogs, TileCollisionMap map,
        ReadOnlySpan<(TileRect Rect, int Plane)> areas)
    {
        bool any = false;
        foreach (var (rect, _) in areas) any |= !rect.IsEmpty;
        if (!any) return null;
        if (map.PlaneCount != document.PlaneCount)
            throw new TileWorldException(TileWorldRefusal.CollisionPlaneCountMismatch,
                $"The collision map has {map.PlaneCount} planes, the document has {document.PlaneCount}")
            { ActualPlaneCount = map.PlaneCount, ExpectedPlaneCount = document.PlaneCount };
        using var world = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        return Stage(world, map, areas);
    }

    /// <summary>Prepares an editable collision delta without changing flags or region membership.</summary>
    internal static Edit? Stage(in TileVersionHold world, TileCollisionMap map, ReadOnlySpan<(TileRect Rect, int Plane)> areas)
    {
        ulong lease = world.ProductLease(out var context);
        Span<khaoz_tiles_map_rebake_area> rows = areas.Length <= 32
            ? stackalloc khaoz_tiles_map_rebake_area[areas.Length]
            : new khaoz_tiles_map_rebake_area[areas.Length];
        int written = 0;
        foreach (var (rect, plane) in areas)
            if (!rect.IsEmpty)
                rows[written++] = new()
                {
                    rect = new() { x = rect.X, z = rect.Z, width = rect.Width, height = rect.Height },
                    plane = plane,
                };
        if (written == 0) return null;

        var live = map.Live;
        khaoz_tiles_map_bake_edit reply;
        khaoz_tiles_product_outcome outcome;
        khaoz_tiles_refusal refusal;
        int status;
        fixed (khaoz_tiles_map_rebake_area* source = rows)
            status = khaoz_tiles_map_rebake(lease, &context, live.Token, source,
                (uint)written, &reply, &outcome, &refusal);
        GC.KeepAlive(live);
        ThrowIfFailed(status, outcome, refusal);
        return reply.token == 0 ? null : AdoptEdit(map, reply);
    }

    private static Edit AdoptEdit(TileCollisionMap map, khaoz_tiles_map_bake_edit reply)
    {
        TileCollisionChange[]? forward = null;
        int consumed = 0;
        Edit? edit = null;
        try
        {
            var rows = new ReadOnlySpan<khaoz_tiles_map_baked_region>(reply.regions, checked((int)reply.region_count));
            forward = rows.IsEmpty ? [] : new TileCollisionChange[rows.Length];
            TileCollisionChange[] reverse = rows.IsEmpty ? [] : new TileCollisionChange[rows.Length];
            int count = map.Regions.Count, peak = count;
            int slots = checked(map.PlaneCount * TileRegion.TileCount);
            for (int i = 0; i < rows.Length; i++)
            {
                ref readonly var row = ref rows[i];
                var region = new RegionCoord(row.key.rx, row.key.rz);
                var previous = map.Block(region);
                reverse[rows.Length - i - 1] = new(region, previous);
                if (row.flags.block == 0)
                {
                    if (previous is null) throw new InvalidDataException("A native rebake removed a missing region.");
                    forward[i] = new(region, null);
                    count--;
                }
                else
                {
                    if (previous is not null || row.flags.kind != (uint)TileBlockKind.Shorts ||
                        row.flags.slots != slots || row.flags.text_units != 0)
                        throw new InvalidDataException("Invalid native rebake region.");
                    consumed = i + 1;
                    var block = TileNativeBlock.Adopt(row.flags.block, (nint)row.flags.address, TileBlockKind.Shorts, slots, 0);
                    forward[i] = new(region, block);
                    peak = Math.Max(peak, checked(++count));
                }
            }
            var keys = new ReadOnlySpan<khaoz_tiles_region_coord>(reply.changed, checked((int)reply.changed_count));
            var marks = new RegionCoord[keys.Length];
            for (int i = 0; i < marks.Length; i++) marks[i] = new(keys[i].rx, keys[i].rz);
            edit = new Edit(map, forward, reverse, marks);
            edit.Reserve(reply.token, peak);
            return edit;
        }
        catch
        {
            edit?.Dispose();
            if (forward is not null)
                foreach (var change in forward) change.Flags?.ReleaseUnpublishedShare();
            for (uint i = (uint)consumed; i < reply.region_count; i++)
                TileNativeBlock.ReleaseToken(reply.regions[i].flags.block);
            khaoz_tiles_map_release_bake(reply.token);
            throw;
        }
    }

    /// <summary>A prepared rebake that can publish once and restore once.</summary>
    internal sealed class Edit(TileCollisionMap map, TileCollisionChange[] forward, TileCollisionChange[] reverse,
        RegionCoord[] marks) : SafeHandle(IntPtr.Zero, ownsHandle: true)
    {
        private enum EditState : byte { Staged, Published, Restored }

        private readonly ulong _before = map.BakeRevision;
        private ulong _after;
        private EditState _state;

        public override bool IsInvalid => handle == 0;

        internal void Reserve(ulong token, int peak)
        {
            _after = map.ReserveNativeBake(peak, marks.Length);
            SetHandle(unchecked((nint)token));
        }

        internal void Exchange()
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            if (_state == EditState.Restored) throw new InvalidOperationException("The collision edit was restored.");
            bool publish = _state == EditState.Staged;
            if (map.BakeRevision != (publish ? _before : _after))
                throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
            int status = khaoz_tiles_map_exchange_bake(unchecked((ulong)handle));
            if (status == (int)KHAOZ_ERROR_STALE_HANDLE) throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
            TileNativeRefusal.ThrowIfFailed(status, default);
            map.ApplyNativeBake(publish ? forward : reverse, marks, publish ? _after : _before);
            _state = publish ? EditState.Published : EditState.Restored;
            GC.KeepAlive(this);
        }

        protected override bool ReleaseHandle()
        {
            try
            {
                map.ReleaseNativeBake(marks.Length);
                return khaoz_tiles_map_release_bake(unchecked((ulong)handle)) == (int)KHAOZ_OK;
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Prepares a comparison batch from the legacy mirror.</summary>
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
        ThrowIfFailed(status, outcome, refusal);
        using var result = TileStoreHandle.AdoptCollision(token);
        return result.Borrow(Copy);
    }

    private static void ThrowIfFailed(int status, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
    {
        if (status == (int)KHAOZ_ERROR_UNSUPPORTED)
            throw new NotSupportedException("The native bake does not take this world and map.");
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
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
