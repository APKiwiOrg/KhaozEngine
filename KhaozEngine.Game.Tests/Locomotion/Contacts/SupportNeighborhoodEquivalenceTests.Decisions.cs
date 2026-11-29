using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Locomotion.Contacts;

[XunitTestCaseDiscoverer("KhaozEngine.Tests.Locomotion.Contacts.SpikeCandidateDiscoverer", "KhaozEngine.Game.Tests")]
internal sealed class SpikeCandidateFactAttribute : FactAttribute;

public sealed class SpikeCandidateDiscoverer(IMessageSink diagnostics) : FactDiscoverer(diagnostics)
{
    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options,
        ITestMethod method, IAttributeInfo attribute) =>
        PhysicsSpikeWorlds.CandidateEnabled ? base.Discover(options, method, attribute) : [];
}

public partial class SupportNeighborhoodEquivalenceTests
{
    [SpikeCandidateFact]
    public void FrozenSupportDecisionsMatchAcrossRepresentedBackends()
    {
        var mismatches = new List<string>();
        var eligibility = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        anchors.GenerateScenes((q, scene, lease) =>
        {
            bool mesh = scene.AuthoredShape is TriangleMeshShape;
            using var read = scene.Control.AcquireQueryReadLease();
            StaticHandle owner = new(0);
            StaticHandle candidateOwner = scene.CandidateHandle!.Value;
            var control = SupportEquivalenceFields.Read(q, scene.Control, read, authored: true);
            var candidate = SupportEquivalenceFields.Read(q, scene.Receiver, lease, candidateOwner, authored: true);
            var reference = Decisions(control).ToArray();
            var observed = Decisions(candidate).ToArray();
            if (!reference.SequenceEqual(observed) || reference.Concat(observed).Any(field => field.Class == "identity" &&
                field.Bits == "FFFFFFFF"))
                mismatches.Add($"{q.Row}: {control.Summary} / {candidate.Summary}");
            if (!Eligibility(control).SequenceEqual(Eligibility(candidate)))
            {
                var bepu = SupportDecisionOracle.Check(q, RepresentedSupportScene.Capture(scene.Control, read, owner,
                    scene.AuthoredShape), scene.Control, read, owner, mesh);
                var jolt = SupportDecisionOracle.Check(q, RepresentedSupportScene.Capture(scene.Receiver, lease,
                    candidateOwner, scene.AuthoredShape), scene.Receiver, lease, candidateOwner, mesh);
                string authored = q.TargetId.HasValue ? SupportDecisionOracle.AuthoredEligibility(q, scene.Oracle, mesh).ToString()
                    : "neighborhood";
                eligibility.Add($"{q.Row} | authored {authored} | Bepu {bepu.Actual}, represented {bepu.Expected} | " +
                    $"Jolt {jolt.Actual}, represented {jolt.Expected} | {jolt.NumericFailure ?? "Jolt encloses represented values"}");
            }
        });
        anchors.Complete();
        output.WriteLine($"Decision mismatches {mismatches.Count}/1952.");
        foreach (string row in eligibility) output.WriteLine(row);
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches.Take(48)));
    }

    [SpikeCandidateFact]
    public void FrozenSupportNumericEnclosuresCoverEachRepresentedGeometry()
    {
        var failures = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        var scenes = new Dictionary<string, (RepresentedSupportScene Bepu, RepresentedSupportScene Jolt)>();
        int bepuChecked = 0, joltChecked = 0, bepuFailures = 0, joltFailures = 0;
        double bepuDisplacement = 0, joltDisplacement = 0;
        string? bepuScene = null, joltScene = null;
        anchors.GenerateScenes((q, scene, lease) =>
        {
            using var read = scene.Control.AcquireQueryReadLease();
            StaticHandle owner = new(0), candidateOwner = scene.CandidateHandle!.Value;
            if (!scenes.TryGetValue(q.SceneDigest, out var source))
            {
                source = (RepresentedSupportScene.Capture(scene.Control, read, owner, scene.AuthoredShape),
                    RepresentedSupportScene.Capture(scene.Receiver, lease, candidateOwner, scene.AuthoredShape));
                scenes.Add(q.SceneDigest, source);
                double bepuDelta = source.Bepu.Displacement(scene.Oracle);
                double joltDelta = source.Jolt.Displacement(scene.Oracle);
                if (bepuDelta > bepuDisplacement) (bepuDisplacement, bepuScene) = (bepuDelta, q.Row);
                if (joltDelta > joltDisplacement) (joltDisplacement, joltScene) = (joltDelta, q.Row);
            }

            bool mesh = scene.AuthoredShape is TriangleMeshShape;
            var bepu = SupportDecisionOracle.Check(q, source.Bepu, scene.Control, read, owner, mesh);
            var jolt = SupportDecisionOracle.Check(q, source.Jolt, scene.Receiver, lease, candidateOwner, mesh);
            bepuChecked++;
            joltChecked++;
            if (bepu.NumericFailure is { } b)
            {
                bepuFailures++;
                failures.Add($"{q.Row} Bepu: {b}");
            }
            if (jolt.NumericFailure is { } j)
            {
                joltFailures++;
                failures.Add($"{q.Row} Jolt: {j}");
            }
        });
        anchors.Complete();
        Assert.Equal(1952, bepuChecked);
        Assert.Equal(1952, joltChecked);
        output.WriteLine($"Represented numeric rows Bepu {bepuChecked} checked, {bepuFailures} failed. " +
            $"Jolt {joltChecked} checked, {joltFailures} failed.");
        output.WriteLine($"Authored displacement over {scenes.Count} scenes. Bepu {bepuDisplacement:E9} m ({bepuScene}), " +
            $"Jolt {joltDisplacement:E9} m ({joltScene}).");
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(64)));
    }

    private static IEnumerable<SupportEquivalenceFields.Field> Eligibility(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class == "eligibility");

    private static IEnumerable<SupportEquivalenceFields.Field> Decisions(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class is "eligibility" or "identity" or "joins");
}
