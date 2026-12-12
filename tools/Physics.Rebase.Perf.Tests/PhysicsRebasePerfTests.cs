using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Physics;

public sealed class PhysicsRebasePerfTests(ITestOutputHelper output)
{
    /// <summary>Bounds the median rebase cost on a warmed resident Jolt world to three steps.</summary>
    [Fact]
    public void Rebase_StaysWithinThreeSteps()
    {
        // Refuse accidental local execution. Build locally, measure only in the dedicated hosted workflow.
        Assert.Equal("true", Environment.GetEnvironmentVariable("GITHUB_ACTIONS"));
        Assert.Equal("physics-rebase-perf", Environment.GetEnvironmentVariable("GITHUB_WORKFLOW"));
        string summaryPath = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") ?? "";
        Assert.False(string.IsNullOrWhiteSpace(summaryPath));
        using IPhysicsWorld world = PhysicsRebaseResidentWorld.CreateWarmed();
        var steps = new double[5];
        var rebases = new double[5];
        // Pair rebase and step samples so both measurements experience similar runner load.
        for (int i = 0; i < steps.Length; i++)
        {
            long beforeStep = Stopwatch.GetTimestamp();
            world.Step(1f / 60f);
            long afterStep = Stopwatch.GetTimestamp();
            world.Rebase(PhysicsRebaseResidentWorld.Shift);
            world.Rebase(Vector3.Zero);
            long afterRebase = Stopwatch.GetTimestamp();
            steps[i] = Stopwatch.GetElapsedTime(beforeStep, afterStep).TotalSeconds;
            rebases[i] = Stopwatch.GetElapsedTime(afterStep, afterRebase).TotalSeconds / 2d;
        }
        PhysicsRebaseTimingResult result = PhysicsRebaseTiming.Summarize(steps, rebases);
        string diagnostics = world is JoltPhysicsWorld jolt ? Profile(jolt) : "";
        // Publish before the assertion so regressions retain the ratio and each original paired sample.
        File.AppendAllText(summaryPath, result.Summary + diagnostics);
        if (world is JoltPhysicsWorld) output.WriteLine(result.Summary + diagnostics);
        Assert.True(result.Passed, result.Summary);
    }

    private static string Profile(JoltPhysicsWorld world)
    {
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        JoltRebaseProfile profile;
        try
        {
            profile = world.ProfileRebase(PhysicsRebaseResidentWorld.Shift);
        }
        catch (Exception exception)
        {
            return $"\nJolt rebase profile unavailable ({exception.GetType().Name}).\n";
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        string placement = profile.PlacedEvidence == 0
            ? FormattableString.Invariant($"| Managed inventory rebuild, placement and index refresh | {Ms(profile.MatchedInventory, profile.StagedEvidence):F6} |")
            : FormattableString.Invariant($"| Managed placement | {Ms(profile.MatchedInventory, profile.PlacedEvidence):F6} |\n| Managed index refresh | {Ms(profile.PlacedEvidence, profile.StagedEvidence):F6} |");
        return FormattableString.Invariant($"""


            ### Jolt profile after the five timed samples

            | Phase | ms |
            | --- | ---: |
            | Native preview and leaf readback | {Ms(profile.Started, profile.Previewed):F6} |
            | Inventory match | {Ms(profile.Previewed, profile.MatchedInventory):F6} |
            {placement}
            | Native commit, broadphase and tick readback | {Ms(profile.StagedEvidence, profile.CommittedNative):F6} |
            | Managed publication | {Ms(profile.CommittedNative, profile.PublishedEvidence):F6} |

            Managed allocation on the calling thread {allocated} B. Process GC collections by generation {GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2}.
            Inventory leaves rebuilt {profile.Work.InventoryLeaves}. Full placements {profile.Work.FullPlacements}. Visible processors {Environment.ProcessorCount}.

            """);
    }

    private static double Ms(long start, long end) => Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
}
