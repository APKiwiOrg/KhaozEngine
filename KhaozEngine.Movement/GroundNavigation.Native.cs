using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    private readonly object _nativeGate;
    private volatile GroundNativeHandle? _view;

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
