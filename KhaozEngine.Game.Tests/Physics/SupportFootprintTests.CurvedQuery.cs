using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using KhaozEngine.Tests.Native;
using Xunit;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;
using B = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;
using P = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Point;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    internal static void ContainsCurvedBounds(double lower, double upper, B reference)
    {
        Assert.True(R.From(lower) <= reference.Lower && R.From(upper) >= reference.Upper,
            $"Certified [{lower:R}, {upper:R}], independent [{reference.Lower}, {reference.Upper}].");
    }

    internal static void ContainsCurvedVector(Vector3 value, float error, P reference)
    {
        Assert.True(float.IsFinite(error) && error >= 0);
        R e = R.From(error);
        Assert.True(R.From(value.X) - e <= reference.X.Lower && R.From(value.X) + e >= reference.X.Upper);
        Assert.True(R.From(value.Y) - e <= reference.Y.Lower && R.From(value.Y) + e >= reference.Y.Upper);
        Assert.True(R.From(value.Z) - e <= reference.Z.Lower && R.From(value.Z) + e >= reference.Z.Upper);
    }

    public static TheoryData<float, SupportProposalStatus, bool> JoltUprightCapPositions => new()
    {
        { MathF.BitDecrement(0.5f), SupportProposalStatus.InvalidStart, true },
        { 0.5f, SupportProposalStatus.Miss, true },
        { MathF.BitIncrement(0.5f), SupportProposalStatus.Miss, false },
    };

    [Theory, Trait("Category", "Native"), MemberData(nameof(JoltUprightCapPositions))]
    [Trait("Category", "NativePhysics")]
    [Trait("Issue", "2097")]
    public void JoltUprightCapClosedTangencyPublishesTheFootWitness(float x, SupportProposalStatus footVerdict,
        bool hasCapWitness)
    {
        using var scene = new SupportFootprintScene();
        var fixture = CurvedQueryRow("cylinder-cap-tangent");
        var owner = scene.Physics.AddStatic(fixture.Shape, fixture.Pose);
        var request = Request(x: x, radius: fixture.Request.Radius, cosine: fixture.Request.CosMaxSlope);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, new ulong[1024]);

        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(footVerdict, result.FootVerdict.Status);
        var caps = members.Take(result.Members).Where(member => member.Static == owner && member.ElementId == 1);
        if (!hasCapWitness)
        {
            Assert.DoesNotContain(caps, cap => cap.HasDiscMaximum || cap.WitnessCount != 0);
            return;
        }
        var cap = Assert.Single(caps);
        Assert.True(cap.HasDiscMaximum);
        Assert.InRange(.75, cap.DiscHeightLower, cap.DiscHeightUpper);
        Assert.Equal(1, cap.WitnessCount);
        Assert.Equal(SupportWitnessRole.Footprint, cap.First.Role);
        Assert.Equal(new Vector3(.25f, .75f, 0), cap.First.Position);
        Assert.Equal(Vector3.UnitY, cap.First.Normal);
        Assert.Equal(1, cap.First.UpwardLower);
    }

    internal static (PhysicsShape Shape, Pose Pose, SupportFootprintRequest Request) CurvedQueryRow(string row)
    {
        bool hidden = row.StartsWith("hidden-", StringComparison.Ordinal);
        string name = hidden ? row[7..] : row;
        bool cylinder = name.StartsWith("cylinder-", StringComparison.Ordinal);
        bool capsule = name.StartsWith("capsule-", StringComparison.Ordinal);
        bool horizontal = name.Contains("horizontal", StringComparison.Ordinal) ||
            name.Contains("end", StringComparison.Ordinal) || name.EndsWith("seam", StringComparison.Ordinal) ||
            ((cylinder || capsule) && name.Contains("tangent", StringComparison.Ordinal) && name != "cylinder-cap-tangent");
        PhysicsShape shape = cylinder ? new CylinderShape(0.25f, 1) : capsule
            ? new CapsuleShape(0.25f, name.EndsWith("zero", StringComparison.Ordinal) ? 0 : 1) : new SphereShape(0.25f);
        Pose pose = new(new(0, -0.25f, 0), horizontal ? new Quaternion(0.5f, 0.5f, 0.5f, 0.5f) : Quaternion.Identity);
        SupportFootprintRequest request = hidden ? Request() : Request(lower: -2, upper: 2);
        if (hidden && name.EndsWith("upright", StringComparison.Ordinal))
            pose = pose with { Position = new(0, cylinder ? -1 : -0.75f, 0) };
        if (name is "sphere-flank") request = Request(x: 0.35f);
        if (name.EndsWith("axis-tangent", StringComparison.Ordinal)) request = Request(x: 0.25f);
        if (name.EndsWith("disc-tangent", StringComparison.Ordinal)) request = Request(x: 0.5f, radius: 0.25f);
        if (name is "capsule-end") request = Request(z: 0.85f);
        if (name is "capsule-seam") request = Request(z: 0.5f);
        if (name is "capsule-core-line")
        {
            shape = new CapsuleShape(0.25f, 1.625f);
            pose = new(new(0, -0.25f, 0), new(0.5f, 0.2692306339740753f, 0.5f, 0.6538458466529846f));
            request = Request(x: -0.3125f, z: 0.75f, lower: -2, upper: 2);
        }
        if (name is "cylinder-finite-end") request = Request(x: 0.35f, z: 1.25f, radius: 0.3f);
        if (name is "cylinder-cap-tangent")
            request = Request(x: 0.5f, radius: 0.25f, cosine: 1);
        if (!hidden && name is "cylinder-upright")
        {
            shape = new CylinderShape(0.4f, 0.5f);
            // Cylinder installation lifts the centre by half its length.
            pose = Pose.Identity;
        }
        if (!hidden && name is "cylinder-horizontal")
        {
            shape = new CylinderShape(0.3f, 2);
            pose = pose with { Position = new(0, 0.3f, -1) };
        }
        if (name.Contains("tilted", StringComparison.Ordinal) || name.Contains("compound", StringComparison.Ordinal) ||
            name.Contains("inverted", StringComparison.Ordinal))
        {
            pose = pose with { Orientation = Quaternion.Identity };
            if (name.Contains("inverted", StringComparison.Ordinal))
                pose = pose with { Orientation = Quaternion.Multiply(pose.Orientation, new Quaternion(1, 0, 0, 0)) };
            if (name.Contains("compound", StringComparison.Ordinal))
                shape = new CompoundShape([
                    new(new SphereShape(0.125f), Pose.At(new(0, -0.125f, 0))),
                    new(shape, new(new(0.125f, 0.125f, -0.125f),
                        Quaternion.Identity)),
                    new(new SphereShape(0.125f), Pose.At(new(0.1f, 0, 0)))
                ]);
            request = Request(radius: 0.5f, cosine: 0.01f, lower: -2, upper: 2);
        }
        if (name.EndsWith("yaw", StringComparison.Ordinal))
        {
            pose = new(cylinder ? new(0.3f, -0.25f, -0.4f) : new(0, -0.25f, 0), new(0.5f, 0.1f, 0.5f, 0.7f));
            request = name.Contains("finite-end", StringComparison.Ordinal) ? Request(x: -0.45f, z: 0.6f, radius: 0.3f) :
                Request(x: 0.08f, z: 0.06f, lower: -2, upper: 2);
        }
        if (name is "capsule-end-tangent") request = Request(z: 1, radius: 0.25f);
        if (name is "cylinder-negative-horizontal")
        {
            pose = new(new(0, -0.25f, 0), new(-0.5f, -0.5f, 0.5f, 0.5f));
            request = Request(lower: -2, upper: 2);
        }
        if (name is "cylinder-ring")
        {
            pose = new(new(0, -0.25f, 0), new(0.5f, 0.5f, 0.5f, 0.5f));
            request = Request(x: 0.45005f, z: 0.5f);
        }
        return (shape, pose, request);
    }
}
