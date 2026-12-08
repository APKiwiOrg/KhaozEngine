using KhaozEngine.Tests.Physics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

/// <summary>Installing a built world's statics into a physics world, mapping them back to their owners and faces, and
/// the legacy-only move context.</summary>
public class MapPhysicsRegistrationTests
{
    [Fact]
    public void Registration_RebasedOriginAndFaultsLeakNothing()
    {
        var world = NativeWorldFixtures.BuildStackedCave();
        using (var physics = PhysicsBackendWorlds.CreateDefault())
        {
            physics.Rebase(new Vector3(64, 0, -64));
            using var r = MapPhysicsRegistration.Register(world, physics);
            Assert.True(physics.Raycast(NativeWorldFixtures.InLowerRoom - physics.Origin, -Vector3.UnitY, 10f, out var hit));
            Assert.Equal(0f, hit.Point.Y + physics.Origin.Y, 4);
        }
        var fault = new NativeRegistrationFaultWorld(failOnAdd: 3);
        Assert.Throws<InvalidOperationException>(() => MapPhysicsRegistration.Register(world, fault));
        Assert.Equal(0, fault.LiveStaticCount);
        var offOrigin = new NativeRegistrationFaultWorld(origin: new Vector3(0.5f, 0, 0));
        var origin = Assert.Throws<MapDocumentException>(() => MapPhysicsRegistration.Register(world, offOrigin));
        Assert.Equal(MapDocumentRefusal.PhysicsRegistrationOriginInvalid, origin.Reason);
        Assert.Equal("Origin", origin.FieldPath);
        Assert.Equal(0.5, origin.PositionX);
        Assert.Equal(0, origin.PositionY);
        Assert.Equal(0, origin.PositionZ);
        Assert.Equal(1_000_000, origin.Limit);
        Assert.Equal(0, offOrigin.LiveStaticCount);
        using var whole = MapPhysicsRegistration.Register(world, new NativeRegistrationFaultWorld(origin: new Vector3(1, 0, 0)));
        Assert.NotEmpty(whole.Handles);
    }

