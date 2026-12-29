using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Physics.SupportFootprintTests;
using InstalledPart = KhaozEngine.Tests.Physics.SupportFootprintCurvedProofOracle.InstalledPart;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;

namespace KhaozEngine.Tests.Physics;

public partial class LyingLogSupportTests
{
    public static IEnumerable<object[]> LyingLogRows()
    {
        foreach (bool capsule in new[] { false, true })
            foreach (float radius in new[] { 0.1f, 0.15f, 0.3f })
                foreach (bool aboutX in new[] { false, true })
                    foreach (int sign in new[] { -1, 1 })
                        yield return [capsule, radius, aboutX, sign];
    }

    public static IEnumerable<object[]> LyingLogFlankRows() => LyingLogRepresentations(LyingLogRows());

    static IEnumerable<object[]> LyingLogRepresentations(IEnumerable<object[]> geometry)
    {
        foreach (object[] row in geometry)
        {
            yield return [.. row, true];
            yield return [.. row, false];
        }
    }

    [Theory, MemberData(nameof(LyingLogFlankRows)), Trait("Category", "NativePhysics")]
    public void LyingLogFlankSupportsWithInstalledPoseOracle(bool capsule, float radius, bool aboutX, int sign, bool horizontal)
    {
        for (int rebuild = 0; rebuild < 2; rebuild++)
        {
            using var scene = new SupportFootprintScene();
            scene.Install(new BoxShape(new(2, 0.1f, 2)), Pose.At(new(0, -0.1f, 0)));
            Quaternion rotation = ContactFollowupScenes.LogRotation(aboutX, horizontal);
            StaticHandle owner = InstallLyingLog(scene, capsule, radius, rotation);
            var query = LyingLogQuery(radius, aboutX, sign * 0.25f);
            var request = FootSupport.DescribeFootprint(query);
            var source = scene.CurvedParts(owner)[0];
            Assert.Equal(horizontal, source.Axis.Y.Lower == R.Zero);
            Assert.InRange(Math.Abs(source.Tangent.Axis.Y), 0, 1e-6);
            var expected = SupportFootprintOracle.Select(Members(scene, request), request);
            Assert.Equal(owner, expected.Static);
            var expectedParts = DescribeLyingLogParts(scene, owner, request, horizontal);
            using var lease = scene.AcquireQueryReadLease();
            foreach (bool reference in new[] { false, true })
            {
                using IDisposable? evaluation = reference ? SupportReferenceEvaluation.Begin() : null;
                Check(FootSupport.Find(null, scene.Physics, lease, query));
                Check(FootSupport.Find(null, scene.Physics, lease, query));
                FootSupport.Find(null, scene.Physics, lease, query with { Axis = new(0.07f, -0.03f) });
                Check(FootSupport.Find(null, scene.Physics, lease, query));
                CheckLyingLogParts(scene, owner, request, expectedParts, lease);
            }

            void Check(SupportSample sample)
            {
                Assert.Equal(SupportStatus.Walkable, sample.Status);
                Assert.Equal(owner, sample.Static);
                Assert.Equal(expected.ElementId, sample.FeatureId);
                Assert.True((double)sample.Height - sample.HeightError <= expected.HeightLower);
                Assert.True((double)sample.Height + sample.HeightError >= expected.HeightUpper);
                Assert.InRange(sample.HeightError, 0f, 0.0005f);
            }
        }
    }

    public static IEnumerable<object[]> LyingLogSeamRows()
    {
        foreach (bool capsule in new[] { false, true })
            foreach (float radius in new[] { 0.15f, 0.3f })
                foreach (bool aboutX in new[] { false, true })
                    foreach (float across in new[] { 0f, -0.25f, 0.25f })
                        foreach (float along in new[] { -0.5f, MathF.BitDecrement(-0.5f), MathF.BitIncrement(-0.5f),
                            0.5f, MathF.BitDecrement(0.5f), MathF.BitIncrement(0.5f) })
                            yield return [capsule, radius, aboutX, across, along];
    }

    // Every seam row, including the exact end seams and their adjacent binary32 axes, certifies against the
    // represented oracle. The former refusals came only from the coefficient box spanning both readings.
    public static IEnumerable<object[]> LyingLogPoseSeamRows() => LyingLogRepresentations(LyingLogSeamRows());

