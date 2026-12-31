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
        byte newest;
        int status = khaoz_nav_route_step(Token, &newest);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "route step");
        return newest != 0;
    }

    internal NavNativeHandle HoldDrop(ReadOnlySpan<khaoz_nav_block_place> places)
    {
        var owner = new NavNativeHandle(Kind.Drop);
        ulong token = 0;
        int status;
        fixed (khaoz_nav_block_place* first = places)
            status = khaoz_nav_drop_hold(Token, first, (uint)places.Length, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "drop hold");
        return owner;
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

    /// <summary>Whether a search from either point starts in one cell and the body may stand at both. Only a plain map
    /// reads the two radii.</summary>
    internal bool SharesStart(Vector3 first, Vector3 second, float radius, float snapRadius)
    {
        khaoz_nav_vector* feet = stackalloc khaoz_nav_vector[] { NavNativeQuery.Vector(first), NavNativeQuery.Vector(second) };
        khaoz_nav_cell* cells = stackalloc khaoz_nav_cell[2];
        byte* admitted = stackalloc byte[2];
        int status = khaoz_nav_find_starts(Token, feet, 2, radius, snapRadius, cells, admitted);
        GC.KeepAlive(this);
        NavNativeStatus.ThrowIfFailed(status, "start");
        // A point without a start cell reports layer -1, and two such points do not match.
        const byte Yes = (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;
        return admitted[0] == Yes && admitted[1] == Yes && cells[0].layer >= 0 &&
            cells[0].layer == cells[1].layer && cells[0].x == cells[1].x && cells[0].z == cells[1].z;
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
