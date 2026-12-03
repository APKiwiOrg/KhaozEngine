using System.Collections.Generic;
using KhaozEngine.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics.Bepu;
using R = KhaozEngine.Tests.Physics.InstalledPoseOracle.R;
using V = KhaozEngine.Tests.Physics.InstalledPoseOracle.V;
using Bounds = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Bounds;
using Point = KhaozEngine.Tests.Physics.SupportFootprintExactOracle.Point;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

internal static partial class SupportFootprintCurvedProofOracle
{
    internal static IReadOnlyList<InstalledPart> Installed(BepuPhysicsWorld world, StaticHandle owner)
    {
        var sim = world.SimulationForTests;
        var handles = world.StaticHandlesForTests;
        sim.Statics.GetDescription(handles[owner.Value].Handle, out StaticDescription description);
        var result = new List<InstalledPart>();
        Pose parent = new(description.Pose.Position, description.Pose.Orientation);
        void Add(TypedIndex index, Pose pose, int leaf)
        {
            Point centre = Point.Exact(V.From(pose.Position));
            // The represented Y column of the actual installed leaf pose, independently rounded per operation.
            V source = InstalledPoseOracle.Represented(pose.Orientation).Y;
            Bounds length = Bounds.Root(source.LengthSquared);
            var axis = new Point((Bounds)source.X / length, (Bounds)source.Y / length, (Bounds)source.Z / length);
            int id = leaf * SupportNeighborhoodOracle.TangentLeafStride;
            void Part(OracleSurface surface, float radius, float half, int part) => result.Add(new(
                new OracleTangent(owner, id + part, surface, centre.Middle, axis.Middle, radius, half)
                { ExactAxis = axis }, centre, axis,
                R.From(radius), R.From(half)));
            if (index.Type == default(Sphere).TypeId)
                Part(OracleSurface.Round, sim.Shapes.GetShape<Sphere>(index.Index).Radius, 0, 0);
            else if (index.Type == default(Capsule).TypeId)
            {
                ref Capsule capsule = ref sim.Shapes.GetShape<Capsule>(index.Index);
                Part(OracleSurface.Round, capsule.Radius, capsule.HalfLength, 0);
            }
            else if (index.Type == default(Cylinder).TypeId)
            {
                ref Cylinder cylinder = ref sim.Shapes.GetShape<Cylinder>(index.Index);
                Part(OracleSurface.CylinderSide, cylinder.Radius, cylinder.HalfLength, 0);
                Part(OracleSurface.CylinderTop, cylinder.Radius, cylinder.HalfLength, 1);
                Part(OracleSurface.CylinderBottom, cylinder.Radius, cylinder.HalfLength, 2);
            }
        }
        if (description.Shape.Type == default(Compound).TypeId)
        {
            ref Compound compound = ref sim.Shapes.GetShape<Compound>(description.Shape.Index);
            for (int leaf = 0; leaf < compound.Children.Length; leaf++)
            {
                var child = compound.Children[leaf];
                Add(child.ShapeIndex, InstalledPoseOracle.Composed(new(child.LocalPose.Position,
                    child.LocalPose.Orientation), parent), leaf);
            }
        }
        else Add(description.Shape, parent, 0);
        return result;
    }
}
