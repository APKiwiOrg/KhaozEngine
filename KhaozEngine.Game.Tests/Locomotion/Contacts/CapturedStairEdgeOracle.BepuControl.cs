using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using Compound = BepuPhysics.Collidables.Compound;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed partial class CapturedStairEdgeOracle
{
    void CaptureBepu(CapturedStairSweepFixture fixture)
    {
        var raw = new List<SupportPolygon>();
        var sim = CertifiedGeneralSweepFixture.Sim(fixture.Scene.World);
        foreach (var handle in fixture.StairHandles.Append(fixture.Approach).Append(fixture.Landing))
        {
            var entry = CertifiedGeneralSweepFixture.Static(fixture.Scene.World, handle);
            sim.Statics.GetDescription(entry.Handle, out var installed);
            var scratch = new CapsuleFeatureCaptureScratch();
            var leaves = new List<CapsuleFeaturePolyhedron>();
            Assert.Equal(CapsuleFeatureStatus.Complete, SupportNeighborhoodPolyhedra.Capture(sim, entry.Shape,
                installed.Pose, scratch, leaves));
            var pool = new SupportPolygonPool();
            foreach (var leaf in leaves) SupportPolygons.Polygons(handle, leaf, pool, raw, footprint: true);
            if (entry.Shape.Type == default(Compound).TypeId)
            {
                ref Compound compound = ref sim.Shapes.GetShape<Compound>(entry.Shape.Index);
                for (int child = 0; child < compound.Children.Length; child++)
                {
                    var part = compound.Children[child];
                    Compound.GetWorldPose(part.LocalPose, installed.Pose, out var pose);
                    Capture(part.ShapeIndex, pose, handle, child);
                }
            }
            else Capture(entry.Shape, installed.Pose, handle, 0);
        }
        Assert.NotEmpty(faces);

        void Capture(TypedIndex shape, BepuPhysics.RigidPose pose, KhaozEngine.Physics.StaticHandle owner, int leaf)
        {
            if (shape.Type == default(Box).TypeId)
            {
                ref Box box = ref sim.Shapes.GetShape<Box>(shape.Index);
                Add([new(-box.HalfWidth, box.HalfHeight, -box.HalfLength), new(-box.HalfWidth, box.HalfHeight, box.HalfLength),
                    new(box.HalfWidth, box.HalfHeight, box.HalfLength), new(box.HalfWidth, box.HalfHeight, -box.HalfLength)], pose, owner, leaf * SupportPolygons.FaceStride + 3);
                return;
            }
            Assert.Equal(default(ConvexHull).TypeId, shape.Type);
            ref ConvexHull hull = ref sim.Shapes.GetShape<ConvexHull>(shape.Index);
            for (int face = 0; face < hull.FaceToVertexIndicesStart.Length; face++)
            {
                hull.GetVertexIndicesForFace(face, out var indices);
                var points = new Vector3[indices.Length];
                for (int i = 0; i < points.Length; i++) hull.GetPoint(indices[i], out points[i]);
                Add(points, pose, owner, leaf * SupportPolygons.FaceStride + face);
            }
        }

        void Add(Vector3[] local, BepuPhysics.RigidPose pose, KhaozEngine.Physics.StaticHandle owner, int id)
        {
            V[] Transform(M map) => local.Select(p => map.Apply(V.From(p)) + V.From(pose.Position)).ToArray();
            V[] real = Transform(Real(pose.Orientation));
            if (V.Cross(real[1] - real[0], real[2] - real[0]).Y <= R.Zero) return;
            var polygon = Assert.Single(raw, p => p.Static == owner && p.ElementId == id);
            Assert.Equal(local, polygon.SourceVertices.ToArray());
            faces.Add((owner, real, Transform(Represented(pose.Orientation)), polygon));
        }
    }

    internal static void AssertBepuRepresentedDiscriminantWins(CapturedStairSweepFixture fixture, SupportFootprintRequest request)
    {
        using var lease = fixture.Read();
        var sim = CertifiedGeneralSweepFixture.Sim(fixture.Scene.World);
        var scratch = new CapsuleFeatureCaptureScratch();
        var leaves = new List<CapsuleFeaturePolyhedron>();
        var pool = new SupportPolygonPool();
        var polygons = new List<SupportPolygon>();
        bool disagreement = false;
        foreach (StaticHandle handle in fixture.StairHandles)
        {
            var entry = CertifiedGeneralSweepFixture.Static(fixture.Scene.World, handle);
            sim.Statics.GetDescription(entry.Handle, out var installed);
            Assert.Equal(CapsuleFeatureStatus.Complete, SupportNeighborhoodPolyhedra.Capture(sim, entry.Shape, installed.Pose, scratch, leaves));
            foreach (CapsuleFeaturePolyhedron leaf in leaves)
            {
                polygons.Clear();
                SupportPolygons.Polygons(handle, leaf, pool, polygons, footprint: true);
                foreach (SupportPolygon polygon in polygons)
                    for (int edge = 0; edge < polygon.SourceVertices.Length; edge++)
                    {
                        V a = V.From(polygon.SourceVertices[edge]), b = V.From(polygon.SourceVertices[(edge + 1) % polygon.SourceVertices.Length]);
                        R Discriminant(M map)
                        {
                            V e = map.Apply(b - a), p = map.Apply(a) + V.From(leaf.InstalledWorldPose.Position) -
                                new V(R.From(request.Axis.X), R.Zero, R.From(request.Axis.Y));
                            return (e.X.Square() + e.Z.Square()) * R.From(request.Radius).Square() -
                                (p.X * e.Z - p.Z * e.X).Square();
                        }
                        R real = Discriminant(Real(leaf.InstalledWorldPose.Orientation));
                        R represented = Discriminant(InstalledPoseOracle.Represented(leaf.InstalledWorldPose.Orientation));
                        if (real >= R.Zero || represented <= R.Zero) continue;
                        disagreement = true;
                        Assert.Equal(GeometrySign.Positive, polygon.SourcePredicates.EdgeDiscriminant(polygon, edge,
                            FeaturePoint.Exact(new Vector3(request.Axis.X, 0, request.Axis.Y)), FeatureNumber.Exact(request.Radius)));
                    }
            }
        }
        Assert.True(disagreement);
    }
}
