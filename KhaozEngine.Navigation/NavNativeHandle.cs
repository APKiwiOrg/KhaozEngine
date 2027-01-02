using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>Owns one native view of a navigation map or of a path world, or one native search.</summary>
internal sealed unsafe class NavNativeHandle : SafeHandle
{
    private enum Kind : byte { Map, World, Search, Budget, Route, Drop }

    private readonly Kind _kind;
    private long _pressure;

    private NavNativeHandle(Kind kind) : base(IntPtr.Zero, ownsHandle: true) => _kind = kind;

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal ulong Token => unchecked((ulong)(nuint)handle);

    /// <summary>Makes a map and tells the collector of the memory it holds outside its heap.</summary>
    internal static NavNativeHandle CreateMap(khaoz_nav_map_desc* desc, long bytes)
    {
        var owner = new NavNativeHandle(Kind.Map);
        ulong token = 0;
        int status = khaoz_nav_map_create(desc, &token);
        owner.Receive(status, token, "map");
        if (bytes > 0) GC.AddMemoryPressure(owner._pressure = bytes);
        return owner;
    }

    internal NavNativeHandle Exclude(uint areas)
    {
        var owner = new NavNativeHandle(Kind.Map);
        ulong token = 0;
        int status = khaoz_nav_map_exclude(Token, areas, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "view");
        return owner;
    }

    /// <summary>Makes the list of loaded blocks that the description names. A refusal gives no list.</summary>
    internal static NavNativeHandle? CreateWorld(khaoz_nav_world_desc* desc, out khaoz_nav_refusal refusal)
    {
        var owner = new NavNativeHandle(Kind.World);
        ulong token = 0;
        khaoz_nav_refusal refused;
        int status = khaoz_nav_world_create(desc, &token, &refused);
        return owner.ReceiveWorld(status, token, refused, out refusal);
    }

