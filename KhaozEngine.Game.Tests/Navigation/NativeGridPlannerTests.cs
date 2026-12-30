using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Navigation.NativeJudge;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Navigation;

/// <summary>The native search answers every question like the managed one: route, kinds, layers, status, price, opened
/// cells and, spread over calls, the units and the number of calls.</summary>
public sealed class NativeGridPlannerTests(ITestOutputHelper output)
{
    const int PointQuestions = 200;
    const int RegionQuestions = 100;

    public static TheoryData<string> Maps => new(JudgeMap.Names);

    [Theory]
    [MemberData(nameof(Maps))]
    public void RandomPointQuestionsGetTheManagedAnswer(string name)
    {
        JudgeMap map = JudgeMap.Create(name);
        (GridPathPlanner managed, NativeGridPlanner native) = Planners(map);
        JudgePrices? prices = map.Rounds ? null : new(map);
        var questions = new JudgeQuestions(map, 5);
        var answers = new JudgeAnswers();
        int seen = 0, pulled = 0;
        for (int i = 0; answers.NeedsMore(i, PointQuestions, "point"); i++)
        {
            JudgeQuestion question = questions.Next(region: false);
            var before = managed.SynchronousWorkForTests;
            NavPath expected;
            try
            {
                expected = managed.FindPath(question.Start, question.Goal, question.Radius, question.Budget);
            }
            catch (IndexOutOfRangeException)
            {
                // A start that rounds past the last cell of all layers breaks the managed search. The native one refuses it.
                Assert.True(map.Rounds);
                Assert.Equal(NavPathStatus.Unreachable, native.FindPath(question.Start, question.Goal, question.Radius, question.Budget).Status);
                answers.Add("lost");
                continue;
            }
            var after = managed.SynchronousWorkForTests;
            NavNativeRoute actual = native.Ask(question.Start, question.Goal, question.Radius, question.Budget);

            Same(expected, actual.Path, $"{name} {i} {question}");
            Assert.Equal(after.Expanded - before.Expanded, actual.Expanded);
            Assert.Equal(after.Certificates - before.Certificates, actual.Certified ? 1 : 0);
            bool inSight = expected.Status == NavPathStatus.Complete && actual.Expanded == 0;
            if (inSight && prices is not null)
            {
                Vector2 from = prices.Cell(question.Start, question).Position, to = expected.Waypoints[0].Position;
                double dx = (double)from.X - to.X, dz = (double)from.Y - to.Y;
                Assert.Equal(Math.Sqrt(dx * dx + dz * dz), actual.Price);
            }
            else if (expected.Status == NavPathStatus.Unreachable)
                Assert.Equal(0d, actual.Price);
            else if (prices is not null)
                Assert.Equal(prices.Of(question, expected, actual.Expanded), actual.Price);

            answers.Add(question.Shape, expected);
            seen += inSight ? 1 : 0;
            pulled += actual.Straightened ? 1 : 0;
        }

        output.WriteLine($"{name}: {answers}, in sight {seen}, pulled {pulled}");
        answers.RequireAll("point");
        Assert.Equal(map.Graph is null, pulled != 0);
        // Below a bound of one a cheap link could be shorter than the straight way.
        Assert.Equal(map.Graph is null && managed.SpatialBoundScaleForTests == 1d, seen != 0);
    }

    public static TheoryData<string> MapsWithHeights => new(JudgeMap.Names.Where(name => name != "flat"));

    [Theory]
    [MemberData(nameof(MapsWithHeights))]
    public void RandomRegionQuestionsGetTheManagedAnswerUnitsAndCalls(string name)
    {
        JudgeMap map = JudgeMap.Create(name);
        (GridPathPlanner managed, NativeGridPlanner native) = Planners(map);
        JudgePrices? prices = map.Rounds ? null : new(map);
        var questions = new JudgeQuestions(map, 9);
        var largest = new PathQueryBudget { MaxExpandedNodes = int.MaxValue, SnapRadius = float.MaxValue };
        using PathPlanWorkspaces managedPool = ((IIncrementalRegionPathPlanner)managed).CreateWorkspaces(1, largest with { MaxExpandedNodes = 100_000 });
        using PathPlanWorkspaces nativePool = ((IIncrementalRegionPathPlanner)native).CreateWorkspaces(1, largest);
        var answers = new JudgeAnswers();
        for (int i = 0; answers.NeedsMore(i, RegionQuestions, JudgeQuestions.Shapes); i++)
        {
            JudgeQuestion question = questions.Next(region: true);
            string where = $"{name} {i} {question}";
            var before = managed.SynchronousWorkForTests;
            NavPath expected;
            try
            {
                expected = managed.FindPath(question.Start, question.Region!, question.Radius, question.Budget);
            }
            catch (IndexOutOfRangeException)
            {
                Assert.True(map.Rounds);
                Assert.Equal(NavPathStatus.Unreachable, native.FindPath(question.Start, question.Region!, question.Radius, question.Budget).Status);
                answers.Add("lost");
                continue;
            }
            var after = managed.SynchronousWorkForTests;
            NavNativeRoute actual = native.Ask(question.Start, question.Region!, question.Radius, question.Budget);
            Same(expected, actual.Path, where);
            Assert.Equal(after.Expanded - before.Expanded, actual.Expanded);
            Assert.Equal(after.Certificates - before.Certificates, actual.Certified ? 1 : 0);
            if (prices is not null) Assert.Equal(prices.Of(question, expected, actual.Expanded), actual.Price);

            Vector3 elsewhere = questions.Point();
            foreach (int quota in new[] { 1, 64 })
            {
                var theirs = Finish(managed, managedPool, question, quota, elsewhere);
                var ours = Finish(native, nativePool, question, quota, elsewhere);
                Same(expected, ours.Path, $"{where} at {quota}");
                Assert.Equal((theirs.Units, theirs.Calls, theirs.Starts), (ours.Units, ours.Calls, ours.Starts));
            }

            answers.Add(question.Shape, expected);
        }

        output.WriteLine($"{name}: {answers}");
        answers.RequireAll(JudgeQuestions.Shapes);
    }

    static (GridPathPlanner Managed, NativeGridPlanner Native) Planners(JudgeMap map)
        => map.Graph is { } graph ? (new(map.Space, graph), new(graph)) : (new(map.Space), new(map.Space));

    static (NavPath Path, long Units, int Calls, bool Starts) Finish(IIncrementalRegionPathPlanner planner,
        PathPlanWorkspaces pool, JudgeQuestion question, int quota, Vector3 elsewhere)
    {
        using PathPlanRequest request = planner.BeginPath(question.Start, question.Region!, question.Radius, question.Budget, pool);
        int calls = 0;
        for (; request.State == PathPlanState.Pending; calls++) request.Advance(new PathWorkBudget(quota));
        return (request.Result!, request.WorkSpent, calls, request.StartsFrom(elsewhere));
    }

    static void Same(NavPath expected, NavPath actual, string where)
        => Assert.True(Text(expected) == Text(actual), $"{where}\nmanaged {Text(expected)}\nnative  {Text(actual)}");

    static string Text(NavPath path) => path.Status + string.Concat(path.Waypoints.Select(step =>
        $" ({BitConverter.SingleToInt32Bits(step.Position.X):x} {BitConverter.SingleToInt32Bits(step.Position.Y):x} {step.Layer} {step.Kind})"));
}
