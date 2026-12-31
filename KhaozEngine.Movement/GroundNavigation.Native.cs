using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    private readonly object _nativeGate;
    private volatile NavNativeHandle? _view;
    private readonly NavNativeSearchPool _searches;

    /// <summary>The native view of this profile, made at the first question or by the bake reader.</summary>
    internal NavNativeHandle NativeView => _view ?? MakeNativeView();

    internal bool HasNativeViewForTests => _view is not null;

    private NavNativeHandle MakeNativeView()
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

    internal NavNativeQuery ToPoint(Vector3 start, Vector3 goal, PathQueryBudget budget, bool straighten)
        => NavNativeQuery.ToPoint(start, goal, (float)_footprint.Radius, budget, straighten);

    internal NavNativeQuery ToRegion(Vector3 start, NavGoalRegion goal, PathQueryBudget budget, bool straighten)
        => NavNativeQuery.ToRegion(NativeView, start, goal, (float)_footprint.Radius, budget, straighten);

    /// <summary>Runs one question to its end on a search lent for this call.</summary>
    internal NavNativeRoute Ask(in NavNativeQuery query) => _searches.Ask(NativeView, query);

    /// <summary>Whether a search from either point starts in one cell and the body may stand at both.</summary>
    internal bool SharesStart(Vector3 first, Vector3 second) => NativeView.SharesStart(first, second, 0f, 0f);

    private unsafe bool CheckWalkSegment(Vector3 from, Vector3 to)
    {
        NavNativeHandle view = NativeView;
        var segment = new khaoz_nav_segment
        {
            from = new() { x = from.X, y = from.Y, z = from.Z },
            to = new() { x = to.X, y = to.Y, z = to.Z },
        };
        byte allowed = 0;
        int status = khaoz_nav_check_segments(view.Token, (uint)khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_WALK,
            &segment, 1, &allowed);
        GC.KeepAlive(view);
        NavNativeStatus.ThrowIfFailed(status, "segment");
        return allowed == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;
    }
}
