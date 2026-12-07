using System;
using System.Linq;
using System.Text.Json;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed partial class CapturedStairExplicitSweepTests
{
    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void CapturedStairBoundaryFootprintMissesTheUnreachableApproachPad(bool candidate)
    {
        using var fixture = Fixture(compound: false, candidate: candidate);
        const float band = 2.2f;
        var request = SupportFootprintTests.Request(0, -2.15f, 0.15f,
            MathF.Cos(fixture.Tuning.MaxSlopeRadians), -band, band);
        AssertCandidateBoundary(fixture, request);
    }

    static readonly Lazy<FrozenBoundary[]> FrozenBoundaries =
        new(() => BepuCutoverBaseline.Read<FrozenBoundary[]>(BepuCutoverBaseline.Stair));

    static SupportFootprintRequest ReadAcquiredBoundary(bool compound)
    {
        var entries = FrozenBoundaries.Value;
        Assert.Equal([false, true], entries.Select(row => row.Compound));
        return entries.Single(row => row.Compound == compound).Request;
    }

    static SupportFootprintRequest FrozenAcquiredBoundary(bool compound, TickCapture candidate)
    {
        var anchor = ReadAcquiredBoundary(compound);
        Assert.Contains(candidate.Footprints, row =>
            SameBits(row.Request.Axis.X, anchor.Axis.X) && SameBits(row.Request.Axis.Y, anchor.Axis.Y) &&
            SameBits(row.Request.Radius, anchor.Radius));
        return anchor;

        static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    }

    static void AssertRecordedBoundary(bool compound, SupportFootprintRequest observed) =>
        Assert.Equal(JsonSerializer.Serialize(ReadAcquiredBoundary(compound), BepuCutoverBaseline.Options),
            JsonSerializer.Serialize(observed, BepuCutoverBaseline.Options));

    static SupportFootprintRequest CaptureBepuAcquiredBoundary(bool compound)
    {
        using var control = Fixture(compound, rotated: true, candidate: false);
        var capture = new TickCapture(control);
        Vector3 along = control.Rotate(Vector3.UnitZ);
        _ = capture.Step(control.StateAtFeet(control.Rotate(new(0, 0.5f, -0.25f))), new(along.X, along.Z));
        var edge = new CapturedStairEdgeOracle(control);
        return capture.Footprints.First(f => edge.HasMapDisagreement(f.Request)).Request;
    }

    static void AssertCandidateBoundary(CapturedStairSweepFixture fixture, SupportFootprintRequest request)
    {
        new CapturedStairEdgeOracle(fixture).AssertNearTangency(request);
        using var lease = fixture.View.AcquireQueryReadLease();
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var result = fixture.View.QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
        Assert.True(result.Members > 0);
        SupportFootprintTests.CheckQueryOracle(fixture.Scene, request, result, members, joins);
        AssertProposal(fixture.Scene, request.AxisProposal, result.AxisVerdict, members.AsSpan(0, result.Members), 1);
        AssertProposal(fixture.Scene, request.FootProposal, result.FootVerdict, members.AsSpan(0, result.Members), 2);
    }

    static void AssertProposal(SupportFootprintScene scene, SupportFootprintProposal proposal,
        SupportProposalVerdict verdict, ReadOnlySpan<SupportFootprintMember> members, byte role)
    {
        var start = InstalledPoseOracle.R.From(proposal.Start.Position.Y) -
            InstalledPoseOracle.R.From(proposal.Probe.Radius) - InstalledPoseOracle.R.From(proposal.Probe.Length / 2d);
        var end = start - InstalledPoseOracle.R.From(proposal.Distance);
        var contacts = scene.Faces.Select(face => (Face: face, Height: SupportFootprintExactOracle.Contact(face, proposal)))
            .Where(row => row.Height is { } height && height.Upper >= end && height.Lower <= start)
            .Select(row => (row.Face, Height: row.Height!.Value)).ToArray();
        if (contacts.Length == 0)
        {
            Assert.Equal(SupportProposalStatus.Miss, verdict.Status);
            Assert.DoesNotContain(members.ToArray(), member => (member.ProposalMask & role) != 0);
            return;
        }
        var firstLow = contacts.Select(row => row.Height.Lower).Aggregate((a, b) => a > b ? a : b);
        var firstHigh = contacts.Select(row => row.Height.Upper).Aggregate((a, b) => a > b ? a : b);
        Assert.Equal(SupportProposalStatus.Contact, verdict.Status);
        Assert.True(InstalledPoseOracle.R.From(verdict.LowestLower) <= firstLow);
        Assert.True(InstalledPoseOracle.R.From(verdict.LowestUpper) >= firstHigh);
        foreach (var contact in contacts.Where(row => row.Height.Upper >= firstLow))
            Assert.Contains(members.ToArray(), member => member.Static == contact.Face.Static &&
                member.ElementId == contact.Face.ElementId && (member.ProposalMask & role) != 0);
    }

    static void AssertShellClear(CapturedStairSweepFixture fixture, TickCapture capture)
    {
        Assert.True(capture.Sweeps.Count >= 3);
        var sweeps = capture.Sweeps;
        Assert.Equal(new Vector3(0, fixture.Tuning.StepHeight, 0), sweeps[0].Delta);
        Assert.Equal(0, sweeps[1].Delta.Y);
        Assert.Equal(0, sweeps[2].Delta.Y);
        Assert.True(sweeps[1].Delta.LengthSquared() > 0);
        Assert.True(sweeps[2].Delta.LengthSquared() > 0);
        foreach (var sweep in sweeps)
        {
            Assert.Equal(CapsuleSweepStatus.Clear, sweep.Result.Status);
            Assert.Null(sweep.Result.ImpactDistance);
            Assert.InRange(sweep.Result.CertifiedErrorMetres, 0, 0.001f);
            Assert.False(fixture.World.SweepCapsule(new CapsuleShape(0.3f, 0.5f), sweep.Pose,
                Vector3.Normalize(sweep.Delta), sweep.Delta.Length(), out _, QueryFilter.StaticsOnly));
        }
    }
}
