using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

public sealed class GroundCorpusTests(ITestOutputHelper output)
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

    [Fact]
    [Trait("Category", "Diagnostic")]
    public void RecordFixtures()
    {
        string? directory = Environment.GetEnvironmentVariable("KHAOZ_GROUND_CORPUS_WRITE");
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);
        foreach (string name in CorpusFixtures.Names)
        {
            var fixture = CorpusFixtures.Create(name);
            Write(Path.Combine(directory, name + Extension), fixture, FixtureQuestions.Create(name, fixture.Map));
        }
    }

    [Fact]
    [Trait("Category", "Diagnostic")]
    public void RecordRealMap()
    {
        string? bake = Environment.GetEnvironmentVariable("KHAOZ_GROUND_CORPUS_BAKE");
        string? directory = Environment.GetEnvironmentVariable("KHAOZ_GROUND_CORPUS_REAL_WRITE");
        if (string.IsNullOrEmpty(bake) && string.IsNullOrEmpty(directory)) return;
        if (string.IsNullOrEmpty(bake) || string.IsNullOrEmpty(directory))
            throw new InvalidOperationException("Set both KHAOZ_GROUND_CORPUS_BAKE and KHAOZ_GROUND_CORPUS_REAL_WRITE.");
        Directory.CreateDirectory(directory);
        var stopwatch = Stopwatch.StartNew();
        var map = RealCorpus.Load(bake);
        Write(Path.Combine(directory, "player" + Extension),
            new(map, map.Identity.Tuning), RealCorpus.Questions(map), narrowQuota: 4096, wideQuota: 24_576);
        output.WriteLine($"Loaded and recorded player in {stopwatch.Elapsed.TotalSeconds:F2} s.");
    }

    private void Write(string path, CorpusFixture fixture, CorpusQuestion[] questions, int narrowQuota = 31, int wideQuota = 193)
    {
        var results = new int[3];
        int certified = 0, observed = 0;
        using var stability = new CorpusReachStability(fixture.Map, narrowQuota, wideQuota);
        long bytes;
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                CorpusFile.Write(stream, fixture.Map, fixture.Tuning, questions, narrowQuota, wideQuota, (question, answer) =>
                {
                    stability.Check(question, observed++, answer);
                    if (answer is not RouteAnswer route) return;
                    results[(int)route.Status]++;
                    if (route.Certificate == 1) certified++;
                });
                bytes = stream.Length;
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        string counts = string.Join(", ", questions.GroupBy(q => q.Kind == QuestionKind.Path ? q.Goal.Kind.ToString()
            : q.Kind.ToString()).Select(group => $"{group.Key}={group.Count()}"));
        output.WriteLine($"{Path.GetFileName(path)} {bytes} bytes. {counts}. Complete/partial/unreachable " +
            $"{string.Join('/', results)}, certified={certified}, sliced={questions.Count(q => q.Slice)}.");
    }

    private static string ResourceName(string name) => ResourcePrefix + name + Extension;

    internal static void Compare(CorpusQuestion question, int index, CorpusAnswer expected, CorpusAnswer actual)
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
        Assert.True(oldRoute.Expanded == route.Expanded, $"{label}. Expanded: {oldRoute.Expanded} vs {route.Expanded}.");
        Assert.True(oldRoute.Certificate == route.Certificate, $"{label}. Certificate: {oldRoute.Certificate} vs {route.Certificate}.");
        Assert.True(oldRoute.Raw.SequenceEqual(route.Raw), $"{label}. Raw route changed.");
        Assert.True(oldRoute.Final.SequenceEqual(route.Final), $"{label}. Final route changed.");
        Assert.Equal(oldRoute.Slices.Length, route.Slices.Length);
        for (int i = 0; i < oldRoute.Slices.Length; i++)
        {
            Assert.Equal(oldRoute.Slices[i].Quota, route.Slices[i].Quota);
            Assert.True(oldRoute.Slices[i].ReadyCall == route.Slices[i].ReadyCall, $"{label}. Ready call changed.");
            Assert.True(oldRoute.Slices[i].Work.SequenceEqual(route.Slices[i].Work), $"{label}. Work by kind changed.");
        }
    }
}
