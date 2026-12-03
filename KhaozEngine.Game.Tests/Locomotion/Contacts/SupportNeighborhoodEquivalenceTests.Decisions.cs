using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Locomotion.Contacts;

[XunitTestCaseDiscoverer("KhaozEngine.Tests.Locomotion.Contacts.NativePhysicsDiscoverer", "KhaozEngine.Game.Tests")]
internal sealed class NativePhysicsFactAttribute : FactAttribute;

public sealed class NativePhysicsDiscoverer(IMessageSink diagnostics) : FactDiscoverer(diagnostics)
{
    public override IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options,
        ITestMethod method, IAttributeInfo attribute) =>
        PhysicsBackendWorlds.CandidateEnabled ? base.Discover(options, method, attribute) : [];
}

public partial class SupportNeighborhoodEquivalenceTests
{
    [NativePhysicsFact, Trait("Category", "PhysicsParity")]
    public void FrozenSupportDecisionsPreserveTheKnownBepuRefusals()
    {
        var mismatchIds = new List<string>();
        var unexpected = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        anchors.GenerateScenes((q, scene, lease) =>
        {
            bool mesh = scene.AuthoredShape is TriangleMeshShape;
            using var read = scene.Control.AcquireQueryReadLease();
            StaticHandle owner = new(0);
            StaticHandle candidateOwner = scene.CandidateHandle!.Value;
            var source = scene.Represented(read, lease);
            var control = SupportEquivalenceFields.Read(q, scene.Control, read, geometry: source.Bepu);
            var candidate = SupportEquivalenceFields.Read(q, scene.Receiver, lease, candidateOwner, geometry: source.Jolt);
            var reference = Decisions(control).ToArray();
            var observed = Decisions(candidate).ToArray();
            bool unprovedAddress = reference.Concat(observed).Any(field => field.Class == "identity" &&
                field.Bits == "FFFFFFFF");
            if (reference.SequenceEqual(observed) && !unprovedAddress) return;

            string mismatch = $"{q.Row}: {control.Summary} / {candidate.Summary}";
            mismatchIds.Add(q.Row);
            output.WriteLine(mismatch);
            var bepu = SupportDecisionOracle.Check(q, source.Bepu, scene.Control, read, owner, mesh);
            var jolt = SupportDecisionOracle.Check(q, source.Jolt, scene.Receiver, lease, candidateOwner, mesh);
            var authored = q.TargetId.HasValue ? SupportDecisionOracle.AuthoredEligibility(q, scene.Oracle, mesh)
                : CapsuleFeatureStatus.Unresolved;
            if (unprovedAddress || authored != CapsuleFeatureStatus.Complete ||
                bepu.Actual != CapsuleFeatureStatus.Unresolved ||
                bepu.Expected != CapsuleFeatureStatus.Complete || bepu.NumericFailure is not null ||
                jolt.Actual != CapsuleFeatureStatus.Complete || jolt.Expected != CapsuleFeatureStatus.Complete ||
                jolt.NumericFailure is not null)
                unexpected.Add($"{mismatch}. Authored expects {authored}, Bepu expects {bepu.Expected}, Jolt expects {jolt.Expected}. " +
                    $"{bepu.NumericFailure} {jolt.NumericFailure}");
        });
        anchors.Complete();
        output.WriteLine($"Decision mismatches {mismatchIds.Count}/1952.");
        Assert.True(unexpected.Count == 0, string.Join("\n", unexpected.Take(48)));
        AssertFrozenIds("support-bepu-refusal-ids.txt", mismatchIds, 26);
    }

    [NativePhysicsFact, Trait("Category", "PhysicsParity")]
    public void FrozenSupportNumericEnclosuresCoverEachRepresentedGeometry()
    {
        var failures = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        var scenes = new HashSet<string>();
        int bepuChecked = 0, joltChecked = 0, bepuFailures = 0, joltFailures = 0;
        double bepuDisplacement = 0, joltDisplacement = 0;
        string? bepuScene = null, joltScene = null;
        anchors.GenerateScenes((q, scene, lease) =>
        {
            using var read = scene.Control.AcquireQueryReadLease();
            StaticHandle owner = new(0), candidateOwner = scene.CandidateHandle!.Value;
            var source = scene.Represented(read, lease);
            if (scenes.Add(q.SceneDigest))
            {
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

    private static IEnumerable<SupportEquivalenceFields.Field> Decisions(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class is "eligibility" or "identity" or "joins");
}