    [Theory, MemberData(nameof(LyingLogPoseSeamRows)), Trait("Category", "NativePhysics")]
    public void LyingLogRolesAndEndSeamsKeepRawParts(bool capsule, float radius, bool aboutX, float across, float along,
        bool horizontal)
    {
        for (int rebuild = 0; rebuild < 2; rebuild++)
        {
            using var scene = new SupportFootprintScene();
            scene.Install(new BoxShape(new(2, 0.1f, 2)), Pose.At(new(0, -0.1f, 0)));
            StaticHandle owner = InstallLyingLog(scene, capsule, radius,
                ContactFollowupScenes.LogRotation(aboutX, horizontal));
            var flank = LyingLogQuery(radius, aboutX, across);
            var query = flank with { Axis = aboutX ? new(across, along) : new(along, across) };
            var request = FootSupport.DescribeFootprint(query);
            var expectedParts = DescribeLyingLogParts(scene, owner, request, horizontal);
            using var lease = scene.AcquireQueryReadLease();
            foreach (bool reference in new[] { false, true })
            {
                using IDisposable? evaluation = reference ? SupportReferenceEvaluation.Begin() : null;
                CheckLyingLogParts(scene, owner, request, expectedParts, lease);
                FootSupport.Find(null, scene.Physics, lease, flank);
                CheckLyingLogParts(scene, owner, request, expectedParts, lease);
            }
        }
    }

    internal static StaticHandle InstallLyingLog(SupportFootprintScene scene, bool capsule, float radius, Quaternion rotation)
    {
        Vector3 centre = new(0, radius, 0);
        return scene.InstallCurvedFixture(capsule ? new CapsuleShape(radius, 1) : new CylinderShape(radius, 1),
            new(capsule ? centre : centre - Vector3.Transform(new Vector3(0, 0.5f, 0), rotation), rotation));
    }

    internal readonly record struct PartExpectation(InstalledPart Source, FootprintOracleMember Member,
        SupportFootprintClosedFormOracle.Reference? Horizontal);

    internal static IReadOnlyList<PartExpectation> DescribeLyingLogParts(SupportFootprintScene scene,
        StaticHandle owner, SupportFootprintRequest request, bool horizontal)
    {
        var parts = scene.CurvedParts(owner);
        return parts.Select(part => SupportFootprintOracle.Curved(part.Tangent, request))
            .OfType<FootprintOracleMember>()
            .OrderBy(member => member.ElementId)
            .Select(member =>
            {
                var source = parts.Single(part => part.Tangent.ElementId == member.ElementId);
                return new PartExpectation(source, member,
                    horizontal ? SupportFootprintClosedFormOracle.Measure(source, request) : null);
            })
            .ToArray();
    }

    internal static void CheckLyingLogParts(SupportFootprintScene scene, StaticHandle owner,
        SupportFootprintRequest request, IReadOnlyList<PartExpectation> expected, IPhysicsQueryLease lease)
    {
        var members = new SupportFootprintMember[256];
        var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, new ulong[1024]);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        var actual = members.Take(result.Members).Where(m => m.Static == owner).OrderBy(m => m.ElementId).ToArray();
        Assert.Equal(expected.Select(part => part.Member.ElementId), actual.Select(m => m.ElementId));
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(owner, actual[i].Static);
            Assert.InRange(actual[i].WitnessCount, 0, 2);
            var part = expected[i];
            if (part.Horizontal is not { } exact) CheckTiltedMember(actual[i], part.Member, part.Source, request);
            else
            {
                Assert.Equal(exact.Witnesses.Count, actual[i].WitnessCount);
                if (exact.Maximum is { } maximum)
                    ContainsCurvedBounds(actual[i].DiscHeightLower, actual[i].DiscHeightUpper, maximum);
                for (int j = 0; j < actual[i].WitnessCount; j++)
                {
                    var witness = j == 0 ? actual[i].First : actual[i].Second;
                    Assert.Equal(exact.Witnesses[j].Role, witness.Role);
                    ContainsCurvedVector(witness.Position, witness.PositionErrorMetres, exact.Witnesses[j].Position);
                    ContainsCurvedVector(witness.Normal, witness.NormalError, exact.Witnesses[j].Normal);
                }
            }
        }
    }
}
