using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>Owns one native view of a navigation map, or one native search.</summary>
internal sealed unsafe class NavNativeHandle : SafeHandle
{
    private readonly bool _search;
    private long _pressure;

    private NavNativeHandle(bool search) : base(IntPtr.Zero, ownsHandle: true) => _search = search;

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal ulong Token => unchecked((ulong)(nuint)handle);

    /// <summary>Makes a map and tells the collector of the memory it holds outside its heap.</summary>
    internal static NavNativeHandle CreateMap(khaoz_nav_map_desc* desc, long bytes)
    {
        var owner = new NavNativeHandle(search: false);
        ulong token = 0;
        int status = khaoz_nav_map_create(desc, &token);
        owner.Receive(status, token, "map");
        if (bytes > 0) GC.AddMemoryPressure(owner._pressure = bytes);
        return owner;
    }

    internal NavNativeHandle Exclude(uint areas)
    {
        var owner = new NavNativeHandle(search: false);
        ulong token = 0;
        int status = khaoz_nav_map_exclude(Token, areas, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "view");
        return owner;
    }

    internal static NavNativeHandle CreateSearch()
    {
        var owner = new NavNativeHandle(search: true);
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
        return admitted[0] != 0 && admitted[1] != 0 && cells[0].layer >= 0 &&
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

    private void Receive(int status, ulong token, string what)
    {
        SetHandle(unchecked((nint)token));
        NavNativeStatus.ThrowIfFailed(status, what);
    }

    protected override bool ReleaseHandle()
    {
        if (_pressure > 0) GC.RemoveMemoryPressure(_pressure);
        return (_search ? khaoz_nav_search_release(Token) : khaoz_nav_map_release(Token)) == 0;
    }
}
