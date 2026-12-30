using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.LyingLogSupportTests;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Category", "NativePhysics")]
    public void LyingLogFlankDoesNotPublishAClippedBarrelRoot(bool aboutX, bool inverted)
    {
        using var scene = new SupportFootprintScene();
        Quaternion quarter = AdjacentQuarterTurn(aboutX, inverted);
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4) * quarter;
        var shape = new CylinderShape(0.3f, 1);
        var pose = new Pose(new(0, -0.05f, 0), rotation);
        StaticHandle owner = scene.InstallCurvedFixture(shape, pose);
        var barrel = scene.CurvedParts(owner).Single(part => part.Tangent.Surface == OracleSurface.CylinderSide);
        Assert.True(inverted ? barrel.Axis.Y.Upper < R.Zero : barrel.Axis.Y.Lower > R.Zero);
        var centre = new Vector2((float)barrel.Tangent.Centre.X, (float)barrel.Tangent.Centre.Z);
        var direction = new Vector2((float)barrel.Tangent.Axis.X, (float)barrel.Tangent.Axis.Z);
        var lateral = Vector2.Normalize(new(-direction.Y, direction.X));
        var inside = Request(x: centre.X, z: centre.Y, radius: 0.2f, lower: -2, upper: 2, cosine: 0.4f);
        Vector2 offset = centre + 0.65f * lateral;
        var outside = Request(x: offset.X, z: offset.Y, radius: inside.Radius, lower: -2, upper: 2, cosine: 0.4f);
        double crossAxis = Math.Abs(Vector2.Dot(direction, lateral));
        double crossReach = barrel.Tangent.Radius + barrel.Tangent.HalfLength * crossAxis;
        Assert.True(Vector2.Distance(outside.Axis, centre) > crossReach + outside.Radius + outside.ContactBand);

        using var lease = scene.AcquireQueryReadLease();
        var members = new SupportFootprintMember[256];
        var joins = new ulong[1024];
        var footprint = Capability(scene.Physics);

        var interior = footprint.QuerySupportFootprint(lease, inside, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, interior.Status);
        var insideBarrel = Assert.Single(members.Take(interior.Members), IsBarrel);
        Assert.True(insideBarrel.HasDiscMaximum);
        Assert.True(insideBarrel.WitnessCount > 0);
        Assert.Equal(SupportProposalStatus.Contact, interior.FootVerdict.Status);

        JoltFootprintCompletion? completion = null;
        var jolt = (JoltPhysicsWorld)scene.Physics;
        jolt.ObserveFootprintForTests = new((_, entering, observed) =>
        {
            if (!entering) completion = observed;
        }, owner);
        var clipped = footprint.QuerySupportFootprint(lease, outside, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, clipped.Status);
        Assert.Equal(SupportProposalStatus.Miss, clipped.FootVerdict.Status);
        Assert.NotNull(Assert.IsType<JoltFootprintCompletion>(completion).Publication);
        Assert.DoesNotContain(members.Take(clipped.Members),
            member => IsBarrel(member) && (member.HasDiscMaximum || member.WitnessCount != 0));

        bool IsBarrel(SupportFootprintMember member) =>
            member.Static == owner && member.ElementId == barrel.Tangent.ElementId;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void LyingLogExactHorizontalAndSphereControls(int shape)
    {
        using var scene = new SupportFootprintScene();
        StaticHandle owner = shape == 2 ? scene.InstallCurvedFixture(new SphereShape(0.15f), Pose.At(new(0, 0.15f, 0))) :
            InstallLyingLog(scene, shape == 1, 0.15f, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f));
        var query = LyingLogQuery(0.15f, true, 0.25f);
        var request = FootSupport.DescribeFootprint(query);
        var expected = SupportFootprintOracle.Select(Members(scene, request), request);
        Assert.InRange(expected.Height, 0.22071069, 0.22071072);
        using var lease = scene.AcquireQueryReadLease();
        var sample = FootSupport.Find(null, scene.Physics, lease, query);
        Assert.Equal(SupportStatus.Walkable, sample.Status);
        Assert.Equal(owner, sample.Static);
        Assert.True((double)sample.Height - sample.HeightError <= expected.HeightLower);
        Assert.True((double)sample.Height + sample.HeightError >= expected.HeightUpper);
        CheckLyingLogParts(scene, owner, request, horizontal: true, lease: lease);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Category", "NativePhysics")]
    public void LyingLogSeparatedProposalStartsRefuseWithoutPublishing(bool aboutX, bool inverted)
    {
        using var scene = new SupportFootprintScene();
        var shape = new CylinderShape(0.3f, 1);
        var pose = new Pose(new(0, -0.05f, 0), AdjacentQuarterTurn(aboutX, inverted));
        StaticHandle owner = scene.InstallCurvedFixture(shape, pose);
        var barrel = scene.CurvedParts(owner).Single(part => part.Tangent.Surface == OracleSurface.CylinderSide);
        var centre = new Vector2((float)barrel.Tangent.Centre.X, (float)barrel.Tangent.Centre.Z);
        var inside = Request(x: centre.X, z: centre.Y, radius: 0.2f, lower: -2, upper: 2, cosine: 0.4f);
        var outside = inside with { Axis = centre + (aboutX ? Vector2.UnitX : Vector2.UnitY) };

        using var lease = scene.AcquireQueryReadLease();
        var footprint = Capability(scene.Physics);
        var control = footprint.QuerySupportFootprint(lease, inside, new SupportFootprintMember[256], new ulong[1024]);
        Assert.Equal(CapsuleFeatureStatus.Complete, control.Status);
        Assert.Equal(SupportProposalStatus.Contact, control.FootVerdict.Status);
        var members = MemberSentinels(256);
        var expectedMembers = members.ToArray();
        var joins = Enumerable.Repeat(73UL, 1024).ToArray();
        var expectedJoins = joins.ToArray();

        var result = footprint.QuerySupportFootprint(lease, outside, members, joins);

        Assert.Equal(CapsuleFeatureStatus.Unsupported, result.Status);
        Assert.Equal(0, result.Members);
        Assert.Equal(0, result.Witnesses);
        Assert.Equal(expectedMembers, members);
        Assert.Equal(expectedJoins, joins);
    }

    static Quaternion AdjacentQuarterTurn(bool aboutX, bool inverted)
    {
        const float middle = 0.70710677f;
        float sin = inverted ? MathF.BitIncrement(middle) : MathF.BitDecrement(middle);
        return aboutX ? new(sin, 0, 0, middle) : new(0, 0, sin, middle);
    }

    [Fact]
    public void LyingLogRepresentedColumnsResolveEitherHorizontalSign()
    {
        foreach (float z in new[] { -1e-8f, 1e-8f })
        {
            var column = new Vector3(1, 1e-8f, z);
            var geometry = new SupportTiltedCurvedGeometry(NewCurvedWork());
            Assert.True(geometry.Begin(ColumnLeaf(column), 0.5, 0.5, 0.25));
            GeometrySign side = geometry.Side(0, out _, out _);
            _output.WriteLine($"z={z:R} side={side}");
            Assert.NotEqual(GeometrySign.Unresolved, side);
        }
    }

    static SupportCurvedLeaf LyingLogBoundaryLeaf(float y) => ColumnLeaf(new(1, y, 0), half: 1);

    // The old box made this flank endpoint's slope unprovable. Each represented column now decides it, and the
    // attained crest still dominates.
    [Theory]
    [InlineData(1e-5f)]
    [InlineData(1e-4f)]
    public void LyingLogBoundaryBelowAnAttainedPointKeepsTheSide(float y)
    {
        var geometry = new SupportTiltedCurvedGeometry(NewCurvedWork());
        double slope = Math.Sqrt(0.84) * (1 - 2.5e-9);
        Assert.True(geometry.Begin(LyingLogBoundaryLeaf(y), 0, -0.1, 0.2));
        // The positive endpoint near z=0.4 has an upward normal near the slope.
        GeometrySign boundary = geometry.SideBoundary(1, slope, out _);
        _output.WriteLine($"y={y:R} boundary={boundary}");
        Assert.NotEqual(GeometrySign.Unresolved, boundary);
        // The crest at z=0 is attained near 0.25, above that endpoint's height near 0.22913.
        Assert.Equal(GeometrySign.Positive, geometry.Side(slope, out _, out var maximum));
        Assert.InRange(maximum.Lower, 0.2499, 0.2501);
        Assert.InRange(maximum.Upper, maximum.Lower, 0.2501);
    }

    [Theory]
    [InlineData(1e-5f, 0.0, -0.1, true)]
    [InlineData(1e-4f, 0.0, -0.1, true)]
    [InlineData(1e-5f, 1 - 1e-5, -0.3, false)]
    [InlineData(1e-4f, 1 - 1e-5, -0.3, false)]
    [InlineData(1e-5f, 0.0, -0.3, true)]
    [InlineData(1e-4f, 0.0, -0.3, true)]
    public void LyingLogBoundaryTakesTheUntaggedCandidateRole(float y, double x, double z, bool steep)
    {
        // Rows: dominated by the attained crest, at the maximum near a finite end, and a slope-gated endpoint.
        double slope = steep ? Math.Sqrt(0.84) * (1 - 2.5e-9) : 0;
        var geometry = new SupportTiltedCurvedGeometry(NewCurvedWork());
        Assert.True(geometry.Begin(LyingLogBoundaryLeaf(y), x, z, 0.2));
        GeometrySign boundary = geometry.SideBoundary(1, slope, out _);
        var tagged = geometry.Side(slope, out var taggedWitness, out var taggedMaximum);
        Assert.True(geometry.Begin(LyingLogBoundaryLeaf(y), x, z, 0.2));
        var untagged = geometry.Side(slope, out var untaggedWitness, out var untaggedMaximum, equations: false);
        _output.WriteLine($"y={y:R} boundary={boundary} tagged={tagged}");
        Assert.NotEqual(GeometrySign.Unresolved, boundary);
        Assert.Equal(untagged, tagged);
        Assert.Equal(untaggedMaximum, taggedMaximum);
        Assert.Equal(untaggedWitness, taggedWitness);
        if (z == -0.1) Assert.Equal(GeometrySign.Positive, tagged);
    }

    [Fact]
    public void LyingLogBoundaryPredicatesEachRejectTheEndpoint()
    {
        var geometry = new SupportTiltedCurvedGeometry(NewCurvedWork());
        // Domain: Q+R*z=-disc gives z=-2, outside the circle for every source.
        Assert.True(geometry.Begin(LyingLogBoundaryLeaf(1e-3f), 0, -0.3, 0.2));
        Assert.Equal(GeometrySign.Negative, geometry.SideBoundary(-1, 0, out _));
        // Slope: the endpoint z=-0.4 has upward normal near 0.9165, below 0.95.
        Assert.Equal(GeometrySign.Positive, geometry.SideBoundary(1, 0, out var flank));
        Assert.Equal(GeometrySign.Negative, geometry.SideBoundary(1, 0.95, out _));
        Assert.Equal(GeometrySign.Negative, geometry.Side(0.95, out _, out _));
        // Finite axis: the endpoint lies near t=1.1, beyond the end at 1, where it would be near 0.2302.
        Assert.True(geometry.Begin(LyingLogBoundaryLeaf(1e-3f), 1.1, -0.3, 0.2));
        Assert.Equal(GeometrySign.Negative, geometry.SideBoundary(1, 0, out _));
        Assert.Equal(GeometrySign.Positive, geometry.Side(0, out _, out var maximum));
        Assert.True(maximum.Lower < flank.Position.Y.Lower);
        Assert.InRange(maximum.Lower, 0.2, 0.22);
    }

    internal static FootSupportQuery LyingLogQuery(float radius, bool aboutX, float across) =>
        new(aboutX ? new(across, 0) : new(0, across), radius == 0.3f ? 0.3f : 0f,
            0.2f, 0.4f, 0.4f, MathF.Cos(MathF.PI / 4));

    static void CheckLyingLogParts(SupportFootprintScene scene, StaticHandle owner,
        SupportFootprintRequest request, bool horizontal, IPhysicsQueryLease lease) =>
        LyingLogSupportTests.CheckLyingLogParts(scene, owner, request,
            DescribeLyingLogParts(scene, owner, request, horizontal), lease);
}
