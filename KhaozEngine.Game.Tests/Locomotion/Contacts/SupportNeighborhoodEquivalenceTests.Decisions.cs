using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public partial class SupportNeighborhoodEquivalenceTests
{
    public static IEnumerable<object[]> CandidateDecisions()
    {
        if (PhysicsSpikeWorlds.CandidateEnabled) yield return [true];
        else yield return [false];
    }

    [Theory]
    [MemberData(nameof(CandidateDecisions))]
    public void FrozenSupportDecisionsMatchAcrossRepresentedBackends(bool candidate)
    {
        var mismatches = new List<string>();
        var eligibility = new List<string>();
        var anchors = new SupportEquivalenceQueryAnchors(candidate: candidate);
        anchors.GenerateScenes((q, scene, lease) =>
        {
            var control = candidate ? ReadControl() : SupportEquivalenceFields.Read(q, scene.Control, lease);
            if (!candidate) return;
            var raw = SupportEquivalenceFields.Read(q, scene.Receiver, lease, scene.CandidateHandle);
            var actual = SupportEquivalenceFields.Read(q, scene.Receiver, lease, scene.CandidateHandle, scene.Correspondence);
            var expectedFields = Decisions(control);
            var actualFields = Decisions(actual);
            if (!expectedFields.SequenceEqual(actualFields))
                mismatches.Add($"{q.Row}: {control.Summary} / {actual.Summary}");
            var first = control.Fields.Zip(raw.Fields).FirstOrDefault(pair => pair.First != pair.Second);
            bool originalEligibility = first.First is { Class: "eligibility" } || first.Second is { Class: "eligibility" };
            if (originalEligibility || !Eligibility(control).SequenceEqual(Eligibility(actual)))
            {
                string verdict;
                try { verdict = SupportDecisionOracle.Compare(q, scene, lease); }
                catch (System.Exception exception) { verdict = $"oracle could not decide ({exception.GetType().Name})"; }
                eligibility.Add($"{q.Row} | {(originalEligibility ? "raw eligibility" : "corresponded eligibility")} | {verdict}");
            }

            SupportEquivalenceFields.Row ReadControl()
            {
                using var read = scene.Control.AcquireQueryReadLease();
                return SupportEquivalenceFields.Read(q, scene.Control, read);
            }
        });
        anchors.Complete();
        output.WriteLine($"Decision mismatches {mismatches.Count}/1952.");
        foreach (string row in eligibility) output.WriteLine(row);
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
    }

    private static IEnumerable<SupportEquivalenceFields.Field> Eligibility(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class == "eligibility");

    private static IEnumerable<SupportEquivalenceFields.Field> Decisions(SupportEquivalenceFields.Row row) =>
        row.Fields.Where(field => field.Class is "eligibility" or "identity" or "joins");
}
