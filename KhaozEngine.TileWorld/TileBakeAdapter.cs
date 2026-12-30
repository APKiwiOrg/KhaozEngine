using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;

namespace KhaozEngine.TileWorld;

/// <summary>A region with all of its new flags, or with null when it is removed.</summary>
internal readonly record struct TileCollisionChange(RegionCoord Region, TileNativeBlock? Flags);

/// <summary>Bakes collision in C++ and puts the result into a <see cref="TileCollisionMap"/>.</summary>
internal static unsafe class TileBakeAdapter
{
    /// <summary>Bakes the held world, which has this many planes.</summary>
    internal static TileCollisionMap Bake(in TileVersionHold world, int planes)
        => Bake(world, planes, default);

    /// <summary>The plane count of the document, refused as an argument when a map cannot have it.</summary>
    internal static int PlanesToBake(TileWorldDocument document)
    {
        int planeCount = document.PlaneCount;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(planeCount);
        return planeCount;
    }

    /// <summary>Captures a game's ground rule before handing the authored world and the masks to the native bake.</summary>
    internal static TileCollisionMap Bake(TileWorldDocument document, TileWorldCatalogs catalogs,
        Func<int, int, int, bool> groundBlocked)
    {
        const int side = TileRegion.Size;
        int planes = PlanesToBake(document);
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
            map.Install(changes);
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
            edit = new Edit(map, forward, reverse);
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
    internal sealed class Edit(TileCollisionMap map, TileCollisionChange[] forward, TileCollisionChange[] reverse)
        : SafeHandle(IntPtr.Zero, ownsHandle: true)
    {
        private enum EditState : byte { Staged, Published, Restored }

        private readonly ulong _before = map.Revision;
        private ulong _after;
        private EditState _state;

        public override bool IsInvalid => handle == 0;

        internal void Reserve(ulong token, int peak)
        {
            _after = map.ReserveEdit(peak);
            SetHandle(unchecked((nint)token));
        }

        internal void Exchange()
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            if (_state == EditState.Restored) throw new InvalidOperationException("The collision edit was restored.");
            bool publish = _state == EditState.Staged;
            if (map.Revision != (publish ? _before : _after))
                throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
            int status = khaoz_tiles_map_exchange_bake(unchecked((ulong)handle));
            if (status == (int)KHAOZ_ERROR_STALE_HANDLE) throw new TileAdmissionException(KHAOZ_TILES_STALE_BASE);
            TileNativeRefusal.ThrowIfFailed(status, default);
            map.ApplyEdit(publish ? forward : reverse, publish ? _after : _before);
            _state = publish ? EditState.Published : EditState.Restored;
            GC.KeepAlive(this);
        }

        /// <summary>The regions that publishing adds or removes, in the order of the frozen rebake.</summary>
        internal (RegionCoord Region, bool Added)[] RegionsForTests => Array.ConvertAll(forward, change => (change.Region, change.Flags is not null));

        protected override bool ReleaseHandle() => khaoz_tiles_map_release_bake(unchecked((ulong)handle)) == (int)KHAOZ_OK;
    }

    private static void ThrowIfFailed(int status, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
    {
        if (status == (int)KHAOZ_ERROR_UNSUPPORTED)
            throw new NotSupportedException("The native bake does not take this world and map.");
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
    }
}
