using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_nav_goal_kind;

namespace KhaozEngine.Movement;

/// <summary>One path question in the native form, with the cells of a goal that only C# can judge.</summary>
internal readonly record struct GroundQuery(khaoz_nav_question Question, khaoz_nav_cell[] Cells)
{
    internal static GroundQuery ToPoint(GroundNavigation navigation, Vector3 start, Vector3 goal, PathQueryBudget budget,
        bool straighten)
    {
        khaoz_nav_question question = Base(navigation, start, budget, straighten);
        question.goal.kind = (byte)KHAOZ_NAV_GOAL_POINT;
        question.goal.anchor = Vector(goal);
        return new(question, []);
    }

    internal static GroundQuery ToRegion(GroundNavigation navigation, Vector3 start, NavGoalRegion goal,
        PathQueryBudget budget, bool straighten)
    {
        khaoz_nav_question question = Base(navigation, start, budget, straighten);
        question.goal.anchor = Vector(goal.Anchor);
        question.goal.extent = goal.HorizontalExtent;
        if (goal.Predicate is ReachGoalSnapshot reach && reach.TryDescribe(ref question.goal)) return new(question, []);
        // Without a place to stand at the start there is no route, and the caller's function is not asked.
        khaoz_nav_cell[] cells = navigation.SharesStart(start, start) ? Choose(navigation, goal) : [];
        question.goal.kind = (byte)KHAOZ_NAV_GOAL_CELLS;
        question.goal.cell_count = (uint)cells.Length;
        return new(question, cells);
    }

    internal static khaoz_nav_vector Vector(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    private static khaoz_nav_question Base(GroundNavigation navigation, Vector3 start, PathQueryBudget budget,
        bool straighten) => new()
        {
            start = Vector(start),
            radius = (float)navigation.Footprint.Radius,
            snap_radius = budget.SnapRadius,
            cell_limit = (uint)Math.Max(budget.MaxExpandedNodes, 0),
            walk_only = budget.WalkOnly ? (byte)1 : (byte)0,
            straighten = straighten ? (byte)1 : (byte)0,
        };

    // The caller's own predicate is asked once for each open cell of the goal's square.
    private static unsafe khaoz_nav_cell[] Choose(GroundNavigation navigation, NavGoalRegion goal)
    {
        GroundNativeHandle view = navigation.NativeView;
        khaoz_nav_vector anchor = Vector(goal.Anchor);
        uint needed = 0;
        int status = khaoz_nav_list_cells(view.Token, anchor, goal.HorizontalExtent, null, 0, &needed);
        if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            GroundNativeStatus.ThrowIfFailed(status, "goal cell");
        var cells = new khaoz_nav_cell[needed];
        fixed (khaoz_nav_cell* first = cells)
            GroundNativeStatus.ThrowIfFailed(
                khaoz_nav_list_cells(view.Token, anchor, goal.HorizontalExtent, first, needed, &needed), "goal cell");
        GC.KeepAlive(view);
        int chosen = 0;
        foreach (khaoz_nav_cell cell in cells)
            if (goal.Contains(new Vector3(cell.feet.x, cell.feet.y, cell.feet.z)))
                cells[chosen++] = cell;
        Array.Resize(ref cells, chosen);
        return cells;
    }
}

/// <summary>A published route with the facts of its search.</summary>
internal readonly record struct GroundRoute(NavPath Path, double Price, int Expanded, bool Certified, bool Straightened);
