using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;
using KhaozEngine.Physics.Bepu;
using BepuCapsule = BepuPhysics.Collidables.Capsule;
using BepuCompound = BepuPhysics.Collidables.Compound;
using BepuCylinder = BepuPhysics.Collidables.Cylinder;
using BepuHull = BepuPhysics.Collidables.ConvexHull;
using BepuMesh = BepuPhysics.Collidables.Mesh;
using BepuSim = BepuPhysics.Simulation;
using BepuSphere = BepuPhysics.Collidables.Sphere;
using BepuStaticDescription = BepuPhysics.StaticDescription;
using BepuStaticHandle = BepuPhysics.StaticHandle;
using BepuTypedIndex = BepuPhysics.Collidables.TypedIndex;

namespace KhaozEngine.Tests.Physics;

internal static partial class SupportNeighborhoodOracle
{
    /// <summary>The faces of the only static in <paramref name="world"/>, a convex hull in its centroid wrapper,
    /// read from the installed shape.</summary>
    internal static List<OracleFace> InstalledHull(BepuPhysicsWorld world, StaticHandle owner,
        Func<Pose, Pose, Vector3, OracleVector>? historical = null, Vector3[]? authored = null)
    {
        BepuSim simulation = world.SimulationForTests;
        Assert.Equal(1, simulation.Statics.Count);
        ref var body = ref simulation.Statics[0];
        Assert.Equal(default(BepuCompound).TypeId, body.Shape.Type);
        ref BepuCompound compound = ref simulation.Shapes.GetShape<BepuCompound>(body.Shape.Index);
        Assert.Equal(1, compound.Children.Length);
        ref var child = ref compound.Children[0];
        Assert.Equal(default(BepuHull).TypeId, child.ShapeIndex.Type);
        Assert.Equal(Quaternion.Identity, child.LocalPose.Orientation);
        ref BepuHull hull = ref simulation.Shapes.GetShape<BepuHull>(child.ShapeIndex.Index);
        BepuCompound.GetWorldPose(child.LocalPose, body.Pose, out var installedPose);
        Pose pose = new(installedPose.Position, installedPose.Orientation);
        Pose root = new(body.Pose.Position, body.Pose.Orientation), localPose = new(child.LocalPose.Position, child.LocalPose.Orientation);
        var faces = new List<OracleFace>();
        for (int face = 0; face < hull.FaceToVertexIndicesStart.Length; face++)
        {
            hull.GetVertexIndicesForFace(face, out var indices);
            var vertices = new OracleVector[indices.Length];
            var local = new Vector3[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                hull.GetPoint(indices[i], out Vector3 point);
                local[i] = point;
                vertices[i] = historical is null ? Point(pose, point) : historical(root, localPose, point);
            }
            faces.Add(new OracleFace(owner, face, vertices)
            {
                ExactVertices = SupportFootprintExactOracle.Transform(local, pose),
                SourcePoints = authored is null ? null : local.Select(SourcePoint).ToArray(),
            });
        }
        return faces;

        InstalledPoseOracle.V? SourcePoint(Vector3 point)
        {
            var retained = authored!.Where(source => source - localPose.Position == point).Distinct().Take(2).ToArray();
            return retained.Length switch
            {
                0 => InstalledPoseOracle.V.From(point) + InstalledPoseOracle.V.From(localPose.Position),
                1 => InstalledPoseOracle.V.From(retained[0]),
                _ => null,
            };
        }
    }

    /// <summary>The triangles of mesh static <paramref name="owner"/>, read from the installed shape and pose. Element
    /// id is the triangle index. Vertices run A, C, B so the normal is the backend's front, Cross(C - A, B - A).</summary>
    internal static List<OracleFace> InstalledMesh(BepuPhysicsWorld world, StaticHandle owner,
        Func<Pose, Vector3, OracleVector>? historical = null)
    {
        BepuSim simulation = Installed(world, owner, out BepuStaticDescription description);
        Assert.Equal(default(BepuMesh).TypeId, description.Shape.Type);
        ref BepuMesh mesh = ref simulation.Shapes.GetShape<BepuMesh>(description.Shape.Index);
        Assert.Equal(Vector3.One, mesh.Scale);
        Pose pose = new(description.Pose.Position, description.Pose.Orientation);
        OracleVector World(Vector3 local) => historical is null ? Point(pose, local) : historical(pose, local);
        var faces = new List<OracleFace>();
        for (int i = 0; i < mesh.Triangles.Length; i++)
        {
            ref var triangle = ref mesh.Triangles[i];
            faces.Add(new OracleFace(owner, i, [World(triangle.A), World(triangle.C), World(triangle.B)])
            {
                ExactVertices = SupportFootprintExactOracle.Transform([triangle.A, triangle.C, triangle.B],
                new Pose(description.Pose.Position, description.Pose.Orientation))
            });
        }
        return faces;
    }

