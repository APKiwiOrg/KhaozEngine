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
    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void FrozenSupportDecisionsPreserveTheKnownBepuRefusals(bool candidate)
    {
        var baseline = BepuCutoverBaseline.SupportRows.Value;
        Assert.Equal(1952, baseline.Count);
        AssertFrozenIds("support-bepu-refusal-ids.txt", baseline.Values.Where(row => row.Refusal is not null)
            .Select(row => row.Row).ToList(), 26);
        var mismatches = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: candidate);
        anchors.GenerateScenes((q, scene, lease) =>
        {
            var frozen = baseline[q.Row];
            var geometry = scene.Represented(lease);
            var actual = SupportEquivalenceFields.Read(q, scene.Receiver, lease, scene.CandidateHandle, geometry: geometry);
            var observed = Decisions(actual).ToArray();
            bool unprovedAddress = frozen.Decisions.Concat(observed)
                .Any(field => field.Class == "identity" && field.Bits == "FFFFFFFF");
            Assert.False(unprovedAddress, q.Row);
            if (!candidate)
            {
                Assert.Equal(frozen.Decisions, observed);
                Assert.Equal(frozen.Correspondence, SupportFeatureCorrespondence.Capture(q, scene.Receiver, lease).Entries());
                if (frozen.Refusal is not null) Assert.Equal(frozen.Refusal, ReadRefusalPremise(q, scene, lease, geometry));
                return;
            }

            if (frozen.Decisions.SequenceEqual(observed)) return;

            mismatches.Add(q.Row);
            output.WriteLine(actual.Summary);
            var premise = Assert.IsType<SupportRefusalPremise>(frozen.Refusal);
            Assert.Equal(CapsuleFeatureStatus.Unresolved, premise.Actual);
            Assert.Equal(CapsuleFeatureStatus.Complete, premise.Authored);
            Assert.Equal(CapsuleFeatureStatus.Complete, premise.Represented);
            Assert.True(q.TargetId.HasValue, q.Row);
            Assert.Equal(premise.Authored, SupportDecisionOracle.AuthoredEligibility(q, scene.Oracle, geometry.IsMesh));
            var audit = SupportDecisionOracle.Check(q, geometry, scene.Receiver, lease, scene.CandidateHandle!.Value, geometry.IsMesh);
            Assert.Equal(CapsuleFeatureStatus.Complete, audit.Expected);
            Assert.Equal(CapsuleFeatureStatus.Complete, audit.Actual);
            Assert.Null(audit.NumericFailure);
        });
        anchors.Complete();
        if (candidate) AssertFrozenIds("support-bepu-refusal-ids.txt", mismatches, 26);
    }

    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void FrozenSupportNumericEnclosuresCoverEachRepresentedGeometry(bool candidate)
    {
        var failures = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: candidate);
        var scenes = new HashSet<string>();
        int checkedRows = 0;
        double maximumDisplacement = 0;
        string? maximumScene = null;
        anchors.GenerateScenes((q, scene, lease) =>
        {
            var geometry = scene.Represented(lease);
            if (scenes.Add(q.SceneDigest))
            {
                double displacement = geometry.Displacement(scene.Oracle);
                if (displacement > maximumDisplacement) (maximumDisplacement, maximumScene) = (displacement, q.Row);
            }

            var audit = SupportDecisionOracle.Check(q, geometry, scene.Receiver, lease,
                scene.CandidateHandle ?? new(0), geometry.IsMesh);
            checkedRows++;
            if (audit.NumericFailure is { } failure) failures.Add($"{q.Row} {failure}");
        });
        anchors.Complete();
        Assert.Equal(1952, checkedRows);
        output.WriteLine($"{checkedRows} represented numeric rows checked, {failures.Count} failed. " +
            $"Authored displacement over {scenes.Count} scenes: {maximumDisplacement:E9} m ({maximumScene}).");
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(64)));
    }

    private static IEnumerable<SupportEquivalenceFields.Field> Decisions(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class is "eligibility" or "identity" or "joins");
}
