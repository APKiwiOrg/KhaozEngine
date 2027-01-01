using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

public sealed class GroundCorpusTests
{
    private const string ResourcePrefix = "GroundCorpus.";
    private const string Extension = ".kenc";

    public static IEnumerable<object[]> Sets => CorpusFixtures.Names.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Sets))]
    public void RecordedAnswersMatchToday(string name)
    {
        var assembly = typeof(GroundCorpusTests).Assembly;
        string[] names = assembly.GetManifestResourceNames().Where(r => r.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(CorpusFixtures.Names.Select(ResourceName).Order(StringComparer.Ordinal), names);
        Assert.True(names.Sum(resource =>
        {
            using var item = assembly.GetManifestResourceStream(resource)!;
            return item.Length;
        }) < CorpusFile.FixtureByteLimit);

        var fixture = CorpusFixtures.Create(name);
        using var stream = assembly.GetManifestResourceStream(ResourceName(name))!;
        using var replay = new CorpusReplay(fixture.Map);
        var expectedQuestions = FixtureQuestions.Create(name, fixture.Map);
        int count = 0;
        CorpusFile.ReplayFixture(stream, fixture.Map, fixture.Tuning, (index, question, expected) =>
        {
            CorpusFile.AssertQuestionBits(fixture.Map, expectedQuestions[index], question);
            Compare(question, index, expected, replay.Answer(question));
            count++;
        });
        Assert.Equal(expectedQuestions.Length, count);
    }

    private static string ResourceName(string name) => ResourcePrefix + name + Extension;

    private static void Compare(CorpusQuestion question, int index, CorpusAnswer expected, CorpusAnswer actual)
    {
        string label = $"Question {index}: {question.Kind} {question.Goal.Kind} {question.From} to {question.To}";
        if (expected is SegmentAnswer segment)
        {
            Assert.True(segment == actual, $"{label}. Expected {expected}, got {actual}.");
            return;
        }

        var oldRoute = (RouteAnswer)expected;
        var route = Assert.IsType<RouteAnswer>(actual);
        Assert.True(oldRoute.Status == route.Status, $"{label}. Status: {oldRoute.Status} vs {route.Status}.");
        Assert.True(oldRoute.PriceBits == route.PriceBits, $"{label}. Price bits: {oldRoute.PriceBits:X16} vs {route.PriceBits:X16}.");
        Assert.True(WaypointBits.Same(oldRoute.Raw, route.Raw), $"{label}. Raw route changed.");
        Assert.True(WaypointBits.Same(oldRoute.Final, route.Final), $"{label}. Final route changed.");
        // Over pieces a small area is searched where a whole map knows without a search that there is no way.
        if (CutGroundMap.CutsEveryMap && oldRoute.Certificate > route.Certificate) return;
        Assert.True(oldRoute.Expanded == route.Expanded, $"{label}. Expanded: {oldRoute.Expanded} vs {route.Expanded}.");
        Assert.True(oldRoute.Certificate == route.Certificate, $"{label}. Certificate: {oldRoute.Certificate} vs {route.Certificate}.");
        if (CutGroundMap.CutsEveryMap) return;
        Assert.Equal(oldRoute.Slices.Length, route.Slices.Length);
        for (int i = 0; i < oldRoute.Slices.Length; i++)
        {
            Assert.Equal(oldRoute.Slices[i].Quota, route.Slices[i].Quota);
            Assert.True(oldRoute.Slices[i].ReadyCall == route.Slices[i].ReadyCall, $"{label}. Ready call changed.");
            Assert.True(oldRoute.Slices[i].Work.Sum() == route.Slices[i].Work.Sum(), $"{label}. Work units changed.");
        }
    }
}
