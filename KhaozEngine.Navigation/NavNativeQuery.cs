using System;
using System.Buffers;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_nav_goal_kind;

namespace KhaozEngine.Navigation;

/// <summary>One path question in the native form, with the cells of a goal that only C# can judge. The search that
/// starts it gives the rented cells back.</summary>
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
        if (TryToReach(start, goal, radius, budget, straighten, out NavNativeQuery query)) return query;
        // Without a place to stand at the start there is no route, and the caller's function is not asked.
        int chosen = 0;
        khaoz_nav_cell[] cells = view.SharesStart(start, start, radius, budget.SnapRadius)
            ? Choose(view, goal, radius, measured, out chosen)
            : [];
        return ToCells(query, cells, chosen);
    }

    /// <summary>A region that the search can judge itself. False when only its own function can.</summary>
    internal static bool TryToReach(Vector3 start, NavGoalRegion goal, float radius, PathQueryBudget budget,
        bool straighten, out NavNativeQuery query)
    {
        khaoz_nav_question question = Base(start, radius, budget, straighten);
        question.goal.anchor = Vector(goal.Anchor);
        question.goal.extent = goal.HorizontalExtent;
        bool described = goal.Predicate is { } reach && reach.TryDescribe(ref question.goal);
        query = new(question, []);
        return described;
    }

    /// <summary>The same question with chosen cells as its goal.</summary>
    internal static NavNativeQuery ToCells(in NavNativeQuery query, khaoz_nav_cell[] cells, int chosen)
    {
        khaoz_nav_question question = query.Question;
        question.goal.kind = (byte)KHAOZ_NAV_GOAL_CELLS;
        question.goal.cell_count = (uint)chosen;
        return new(question, cells);
    }

    /// <summary>Whether the goal is a list of cells, which belongs to the map that they were read from.</summary>
    internal bool NamesCells => Question.goal.kind == (byte)KHAOZ_NAV_GOAL_CELLS;

    internal ReadOnlySpan<khaoz_nav_cell> ChosenCells => Cells.AsSpan(0, (int)Question.goal.cell_count);

    internal void ReturnCells()
    {
        if (Cells.Length > 0) ArrayPool<khaoz_nav_cell>.Shared.Return(Cells);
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
    private static khaoz_nav_cell[] Choose(NavNativeHandle view, NavGoalRegion goal, float radius, NavSpace? measured,
        out int chosen)
    {
        khaoz_nav_cell[] cells = view.RentCells(goal.Anchor, goal.HorizontalExtent, out int listed);
        chosen = 0;
        foreach (khaoz_nav_cell cell in cells.AsSpan(0, listed))
            if ((measured is null || measured.Layers[cell.layer].IsPassable(cell.x, cell.z, radius)) &&
                goal.Contains(new Vector3(cell.feet.x, cell.feet.y, cell.feet.z)))
                cells[chosen++] = cell;
        return cells;
    }
}
