using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using B = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;
using P = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Point;
using Proof = KhaozEngine.Tests.Physics.SupportFootprintCurvedProofOracle;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Fact, Trait("Category", "Native")]
    [Trait("Category", "NativePhysics")]
    public void InvertedCompoundUsesTheLocalBottomCapForItsCrest()
    {
        using var scene = new SupportFootprintScene();
        var cylinder = new CylinderShape(0.25f, 0.5f);
        var child = new Pose(new(0.125f, 0.25f, -0.25f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6));
        var compound = new CompoundShape([
            new(cylinder, child),
            new(new BoxShape(Vector3.One), Pose.At(new(8, 0, 0))),
        ]);
        var parent = new Pose(new(-0.375f, 0.5f, 0.25f), new Quaternion(1, 0, 0, 0));
        StaticHandle owner = scene.Physics.AddStatic(compound, parent);
        var parts = Proof.CapturedParts(scene.Physics, owner, compound, parent);
        var upward = parts.Single(part => part.Tangent.Surface == OracleSurface.CylinderBottom);
        var downward = parts.Single(part => part.Tangent.Surface == OracleSurface.CylinderTop);
        Assert.True(upward.Axis.Y.Upper < R.Zero);

        var cap = upward.Tangent.Centre - upward.Tangent.Axis * upward.Tangent.HalfLength;
        var request = Request(x: (float)cap.X, z: (float)cap.Z, radius: 0.5f, cosine: 0.4f, lower: -2, upper: 2);
        var crest = Proof.Crest(upward, request);
        B dx = crest.Witness.X - (B)R.From(request.Axis.X), dz = crest.Witness.Z - (B)R.From(request.Axis.Y);
        Assert.True((dx * dx + dz * dz).Upper < R.From(request.Radius).Square());
        Assert.True(crest.Normal.Y.Lower >= R.From(request.CosMaxSlope));

        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var capMembers = members.Take(result.Members).Where(member => member.Static == owner).ToArray();
        var bottom = Assert.Single(capMembers, member => member.ElementId == upward.Tangent.ElementId);
        var top = Assert.Single(capMembers, member => member.ElementId == downward.Tangent.ElementId);
        Assert.Equal(0, top.WitnessCount);
        Assert.Equal(SupportElementKind.Tangent, bottom.Kind);
        Assert.True(bottom.HasDiscMaximum);
        ContainsCurvedBounds(bottom.DiscHeightLower, bottom.DiscHeightUpper, crest.Witness.Y);
        Assert.InRange(bottom.WitnessCount, 1, 2);
        var witness = bottom.First.Role == SupportWitnessRole.Footprint ? bottom.First : bottom.Second;
        Assert.Equal(SupportWitnessRole.Footprint, witness.Role);
        ContainsCurvedVector(witness.Position, witness.PositionErrorMetres, crest.Witness);
        ContainsCurvedVector(witness.Normal, witness.NormalError, crest.Normal);
        lease.AssertCurrent();
    }

    internal static void CheckTiltedMember(SupportFootprintMember member, FootprintOracleMember reference,
        SupportFootprintCurvedProofOracle.InstalledPart source, in SupportFootprintRequest request)
    {
        Assert.Equal(reference.ElementId, member.ElementId);
        Assert.Equal(reference.Witnesses.Count, member.WitnessCount);
        Assert.Equal(reference.HasDiscMaximum, member.HasDiscMaximum);
        if (reference.GeometricMaximum is { } maximum)
        {
            var enclosed = SupportFootprintTiltedOracle.Enclose(source, maximum, request, restricted: false);
            ContainsCurvedBounds(member.DiscHeightLower, member.DiscHeightUpper, enclosed.Position.Y);
        }
        for (int role = 0; role < member.WitnessCount; role++)
        {
            var witness = role == 0 ? member.First : member.Second;
            var expected = reference.Witnesses[role];
            Assert.Equal(expected.Role, witness.Role);
            var enclosed = SupportFootprintTiltedOracle.Enclose(source, expected, request);
            ContainsCurvedVector(witness.Position, witness.PositionErrorMetres, enclosed.Position);
            ContainsCurvedVector(witness.Normal, witness.NormalError, enclosed.Normal);
            Assert.True(R.From(witness.UpwardLower) <= enclosed.Normal.Y.Lower,
                $"upward={witness.UpwardLower:R} oracle=[{enclosed.Normal.Y.Lower}, {enclosed.Normal.Y.Upper}]");
            if (expected.Role == member.First.Role)
                Assert.Equal(witness.UpwardLower, member.UpwardLower);
        }
        var selected = member.First.Role == SupportWitnessRole.Footprint ? member.First : member.Second;
        B Component(float value, float error) => new(R.From(value) - R.From(error), R.From(value) + R.From(error));
        CheckTiltedPerPointEnclosure(member.HasDiscMaximum,
            new P(Component(selected.Position.X, selected.PositionErrorMetres),
                Component(selected.Position.Y, selected.PositionErrorMetres),
                Component(selected.Position.Z, selected.PositionErrorMetres)),
            new P(Component(selected.Normal.X, selected.NormalError),
                Component(selected.Normal.Y, selected.NormalError),
                Component(selected.Normal.Z, selected.NormalError)),
            source, request);
    }

    static void CheckTiltedPerPointEnclosure(bool hasDiscMaximum, P position, P normal,
        SupportFootprintCurvedProofOracle.InstalledPart source,
        in SupportFootprintRequest request)
    {
        var part = source.Tangent;
        var reading = SupportFootprintOracle.PerPointSupremum(part, request);
        if (double.IsNegativeInfinity(reading.Upper))
        {
            Assert.Equal(double.NegativeInfinity, reading.Lower);
            return;
        }
        Assert.True(hasDiscMaximum);
        // A per-point supremum differs from SG-19's selected tangent. The attained tangent
        // bounds it below, and the independent unit-axis solid bounds every point above.
        R upper = R.From(part.Centre.Y) + R.From(part.HalfLength) + R.From(part.Radius);
        B ny = normal.Y;
        if (ny.Lower <= R.Zero)
        {
            var reference = SupportFootprintOracle.Curved(part, request)!;
            var locator = reference.Witnesses.Single(w => w.Role == SupportWitnessRole.Footprint);
            ny = SupportFootprintTiltedOracle.Enclose(source, locator, request).Normal.Y;
            Assert.True(ny.Lower > R.Zero);
        }
        B px = position.X, py = position.Y, pz = position.Z, nx = normal.X, nz = normal.Z;
        B plane = py + (nx * (px - (B)R.From(request.Axis.X)) + nz * (pz - (B)R.From(request.Axis.Y))) / ny;
        R lower = py.Lower < plane.Lower ? py.Lower : plane.Lower;
        ContainsCurvedBounds(SupportFootprintCurvedProofOracle.Publish(new(lower, upper)).Lower,
            SupportFootprintCurvedProofOracle.Publish(new(lower, upper)).Upper,
            new(R.From(reading.Lower), R.From(reading.Upper)));
    }
}
