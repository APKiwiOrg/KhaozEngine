using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Movement;
using KhaozEngine.Tests.Physics;
using KhaozEngine.Tests.TileWorld.Physics.Fixtures;
using KhaozEngine.TileWorld.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public class ContactTerrainLargeCaptureTests
{
    [Fact]
    public void MovementCaptureAcceptsTheSameCompleteOverlappingStaticInventory()
    {
        const int walls = 4097, required = walls + 2;
        var doc = TileWorldMovementNavigationTests.Drawn(0, 0, 1, 1);
        var catalogs = TileWorldCatalogs.LoadJson("{\"materials\":[],\"archetypes\":[]}", "contact-terrain-tests");
        var colliders = TileWorldColliders.Build(doc, catalogs, "world");
        using IPhysicsWorld world = PhysicsBackendWorlds.DefaultIsCandidate
            ? JoltPhysicsWorld.Create(JoltWorldOptions.Default with
            {
                Gravity = Vector3.Zero,
                BodyCapacity = checked((uint)(walls + colliders.Colliders.Count)),
            })
            : PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var installed = colliders.AddTo(world);
        var builder = installed.CreateMovementRegistrationBuilder("world",
            new(new(-20, -120, -20), new(20, 20, 20), -101, 10));
        var shape = new TriangleMeshShape([new(0.25f, 1, -0.75f), new(0.25f, 2, -0.75f), new(0.25f, 2, -0.25f)], [0, 1, 2]);
        for (int i = 0; i < walls; i++)
        {
            var handle = world.AddStatic(shape, Pose.Identity);
            builder.Add(handle, 0, 0, new("world", $"wall/{i}"), new(0.25f, 1, -0.75f), new(0.25f, 2, -0.25f));
        }
        OrdinaryMovementRegistration registration;
        using (var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease()) registration = builder.Build(read);
        using var context = new GroundMoveContext(colliders.MovementGroundHeight, colliders.MovementGroundNormal, world,
            null, null, null, null, registration, MovementBoundary.Rectangle(0, -3, 5, 0));
        var options = new PhysicsNavBakeOptions(0, -1, 1, 0, 1, 10, 14,
            ContactTerrainScene.Tuning.MaxSlopeRadians, 1, 8192);
        int observed = 0;
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease())
        {
            Assert.Equal(PhysicsEvidenceStatus.Complete, ((IPhysicsStaticEvidence)world).CaptureStaticEvidence(lease,
                new(0, -4, -1), new(1, 10, 0), required, Visit));
            Assert.Equal(required, observed);
        }
        using var capture = PhysicsNavBake.CaptureDescent(context, options, _ => 0);
        var evidence = Assert.IsType<PhysicsNavDescentEvidence>(capture.DescentEvidence);
        Assert.Equal(required, evidence.FaceCount);
        Assert.Equal(DescentCoverage.Complete, evidence.Coverage(0, 0));
        Assert.Equal(1, evidence.RawCount);
        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points) { observed++; return true; }
    }
}
