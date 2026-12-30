using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_nav_goal_kind;

namespace KhaozEngine.Navigation;

/// <summary>One path question in the native form, with the cells of a goal that only C# can judge.</summary>
internal readonly record struct NavNativeQuery(khaoz_nav_question Question, khaoz_nav_cell[] Cells)
{
    internal static NavNativeQuery ToPoint(Vector3 start, Vector3 goal, float radius, PathQueryBudget budget,
        bool straighten = false)
    {
        khaoz_nav_question question = Base(start, radius, budget, straighten);
        question.goal.kind = (byte)KHAOZ_NAV_GOAL_POINT;
        question.goal.anchor = Vector(goal);
        return new(question, []);
    }

    /// <summary>A plain map gives its space in <paramref name="measured"/>, whose cells the radius still has to fit.</summary>
    internal static NavNativeQuery ToRegion(NavNativeHandle view, Vector3 start, NavGoalRegion goal, float radius,
        PathQueryBudget budget, bool straighten = false, NavSpace? measured = null)
    {
        khaoz_nav_question question = Base(start, radius, budget, straighten);
        question.goal.anchor = Vector(goal.Anchor);
        question.goal.extent = goal.HorizontalExtent;
        if (goal.Predicate is { } reach && reach.TryDescribe(ref question.goal)) return new(question, []);
        // Without a place to stand at the start there is no route, and the caller's function is not asked.
        khaoz_nav_cell[] cells = view.SharesStart(start, start, radius, budget.SnapRadius)
            ? Choose(view, goal, radius, measured)
            : [];
        question.goal.kind = (byte)KHAOZ_NAV_GOAL_CELLS;
        question.goal.cell_count = (uint)cells.Length;
        return new(question, cells);
    }

    internal static khaoz_nav_vector Vector(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    private static khaoz_nav_question Base(Vector3 start, float radius, PathQueryBudget budget, bool straighten) => new()
    {
        start = Vector(start),
        radius = radius,
        snap_radius = budget.SnapRadius,
        cell_limit = (uint)Math.Max(budget.MaxExpandedNodes, 0),
        walk_only = budget.WalkOnly ? (byte)1 : (byte)0,
        straighten = straighten ? (byte)1 : (byte)0,
    };

    // The caller's own predicate is asked once for each open cell of the goal's square.
    private static khaoz_nav_cell[] Choose(NavNativeHandle view, NavGoalRegion goal, float radius, NavSpace? measured)
    {
        khaoz_nav_cell[] cells = view.ListCells(goal.Anchor, goal.HorizontalExtent);
        int chosen = 0;
        foreach (khaoz_nav_cell cell in cells)
            if ((measured is null || measured.Layers[cell.layer].IsPassable(cell.x, cell.z, radius)) &&
                goal.Contains(new Vector3(cell.feet.x, cell.feet.y, cell.feet.z)))
                cells[chosen++] = cell;
        Array.Resize(ref cells, chosen);
        return cells;
    }
}
