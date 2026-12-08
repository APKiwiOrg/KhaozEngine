using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using StaticHandle = KhaozEngine.Physics.StaticHandle;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics.Bepu;
using BepuBox = BepuPhysics.Collidables.Box;
using BepuCompound = BepuPhysics.Collidables.Compound;
using BepuHull = BepuPhysics.Collidables.ConvexHull;
using BepuStaticHandle = BepuPhysics.StaticHandle;
using BepuSim = BepuPhysics.Simulation;

namespace KhaozEngine.Tests.Physics;

internal sealed partial class SupportFootprintScene
{
    internal SupportFootprintScene(bool candidate) : this(PhysicsBackendWorlds.Create(candidate, Vector3.Zero)) { }

    internal BepuPhysicsWorld World => (BepuPhysicsWorld)Physics;

    void CaptureAuthored(JoltPhysicsWorld world, StaticHandle owner, PhysicsShape shape, Pose pose)
    {
        var roster = JoltCurvedInstallationOracle.Flatten(shape);
        var curvedLeaves = Enumerable.Range(0, roster.Count)
            .Where(leaf => JoltCurvedInstallationOracle.IsCurved(roster[leaf].Shape)).ToHashSet();
        if (curvedLeaves.Count > 0)
        {
            var curved = SupportFootprintCurvedProofOracle.RepresentedJoltParts(roster, pose, owner);
            installedCurves.Add(owner, curved);
            Curves.AddRange(curved.Select(part => part.Tangent));
        }
        if (curvedLeaves.Count == roster.Count) return;

        foreach (var face in JoltFootprintOracle.CapturePolyhedra(world, owner, curvedLeaves))
        {
            Faces.Add(face.Face);
            CapturedFaces.Add(face);
        }
        if (shape is TriangleMeshShape) Meshes.Add(owner);
    }

    internal void Capture(StaticHandle owner)
    {
        Faces.RemoveAll(f => f.Static == owner);
        Curves.RemoveAll(f => f.Static == owner);
        bool mesh = Meshes.Remove(owner);
        CapturedFaces.RemoveAll(f => f.Face.Static == owner);
        if (Physics is JoltPhysicsWorld jolt)
        {
            if (installedCurves.ContainsKey(owner))
                throw new NotSupportedException("Curved fixtures require authored geometry to recapture their oracle.");
            foreach (var face in JoltFootprintOracle.CapturePolyhedra(jolt, owner, excludedLeaves: null))
            {
                Faces.Add(face.Face);
                CapturedFaces.Add(face);
            }
            if (mesh) Meshes.Add(owner);
            return;
        }
        BepuSim sim = World.SimulationForTests;
        var handles = World.StaticHandlesForTests;
        sim.Statics.GetDescription(handles[owner.Value].Handle, out StaticDescription description);
        TypedIndex shape = description.Shape;
        if (shape.Type == default(Mesh).TypeId)
        {
            Faces.AddRange(SupportNeighborhoodOracle.InstalledMesh(World, owner));
            Meshes.Add(owner);
            return;
        }
        if (shape.Type == default(BepuCompound).TypeId)
        {
            ref BepuCompound compound = ref sim.Shapes.GetShape<BepuCompound>(shape.Index);
            for (int leaf = 0; leaf < compound.Children.Length; leaf++)
            {
                var child = compound.Children[leaf];
                BepuCompound.GetWorldPose(child.LocalPose, description.Pose, out RigidPose pose);
                CapturePolyhedron(sim, child.ShapeIndex, pose, owner, leaf);
            }
        }
        else CapturePolyhedron(sim, shape, description.Pose, owner, 0);
        Curves.AddRange(SupportNeighborhoodOracle.InstalledCurved(World, owner));
    }

    void CapturePolyhedron(BepuSim sim, TypedIndex shape, RigidPose installed, StaticHandle owner, int leaf)
    {
        Pose pose = new(installed.Position, installed.Orientation);
        if (shape.Type == default(BepuBox).TypeId)
        {
            ref BepuBox box = ref sim.Shapes.GetShape<BepuBox>(shape.Index);
            foreach (OracleFace face in SupportNeighborhoodOracle.Box(owner,
                         new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength), pose))
                Faces.Add(face with { ElementId = leaf * 256 + face.ElementId });
        }
        else if (shape.Type == default(BepuHull).TypeId)
        {
            ref BepuHull hull = ref sim.Shapes.GetShape<BepuHull>(shape.Index);
            for (int face = 0; face < hull.FaceToVertexIndicesStart.Length; face++)
            {
                hull.GetVertexIndicesForFace(face, out var indices);
                var vertices = new OracleVector[indices.Length];
                var local = new Vector3[indices.Length];
                for (int i = 0; i < indices.Length; i++)
                {
                    hull.GetPoint(indices[i], out Vector3 point);
                    local[i] = point;
                    vertices[i] = SupportNeighborhoodOracle.Point(pose, point);
                }
                Faces.Add(new(owner, leaf * 256 + face, vertices) { ExactVertices = SupportFootprintExactOracle.Transform(local, pose) });
            }
        }
    }
}

internal static partial class SupportFootprintScenes
{
    internal static SupportFootprintResult PublishTestFootprint(SupportFootprintProof collector,
        IPhysicsWorld receiver, IPhysicsQueryLease lease, Span<SupportFootprintMember> members, Span<ulong> joins,
        bool certificationJoins)
    {
        var payload = collector.Evaluate(members.Length, joins.Length, certificationJoins, default);
        if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
        var result = SupportFootprintResult.Completed(receiver, lease, payload.Members, payload.Witnesses,
            payload.AxisVerdict, payload.FootVerdict);
        collector.CopyTo(members, joins, default);
        return result;
    }
}

public partial class SupportFootprintTests
{
    // The idle footprint collector of the world's only query scratch. Every operation restores its collector
    // before returning, so this holds between queries even while a lease is open.
    internal static SupportFootprintCollector FootprintScratch(BepuPhysicsWorld world) =>
        Assert.Single(ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed()).Footprints.Idle!;

    internal static BepuPhysics.Simulation SimulationOf(BepuPhysicsWorld world) =>
        world.SimulationForTests;

    internal static IReadOnlyDictionary<int, (BepuPhysics.StaticHandle Handle, BepuPhysics.Collidables.TypedIndex Shape)> HandlesOf(BepuPhysicsWorld world) =>
        world.StaticHandlesForTests;
}
