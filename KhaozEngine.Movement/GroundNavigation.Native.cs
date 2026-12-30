using System;
using System.Collections.Concurrent;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    private readonly object _nativeGate;
    private volatile GroundNativeHandle? _view;
    private readonly ConcurrentBag<GroundNativeSearch> _searches;

    /// <summary>The native view of this profile, made at the first question or by the bake reader.</summary>
    internal GroundNativeHandle NativeView => _view ?? MakeNativeView();

    internal bool HasNativeViewForTests => _view is not null;

    private GroundNativeHandle MakeNativeView()
    {
        // Views share their source's gate, so one map is made however many callers ask first.
        lock (_nativeGate)
        {
            _view ??= AreaExclusionSource is { } source
                ? source.NativeView.Exclude(_footprint.ExcludedAreas)
                : GroundNativeMapBuilder.Create(this);
            return _view;
        }
    }

    /// <summary>Runs one question to its end on a search lent for this call.</summary>
    internal GroundRoute Ask(in GroundQuery query)
    {
        GroundNativeHandle view = NativeView;
        // Callers can overlap, and a predicate can ask again, so each call takes its own search.
        if (!_searches.TryTake(out GroundNativeSearch? search)) search = new GroundNativeSearch();
        khaoz_nav_answer answer = search.Start(view, query.Question, query.Cells);
        var route = new GroundRoute(search.Path(answer), answer.price, (int)answer.expanded_cells,
            answer.certified != 0, answer.straightened != 0);
        _searches.Add(search);
        return route;
    }

    /// <summary>Whether a search from either point starts in one cell and the body may stand at both.</summary>
    internal unsafe bool SharesStart(Vector3 first, Vector3 second)
    {
        GroundNativeHandle view = NativeView;
        khaoz_nav_vector* feet = stackalloc khaoz_nav_vector[] { GroundQuery.Vector(first), GroundQuery.Vector(second) };
        khaoz_nav_cell* cells = stackalloc khaoz_nav_cell[2];
        byte* admitted = stackalloc byte[2];
        int status = khaoz_nav_find_starts(view.Token, feet, 2, 0f, 0f, cells, admitted);
        GC.KeepAlive(view);
        GroundNativeStatus.ThrowIfFailed(status, "start");
        // A point without a start cell reports layer -1, and two such points do not match.
        return admitted[0] != 0 && admitted[1] != 0 && cells[0].layer >= 0 &&
            cells[0].layer == cells[1].layer && cells[0].x == cells[1].x && cells[0].z == cells[1].z;
    }

    private unsafe bool CheckWalkSegment(Vector3 from, Vector3 to)
    {
        GroundNativeHandle view = NativeView;
        var segment = new khaoz_nav_segment
        {
            from = new() { x = from.X, y = from.Y, z = from.Z },
            to = new() { x = to.X, y = to.Y, z = to.Z },
        };
        byte allowed = 0;
        int status = khaoz_nav_check_segments(view.Token, (uint)khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_WALK,
            &segment, 1, &allowed);
        GC.KeepAlive(view);
        GroundNativeStatus.ThrowIfFailed(status, "segment");
        return allowed != 0;
    }
}
