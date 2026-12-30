// The neighborhood cost task's equivalence proof. The neighborhood rows were recorded from the code before the
// support neighborhood was made allocation free and its join pass pruned. Each row holds one digest per question:
// the neighborhood status, every element field bit for bit, the whole join matrix and the certified contributions, or
// for a feature row the whole closest-feature result and its incident faces. A changed bit anywhere changes the
// digest. Poses follow the brute force oracle rows: random boxes, hulls, meshes and curved solids under random
// rotations with the probe placed against a surface point, then dense fans and closest-feature queries.
// Every row is platform independent. No input passes through a live sweep, whose contact distances differ in the last
// bits between x64 and arm64, or through MathF trigonometry, which differs between platform maths libraries. Scene
// coordinates come from exact arithmetic, and the slope limit is a literal.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public abstract partial class SupportNeighborhoodEquivalenceTests(ITestOutputHelper output, string generator)
{
    internal string Generator => generator;

    [Fact, Trait("Category", "NativePhysics")]
    public void NeighborhoodsAndSupportMatchTheRecordedFixture()
    {
        var lines = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors();
        anchors.GenerateScenes(generator, (query, scene, lease) =>
        {
            SupportFeatureCorrespondence? correspondence = scene.CandidateHandle.HasValue
                ? SupportFeatureCorrespondence.FromEntries(BepuCutoverBaseline.SupportRows.Value[query.Row].Correspondence)
                : null;
            lines.Add(SupportEquivalenceFields.Read(query, scene.Receiver, lease, scene.CandidateHandle,
                correspondence).Line);
        });
        anchors.Complete(generator);
        string[] recorded = File.ReadAllLines(SupportEquivalenceFields.Fixture("support-equivalence.txt"));
        Assert.Equal(1952, recorded.Length);
        string[] expected = [.. SupportEquivalenceQueryAnchors.RowsOf(generator, recorded)];
        var mismatches = new List<string>();
        var exactRows = new List<string>();
        Assert.Equal(expected.Length, lines.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            string want = expected[i], got = lines[i];
            string question = want[..want.IndexOf(' ')];
            Assert.StartsWith(question + " ", got, StringComparison.Ordinal);
            if (want == got) exactRows.Add(question);
            else mismatches.Add($"row {i}: expected '{want}', got '{got}'");
        }
        output.WriteLine($"{lines.Count} rows compared, {mismatches.Count} differ.");
        output.WriteLine($"{exactRows.Count} exact matches.");
        AssertFrozenIds("support-jolt-exact-ids.txt", exactRows, 764);
    }

    void AssertFrozenIds(string filename, List<string> actualRows, int expectedCount)
    {
        string[] expected = File.ReadAllLines(SupportEquivalenceFields.Fixture(filename));
        Assert.Equal(expectedCount, expected.Length);
        Assert.Equal(expectedCount, expected.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SupportEquivalenceQueryAnchors.RowsOf(generator, expected), actualRows.Order(StringComparer.Ordinal));
    }
}
