using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

/// <summary>A whole bake, copied into the native search at the first question or by the bake reader.</summary>
internal sealed class WholeGroundMap : GroundMap
{
    private readonly GroundNavigation _navigation;
    private readonly WholeGroundMap? _source;
    private readonly object _gate;
    private readonly NavNativeSearchPool _searches;
    private volatile NavNativeHandle? _view;

    internal WholeGroundMap(GroundNavigation navigation) : this(navigation, null)
    {
    }

    private WholeGroundMap(GroundNavigation navigation, WholeGroundMap? source)
    {
        _navigation = navigation;
        _source = source;
        // Views share their source's gate, so one map is made however many callers ask first.
        _gate = source?._gate ?? new();
        _searches = source?._searches ?? new();
        Routes = new NavSpaceRouteMap(navigation.Graph.Space);
    }

    internal NavNativeHandle View => _view ?? MakeView();

    internal bool HasView => _view is not null;

    /// <summary>Forgets a view that was made before the last facts of the profile.</summary>
    internal void Renew() => _view = null;

    internal override NavRouteMap Routes { get; }

    internal override bool SupportsRequests
    {
        get
        {
            foreach (NavGrid grid in _navigation.Graph.Space.Layers)
                if (!grid.HasSurfaceHeights) return false;
            return true;
        }
    }

    internal override void Prepare() => _ = View;

    private NavNativeHandle MakeView()
    {
        lock (_gate)
        {
            _view ??= _source is null ? GroundNativeMapBuilder.Create(_navigation)
                : _source.View.Exclude(_navigation.Footprint.ExcludedAreas);
            return _view;
        }
    }

    internal NavNativeQuery Query(in GroundQuestion question)
    {
        var radius = (float)_navigation.Footprint.Radius;
        return question.Region is { } region
            ? NavNativeQuery.ToRegion(View, question.Start, region, radius, question.Budget, question.Straighten)
            : NavNativeQuery.ToPoint(question.Start, question.Point, radius, question.Budget, question.Straighten);
    }

    internal override NavNativeRoute FindPath(in GroundQuestion question, MissingBlocks missing)
        => _searches.Ask(View, Query(question));

    internal override LeasedPathRequest Request(GroundPlanningWorkspaces pool, GroundPlanner planner,
        in GroundQuestion question) => new GroundPathRequest(pool, this, planner, question);

    internal override bool SharesStart(Vector3 first, Vector3 second) => View.SharesStart(first, second, 0f, 0f);

    internal override GroundMap For(GroundNavigation view) => new WholeGroundMap(view, this);

    internal override Vector3? WayBack(Vector3 feet) => View.WayBack(feet);

    internal override bool AllowsStepBack(Vector3 from, Vector3 to) => View.AllowsStepBack(from, to);

    internal override unsafe bool AllowsSegment(Vector3 from, Vector3 to)
    {
        NavNativeHandle view = View;
        var segment = new khaoz_nav_segment { from = NavNativeQuery.Vector(from), to = NavNativeQuery.Vector(to) };
        byte allowed = 0;
        int status = khaoz_nav_check_segments(view.Token, (uint)khaoz_nav_segment_rule.KHAOZ_NAV_SEGMENT_WALK,
            &segment, 1, &allowed);
        GC.KeepAlive(view);
        NavNativeStatus.ThrowIfFailed(status, "segment");
        return allowed == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES;
    }

    internal override GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet)
    {
        IReadOnlyList<NavGrid> layers = _navigation.Graph.Space.Layers;
        // The centre of the point's own cell always lies within one cell of the point.
        khaoz_nav_cell[] rented = View.RentCells(centre, MathF.Max(halfExtent, layers[0].CellSize), out int count);
        try
        {
            Span<khaoz_nav_cell> cells = rented.AsSpan(0, count);
            if (layers.Count > 1) cells.Sort(static (a, b) => GroundStands.ByPlace(a, b));
            GroundStands.Add(cells, layers[0].CellOf(centre.X, centre.Z), centre, halfExtent, feet);
        }
        finally
        {
            ArrayPool<khaoz_nav_cell>.Shared.Return(rented);
        }
        return GroundMapCoverage.Whole;
    }
}
