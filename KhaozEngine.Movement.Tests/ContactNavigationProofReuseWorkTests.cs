using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement;

public sealed class ContactNavigationProofReuseWorkTests(ContactNavigationProofReuseWorkTests.Measurements measurements,
    ITestOutputHelper output) : IClassFixture<ContactNavigationProofReuseWorkTests.Measurements>
{
    internal sealed record Target(int Volumes, int Avoided, int EdgeSteps, int Holds, int Find, int FindMemoHits);

    internal static readonly IReadOnlyDictionary<string, Target> Targets = new Dictionary<string, Target>
    {
        // Directed supported-pose rounding (#1647 I2) changed exact memo operands. Semantic parity holds.
        ["low-lip-bank"] = new(8108, 2356, 4032, 328, 12200, 4092),
        ["deck-over-ground"] = new(16024, 7944, 8064, 656, 24208, 8184),
        ["wade-only-pool"] = new(24752, 12308, 12416, 548, 37276, 12524),
        ["rebased-origin"] = new(8108, 3940, 4032, 328, 12200, 4092),
        ["mixed-legacy-contact"] = new(8012, 3972, 4032, 328, 12104, 4092),
        ["stair-accepted-refused"] = new(4116, 1259, 1686, 17, 5827, 1711),
        ["multi-layer-row-bands"] = new(10379, 5286, 6076, 80, 20612, 10233),
        // Directed supported-pose rounding (#1647 I2) changed exact memo operands. Semantic parity holds.
        ["wide-lip-576"] = new(69532, 29144, 34992, 2888, 104984, 35452),
        ["single-flat"] = new(5, 0, 0, 0, 6, 1),
    };

    public static IEnumerable<object[]> Matrix => Targets.Keys.SelectMany(fixture =>
        ContactNavigationProofReuseBaselineTests.Degrees(fixture).Select(degree => new object[] { fixture, degree }));

    public static IEnumerable<object[]> Workers => Matrix.Where(row => (int)row[1] > 1);

    [Theory]
    [MemberData(nameof(Workers))]
    public void EveryModePreservesSerialWorkAcrossWorkerAssignments(string fixture, int degree)
    {
        var serial = measurements.Get(fixture, 1);
        var measured = measurements.Get(fixture, degree);
        Write(fixture, degree, measured);
        for (int mode = 0; mode < measured.Length; mode++)
        {
            Assert.Equal(serial[mode].File, measured[mode].File);
            Assert.Equal(WorkCounts(serial[mode].Counts), WorkCounts(measured[mode].Counts));
            Assert.Equal(serial[mode].FindTrace, measured[mode].FindTrace);
            Assert.Equal(serial[mode].Routes, measured[mode].Routes);
            Assert.Equal(serial[mode].Retention, measured[mode].Retention);
        }
    }

    // Source sessions end before another source, band or phase. No work in this projection depends on which
    // worker claimed a source. First pins and shared world-form construction are deliberately outside it.
    static long[] WorkCounts(SupportQueryCounts c) => [c.Find, c.FindMemoHits, c.Volumes, c.Proposals,
        c.FootprintReuseHits, c.FootprintReuseMisses, c.FootprintReuseStores, c.FootprintReuseBudgetSkips,
        c.EdgeSteps, c.InitialHoldReuseHits, c.AnalyticSamples, c.Bindings];

    [Theory]
    [MemberData(nameof(Matrix))]
    public void CombinedModeSavesOnlyCertifiedInitialHolds(string fixture, int degree)
    {
        var measured = measurements.Get(fixture, degree);
        // Print before assertions too, so a failed target still leaves the honest measured counters.
        Write(fixture, degree, measured);
        var reference = measured[0];
        var combined = measured[1];
        Assert.Equal(reference.File, combined.File);
        Assert.Equal(ContactNavigationProofReuseBaselineTests.Phases(fixture), reference.Phases);
        if (fixture != "single-flat") Assert.True(combined.Counts.InitialHoldReuseHits > 0);
        Assert.Equal(reference.Counts.EdgeSteps - combined.Counts.InitialHoldReuseHits, combined.Counts.EdgeSteps);
        Assert.Equal(combined.Counts.Find, combined.Counts.FindMemoHits + combined.Counts.Volumes + combined.Counts.FootprintReuseHits);
        Assert.Equal(2 * combined.Counts.Volumes, combined.Counts.Proposals);
        Assert.True(combined.Counts.Volumes <= reference.Counts.Volumes);
        foreach (var result in measured) Bounded(result.Retention);
        if (fixture == "single-flat")
        {
            Assert.All(measured, result => Assert.Equal(5, result.Counts.Volumes));
            Assert.All(measured, result => Assert.Equal(0, result.Counts.EdgeSteps));
            Assert.All(measured, result => Assert.Equal(0, result.Counts.InitialHoldReuseHits));
        }
    }

    static void Bounded(SupportProofReuseRetention retention)
    {
        Assert.InRange(retention.PeakKeys, 0, 512);
        Assert.InRange(retention.PeakBytes, 0, 2 * 1024 * 1024);
        Assert.Equal(0, retention.Keys);
        Assert.Equal(0, retention.Bytes);
    }

    void Write(string fixture, int degree, Result[] results)
    {
        for (int mode = 0; mode < results.Length; mode++)
        {
            var result = results[mode];
            var c = result.Counts;
            output.WriteLine($"WORK {fixture} degree={degree} stableHolds={mode == 1} " +
                $"Find={c.Find} ObservedFinds={result.ObservedFinds} FindMemoHits={c.FindMemoHits} Volumes={c.Volumes} Proposals={c.Proposals} " +
                $"Hits={c.FootprintReuseHits} Misses={c.FootprintReuseMisses} Stores={c.FootprintReuseStores} " +
                $"BudgetSkips={c.FootprintReuseBudgetSkips} EdgeSteps={c.EdgeSteps} Holds={c.InitialHoldReuseHits} " +
                $"Keys={result.Retention.Keys} Bytes={result.Retention.Bytes} " +
                $"PeakKeys={result.Retention.PeakKeys} PeakBytes={result.Retention.PeakBytes}");
        }
    }

    internal sealed record Result(byte[] File, SupportQueryCounts Counts, SupportProofReuseRetention Retention,
        int ObservedFinds, string FindTrace, SupportRouteCounts Routes, (int Captured, int Layers, int Links) Phases);

    // Share observations, never physics state or mutable reuse sessions. Each named configuration builds once.
    public sealed class Measurements
    {
        readonly ConcurrentDictionary<(string Fixture, int Degree), Lazy<Result[]>> _results = new();
        internal Result[] Get(string fixture, int degree) => _results.GetOrAdd((fixture, degree), key =>
            new(() => Measure(key.Fixture, key.Degree), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

        static Result[] Measure(string fixture, int degree)
        {
            var results = new List<Result>(2);
            foreach (ContactNavigationReuseMode mode in new[] { ContactNavigationReuseMode.Off, ContactNavigationReuseMode.Combined })
            {
                var finds = new ConcurrentQueue<string>();
                Action<SupportFindObservation> observe = observation => finds.Enqueue(FindBits(observation));
                var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true) with { Find = observe });
                var priorWorkerObserver = WorkerDiagnostics.ExchangeFindObserver(observe);
                try
                {
                    var bake = ContactNavigationReuseFixture.Build(fixture, mode, degree);
                    SupportQueryCounts counts = SupportQueryDiagnostics.Snapshot();
                    Assert.Equal(counts.Find, finds.Count);
                    NavSpace space = bake.Bake.GetProfile(bake.Expectation.Profiles[^1].Name).Graph.Space;
                    results.Add(new(GroundNavigationBakeRoundTripTests.Write(bake.Bake), counts,
                        SupportQueryDiagnostics.Retention, finds.Count, Digest(finds.Order(StringComparer.Ordinal)),
                        SupportQueryDiagnostics.Routes,
                        (space.Layers[0].Height, space.Layers.Sum(layer => layer.Height), space.Links.Count)));
                }
                finally
                {
                    WorkerDiagnostics.ExchangeFindObserver(priorWorkerObserver);
                    SupportQueryDiagnostics.Exchange(prior);
                }
            }
            return results.ToArray();
        }

        static string Digest(IEnumerable<string> lines)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> bytes = stackalloc byte[128];
            ReadOnlySpan<byte> separator = [10];
            foreach (string line in lines)
            {
                int count = Encoding.ASCII.GetBytes(line.AsSpan(), bytes);
                hash.AppendData(bytes[..count]);
                hash.AppendData(separator);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }

        static string FindBits(SupportFindObservation value) => string.Join(",", new[] { value.Axis.X, value.Axis.Y,
            value.FeetY, value.Radius, value.ReachUp, value.ReachDown, value.CosMaxSlope, value.Height, value.HeightError }
            .Select(number => BitConverter.SingleToInt32Bits(number).ToString("x8"))) + "," + value.Status;
    }
}
