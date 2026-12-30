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
                straighten: i % 2 == 0, slice: name != "aquatic" && excluded == 0 && goal.Kind != GoalKind.Point));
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
            var target = Feet(map, 0, 4, 2);
            questions.Add(Path(a, MakeGoal(0, target), expansionLimit: 3));
            questions.Add(Path(a, MakeGoal(0, target), expansionLimit: 2));
            Vector3 offset = new(0.125f, 0f, -0.25f);
            Vector3 otherOffset = new(-0.25f, 0f, 0.125f);
            questions.Add(Path(a + offset, MakeGoal(0, a + otherOffset), straighten: true));
            questions.Add(Path(a + offset, MakeGoal(0, target + otherOffset), straighten: true));
        }
        if (name == "separated")
        {
            var start = Feet(map, 0, 2, 2);
            var target = Feet(map, 0, 7, 2);
            questions.Add(Path(start, MakeGoal(0, target)));
            questions.Add(Path(start, MakeGoal(3, target), straighten: true, slice: true));
        }
        if (name == "marked") AddMarked(map, questions);
        AddBoundaries(name, map, questions);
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

    private static void AddBoundaries(string name, GroundNavigation map, List<CorpusQuestion> questions)
    {
        switch (name)
        {
            case "directed":
                Vector3 from = new(1.5f, 0f, 1.5f), to = new(3.5f, 0f, 3.5f);
                questions.Add(Check(QuestionKind.WalkSegment, from, to));
                questions.Add(Check(QuestionKind.WalkSegment, to, from));
                questions.Add(Path(from, MakeGoal(0, to)));
                questions.Add(Path(to, MakeGoal(0, from)));
                break;
            case "companion":
                Vector3 start = Feet(map, 0, 3, 3), goal = Feet(map, 0, 4, 4);
                questions.Add(Check(QuestionKind.FootprintSegment, start, goal, Area));
                questions.Add(Path(start, MakeGoal(0, goal), Area));
                break;
            case "two-layers":
                var stacked = new Vector3(2.5f, 2f, 2.5f);
                var below = stacked with { Y = MathF.BitDecrement(stacked.Y) };
                questions.Add(Check(QuestionKind.FootprintPoint, stacked, stacked, NavAreaFootprintRowsTests.UpperArea));
                questions.Add(Check(QuestionKind.FootprintPoint, below, below, NavAreaFootprintRowsTests.UpperArea));
                Vector3 under = Feet(map, 0, 6, 6);
                questions.Add(Check(QuestionKind.FootprintPoint, under, under));
                break;
            case "drop":
                Vector3 upper = Feet(map, 0, 1, 1);
                questions.Add(Check(QuestionKind.WalkSegment, upper with { Y = MathF.BitDecrement(4.4f) }, upper));
                break;
            case "resting-height":
                Vector3 midpoint = new(1.5f, 0.125f, 1.5f);
                questions.Add(Check(QuestionKind.WalkSegment, midpoint, Feet(map, 0, 3, 1)));
                questions.Add(Path(midpoint, MakeGoal(0, Feet(map, 0, 3, 1))));
                break;
            case "negative-origin":
                var signed = new Vector3(-0f, -0f, -0f);
                questions.Add(Check(QuestionKind.FootprintSegment, signed, new Vector3(0f, 0f, -2.5f)));
                break;
            case "aquatic":
                float floatY = -map.Identity.Tuning.SwimSurfaceSubmersionFraction * map.AgentHeight;
                Vector3 waterStart = new(-1.375f, floatY, 0.125f), waterGoal = new(1.375f, floatY, 0.125f);
                questions.Add(Check(QuestionKind.FootprintPoint, waterStart, waterStart));
                questions.Add(Check(QuestionKind.FootprintSegment, waterStart, waterGoal));
                questions.Add(Check(QuestionKind.WalkSegment, waterStart, waterGoal));
                questions.Add(Path(waterStart, MakeGoal(0, waterGoal), straighten: true));
                questions.Add(Path(waterStart, MakeGoal(1, waterGoal), straighten: true, slice: true));
                break;
        }
    }

    private static void AddMarked(GroundNavigation map, List<CorpusQuestion> questions)
    {
        var a = Feet(map, 0, 2, 2);
        var b = Feet(map, 0, 9, 5);
        var marked = Feet(map, 0, 4, 2);
        foreach (float z in new[] { 1.75f, MathF.BitDecrement(1.75f) })
            questions.Add(Check(QuestionKind.FootprintSegment, new(3.5f, 0f, z), new(5.5f, 0f, z), Area));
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