    /// <summary>The curved surface elements of static <paramref name="owner"/>, read from the installed shapes and
    /// poses: a sphere or capsule static, or every sphere, capsule and cylinder leaf of a compound. A cylinder's leaf
    /// pose carries the base alignment lift.</summary>
    internal static List<OracleTangent> InstalledCurved(BepuPhysicsWorld world, StaticHandle owner,
        Func<Pose, Pose?, (OracleVector Centre, OracleVector Axis)>? historical = null)
    {
        BepuSim simulation = Installed(world, owner, out BepuStaticDescription description);
        var tangents = new List<OracleTangent>();
        Quaternion orientation = description.Pose.Orientation;
        OracleVector position = OracleVector.From(description.Pose.Position);
        if (description.Shape.Type != default(BepuCompound).TypeId)
        {
            var frame = historical is null ? (position, RepresentedAxis(orientation))
                : historical(new(description.Pose.Position, orientation), null);
            AddCurved(simulation, description.Shape, owner, 0, frame.Item1, frame.Item2, tangents);
            return tangents;
        }
        ref BepuCompound compound = ref simulation.Shapes.GetShape<BepuCompound>(description.Shape.Index);
        for (int leaf = 0; leaf < compound.Children.Length; leaf++)
        {
            var child = compound.Children[leaf];
            // The actual composed binary32 leaf pose, whose represented Y column is the support axis.
            BepuCompound.GetWorldPose(child.LocalPose, description.Pose, out var installed);
            OracleVector centre = OracleVector.From(installed.Position);
            OracleVector axis = RepresentedAxis(installed.Orientation);
            if (historical is not null)
                (centre, axis) = historical(new(description.Pose.Position, orientation), new Pose(child.LocalPose.Position, child.LocalPose.Orientation));
            AddCurved(simulation, child.ShapeIndex, owner, leaf, centre, axis, tangents);
        }
        return tangents;
    }

    static void AddCurved(BepuSim simulation, BepuTypedIndex shape, StaticHandle owner, int leaf, OracleVector centre,
        OracleVector axis, List<OracleTangent> tangents)
    {
        int id = leaf * TangentLeafStride;
        if (shape.Type == default(BepuSphere).TypeId)
        {
            float radius = simulation.Shapes.GetShape<BepuSphere>(shape.Index).Radius;
            tangents.Add(new(owner, id, OracleSurface.Round, centre, axis, radius, 0));
        }
        else if (shape.Type == default(BepuCapsule).TypeId)
        {
            BepuCapsule capsule = simulation.Shapes.GetShape<BepuCapsule>(shape.Index);
            tangents.Add(new(owner, id, OracleSurface.Round, centre, axis, capsule.Radius, capsule.HalfLength));
        }
        else if (shape.Type == default(BepuCylinder).TypeId)
        {
            BepuCylinder cylinder = simulation.Shapes.GetShape<BepuCylinder>(shape.Index);
            foreach (OracleSurface surface in (ReadOnlySpan<OracleSurface>)[OracleSurface.CylinderSide,
                         OracleSurface.CylinderTop, OracleSurface.CylinderBottom])
                tangents.Add(new(owner, id + (int)surface - 1, surface, centre, axis, cylinder.Radius,
                    cylinder.HalfLength));
        }
    }

    static BepuSim Installed(BepuPhysicsWorld world, StaticHandle owner, out BepuStaticDescription description)
    {
        BepuSim simulation = world.SimulationForTests;
        var handles = world.StaticHandlesForTests;
        simulation.Statics.GetDescription(handles[owner.Value].Handle, out description);
        return simulation;
    }
}
