using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed partial class CapturedStairExplicitSweepTests
{
    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void CapturedStairZeroOriginInitialTickUsesRepresentedSupport(bool candidate)
    {
        using var fixture = Fixture(true, true, false, candidate);
        fixture.RecordBindings = true;
        var state = fixture.StateAtFeet(fixture.Rotate(new(0, 0.5f, -0.25f)));
        Vector3 along = fixture.Rotate(Vector3.UnitZ);
        var capture = new TickCapture(fixture);
        MovementStepResult result = capture.Step(state, new(along.X, along.Z));
        foreach (var footprint in capture.Footprints)
            output.WriteLine($"Request {footprint.Request}, status {footprint.Result.Status}, bits " +
                InstalledSupportPoseTests.Raw(footprint.Request, fixture.World, footprint.Result.Lease!) + ".");
        Assert.Equal(MovementStepOutcome.Advanced, result.Outcome);
        Assert.Equal(MovementAvailability.Known, fixture.LastAcquisitionStatus);
        Assert.Equal(6, capture.Footprints.Count);
        SupportFootprintRequest boundary = capture.Footprints[1].Request;
        Assert.Equal(unchecked((int)0xbe199999), BitConverter.SingleToInt32Bits(boundary.Axis.X));
        Assert.Equal(0x3e19999a, BitConverter.SingleToInt32Bits(boundary.Radius));
        if (candidate) AssertCandidateBoundary(fixture, boundary);
        else
        {
            new CapturedStairEdgeOracle(fixture).AssertRepresentedDisagreement(boundary);
            CapturedStairEdgeOracle.AssertBepuRepresentedDiscriminantWins(fixture, boundary);
        }
        Assert.All(capture.Footprints, f => Assert.Equal(CapsuleFeatureStatus.Complete, f.Result.Status));
        AssertAccepted(fixture, state, result, capture.Reads);
        Assert.True(Vector3.Dot(result.State.State.Position - state.State.Position, along) > 0);
        Assert.Equal(new MovementSupportKey("world", "stairs"), result.State.Selection!.Value.Support);
        Assert.Throws<ObjectDisposedException>(fixture.LastLease!.AssertCurrent);
    }
}
