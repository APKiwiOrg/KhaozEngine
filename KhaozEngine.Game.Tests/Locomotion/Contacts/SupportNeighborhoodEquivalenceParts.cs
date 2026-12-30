using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Locomotion.Contacts;

// One class per generator, because xUnit runs the cases of one class one after another.
public sealed class PolyhedraSupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
    : SupportNeighborhoodEquivalenceTests(output, "poly");

public sealed class MeshSupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
    : SupportNeighborhoodEquivalenceTests(output, "mesh");

public sealed class CurvedSupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
    : SupportNeighborhoodEquivalenceTests(output, "curved");

public sealed class FanSupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
    : SupportNeighborhoodEquivalenceTests(output, "fan");

public sealed class FeatureSupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
    : SupportNeighborhoodEquivalenceTests(output, "feature");

/// <summary>Holds the parts to the whole frozen set and the generators to every original question.</summary>
public class SupportNeighborhoodEquivalenceCoverageTests
{
    [Fact]
    public void PartsCoverEveryFrozenRowOnce()
    {
        // xUnit looks for tests in the exported types alone, so a part that is not public would never run.
        string[] generators = typeof(SupportNeighborhoodEquivalenceTests).Assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && type.IsSubclassOf(typeof(SupportNeighborhoodEquivalenceTests)))
            .Select(type => ((SupportNeighborhoodEquivalenceTests)Activator.CreateInstance(type, [null])!).Generator)
            .ToArray();

        Assert.Equal(1952, SupportEquivalenceQueryAnchors.FrozenRows.Count);
        AssertCovered(SupportEquivalenceQueryAnchors.FrozenRows);
        AssertCovered(BepuCutoverBaseline.SupportRows.Value.Keys);
        string[] recorded = File.ReadAllLines(SupportEquivalenceFields.Fixture("support-equivalence.txt"));
        string[] exact = File.ReadAllLines(SupportEquivalenceFields.Fixture("support-jolt-exact-ids.txt"));
        AssertCovered(recorded);
        AssertCovered(exact);
        // A part sees only the order within its own rows.
        Assert.Equal(SupportEquivalenceQueryAnchors.FrozenRows, recorded.Select(line => line[..line.IndexOf(' ')]));
        Assert.Equal(exact.Order(StringComparer.Ordinal), exact);
        AssertCovered(File.ReadAllLines(SupportEquivalenceFields.Fixture("support-bepu-refusal-ids.txt")));
        Assert.Equal(BepuCutoverBaseline.HistoricalRows.Value.Keys.Order(StringComparer.Ordinal),
            generators.SelectMany(SupportEquivalenceQueryAnchors.HistoricalScenesOf).Order(StringComparer.Ordinal));

        void AssertCovered(IReadOnlyCollection<string> rows) => Assert.Equal(rows.Order(StringComparer.Ordinal),
            generators.SelectMany(generator => SupportEquivalenceQueryAnchors.RowsOf(generator, rows))
                .Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SupportEquivalenceAnchorsKeepEveryOriginalQueryBit(bool frozenHistory)
    {
        var anchors = new SupportEquivalenceQueryAnchors(verifyOnly: true, frozenHistory: frozenHistory);
        anchors.GenerateScenes((_, _, _) => { });
        anchors.Complete();
    }
}
