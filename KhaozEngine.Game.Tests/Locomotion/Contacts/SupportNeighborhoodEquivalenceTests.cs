// The neighborhood cost task's equivalence proof. The neighborhood rows were recorded from the code before the
// support neighborhood was made allocation free and its join pass pruned. Each row holds one digest per question:
// the neighborhood status, every element field bit for bit, the whole join matrix and the certified contributions, or
// for a feature row the whole closest-feature result and its incident faces. A changed bit anywhere changes the
// digest. Poses follow the brute force oracle rows: random boxes, hulls, meshes and curved solids under random
// rotations with the probe placed against a surface point, then dense fans and closest-feature queries.
// Every row is platform independent. No input passes through a Bepu sweep, whose contact distances differ in the last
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

public partial class SupportNeighborhoodEquivalenceTests(ITestOutputHelper output)
{
    // Names a file to write the recorded digests to instead of comparing. Used once, on the code before the change.
    const string CaptureVariable = "KHAOZENGINE_SUPPORT_EQUIVALENCE_CAPTURE";

    [Theory]
    [MemberData(nameof(PhysicsSpikeWorlds.Backends), MemberType = typeof(PhysicsSpikeWorlds))]
    public void NeighborhoodsAndSupportMatchTheRecordedFixture(bool candidate)
    {
        var lines = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: candidate);
        Generate(lines, anchors);
        anchors.Complete();
        string? capture = Environment.GetEnvironmentVariable(CaptureVariable);
        if (!candidate && !string.IsNullOrEmpty(capture))
        {
            File.WriteAllLines(capture, lines);
            output.WriteLine($"Recorded {lines.Count} rows to {capture}.");
            return;
        }
        string[] expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Locomotion", "Contacts",
            "Fixtures", "support-equivalence.txt"));
        var mismatches = new List<string>();
        var protectedMismatches = new List<string>();
        for (int i = 0; i < Math.Max(expected.Length, lines.Count); i++)
        {
            string? want = i < expected.Length ? expected[i] : null, got = i < lines.Count ? lines[i] : null;
            if (want != got)
            {
                string mismatch = $"row {i}: expected '{want}', got '{got}'";
                mismatches.Add(mismatch);
                if (want is not null && (want.StartsWith("feature/", StringComparison.Ordinal) ||
                    want.StartsWith("fan/", StringComparison.Ordinal) ||
                    want.StartsWith("mesh/", StringComparison.Ordinal) && int.Parse(want.Split('/')[1]) % 2 == 0))
                    protectedMismatches.Add(mismatch);
            }
        }
        output.WriteLine($"{lines.Count} rows compared, {mismatches.Count} differ.");
        output.WriteLine($"{lines.Count - mismatches.Count} exact matches.");
        output.WriteLine($"{protectedMismatches.Count} identity mesh, fan or legacy feature rows differ.");
        if (mismatches.Count != 0) output.WriteLine($"First mismatch: {mismatches[0]}");
        Assert.True(protectedMismatches.Count == 0, string.Join("\n", protectedMismatches));
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches.Take(20)));
    }

    [Fact]
    public void SupportEquivalenceAnchorsKeepEveryOriginalQueryBit()
    {
        var anchors = new SupportEquivalenceQueryAnchors(verifyOnly: true);
        Generate([], anchors);
        anchors.Complete();
    }

    static void Generate(List<string> lines, SupportEquivalenceQueryAnchors anchors) =>
        anchors.GenerateScenes((query, scene, lease) =>
            lines.Add(SupportEquivalenceFields.Read(query, scene.Receiver, lease, scene.CandidateHandle,
                scene.CandidateHandle.HasValue ? scene.Correspondence : null).Line));
}
