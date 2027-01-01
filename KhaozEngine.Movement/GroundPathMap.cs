using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>A path world for one body. Its blocks come and go, and it holds none of the map itself.</summary>
internal sealed class GroundPathMap : GroundMap
{
    private readonly uint _body;
    private readonly float _radius;
    private readonly NavNativeHandle _view;

    internal GroundPathMap(NavPathWorld world, uint body, uint excludedAreas, float radius)
    {
        World = world;
        _body = body;
        _radius = radius;
        _view = world.View(body, excludedAreas);
        Routes = new NavWorldRouteMap(world, _view);
    }

    internal NavPathWorld World { get; }

    internal NavNativeHandle View
    {
        get
        {
            World.RequireLive();
            return _view;
        }
    }

    internal override NavRouteMap Routes { get; }

    internal override bool SupportsRequests => true;

    internal override void Prepare()
    {
    }

    internal override bool AllowsSegment(Vector3 from, Vector3 to) => View.AllowsWalk(from, to);

    internal override Vector3? WayBack(Vector3 feet) => View.WayBack(feet);

    internal override bool AllowsStepBack(Vector3 from, Vector3 to) => View.AllowsStepBack(from, to);

    internal override bool CanWait => true;

    internal override bool WaitsFor(Vector3 from, Vector3 to)
    {
        if (View.MissingFor(from, to) is not { } place) return false;
        World.Want(place);
        return true;
    }

    internal override PathPlanRequest Request(GroundPlanner planner, in GroundQuestion question)
        => new GroundOwnRequest(planner, new(this, question, planner.Missing));

    internal override bool SharesStart(Vector3 first, Vector3 second) => View.SharesStart(first, second, 0f, 0f);

    internal override NavNativeRoute FindPath(in GroundQuestion question, MissingBlocks missing)
    {
        // Nobody waits within one call.
        var run = new GroundPathRun(this, question, missing == MissingBlocks.Close ? missing : MissingBlocks.Stop);
        World.RequireLive();
        NavNativeSearch search = World.TakeSearch();
        int spent = 0;
        try
        {
            return run.Advance(search, 0, ref spent) ?? new(NavPath.MapChanged, 0d, 0, false, false);
        }
        finally
        {
            World.ReturnSearch(search);
        }
    }

    internal override LeasedPathRequest Request(GroundPlanningWorkspaces pool, GroundPlanner planner,
        in GroundQuestion question) => new GroundWorldRequest(pool, planner, new(this, question, planner.Missing));

    internal override GroundMap For(GroundNavigation view) => new GroundPathMap(World, _body, view.ExcludedAreas, _radius);

    /// <summary>The native form of a question. A goal that is the caller's own function first needs the blocks of its
    /// square, and <paramref name="missing"/> names one that is not there.</summary>
    internal NavNativeQuery Query(in GroundQuestion question, out NavBlockPlace? missing)
    {
        missing = null;
        if (question.Region is not { } region)
            return NavNativeQuery.ToPoint(question.Start, question.Point, _radius, question.Budget, question.Straighten);
        if (NavNativeQuery.TryToReach(question.Start, region, _radius, question.Budget, question.Straighten,
            out NavNativeQuery reach)) return reach;
        // Without a start there is no route, and the caller's function is not asked.
        if (!View.StartsRoute(question.Start, out missing)) return NavNativeQuery.ToCells(reach, [], 0);
        khaoz_nav_cell[] cells = RentCells(region.Anchor, region.HorizontalExtent, null, out int count, out missing, out _);
        int chosen = 0;
        bool transferred = false;
        try
        {
            foreach (khaoz_nav_cell cell in cells.AsSpan(0, count))
                if (Math.Abs((double)cell.feet.x - region.Anchor.X) <= region.HorizontalExtent &&
                    Math.Abs((double)cell.feet.z - region.Anchor.Z) <= region.HorizontalExtent &&
                    region.Contains(new(cell.feet.x, cell.feet.y, cell.feet.z)))
                    cells[chosen++] = cell;
            NavNativeQuery query = NavNativeQuery.ToCells(reach, cells, chosen);
            transferred = true;
            return query;
        }
        finally
        {
            if (!transferred && cells.Length != 0) ArrayPool<khaoz_nav_cell>.Shared.Return(cells);
        }
    }

    internal override GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet)
    {
        (int X, int Z) own = World.Frame.ColumnOf(centre.X, centre.Z);
        for (int tries = 0; ; tries++)
        {
            long before = World.Revision.Now;
            khaoz_nav_cell[] cells = RentCells(centre, halfExtent, own, out int count, out NavBlockPlace? missing,
                out bool atOnce);
            try
            {
                bool oneMap = atOnce || World.Revision.IsStill(before);
                if (!oneMap && tries == 0) continue;
                GroundStands.Add(cells.AsSpan(0, count), own, centre, halfExtent, feet);
                return oneMap && missing is null ? GroundMapCoverage.Whole : GroundMapCoverage.Partial;
            }
            finally
            {
                if (cells.Length > 0) ArrayPool<khaoz_nav_cell>.Shared.Return(cells);
            }
        }
    }

    // The cells of a square and of one more column by row, column and rank, from the blocks that are there. Taken at
    // once they are from one map, otherwise block by block from the newest ones.
    private khaoz_nav_cell[] RentCells(Vector3 centre, float halfExtent, (int X, int Z)? own, out int count,
        out NavBlockPlace? missing, out bool atOnce)
    {
        NavWorldFrame frame = World.Frame;
        float reach = own is null ? halfExtent : MathF.Max(halfExtent, frame.CellSize);
        khaoz_nav_cell[] all = View.RentWorldCells(centre, reach, out count, out missing);
        atOnce = missing is null;
        if (atOnce) return all;
        ArrayPool<khaoz_nav_cell>.Shared.Return(all);

        // The call ends at the first block that is not there, and may have looked beyond the square for it.
        missing = null;
        (int firstX, int lastX) = frame.ColumnsWithin(centre.X, halfExtent, own?.X, alongX: true);
        (int firstZ, int lastZ) = frame.ColumnsWithin(centre.Z, halfExtent, own?.Z, alongX: false);
        all = [];
        count = 0;
        for (int z = firstZ >> NavWorldFrame.BlockShift; z <= lastZ >> NavWorldFrame.BlockShift; z++)
            for (int x = firstX >> NavWorldFrame.BlockShift; x <= lastX >> NavWorldFrame.BlockShift; x++)
            {
                var place = new NavBlockPlace(x, z);
                khaoz_nav_cell[] block = View.RentWorldCells(frame.MiddleOf(place, centre.Y), frame.InnerExtent, out int listed,
                    out NavBlockPlace? absent);
                missing ??= absent;
                Append(ref all, ref count, block.AsSpan(0, listed));
                ArrayPool<khaoz_nav_cell>.Shared.Return(block);
            }
        all.AsSpan(0, count).Sort(static (a, b) => GroundStands.ByPlace(a, b));
        return all;
    }

    private static void Append(ref khaoz_nav_cell[] all, ref int count, ReadOnlySpan<khaoz_nav_cell> more)
    {
        if (count + more.Length > all.Length)
        {
            khaoz_nav_cell[] larger = ArrayPool<khaoz_nav_cell>.Shared.Rent(Math.Max(2 * all.Length, count + more.Length));
            all.AsSpan(0, count).CopyTo(larger);
            if (all.Length > 0) ArrayPool<khaoz_nav_cell>.Shared.Return(all);
            all = larger;
        }
        more.CopyTo(all.AsSpan(count));
        count += more.Length;
    }
}