    /// <summary>Publishes one addition, replacement and removal of blocks.</summary>
    internal khaoz_nav_refusal Change(ReadOnlySpan<ulong> blocks, ReadOnlySpan<khaoz_nav_block_place> remove)
    {
        khaoz_nav_refusal refusal;
        int status;
        fixed (ulong* first = blocks)
        fixed (khaoz_nav_block_place* removed = remove)
            status = khaoz_nav_world_change(Token, first, (uint)blocks.Length, removed, (uint)remove.Length, &refusal);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "world change");
        return refusal;
    }

    internal static NavNativeHandle CreateBudget(ulong bytes)
    {
        var owner = new NavNativeHandle(Kind.Budget);
        ulong token = 0;
        owner.Receive(khaoz_nav_world_budget_create(bytes, &token), token, "world budget");
        return owner;
    }

    internal khaoz_nav_old_blocks OldBlocks()
    {
        khaoz_nav_old_blocks counts;
        int status = khaoz_nav_world_budget_counts(Token, &counts);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "world budget counts");
        return counts;
    }

    internal static NavNativeHandle? OwnRoute(ulong token)
    {
        if (token == 0) return null;
        try
        {
            var owner = new NavNativeHandle(Kind.Route);
            owner.SetHandle(unchecked((nint)token));
            return owner;
        }
        catch
        {
            khaoz_nav_route_release(token);
            throw;
        }
    }

    internal bool RouteIsCurrent()
    {
        bool? current = RouteIsCurrent(Token);
        GC.KeepAlive(this);
        return current ?? throw new ObjectDisposedException(nameof(NavNativeHandle));
    }

    /// <summary>Whether a route still has the blocks that it was found on, null when it was released. One that has not
    /// lets them go here.</summary>
    internal static bool? RouteIsCurrent(ulong route)
    {
        byte newest;
        int status = khaoz_nav_route_step(route, &newest);
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE) return null;
        NavNativeStatus.ThrowIfFailed(status, "route step");
        return newest != 0;
    }

    /// <summary>A hold on one or two blocks of this route, or null when the route has let go.</summary>
    internal NavNativeHandle? HoldDrop(ReadOnlySpan<khaoz_nav_block_place> places)
    {
        var owner = new NavNativeHandle(Kind.Drop);
        ulong token = 0;
        int status;
        fixed (khaoz_nav_block_place* first = places)
            status = khaoz_nav_drop_hold(Token, first, (uint)places.Length, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "drop hold");
        return token == 0 ? null : owner;
    }

    /// <summary>The path world for one of its bodies, without some more areas.</summary>
    internal NavNativeHandle ForBody(uint body, uint excludedAreas)
    {
        var owner = new NavNativeHandle(Kind.World);
        ulong token = 0;
        int status = khaoz_nav_world_view(Token, body, excludedAreas, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "world view");
        return owner;
    }

    internal static NavNativeHandle CreateSearch()
    {
        var owner = new NavNativeHandle(Kind.Search);
        ulong token = 0;
        int status = khaoz_nav_search_create(&token);
        owner.Receive(status, token, "search");
        return owner;
    }

    /// <summary>Whether a route from the first point also begins at the second one: a search from either starts in one
    /// cell, and a body that has to go back from an edge now already had to then. Only a plain map reads the two
    /// radii.</summary>
    internal bool SharesStart(Vector3 first, Vector3 second, float radius, float snapRadius)
    {
        khaoz_nav_vector* feet = stackalloc khaoz_nav_vector[] { NavNativeQuery.Vector(first), NavNativeQuery.Vector(second) };
        khaoz_nav_cell* cells = stackalloc khaoz_nav_cell[2];
        byte* admitted = stackalloc byte[2];
        int status = khaoz_nav_find_starts(Token, feet, 2, radius, snapRadius, cells, admitted);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "start");
        // A point without a start cell reports layer -1, and two such points do not match.
        return CanStart(admitted[0]) && CanStart(admitted[1]) && cells[0].layer >= 0 &&
            (admitted[1] != (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BACK || admitted[0] == admitted[1]) &&
            cells[0].layer == cells[1].layer && cells[0].x == cells[1].x && cells[0].z == cells[1].z;
    }

    private static bool CanStart(byte verdict)
        => verdict is (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES or (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BACK;

    /// <summary>The stand to which a body near an edge first goes back. Null where it may stand, and where no such stand
    /// is known.</summary>
    internal Vector3? WayBack(Vector3 point)
    {
        khaoz_nav_vector feet = NavNativeQuery.Vector(point);
        khaoz_nav_cell cell;
        byte admitted;
        int status = khaoz_nav_find_starts(Token, &feet, 1, 0f, 0f, &cell, &admitted);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "way back");
        return admitted == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BACK
            ? new(cell.feet.x, cell.feet.y, cell.feet.z) : null;
    }

    /// <summary>Whether a step leads a body back from an edge.</summary>
    internal bool AllowsStepBack(Vector3 from, Vector3 to)
    {
        var segment = new khaoz_nav_segment { from = NavNativeQuery.Vector(from), to = NavNativeQuery.Vector(to) };
        byte allowed;
        int status = khaoz_nav_check_segments(Token, (uint)khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_BACK, &segment, 1,
            &allowed);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "step back");
        return allowed == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;
    }

    /// <summary>Whether a route can start at a point of a path world, with the block that the answer lacks.</summary>
    internal bool StartsRoute(Vector3 point, out NavBlockPlace? missing)
    {
        khaoz_nav_vector feet = NavNativeQuery.Vector(point);
        khaoz_nav_cell cell;
        khaoz_nav_world_verdict admitted;
        int status = khaoz_nav_world_find_starts(Token, &feet, 1, &cell, &admitted);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "world start");
        Answer(admitted, out missing);
        return CanStart(admitted.verdict);
    }

    /// <summary>Whether a body on a path world may walk along a line. A missing block refuses it.</summary>
    internal bool AllowsWalk(Vector3 from, Vector3 to)
        => Ask(khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_WALK, from, to).verdict ==
            (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;

    /// <summary>The block that the answer to a step on a path world lacks, whether the body walks or goes back from an
    /// edge.</summary>
    internal NavBlockPlace? MissingFor(Vector3 from, Vector3 to)
    {
        Answer(Ask(khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_WALK, from, to), out NavBlockPlace? missing);
        if (missing is null) Answer(Ask(khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_BACK, from, to), out missing);
        return missing;
    }

    private khaoz_nav_world_verdict Ask(khaoz_nav_segment_rule rule, Vector3 from, Vector3 to)
    {
        var segment = new khaoz_nav_segment { from = NavNativeQuery.Vector(from), to = NavNativeQuery.Vector(to) };
        khaoz_nav_world_verdict allowed;
        int status = khaoz_nav_world_check_segments(Token, (uint)rule, &segment, 1, &allowed);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "world segment");
        return allowed;
    }

    private static bool Answer(in khaoz_nav_world_verdict verdict, out NavBlockPlace? missing)
    {
        missing = verdict.verdict == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_BLOCK
            ? new(verdict.need.block.x, verdict.need.block.z) : null;
        return verdict.verdict == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;
    }

    /// <summary>The open cells of a square of a path world by Z, X and rank, in an array of the shared pool. None when a
    /// block of the square is missing.</summary>
    internal khaoz_nav_cell[] RentWorldCells(Vector3 anchor, float extent, out int count, out NavBlockPlace? missing)
    {
        khaoz_nav_vector centre = NavNativeQuery.Vector(anchor);
        khaoz_nav_cell[] cells = [];
        while (true)
        {
            uint needed = 0;
            khaoz_nav_block_need need;
            int status;
            fixed (khaoz_nav_cell* first = cells)
                status = khaoz_nav_world_list_cells(Token, centre, extent, first, (uint)cells.Length, &needed, &need);
            GC.KeepAlive(this);
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                // The loader may add blocks between two calls, so the room is asked for again.
                if (cells.Length > 0) ArrayPool<khaoz_nav_cell>.Shared.Return(cells);
                cells = ArrayPool<khaoz_nav_cell>.Shared.Rent((int)needed);
                continue;
            }
            NavNativeStatus.ThrowIfFailed(status, "world cell");
            missing = need.present == 0 ? null : new(need.block.x, need.block.z);
            count = missing is null ? (int)needed : 0;
            return cells;
        }
    }

    /// <summary>The open cells of a square in the order of layer, Z and X, in an array of the shared pool.</summary>
    internal khaoz_nav_cell[] RentCells(Vector3 anchor, float extent, out int count)
    {
        khaoz_nav_vector centre = NavNativeQuery.Vector(anchor);
        uint needed = 0;
        int status = khaoz_nav_list_cells(Token, centre, extent, null, 0, &needed);
        if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            NavNativeStatus.ThrowIfFailed(status, "goal cell");
        khaoz_nav_cell[] cells = ArrayPool<khaoz_nav_cell>.Shared.Rent((int)needed);
        fixed (khaoz_nav_cell* first = cells)
            NavNativeStatus.ThrowIfFailed(khaoz_nav_list_cells(Token, centre, extent, first, needed, &needed), "goal cell");
        GC.KeepAlive(this);
        count = (int)needed;
        return cells;
    }

    private NavNativeHandle? ReceiveWorld(int status, ulong token, khaoz_nav_refusal refused, out khaoz_nav_refusal refusal)
    {
        refusal = refused;
        Receive(status, token, "world");
        return refused.present == 0 ? this : null;
    }

    private void Receive(int status, ulong token, string what)
    {
        SetHandle(unchecked((nint)token));
        NavNativeStatus.ThrowIfFailed(status, what);
    }

    protected override bool ReleaseHandle()
    {
        if (_pressure > 0) GC.RemoveMemoryPressure(_pressure);
        return _kind switch
        {
            Kind.World => khaoz_nav_world_release(Token),
            Kind.Search => khaoz_nav_search_release(Token),
            Kind.Budget => khaoz_nav_world_budget_release(Token),
            Kind.Route => khaoz_nav_route_release(Token),
            Kind.Drop => khaoz_nav_drop_release(Token),
            _ => khaoz_nav_map_release(Token),
        } == 0;
    }
}
