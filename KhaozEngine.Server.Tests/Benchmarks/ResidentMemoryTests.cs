using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Benchmarks.Items;
using Xunit;

namespace KhaozEngine.Tests.Benchmarks;

/// <summary>The instrument every memory budget is read through, measured in a process of its own.</summary>
public sealed class ResidentMemoryTests(ResidentMemoryTests.CheckRun run) : IClassFixture<ResidentMemoryTests.CheckRun>
{
    /// <summary>What two readings may disagree by with nothing retained between them.</summary>
    const long NoiseBytes = 4L * ResidentMemoryCheck.BlockBytes;

    [Fact]
    public void Retaining_a_known_live_set_moves_the_reading_up() => AssertMoved(ResidentMemoryCheck.LiveSet);

    // https://github.com/APKiwiOrg/KhaozEngine/issues/1043
    [Fact]
    public void Free_large_object_heap_space_left_by_earlier_work_does_not_absorb_a_retention() => AssertMoved(ResidentMemoryCheck.LargeObjectGaps);

    // https://github.com/APKiwiOrg/KhaozEngine/issues/1018
    [Fact]
    public void A_region_the_collector_hands_back_between_the_readings_does_not_turn_a_retention_negative() => AssertMoved(ResidentMemoryCheck.ReturnedRegion);

    [Fact]
    public void Two_readings_with_nothing_retained_between_them_agree() => AssertMoved(ResidentMemoryCheck.NothingRetained);

    void AssertMoved(string name)
    {
        Assert.True(run.Steps.TryGetValue(name, out ResidentMemoryStep step), $"The check printed no step '{name}'.\n{run.Output}");
        Assert.InRange(step.MeasuredBytes, step.ExpectedBytes - NoiseBytes, step.ExpectedBytes + NoiseBytes);
    }

    public sealed class CheckRun : IAsyncLifetime
    {
        internal IReadOnlyDictionary<string, ResidentMemoryStep> Steps { get; private set; } = null!;

        internal string Output { get; private set; } = "";

        public async Task InitializeAsync()
        {
            BenchmarkRun run = await BenchmarkProcess.RunAsync("--resident-memory-check");
            Assert.True(run.ExitCode == 0, $"The check ended with {run.ExitCode}.\n{run.Output}\n{run.Error}");
            Output = run.Output;
            Steps = run.Output.Split('\n').Where(line => line.StartsWith(ResidentMemoryCheck.Prefix, StringComparison.Ordinal))
                .Select(line => JsonSerializer.Deserialize<ResidentMemoryStep>(line[ResidentMemoryCheck.Prefix.Length..]))
                .ToDictionary(step => step.Name);
        }

        public Task DisposeAsync() => Task.CompletedTask;
    }
}
