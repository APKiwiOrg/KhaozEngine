using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal enum QuestionKind : byte { FootprintPoint, FootprintSegment, WalkSegment, Path }
internal enum GoalKind : byte { Point, Capsule, Box, ReachPoint }

internal readonly record struct CorpusGoal(GoalKind Kind, Vector3 Target, float Range = 0,
    float TargetRadius = 0, float TargetHalfHeight = 0, Vector3 HalfExtents = default, float Yaw = 0)
{
    internal NavGoalRegion Region(GroundNavigation nav)
    {
        var target = Kind switch
        {
            GoalKind.Capsule => ReachTarget.Capsule(new MovementBody(Target, TargetRadius, TargetHalfHeight)),
            GoalKind.Box => ReachTarget.Box(Target, HalfExtents, Yaw),
            GoalKind.ReachPoint => ReachTarget.Point(Target),
            _ => throw new InvalidOperationException("A point query has no reach region."),
        };
        var snapshot = new ReachGoalSnapshot(target, Range, nav.AgentRadius, nav.AgentHeight * 0.5f);
        return snapshot.CreateRegion(ReachGoalSnapshot.AnchorFor(target));
    }
}

internal readonly record struct CorpusQuestion(QuestionKind Kind, uint Excluded, Vector3 From, CorpusGoal Goal,
    PathQueryBudget Budget = default, bool Straighten = false, bool Slice = false)
{
    internal Vector3 To => Goal.Target;

    internal static CorpusQuestion Check(QuestionKind kind, Vector3 from, Vector3 to, uint excluded = 0)
        => new(kind, excluded, from, new(GoalKind.Point, to));

    internal static CorpusQuestion Path(Vector3 from, CorpusGoal goal, uint excluded = 0, bool walkOnly = false,
        bool small = false, bool straighten = false, bool slice = false, int? expansionLimit = null)
        => new(QuestionKind.Path, excluded, from, goal, new PathQueryBudget
        {
            MaxExpandedNodes = expansionLimit ?? (small ? 3 : PathQueryBudget.Default.MaxExpandedNodes),
            SnapRadius = PathQueryBudget.Default.SnapRadius,
            WalkOnly = walkOnly,
        }, straighten, slice);
}
