using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainInstallErrorTests(ITestOutputHelper output)
{
    static readonly PhysicsNavBakeOptions Options = new(0, -3, 4, 0, 0.25f, 10, 14,
        ContactTerrainScene.Tuning.MaxSlopeRadians, 256, 1024);

    public static IEnumerable<object[]> BackendsAndFrames() =>
        PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(BackendsAndFrames))]
    public void AuthenticatesInstalledTerrainInBothFrames(bool rebased, bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var colliders = Ramp();
        using var installed = colliders.AddTo(world);
        if (rebased) world.Rebase(new(8, 0, 8));
        using var context = Context(world, colliders, installed);

        using var capture = PhysicsNavBake.CaptureDescent(context, Options, _ => 0);
        var evidence = Assert.IsType<PhysicsNavDescentEvidence>(capture.DescentEvidence);
        Assert.Equal(30, evidence.FaceCount);
        Assert.True(capture.Columns.SurfaceCount > 0);
        Assert.Equal(capture.Columns.SurfaceCount, evidence.RawCount);
        var keys = Enumerable.Range(0, evidence.FaceCount).Select(index =>
        {
            var face = evidence.Face(index);
            Assert.True(face.Analytic);
            return face.Key;
        });
        Assert.Equal(evidence.FaceCount, keys.Distinct().Count());
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void RefusesAVertexOutsideItsPublishedInstallDrift(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var colliders = Ramp();
        using var installed = colliders.AddTo(world);
        using var context = Context(world, colliders, installed);
        using var capture = PhysicsNavBake.Capture(context, Options, _ => 0);
        var evidence = new MovedVertex((IPhysicsStaticEvidence)world);

        var error = Assert.Throws<PhysicsNavDescentEvidenceException>(() => PhysicsNavDescentCapture.Capture(capture, evidence));
        Assert.Equal(PhysicsNavDescentEvidenceReason.IdentityUnavailable, error.Reason);
        Assert.Equal(PhysicsEvidenceStatus.Unavailable, error.Status);
    }

    private sealed class MovedVertex(IPhysicsStaticEvidence source) : IPhysicsStaticEvidence
    {
        public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
            int maximumFeatures, PhysicsEvidenceVisitor visitor)
        {
            bool changed = false;
            return source.CaptureStaticEvidence(lease, minimum, maximum, maximumFeatures, Visit);

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
            {
                if (changed || face.Kind != PhysicsEvidenceKind.Triangle) return visitor(face, points);
                changed = true;
                var shifted = points.ToArray();
                shifted[0] = shifted[0] with { Y = shifted[0].Y + Math.Max(0.125, 3d * face.AuthoredDriftMetres) };
                return visitor(face, shifted);
            }
        }
    }

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void AuthoredBoundaryRetainsEveryTouchingTriangle(bool candidate)
    {
        using var control = PhysicsBackendWorlds.Create(PhysicsBackend.Bepu, Vector3.Zero);
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var colliders = Ramp();
        using var controlInstall = colliders.AddTo(control);
        using var install = colliders.AddTo(world);

        var lower = new Vector3(0, -4, -3);
        var upper = new Vector3(4, 10, 0);
        var expected = Capture(control, lower, upper);
        var actual = Capture(world, lower, upper);
        Assert.Equal(30, expected.Count);
        if (expected.Keys.Except(actual.Keys).Any())
        {
            var adjacent = Capture(world, lower, upper with { X = 5 });
            foreach (int missing in expected.Keys.Except(actual.Keys))
                output.WriteLine($"Feature {missing} authored min X {expected[missing]:R}, represented min X {adjacent[missing]:R}");
        }
        Assert.Equal(expected.Keys, actual.Keys);
    }

    static SortedDictionary<int, double> Capture(IPhysicsWorld world, Vector3 lower, Vector3 upper)
    {
        var features = new SortedDictionary<int, double>();
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var status = ((IPhysicsStaticEvidence)world).CaptureStaticEvidence(lease, lower - lease.Origin,
            upper - lease.Origin, Options.MaxLayerCells, Visit);
        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        return features;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            double minimumX = double.PositiveInfinity;
            foreach (var point in points) minimumX = Math.Min(minimumX, point.X + lease.Origin.X);
            features.Add(face.Feature, minimumX);
            return true;
        }
    }

    static TileWorldColliders Ramp() => TileWorldColliders.Build(ContactTerrainScene.Document(1.3f),
        TileWorldCatalogs.LoadJson("{\"materials\":[],\"archetypes\":[]}", "contact-terrain-tests"), "world");

    static GroundMoveContext Context(IPhysicsWorld world, TileWorldColliders colliders, TileColliderRegistration installed)
    {
        var builder = installed.CreateMovementRegistrationBuilder("world",
            new(new(-20, -120, -20), new(20, 20, 20), -101, 10));
        OrdinaryMovementRegistration registration;
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease()) registration = builder.Build(lease);
        return new(colliders.MovementGroundHeight, colliders.MovementGroundNormal, world, null, null, null,
            null, registration, MovementBoundary.Rectangle(0, -3, 5, 0));
    }
}
