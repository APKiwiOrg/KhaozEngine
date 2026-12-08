using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public partial class SupportNeighborhoodEquivalenceTests
{
    [Fact, Trait("Category", "PhysicsParity")]
    public void FrozenSupportDecisionsPreserveTheKnownBepuRefusals()
    {
        var baseline = BepuCutoverBaseline.SupportRows.Value;
        Assert.Equal(1952, baseline.Count);
        AssertFrozenIds("support-bepu-refusal-ids.txt", baseline.Values.Where(row => row.Refusal is not null)
            .Select(row => row.Row).ToList(), 26);
        var mismatches = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors();
        anchors.GenerateScenes((q, scene, lease) =>
        {
            var frozen = baseline[q.Row];
            var geometry = scene.Represented(lease);
            var actual = SupportEquivalenceFields.Read(q, scene.Receiver, lease, scene.CandidateHandle, geometry: geometry);
            var observed = Decisions(actual).ToArray();
            bool unprovedAddress = frozen.Decisions.Concat(observed)
                .Any(field => field.Class == "identity" && field.Bits == "FFFFFFFF");
            Assert.False(unprovedAddress, q.Row);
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
        AssertFrozenIds("support-bepu-refusal-ids.txt", mismatches, 26);
    }

    [Fact, Trait("Category", "PhysicsParity")]
    public void FrozenSupportNumericEnclosuresCoverEachRepresentedGeometry()
    {
        var failures = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors();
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
