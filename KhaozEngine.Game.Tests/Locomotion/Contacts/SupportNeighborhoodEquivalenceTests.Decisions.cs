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
        var numericFailures = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: true);
        int checkedRows = 0, authoredStatusDifferences = 0;
        anchors.GenerateScenes((q, scene, lease) =>
        {
            bool mesh = scene.AuthoredShape is TriangleMeshShape;
            using var read = scene.Control.AcquireQueryReadLease();
            var control = SupportEquivalenceFields.Read(q, scene.Control, read, authored: true);
            var candidate = SupportEquivalenceFields.Read(q, scene.Receiver, lease, scene.CandidateHandle, authored: true);
            if (!Decisions(control).SequenceEqual(Decisions(candidate)))
                mismatches.Add($"{q.Row}: {control.Summary} / {candidate.Summary}");
            var oracle = SupportDecisionOracle.Check(q, scene.Oracle, scene.Receiver, lease, scene.CandidateHandle!.Value, mesh);
            checkedRows++;
            if (oracle.Expected != oracle.Actual) authoredStatusDifferences++;
            if (oracle.NumericFailure is { } failure) numericFailures.Add($"{q.Row}: {failure}");
            if (!Eligibility(control).SequenceEqual(Eligibility(candidate)))
            {
                var controlOracle = SupportDecisionOracle.Check(q, scene.Oracle, scene.Control, read, new(0), mesh);
                eligibility.Add($"{q.Row} | authored {oracle.Expected} | Bepu {controlOracle.Actual} | Jolt {oracle.Actual} | " +
                    (oracle.NumericFailure ?? "Jolt covers authored values"));
            }
        });
        anchors.Complete();
        Assert.Equal(1952, checkedRows);
        output.WriteLine($"Decision mismatches {mismatches.Count}/1952.");
        output.WriteLine($"Authored oracle checked {checkedRows}/1952. Numeric mismatches {numericFailures.Count}, " +
            $"candidate status differences {authoredStatusDifferences}.");
        foreach (string row in eligibility) output.WriteLine(row);
        Assert.True(mismatches.Count == 0 && numericFailures.Count == 0 && authoredStatusDifferences == 0,
            string.Join("\n", mismatches.Take(32).Concat(numericFailures.Take(32))));
    }

    private static IEnumerable<SupportEquivalenceFields.Field> Eligibility(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class == "eligibility");

    private static IEnumerable<SupportEquivalenceFields.Field> Decisions(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class is "eligibility" or "identity" or "joins");
}
