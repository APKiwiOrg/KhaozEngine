using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Physics;

public class SupportFootprintLargeFloorPrerequisiteTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> FloorWidths() => PhysicsBackendWorlds.WithBackends(
        [[20f], [63.999996185302734375f], [64f], [64.00000762939453125f], [96f], [2047.9998779296875f], [2048f]]);

    [Theory, MemberData(nameof(FloorWidths))]
    [Trait("Category", "PhysicsParity")]
    public void CompleteFootprintCertifiesTheInteriorOfTheInstalledFloor(float halfWidth, bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var pose = Pose.At(new(0, -0.125f, 0));
        var floor = world.AddStatic(new BoxShape(new(halfWidth, 0.125f, halfWidth)), pose);
        var query = new FootSupportQuery(new(4, 4), 0, 0.25f, 0.4f, 0.4f, MathF.Cos(MathF.PI / 4));
        var request = FootSupport.DescribeFootprint(query);
        foreach (var proposal in new[] { request.AxisProposal, request.FootProposal })
        {
            Assert.True(world.SweepCapsule(proposal.Probe, proposal.Start, -Vector3.UnitY,
                proposal.Distance, out var hit, QueryFilter.StaticsOnly with { CullBackFaces = true }));
            Assert.Equal(floor, hit.Body);
        }
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world).QuerySupportFootprint(lease, request, members, joins, QueryFilter.StaticsOnly);
        var sample = FootSupport.Find(null, world, lease, query);
        var vertex = new Vector3(halfWidth, 0.125f, halfWidth);
        if (world is BepuPhysicsWorld)
        {
            Assert.True(BepuInstalledPose.TryCreate(new(pose.Position, pose.Orientation), out var transform));
            var vertexStatus = CapsuleFeatureTopology.TransformVertex(vertex, pose, transform, out _);
            bool pointResolved = RepresentedGeometryTransforms.PosePoint(pose, vertex).IsResolved;
            output.WriteLine($"halfWidth={halfWidth:R} query={result.Status} members={result.Members} " +
                $"support={sample.Status} pointResolved={pointResolved} vertex={vertexStatus}");
        }
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Contains(members[..result.Members], member => member.Static == floor && member.HasDiscMaximum &&
            member.DiscHeightLower <= 0 && member.DiscHeightUpper >= 0);
        Assert.Equal(SupportStatus.Walkable, sample.Status);
        Assert.Equal(0, sample.Height);
    }

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void CurvedLeafSizeAdmissionRetainsItsSeparateRangeDomain(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        float radius = MathF.BitIncrement(64f);
        world.AddStatic(new SphereShape(radius), Pose.Identity);
        var query = new FootSupportQuery(Vector2.Zero, 64, 0.25f, 0.4f, 0.4f, MathF.Cos(MathF.PI / 4));
        var request = FootSupport.DescribeFootprint(query);
        if (candidate)
        {
            // Keep the crest in the support column and isolate leaf admission from proposal reconstruction.
            request = request with { AxisProposal = OutsideSphere(request.AxisProposal), FootProposal = OutsideSphere(request.FootProposal) };
            Assert.True(SupportFootprintBounds.TryCreate(request, out var aperture));
            Assert.InRange(radius, aperture.Minimum.Y, aperture.Maximum.Y);
        }

        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var result = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world).QuerySupportFootprint(lease, request,
            new SupportFootprintMember[256], new ulong[1024], QueryFilter.StaticsOnly);
        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(0, result.Members);

        SupportFootprintProposal OutsideSphere(SupportFootprintProposal proposal)
        {
            const float x = 128;
            Assert.True(x - proposal.Probe.Radius > radius);
            return proposal with { Start = Pose.At(new(x, proposal.Start.Position.Y, 0)) };
        }
    }
}
