using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Physics.Jolt;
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
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void CurvedTiltedUncertifiedSourceFamilyRefusesAtomicallyAtCellBound(bool candidate)
    {
        using var scene = new SupportFootprintScene(candidate);
        var shape = new CylinderShape(0.25f, 1);
        var pose = new Pose(new(0.08349365f, -0.25f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6));
        StaticHandle owner = candidate ? scene.Physics.AddStatic(shape, pose) : scene.InstallCurvedFixture(shape, pose);
        Proof.InstalledPart source;
        if (scene.Physics is JoltPhysicsWorld placed)
        {
            var basis = InstalledPoseOracle.JoltRepresented(pose.Orientation);
            Pose centre = SupportFootprintSourceFixture.PrimitiveCentre(shape, pose, basis);
            // Real Jolt bounds certify this tilt below the cell bound, so inflate the placement to reach capacity refusal.
            float enclosure = shape.Radius + shape.Length * 0.5f;
            var bounds = new PhysicsAabb(centre.Position - new Vector3(enclosure), centre.Position + new Vector3(enclosure));
            Assert.True(bounds.Upper.Y < 1.75f);
            Assert.True(placed.ReplaceProofPlacementForTests(owner, 0, centre, bounds));
            source = Proof.Parts(owner, shape, centre, basis.Y)[0];
        }
        else source = scene.CurvedParts(owner)[0];
        var part = source.Tangent;
        double u = Math.Sqrt(part.Axis.X * part.Axis.X + part.Axis.Z * part.Axis.Z);
        var cap = part.Centre + part.Axis * part.HalfLength;
        var crest = cap + new OracleVector(-part.Axis.Y * part.Axis.X / u, u,
            -part.Axis.Y * part.Axis.Z / u) * part.Radius;
        var request = Request(x: (float)(crest.X + 0.2f), lower: -2, upper: 2, cosine: 0.4f);
        if (candidate)
            request = request with
            {
                AxisProposal = request.AxisProposal with { Distance = 0.25f },
                FootProposal = request.FootProposal with { Distance = 0.25f },
            };
        var expected = SupportFootprintOracle.Curved(part, request);
        Assert.NotNull(expected);
        Assert.True(expected.Admitted);
        Assert.True(expected.HasDiscMaximum);
        var reading = SupportFootprintTiltedOracle.Enclose(source, expected.GeometricMaximum!.Value, request, restricted: false);
        Assert.True(reading.Normal.Y.Lower > R.Zero);
        var volume = SupportFootprintOracle.Volume(request);
        Assert.True(reading.Position.Y.Lower >= R.From(volume.Bottom));
        Assert.True(reading.Position.Y.Upper <= R.From(volume.Top));
        var interior = SupportFootprintTiltedOracle.Crest(source, false).Position;
        R inward = new(1, 1024);
        Assert.True(source.Half > inward);
        interior = new(interior.X - source.Axis.X * (B)inward,
            interior.Y - source.Axis.Y * (B)inward, interior.Z - source.Axis.Z * (B)inward);
        B ix = interior.X - (B)R.From(request.Axis.X), iz = interior.Z - (B)R.From(request.Axis.Y);
        Assert.True((ix * ix + iz * iz).Upper <= R.From(request.Radius).Square());
        Assert.True(interior.Y.Lower >= R.From(volume.Bottom) && interior.Y.Upper <= R.From(volume.Top));
        B dx = reading.Position.X - (B)R.From(request.Axis.X), dz = reading.Position.Z - (B)R.From(request.Axis.Y);
        R expanded = R.From(request.Radius) + R.From(request.ContactBand);
        Assert.True((dx * dx + dz * dz).Upper <= expanded.Square());
        var perPoint = SupportFootprintOracle.PerPointSupremum(part, request);
        Assert.True(double.IsFinite(perPoint.Lower) && perPoint.Lower <= perPoint.Upper);
        Assert.True(R.From(perPoint.Upper) <= R.From(part.Centre.Y) + source.Half + source.Radius);
        using var lease = ((IPhysicsQueryLeaseSource)scene.Physics).AcquireQueryReadLease();
        var footprint = Capability(scene.Physics);
        JoltFootprintCompletion? completion = null;
        if (scene.Physics is JoltPhysicsWorld jolt)
            jolt.ObserveFootprintForTests = new((_, entering, snapshot) =>
            {
                if (!entering) completion = snapshot;
            });
        var members = MemberSentinels(256); var before = (SupportFootprintMember[])members.Clone();
        var joins = Enumerable.Repeat(73UL, 1024).ToArray();
        var result = footprint.QuerySupportFootprint(lease, request, members, joins);
        _output.WriteLine(candidate ? completion.ToString() : TiltedStatistics(scene.World));
        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(before, members);
        Assert.All(joins, word => Assert.Equal(73UL, word));
        var observation = candidate ? completion!.Value.Tilted : TiltedObservation(scene.World);
        Assert.True(observation.RootCapacityRefused || observation.AdmissionCapacityRefused);
        SupportFootprintResult warm = default;
        long allocation = AllocationMeasurement.Measure(nameof(CurvedTiltedUncertifiedSourceFamilyRefusesAtomicallyAtCellBound), () =>
            warm = footprint.QuerySupportFootprint(lease, request, members, joins));
        Assert.Equal(CapsuleFeatureStatus.Unsupported, warm.Status);
        Assert.Equal(0, allocation);
        Assert.Equal(before, members);
        Assert.All(joins, word => Assert.Equal(73UL, word));

        var refused = candidate ? completion!.Value.Tilted : TiltedObservation(scene.World);
        var clear = footprint.QuerySupportFootprint(lease, Request(x: 10), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, clear.Status);
        Assert.True(refused.RootCapacityRefused || refused.AdmissionCapacityRefused);
    }

    [NativeFact]
    [Trait("Category", "PhysicsParity")]
    public void InvertedCompoundUsesTheLocalBottomCapForItsCrest()
    {
        using var scene = new SupportFootprintScene(candidate: true);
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

    public static IEnumerable<object[]> TiltedStrata() => PhysicsBackendWorlds.WithBackends(
        [["capsule"], ["finite-end"], ["cap-boundary"], ["hidden"], ["compound"], ["inverted"]]);

    [Theory, MemberData(nameof(TiltedStrata))]
    [Trait("Category", "PhysicsParity")]
    [Trait("Issue", "2086")]
    public void CurvedTiltedQueryEnclosesEveryIndependentPart(string stratum, bool candidate)
    {
        using var scene = new SupportFootprintScene(candidate);
        Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6);
        PhysicsShape shape = stratum == "capsule" ? new CapsuleShape(0.3f, 2) : new CylinderShape(0.3f, 2);
        Pose pose = new(new(0, -0.25f, 0), tilt);
        if (stratum == "inverted") pose = pose with { Orientation = Quaternion.Multiply(tilt, new Quaternion(1, 0, 0, 0)) };
        if (stratum == "compound")
        {
            shape = new CompoundShape([new(shape, pose)]);
            pose = new(new(0.1f, 0, -0.1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f));
        }
        StaticHandle owner = candidate ? scene.Physics.AddStatic(shape, pose) : scene.InstallCurvedFixture(shape, pose);
        var parts = candidate ? SupportFootprintCurvedProofOracle.CapturedParts(scene.Physics, owner, shape, pose)
            : scene.CurvedParts(owner);
        var request = Request(z: 0.1f, lower: -2, upper: 2, cosine: 0.4f);
        if (stratum is "finite-end" or "cap-boundary")
        {
            var part = parts[0].Tangent;
            var cap = part.Centre + part.Axis * part.HalfLength;
            double u = Math.Sqrt(part.Axis.X * part.Axis.X + part.Axis.Z * part.Axis.Z);
            var crest = cap + new OracleVector(-part.Axis.Y * part.Axis.X / u, u,
                -part.Axis.Y * part.Axis.Z / u) * part.Radius;
            request = Request(x: (float)crest.X + (stratum == "cap-boundary" ? 0.19f : 0),
                z: stratum == "cap-boundary" ? 0.15f : 0.1f, lower: -2, upper: 2, cosine: 0.4f);
        }
        if (stratum == "hidden")
        {
            var wedge = scene.Install(new BoxShape(new(0.4f, 0.1f, 0.4f)),
                new(new(0, 2.2f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 3)));
            Assert.True(scene.Physics.SweepCapsule(request.FootProposal.Probe, request.FootProposal.Start,
                -Vector3.UnitY, request.FootProposal.Distance, out SweepHit hit));
            Assert.Equal(wedge, hit.Body);
        }
        var expected = parts.Select(p => SupportFootprintOracle.Curved(p.Tangent, request))
            .OfType<FootprintOracleMember>().OrderBy(m => m.ElementId).ToArray();
        Assert.NotEmpty(expected);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
        var members = new SupportFootprintMember[256]; var joins = new ulong[1024];
        var capability = Capability(scene.Physics);
        var result = capability.QuerySupportFootprint(lease, request, members, joins);
        var actual = members.Take(result.Members).Where(m => m.Static == owner).ToArray();
        string coldStatistics = candidate ? "" : TiltedStatistics(scene.World);
        SupportFootprintResult warm = default;
        long bytes = AllocationMeasurement.Measure($"{nameof(CurvedTiltedQueryEnclosesEveryIndependentPart)} {stratum}", () =>
            warm = capability.QuerySupportFootprint(lease, request, members, joins));
        _output.WriteLine($"{stratum} status={result.Status} {coldStatistics}");
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < actual.Length; i++)
        {
            var source = parts.Single(p => p.Tangent.ElementId == actual[i].ElementId);
            if (stratum == "finite-end" && actual[i].HasDiscMaximum)
            {
                var exact = SupportFootprintTiltedOracle.Crest(source, source.Tangent.Surface != OracleSurface.CylinderSide);
                B dx = exact.Position.X - (B)R.From(request.Axis.X), dz = exact.Position.Z - (B)R.From(request.Axis.Y);
                Assert.True((dx * dx + dz * dz).Upper <= R.From(request.Radius).Square());
                Assert.True(exact.Normal.Y.Lower >= R.From(request.CosMaxSlope));
            }
            CheckTiltedMember(actual[i], expected[i], source, request);
        }
        _output.WriteLine($"{stratum} {coldStatistics}");
        Assert.Equal(CapsuleFeatureStatus.Complete, warm.Status);
        if (candidate)
            Assert.Equal(actual, members.Take(warm.Members).Where(member => member.Static == owner));
        Assert.Equal(0, bytes);
    }

    static void CheckTiltedMember(SupportFootprintMember member, FootprintOracleMember reference,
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

    static string TiltedStatistics(object world)
    {
        var observation = TiltedObservation(world);
        return $"root cells={observation.RootCellCount} frontier={observation.RootLiveHighWater} terminal={observation.RootTerminalHighWater} " +
            $"admission cells={observation.AdmissionTotalCells} frontier={observation.AdmissionFrontierHighWater}";
    }

    static KhaozEngine.Physics.Geometry.SupportTiltedCurvedObservation TiltedObservation(object world) =>
        FootprintScratch((KhaozEngine.Physics.Bepu.BepuPhysicsWorld)world).TiltedObservationForTests;
}