    [Fact]
    public void StackedCave_SidednessHoldsInTheBackend()
    {
        using var physics = PhysicsBackendWorlds.CreateDefault();
        using var r = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), physics);
        Assert.True(physics.Raycast(NativeWorldFixtures.InLowerRoom, Vector3.UnitY, 10f, out var ceiling));
        Assert.Equal(3f, ceiling.Point.Y, 4);
        Assert.True(physics.Raycast(NativeWorldFixtures.InLowerRoom, -Vector3.UnitY, 10f, out var floor));
        Assert.Equal(0f, floor.Point.Y, 4);
        Assert.True(physics.Raycast(NativeWorldFixtures.InShaftBelowUpperFloor, Vector3.UnitY, 10f, out var shaftTop));
        Assert.Equal(6.5f, shaftTop.Point.Y, 4);
    }

    [Fact]
    public void FeatureQueryFaces_MapToCanonicalOwners()
    {
        var world = NativeWorldFixtures.BuildStackedCave();
        using var physics = PhysicsBackendWorlds.CreateDefault();
        var evidence = (IPhysicsStaticEvidence)physics;
        using var r = MapPhysicsRegistration.Register(world, physics);
        var chunk = r.Handles.First(h => r.TryOwner(h, out var o) && o.Kind == MapStaticKind.TerrainChunk && o.OwnerId == NativeWorldFixtures.LowerFloorChunkId);
        var expected = world.Terrain.Chunks.Single(c => c.ChunkId == NativeWorldFixtures.LowerFloorChunkId);
        var installed = world.Statics.Single(s => s.OwnerId == NativeWorldFixtures.LowerFloorChunkId);
        var mesh = Assert.IsType<TriangleMeshShape>(installed.Shape);
        Span<CapsuleIncidentFace> faces = stackalloc CapsuleIncidentFace[256];
        foreach (var at in new[] { NativeWorldFixtures.InsideOneLowerFloorTriangle, NativeWorldFixtures.OnLowerFloorTriangleEdge })
        {
            Vector3 local = at - installed.Position;
            int[] expectedFaces = Enumerable.Range(0, mesh.Indices.Length / 3)
                .Where(id => TriangleContainsXz(mesh, id, local)).ToArray();
            Assert.Equal(at == NativeWorldFixtures.OnLowerFloorTriangleEdge ? 2 : 1, expectedFaces.Length);
            using var lease = ((IPhysicsQueryLeaseSource)physics).AcquireQueryReadLease();
            if (evidence.MayDriftFromAuthored && expectedFaces.Length == 2)
            {
                Vector3 represented = RepresentedEdgeAt(evidence, lease, chunk, at, expectedFaces);
                CapsuleIncidentFace previous = faces[0];
                var edge = ((IPhysicsCapsuleFeatures)physics).QueryCapsuleFeature(lease, chunk, new CapsuleShape(0.2f, 0.4f),
                    Pose.At(represented + new Vector3(0, 0.405f, 0)), 0.01f, faces);
                Assert.Equal(CapsuleFeatureStatus.Unresolved, edge.Status);
                Assert.Equal(0, edge.Written);
                Assert.Equal(previous, faces[0]);
                continue;
            }
            var result = ((IPhysicsCapsuleFeatures)physics).QueryCapsuleFeature(lease, chunk, new CapsuleShape(0.2f, 0.4f), Pose.At(at + new Vector3(0, 0.405f, 0)), 0.01f, faces);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            Assert.Equal(expectedFaces, faces[..result.Written].ToArray().Select(face => face.FaceId).Order().ToArray());
            for (int i = 0; i < result.Written; i++)
            {
                Assert.True(r.TryFaceOwner(chunk, faces[i].FaceId, out var face));
                Assert.Equal(expected.TriangleOwners[faces[i].FaceId], face);
                Assert.Equal(MapFaceRole.SupportFloor, expected.TriangleRoles[faces[i].FaceId]);
            }
        }
    }

    static Vector3 RepresentedEdgeAt(IPhysicsStaticEvidence evidence, IPhysicsQueryLease lease,
        StaticHandle chunk, Vector3 authored, int[] expectedFaces)
    {
        var faces = new Dictionary<int, PhysicsEvidencePoint[]>();
        var extent = new Vector3(0.01f);
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            evidence.CaptureStaticEvidence(lease, authored - extent, authored + extent, 256, Visit));
        PhysicsEvidencePoint[] shared = faces[expectedFaces[0]].Intersect(faces[expectedFaces[1]]).ToArray();
        Assert.Equal(2, shared.Length);
        var a = shared[0];
        var b = shared[1];
        Assert.InRange(authored.X, Math.Min(a.X, b.X), Math.Max(a.X, b.X));
        double z = a.Z + (authored.X - a.X) * (b.Z - a.Z) / (b.X - a.X);
        var represented = new Vector3(authored.X, (float)a.Y, (float)z);
        Assert.Equal(a.Y, b.Y);
        Assert.Equal(a.Y, (double)represented.Y);
        Assert.Equal((b.X - a.X) * (represented.Z - a.Z), (b.Z - a.Z) * (represented.X - a.X));
        return represented;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            if (face.Static == chunk && expectedFaces.Contains(face.Feature)) faces.Add(face.Feature, points.ToArray());
            return true;
        }
    }

    [Fact]
    public void Dispose_RetriesAfterARefusedRemoval()
    {
        var fault = new NativeRegistrationFaultWorld(failOnRemove: 2);
        var r = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), fault);
        int installed = fault.LiveStaticCount;
        Assert.True(installed > 2);
        Assert.Single(Assert.Throws<AggregateException>(r.Dispose).InnerExceptions);
        Assert.Equal(1, fault.LiveStaticCount);
        Assert.Single(r.Handles);
        r.Dispose();
        Assert.Equal(0, fault.LiveStaticCount);
        Assert.Empty(r.Handles);
        Assert.Equal(installed, fault.Removed.Count);
    }

    [Fact]
    public void Dispose_AfterThePhysicsWorldWasDisposed_Completes()
    {
        var physics = PhysicsBackendWorlds.CreateDefault();
        var r = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), physics);
        Assert.NotEmpty(r.Handles);
        physics.Dispose();
        r.Dispose();
        Assert.Empty(r.Handles);
        r.Dispose();
    }

    [Fact]
    public void Rollback_RemovesInReverseOrder()
    {
        var fault = new NativeRegistrationFaultWorld(failOnAdd: 4);
        Assert.Throws<InvalidOperationException>(() => MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), fault));
        Assert.Equal(new[] { 3, 2, 1 }, fault.Removed);
        Assert.Equal(0, fault.LiveStaticCount);
    }

    [Fact]
    public void OriginBeyondTheWorldLimit_IsRefused()
    {
        var far = new NativeRegistrationFaultWorld(origin: new Vector3(0f, 0f, 2_000_000f));
        var world = NativeWorldFixtures.BuildStackedCave();
        var error = Assert.Throws<MapDocumentException>(() => MapPhysicsRegistration.Register(world, far));
        Assert.Equal(MapDocumentRefusal.PhysicsRegistrationOriginInvalid, error.Reason);
        Assert.Equal(0, error.PositionX);
        Assert.Equal(0, error.PositionY);
        Assert.Equal(2_000_000, error.PositionZ);
        Assert.Equal(1_000_000, error.Limit);
        Assert.Equal(0, far.LiveStaticCount);
        using var boundary = MapPhysicsRegistration.Register(world, new NativeRegistrationFaultWorld(origin: new Vector3(0, 0, 1_000_000)));
        Assert.NotEmpty(boundary.Handles);
    }

    [Fact]
    public void TryFaceOwner_RefusesPlacementsOutOfRangeFacesAndForeignHandles()
    {
        var world = NativeWorldFixtures.BuildBridge();
        using var physics = PhysicsBackendWorlds.CreateDefault();
        using var r = MapPhysicsRegistration.Register(world, physics);
        int placement = world.Statics.ToList().FindIndex(s => s.Kind == MapStaticKind.Placement);
        int terrain = world.Statics.ToList().FindIndex(s => s.Kind == MapStaticKind.TerrainChunk);
        Assert.False(r.TryFaceOwner(r.Handles[placement], 0, out _));
        Assert.True(r.TryFaceOwner(r.Handles[terrain], 0, out _));
        Assert.False(r.TryFaceOwner(r.Handles[terrain], world.Statics[terrain].TriangleOwners.Count, out _));
        Assert.False(r.TryFaceOwner(r.Handles[terrain], -1, out _));
        var foreign = new StaticHandle(-1);
        Assert.DoesNotContain(foreign, r.Handles);
        Assert.False(r.TryFaceOwner(foreign, 0, out _));
        Assert.False(r.TryOwner(foreign, out _));
    }

    [Fact]
    public void RebaseWithAHeightOffset_StillHitsTheFloorAtWorldZero()
    {
        using var physics = PhysicsBackendWorlds.CreateDefault();
        physics.Rebase(new Vector3(64, 32, -64));
        using var r = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), physics);
        Assert.True(physics.Raycast(NativeWorldFixtures.InLowerRoom - physics.Origin, -Vector3.UnitY, 10f, out var hit));
        Assert.Equal(0f, hit.Point.Y + physics.Origin.Y, 4);
    }

    // Whether triangle t of the mesh contains the XZ of a point in the mesh's own frame, edges included.
    static bool TriangleContainsXz(TriangleMeshShape mesh, int t, Vector3 p)
    {
        Vector3 a = mesh.Vertices[mesh.Indices[3 * t]], b = mesh.Vertices[mesh.Indices[3 * t + 1]],
            c = mesh.Vertices[mesh.Indices[3 * t + 2]];
        static float Side(Vector3 u, Vector3 v, Vector3 q) => (v.X - u.X) * (q.Z - u.Z) - (v.Z - u.Z) * (q.X - u.X);
        float ab = Side(a, b, p), bc = Side(b, c, p), ca = Side(c, a, p);
        return (ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0);
    }

    [Fact]
    public void BridgeDeck_OverhangsSupportAndParapetsBlock()
    {
        using var physics = PhysicsBackendWorlds.CreateDefault();
        using var r = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildBridge(), physics);
        foreach (float x in new[] { -8.75f, 8.75f })
        {
            Assert.True(physics.Raycast(new Vector3(x, 10f, 0f), -Vector3.UnitY, 20f, out var deck));
            Assert.Equal(2.825f, deck.Point.Y, 4);
        }
        Assert.True(physics.Raycast(NativeWorldFixtures.OnDeckFacingParapet, Vector3.UnitZ, 3f, out var parapet));
        Assert.True(r.TryOwner(parapet.Body!.Value, out var owner) && owner.OwnerId.StartsWith("parapet-", StringComparison.Ordinal));
    }

    [Fact]
    public void LegacyMoveContext_IsLegacyOnly()
    {
        using var physics = PhysicsBackendWorlds.CreateDefault();
        using var native = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildStackedCave(), physics);
        var error = Assert.Throws<MapDocumentException>(() => native.CreateLegacyMoveContext());
        Assert.Equal(MapDocumentRefusal.PhysicsLegacyMoveContextUnsupported, error.Reason);
        Assert.Equal(2, error.ResolverVersion);
        using var legacyPhysics = PhysicsBackendWorlds.CreateDefault();
        using var legacy = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildLegacySlope(), legacyPhysics);
        Assert.Same(legacyPhysics, legacy.CreateLegacyMoveContext().Physics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolverOneContextRefusesContactOnFirstUseNamingNativeG1b(bool water)
    {
        using var physics = PhysicsBackendWorlds.CreateDefault();
        using var registration = MapPhysicsRegistration.Register(NativeWorldFixtures.BuildLegacySlope(), physics);
        using var context = registration.CreateLegacyMoveContext(water);
        var tuning = KhaozEngine.Locomotion.MoveTuning.Default with
        {
            Controller = KhaozEngine.Locomotion.MovementControllerKind.Contact,
            Water = new(KhaozEngine.Locomotion.WaterTraversalMode.DryOnly)
        };
        Assert.False(context.SupportsContactController);
        var failure = Assert.Throws<GroundContactCapabilityException>(() => KhaozEngine.Movement.NpcGroundMovement.Hold(
            default, 0.1f, tuning, context));
        Assert.Equal(GroundContactCapabilityRefusal.ContactProducerRestricted, failure.Reason);
        Assert.Equal(GroundContactProducerKind.MapDocResolverOne, failure.ProducerKind);
        Assert.Equal(GroundContactCapability.NativeMapDocContact, failure.RequiredCapability);
        Assert.NotNull(failure.Restriction);
        Assert.IsAssignableFrom<NotSupportedException>(failure);
        var legacy = KhaozEngine.Movement.NpcGroundMovement.Hold(default, 0.1f,
            tuning with { Controller = KhaozEngine.Locomotion.MovementControllerKind.Legacy, Water = default }, context);
        Assert.True(float.IsFinite(legacy.Position.Y));
    }
}
