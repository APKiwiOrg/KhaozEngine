using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public partial class SupportFootprintTests
{
    public static IEnumerable<object[]> SlopedPartitions() => PhysicsBackendWorlds.WithBackends(
        [[FootprintPartition.Boxes], [FootprintPartition.Hulls], [FootprintPartition.Compound], [FootprintPartition.Mesh]]);

    [Theory, MemberData(nameof(SlopedPartitions))]
    [Trait("Category", "PhysicsParity")]
    public void InstalledSlopedFacesResolveAcrossPartitions(FootprintPartition partition, bool candidate)
    {
        foreach (float slope in new[] { 50f, 60f, 70f })
        {
            using var scene = SupportFootprintScenes.HiddenCrate(partition, slope: slope, candidate: candidate);
            var request = Request();
            if (candidate)
            {
                using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(scene.Physics).AcquireQueryReadLease();
                var members = new SupportFootprintMember[256];
                var joins = new ulong[1024];
                var result = Capability(scene.Physics).QuerySupportFootprint(lease, request, members, joins);
                CheckQueryOracle(scene, request, result, members, joins);
                continue;
            }
            foreach (SupportPolygon polygon in CapturedPolygons(scene, request))
            {
                OracleFace face = scene.Faces.Find(f => f.Static == polygon.Static && f.ElementId == polygon.ElementId)!;
                FootprintOracleMember? oracle = SupportFootprintOracle.Polygon(face, request);
                GeometrySign measured = SupportFootprintPolygon.Measure(polygon, request, out var member);
                Assert.True(measured == (oracle is null ? GeometrySign.Negative : GeometrySign.Positive),
                    $"{partition} slope={slope} {polygon.Static}/{polygon.ElementId} {measured}");
                if (oracle is not null && oracle.Normal.Y > 0 && oracle.HasDiscMaximum) CheckMaximum(member, oracle);
            }
        }
    }

    static List<SupportPolygon> CapturedPolygons(SupportFootprintScene scene, SupportFootprintRequest request)
    {
        var simulation = scene.World.SimulationForTests;
        var handles = scene.World.StaticHandlesForTests;
        var polygons = new List<SupportPolygon>();
        var pool = new SupportPolygonPool();
        var scratch = new CapsuleFeatureCaptureScratch();
        var leaves = new List<CapsuleFeaturePolyhedron>();
        Assert.True(SupportFootprintBounds.TryCreate(request, out var bounds));
        foreach (var (owner, installed) in handles)
        {
            simulation.Statics.GetDescription(installed.Handle, out StaticDescription description);
            if (SupportNeighborhoodMesh.IsMesh(description.Shape))
                Assert.Equal(CapsuleFeatureStatus.Complete, SupportNeighborhoodMesh.Polygons(simulation,
                    description.Shape, description.Pose, new StaticHandle(owner), FeaturePoint.Exact(new Vector3(0, bounds.Minimum.Y, 0)),
                    FeaturePoint.Exact(new Vector3(0, bounds.Maximum.Y, 0)),
                    [bounds.Minimum.X, bounds.Minimum.Y, bounds.Minimum.Z],
                    [bounds.Maximum.X, bounds.Maximum.Y, bounds.Maximum.Z], GeometryInterval.Exact(1), [], pool, polygons, exactZeroProducts: true));
            else
            {
                scratch.Reset();
                Assert.Equal(CapsuleFeatureStatus.Complete, SupportNeighborhoodPolyhedra.Capture(simulation,
                    description.Shape, description.Pose, scratch, leaves));
                foreach (var leaf in leaves) SupportPolygons.Polygons(new StaticHandle(owner), leaf, pool, polygons, footprint: true);
            }
        }
        Assert.NotEmpty(polygons);
        return polygons;
    }
}
