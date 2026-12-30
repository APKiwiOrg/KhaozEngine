using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

/// <summary>Owns one native view of a ground map, or one native search.</summary>
internal sealed unsafe class GroundNativeHandle : SafeHandle
{
    private readonly bool _search;

    private GroundNativeHandle(bool search) : base(IntPtr.Zero, ownsHandle: true) => _search = search;

    public override bool IsInvalid => handle == IntPtr.Zero;

    internal ulong Token => unchecked((ulong)(nuint)handle);

    internal static GroundNativeHandle CreateMap(khaoz_nav_map_desc* desc)
    {
        var owner = new GroundNativeHandle(search: false);
        ulong token = 0;
        int status = khaoz_nav_map_create(desc, &token);
        owner.Receive(status, token, "map");
        return owner;
    }

    internal GroundNativeHandle Exclude(uint areas)
    {
        var owner = new GroundNativeHandle(search: false);
        ulong token = 0;
        int status = khaoz_nav_map_exclude(Token, areas, &token);
        GC.KeepAlive(this);
        owner.Receive(status, token, "view");
        return owner;
    }

    internal static GroundNativeHandle CreateSearch()
    {
        var owner = new GroundNativeHandle(search: true);
        ulong token = 0;
        int status = khaoz_nav_search_create(&token);
        owner.Receive(status, token, "search");
        return owner;
    }

    private void Receive(int status, ulong token, string what)
    {
        SetHandle(unchecked((nint)token));
        GroundNativeStatus.ThrowIfFailed(status, what);
    }

    protected override bool ReleaseHandle()
        => (_search ? khaoz_nav_search_release(Token) : khaoz_nav_map_release(Token)) == 0;
}
