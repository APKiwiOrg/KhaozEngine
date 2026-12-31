using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>Owns the native workspace of a path world question between calls.</summary>
internal sealed unsafe class NavNativeWorldSearch : IDisposable
{
    private readonly NavNativeHandle _search = NavNativeHandle.CreateSearch();

    internal khaoz_nav_world_answer Ask(NavNativeHandle world, khaoz_nav_world_question request,
        ReadOnlySpan<khaoz_nav_cell> cells, Span<khaoz_nav_waypoint> waypoints,
        Span<khaoz_nav_waypoint_stand> stands, out NavNativeHandle? route)
    {
        if (!stands.IsEmpty && stands.Length < waypoints.Length)
            throw new ArgumentException("The stand buffer needs room for every waypoint.", nameof(stands));

        request.byte_size = (uint)sizeof(khaoz_nav_world_question);
        request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        request.question.view = world.Token;
        request.question.search = _search.Token;
        request.cell_count = (uint)cells.Length;
        request.waypoint_capacity = (uint)waypoints.Length;
        khaoz_nav_world_answer answer;
        fixed (khaoz_nav_cell* chosen = cells)
        fixed (khaoz_nav_waypoint* routeRows = waypoints)
        fixed (khaoz_nav_waypoint_stand* standRows = stands)
        {
            request.cells = chosen;
            request.waypoints = routeRows;
            request.stands = standRows;
            int status = khaoz_nav_world_path(&request, &answer);
            GC.KeepAlive(world);
            GC.KeepAlive(_search);
            NavNativeStatus.ThrowIfFailed(status, "world path");
        }

        route = NavNativeHandle.OwnRoute(answer.route);
        return answer;
    }

    public void Dispose() => _search.Dispose();
}
