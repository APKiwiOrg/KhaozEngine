using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Navigation.ReferenceJudge;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Navigation;

/// <summary>The planner answers random questions like the reference search: route, kinds, layers, status, price and opened
/// cells, in one go and spread over calls.</summary>
public sealed class GridPathPlannerReferenceTests(ITestOutputHelper output)
{
    const int PointQuestions = 200;
    const int RegionQuestions = 100;

    public static TheoryData<string> Maps => new(JudgeMap.Names);

    [Theory]
    [MemberData(nameof(Maps))]
    public void RandomPointQuestionsGetTheReferenceAnswer(string name)
    {
        JudgeMap map = JudgeMap.Create(name);
        (GridPathPlanner planner, ReferenceGridPathPlanner reference) = Planners(map);
        var questions = new JudgeQuestions(map, 5);
        var answers = new JudgeAnswers();
        int seen = 0, pulled = 0, landed = 0;
        for (int i = 0; answers.NeedsMore(i, PointQuestions, "point"); i++)
        {
            JudgeQuestion question = questions.Next(region: false);
            ReferenceRoute expected = reference.Ask(question.Start, question.Goal, question.Radius, question.Budget);
            NavNativeRoute actual = planner.Ask(question.Start, question.Goal, question.Radius, question.Budget);

            Same(expected, actual, $"{name} {i} {question}");
            answers.Add(question.Shape, expected.Path);
            seen += expected.InSight ? 1 : 0;
            pulled += actual.Straightened ? 1 : 0;
            landed += expected.Path is { Status: NavPathStatus.Complete, Waypoints: [.., { Kind: NavWaypointKind.Drop }, _] } ? 1 : 0;
        }

        output.WriteLine($"{name}: {answers}, in sight {seen}, pulled {pulled}, walked from a landing {landed}");
        answers.RequireAll("point");
        Assert.Equal(map.Graph is null && map.Space.Links.Any(link => link.Kind == NavLinkKind.Drop), landed != 0);
        Assert.Equal(map.Graph is null, pulled != 0);
        // Below a price bound of one a cheap link could be shorter than the straight way.
        Assert.Equal(map.Graph is null && reference.PriceBound == 1d, seen != 0);
    }

    public static TheoryData<string> MapsWithHeights => new(JudgeMap.Names.Where(name => name != "flat"));

    [Theory]
    [MemberData(nameof(MapsWithHeights))]
    public void RandomRegionQuestionsGetTheReferenceAnswerAtAnyQuota(string name)
    {
        JudgeMap map = JudgeMap.Create(name);
        (GridPathPlanner planner, ReferenceGridPathPlanner reference) = Planners(map);
        var questions = new JudgeQuestions(map, 9);
        IIncrementalRegionPathPlanner incremental = planner;
        using PathPlanWorkspaces pool = incremental.CreateWorkspaces(1,
            new PathQueryBudget { MaxExpandedNodes = int.MaxValue, SnapRadius = float.MaxValue });
        var answers = new JudgeAnswers();
        for (int i = 0; answers.NeedsMore(i, RegionQuestions, JudgeQuestions.Shapes); i++)
        {
            JudgeQuestion question = questions.Next(region: true);
            string where = $"{name} {i} {question}";
            ReferenceRoute expected = reference.Ask(question.Start, question.Region!, question.Radius, question.Budget);
            Same(expected, planner.Ask(question.Start, question.Region!, question.Radius, question.Budget), where);

            Vector3 elsewhere = questions.Point();
            bool shares = reference.SharesStart(question.Start, elsewhere, question.Radius, question.Budget.SnapRadius);
            long units = Finish(1);
            Assert.Equal(units, Finish(64));

            long Finish(int quota)
            {
                using PathPlanRequest request = incremental.BeginPath(question.Start, question.Region!, question.Radius,
                    question.Budget, pool);
                int calls = 0;
                for (; request.State == PathPlanState.Pending; calls++)
                {
                    long before = request.WorkSpent;
                    request.Advance(new PathWorkBudget(quota));
                    Assert.InRange(request.WorkSpent - before, request.State == PathPlanState.Pending ? 1 : 0,
                        Math.Max(quota, PathPlanningConfig.MinimumQuotaUnits));
                }
                int most = quota - PathPlanningConfig.MinimumQuotaUnits + 1;
                if (most > 0) Assert.True(calls <= Math.Max(1, (request.WorkSpent + most - 1) / most), $"{where}: {calls} calls");
                Assert.True(Text(expected.Path) == Text(request.Result!), $"{where} at {quota}");
                Assert.Equal(shares, request.StartsFrom(elsewhere));
                return request.WorkSpent;
            }

            answers.Add(question.Shape, expected.Path);
        }

        output.WriteLine($"{name}: {answers}");
        answers.RequireAll(JudgeQuestions.Shapes);
    }

    static (GridPathPlanner Planner, ReferenceGridPathPlanner Reference) Planners(JudgeMap map)
        => map.Graph is { } graph ? (new(map.Space, graph), new(map.Space, graph)) : (new(map.Space), new(map.Space));

    // The reference knows no refusal before a search, so it opens cells where a certified answer opens none.
    static void Same(ReferenceRoute expected, NavNativeRoute actual, string where)
    {
        Assert.True(Text(expected.Path) == Text(actual.Path), $"{where}\nreference {Text(expected.Path)}\nplanner   {Text(actual.Path)}");
        Assert.True(expected.Price == actual.Price, $"{where}: price {actual.Price}, reference {expected.Price}");
        Assert.True((actual.Certified ? 0 : expected.Expanded) == actual.Expanded,
            $"{where}: opened {actual.Expanded}, reference {expected.Expanded}");
    }

    static string Text(NavPath path) => path.Status + string.Concat(path.Waypoints.Select(step =>
        $" ({BitConverter.SingleToInt32Bits(step.Position.X):x} {BitConverter.SingleToInt32Bits(step.Position.Y):x} {step.Layer} {step.Kind})"));
}
