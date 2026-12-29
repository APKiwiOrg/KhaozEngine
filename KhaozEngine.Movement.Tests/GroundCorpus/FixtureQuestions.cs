using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using static KhaozEngine.Tests.Movement.GroundCorpus.CorpusQuestion;
using static KhaozEngine.Tests.Movement.GroundCorpus.CorpusFixtures;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal static class FixtureQuestions
{
    internal static CorpusQuestion[] Create(string name, GroundNavigation map)
    {
        var questions = new List<CorpusQuestion>();
        AddBounds(map, questions);
        AddHostile(name, map, questions);
        Vector3[] feet = AcceptedFeet(map);
        var random = new Random(0x4e4156);
        for (int i = 0; i < 12; i++)
        {
            Vector3 from = feet[random.Next(feet.Length)], to = feet[random.Next(feet.Length)];
            uint excluded = (name is "marked" or "terrain-descent") && i % 4 == 3 ? Area : 0;
            questions.Add(Check(QuestionKind.FootprintPoint, from, from, excluded));
            questions.Add(Check(QuestionKind.FootprintSegment, from, to, excluded));
            questions.Add(Check(QuestionKind.WalkSegment, from, to, excluded));

            var goal = MakeGoal(i % 4, to);
            questions.Add(Path(from, goal, excluded, walkOnly: i % 3 == 0, small: i % 5 == 0,
                straighten: i % 2 == 0, slice: excluded == 0 && goal.Kind != GoalKind.Point));
        }
        return [.. questions];
    }

    private static CorpusGoal MakeGoal(int kind, Vector3 feet) => kind switch
    {
        0 => new(GoalKind.Point, feet),
        1 => new(GoalKind.Capsule, feet + Vector3.UnitY * 0.75f, 0.45f, 0.3f, 0.75f),
        2 => new(GoalKind.Box, feet + Vector3.UnitY * 0.75f, 0.45f,
            HalfExtents: new(0.7f, 0.5f, 0.3f), Yaw: 0.7f),
        _ => new(GoalKind.ReachPoint, feet + Vector3.UnitY * 0.75f, 0.45f),
    };

    private static void AddBounds(GroundNavigation map, List<CorpusQuestion> questions)
    {
        var options = map.Footprint.Options;
        float radius = map.AgentRadius;
        float z = (options.MinZ + options.MaxZ) * 0.5f;
        Vector3 from = AcceptedFeet(map)[0];
        float left = options.MinX + radius, right = options.MaxX - radius;
        Vector3[] ends = [new(options.MinX - options.CellSize, from.Y, z), new(left, from.Y, z),
            new(MathF.BitDecrement(right), from.Y, z), new(right, from.Y, z),
            new(options.MaxX + options.CellSize, from.Y, z)];
        foreach (var end in ends)
        {
            questions.Add(Check(QuestionKind.FootprintPoint, end, end));
            questions.Add(Check(QuestionKind.FootprintSegment, from, end));
            questions.Add(Check(QuestionKind.WalkSegment, from, end));
        }
        questions.Add(Check(QuestionKind.WalkSegment, from, from));
    }

    private static void AddHostile(string name, GroundNavigation map, List<CorpusQuestion> questions)
    {
        if (name == "flat")
        {
            var a = Feet(map, 0, 2, 2);
            questions.Add(Check(QuestionKind.WalkSegment, a, Feet(map, 0, 10, 2)));
            questions.Add(Check(QuestionKind.WalkSegment, a, Feet(map, 0, 9, 9)));
            questions.Add(Check(QuestionKind.WalkSegment, a, Feet(map, 0, 11, 5)));
            questions.Add(Path(a, MakeGoal(0, a)));
            questions.Add(Path(a, MakeGoal(2, Feet(map, 0, 13, 10)), small: true, straighten: true, slice: true));
            for (int x = 4; x <= 12; x++)
                for (int z = 3; z <= 8; z++)
                    questions.Add(Path(a, MakeGoal(0, Feet(map, 0, x, z)), straighten: true));
        }
        if (name == "separated")
        {
            var start = Feet(map, 0, 2, 2);
            var target = Feet(map, 0, 7, 2);
            questions.Add(Path(start, MakeGoal(0, target)));
            questions.Add(Path(start, MakeGoal(3, target), straighten: true, slice: true));
        }
        if (name == "marked") AddMarked(map, questions);
        foreach (var link in map.Graph.Links.Take(8))
        {
            var from = Feet(map, link.FromLayer, link.FromX, link.FromZ);
            var to = Feet(map, link.ToLayer, link.ToX, link.ToZ);
            questions.Add(Check(QuestionKind.WalkSegment, from, to));
            questions.Add(Path(from, MakeGoal(0, to), straighten: true));
            questions.Add(Path(from, MakeGoal(0, to), walkOnly: true, straighten: true));
        }
        if (name == "three-layers")
            questions.Add(Path(Feet(map, 0, 2, 2), MakeGoal(3, Feet(map, 2, 10, 4)), walkOnly: true,
                straighten: true, slice: true));
        if (name == "terrain-descent")
        {
            var from = new Vector3(-0.375f, 4, 0.125f);
            var to = new Vector3(1.375f, 0, 0.125f);
            questions.Add(Path(from, MakeGoal(0, to), straighten: true));
            questions.Add(Path(from, MakeGoal(0, to), Area, straighten: true));
        }
    }

    private static void AddMarked(GroundNavigation map, List<CorpusQuestion> questions)
    {
        var a = Feet(map, 0, 2, 2);
        var b = Feet(map, 0, 9, 5);
        var marked = Feet(map, 0, 4, 2);
        foreach (uint excluded in new[] { 0u, Area })
        {
            questions.Add(Check(QuestionKind.FootprintPoint, marked, marked, excluded));
            questions.Add(Check(QuestionKind.FootprintSegment, a, marked, excluded));
            questions.Add(Check(QuestionKind.WalkSegment, a, marked, excluded));
            questions.Add(Path(a, MakeGoal(1, b), excluded, straighten: true, slice: excluded == 0));
        }
        for (int x = 6; x <= 10; x++)
            for (int z = 1; z <= 7; z++)
                questions.Add(Path(a, MakeGoal(0, Feet(map, 0, x, z)), Area, straighten: true));
    }
}
