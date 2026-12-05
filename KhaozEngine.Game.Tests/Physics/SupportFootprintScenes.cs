using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;
using StaticHandle = KhaozEngine.Physics.StaticHandle;
using CompoundChild = KhaozEngine.Physics.CompoundChild;

namespace KhaozEngine.Tests.Physics;

public enum FootprintPartition { Boxes, Hulls, Compound, Mesh }

/// <summary>Independent geometry for footprint fixtures and their proof oracles.</summary>
internal sealed partial class SupportFootprintScene(bool candidate = PhysicsBackendWorlds.DefaultIsCandidate) : IDisposable
{
    internal IPhysicsWorld Physics { get; } = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
    internal List<CapturedPolyhedronFace> CapturedFaces { get; } = [];
    internal StaticHandle Crate { get; set; }
    internal List<OracleFace> Faces { get; } = [];
    internal List<OracleTangent> Curves { get; } = [];
    /// <summary>Statics installed as triangle meshes, whose faces are open triangles rather than a convex solid.</summary>
    internal HashSet<StaticHandle> Meshes { get; } = [];

    internal StaticHandle Install(PhysicsShape shape, Pose pose)
    {
        StaticHandle handle = Physics.AddStatic(shape, pose);
        if (Physics is JoltPhysicsWorld jolt) CaptureAuthored(jolt, handle, shape, pose);
        else Capture(handle);
        return handle;
    }

    readonly Dictionary<StaticHandle, IReadOnlyList<SupportFootprintCurvedProofOracle.InstalledPart>> installedCurves = [];

    internal StaticHandle InstallCurvedFixture(PhysicsShape shape, Pose pose)
    {
        if (Physics is JoltPhysicsWorld)
        {
            StaticHandle handle = Install(shape, pose);
            Assert.NotEmpty(CurvedParts(handle));
            return handle;
        }
        var parts = SupportFootprintCurvedProofOracle.AuthoredParts(shape, pose, default);
        Assert.NotEmpty(parts);
        StaticHandle owner = Install(shape, pose);
        var owned = parts.Select(part => part with { Tangent = part.Tangent with { Static = owner } }).ToArray();
        Assert.Equal(SupportFootprintCurvedProofOracle.Installed(World, owner), owned);
        installedCurves.Add(owner, owned);
        Curves.RemoveAll(part => part.Static == owner);
        Curves.AddRange(owned.Select(part => part.Tangent));
        return owner;
    }

    internal IReadOnlyList<SupportFootprintCurvedProofOracle.InstalledPart> CurvedParts(StaticHandle owner) =>
        installedCurves[owner];

    internal IPhysicsQueryLease AcquireQueryReadLease() => ((IPhysicsQueryLeaseSource)Physics).AcquireQueryReadLease();

    internal StaticHandle InstallFixture(PhysicsShape shape, Pose pose, M basis)
    {
        if (shape is CompoundShape)
            throw new NotSupportedException("The authored fixture supports one leaf.");

        Pose centeredPose = SupportFootprintSourceFixture.PrimitiveCentre(shape, pose, basis);

        StaticHandle owner = Physics.AddStatic(shape, pose);
        Faces.AddRange(SupportNeighborhoodOracle.FixtureFaces(owner, shape, pose, basis));
        foreach (var part in SupportFootprintCurvedProofOracle.Parts(owner, shape, centeredPose, basis.Y))
            Curves.Add(part.Tangent);
        if (shape is TriangleMeshShape) Meshes.Add(owner);
        return owner;
    }

    public void Dispose() => Physics.Dispose();
}

internal static partial class SupportFootprintScenes
{
    internal static SupportFootprintScene HiddenCrate(FootprintPartition partition, bool reverse = false, float slope = 60, bool candidate = PhysicsBackendWorlds.DefaultIsCandidate)
    {
        var scene = new SupportFootprintScene(candidate);
        float angle = slope * MathF.PI / 180;
        Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        Vector3 top = new(0.2f, 0.25f, 0);
        var shapes = new (PhysicsShape Shape, Pose Pose)[3];
        shapes[0] = (new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
        shapes[1] = (new BoxShape(new((0.12f - 0.05f) / 2, 0.05f, 0.1f)),
            Pose.At(new((0.12f + 0.05f) / 2, 0.05f, 0)));
        shapes[2] = (new BoxShape(new(0.05f / MathF.Cos(angle), 0.1f, 0.2f)),
            new(top + Vector3.Transform(new Vector3(0, -0.1f, 0), tilt), tilt));
        int[] order = reverse ? [2, 1, 0] : [0, 1, 2];
        if (partition == FootprintPartition.Compound)
        {
            var children = new CompoundChild[3];
            for (int i = 0; i < order.Length; i++)
                children[i] = new(shapes[order[i]].Shape, shapes[order[i]].Pose);
            var authored = new List<OracleFace>();
            if (candidate)
                foreach (int index in order)
                {
                    var (shape, pose) = shapes[index];
                    authored.AddRange(SupportNeighborhoodOracle.FixtureFaces(default, shape, pose, Real(pose.Orientation)));
                }
            scene.Crate = scene.Install(new CompoundShape(children), Pose.Identity);
            if (candidate) SupportFootprintSourceFixture.AssertInstalledFaces(scene, scene.Crate, authored);
            return scene;
        }
        foreach (int i in order)
        {
            (PhysicsShape shape, Pose pose) = shapes[i];
            if (partition == FootprintPartition.Hulls)
            {
                var box = (BoxShape)shape;
                shape = new ConvexHullShape(Corners(box.HalfExtents));
            }
            else if (partition == FootprintPartition.Mesh)
            {
                float Height(float x) => 0.25f + MathF.Tan(angle) * (x - 0.2f);
                Vector3[] quad = i switch
                {
                    0 => [new(-2, 0, -2), new(2, 0, -2), new(-2, 0, 2), new(2, 0, 2)],
                    1 => [new(0.05f, 0.1f, -0.1f), new(0.12f, 0.1f, -0.1f),
                        new(0.05f, 0.1f, 0.1f), new(0.12f, 0.1f, 0.1f)],
                    _ => [new(0.15f, Height(0.15f), -0.2f), new(0.25f, Height(0.25f), -0.2f),
                        new(0.15f, Height(0.15f), 0.2f), new(0.25f, Height(0.25f), 0.2f)],
                };
                shape = new TriangleMeshShape(quad, [0, 1, 2, 1, 3, 2]);
                pose = Pose.Identity;
            }
            StaticHandle handle = candidate ? SupportFootprintSourceFixture.InstallPolyhedron(scene, shape, pose)
                : scene.Install(shape, pose);
            if (i == 1) scene.Crate = handle;
        }
        return scene;
    }

    internal static SupportFootprintScene Fan(int count, bool candidate = PhysicsBackendWorlds.DefaultIsCandidate)
    {
        if (count < 3) throw new ArgumentOutOfRangeException(nameof(count));
        var vertices = new Vector3[count * 3];
        for (int i = 0; i < count; i++)
        {
            float a = 2 * MathF.PI * i / count, b = 2 * MathF.PI * (i + 1) / count;
            vertices[3 * i] = Vector3.Zero;
            vertices[3 * i + 1] = new(2 * MathF.Cos(a), 0, 2 * MathF.Sin(a));
            vertices[3 * i + 2] = new(2 * MathF.Cos(b), 0, 2 * MathF.Sin(b));
        }
        var scene = new SupportFootprintScene(candidate);
        int[] indices = new int[vertices.Length];
        for (int i = 0; i < count; i++)
        {
            indices[3 * i] = 3 * i;
            indices[3 * i + 1] = 3 * i + 1;
            indices[3 * i + 2] = 3 * i + 2;
        }
        scene.Install(new TriangleMeshShape(vertices, indices), Pose.Identity);
        Assert.Equal(count, scene.Faces.Count);
        return scene;
    }

    internal static SupportFootprintScene Grid(int cells, bool candidate = PhysicsBackendWorlds.DefaultIsCandidate)
    {
        if (cells < 1) throw new ArgumentOutOfRangeException(nameof(cells));
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        for (int z = 0; z < cells; z++)
            for (int x = 0; x < cells; x++)
            {
                float x0 = -0.2f + 0.4f * x / cells, x1 = -0.2f + 0.4f * (x + 1) / cells;
                float z0 = -0.2f + 0.4f * z / cells, z1 = -0.2f + 0.4f * (z + 1) / cells;
                int start = vertices.Count;
                vertices.AddRange([new(x0, 0, z0), new(x1, 0, z0), new(x0, 0, z1), new(x1, 0, z1)]);
                indices.AddRange([start, start + 1, start + 2, start + 1, start + 3, start + 2]);
            }
        var scene = new SupportFootprintScene(candidate);
        scene.Install(new TriangleMeshShape([.. vertices], [.. indices]), Pose.Identity);
        Assert.Equal(2 * cells * cells, scene.Faces.Count);
        return scene;
    }

    /// <summary>Exactly rawMembers admitted surfaces for the standard origin disc and [-0.4, 0.4] band.
    /// Thick slabs keep their bottom and side faces outside the volume. Curved rows count sphere parts.</summary>
    internal static SupportFootprintScene Cluster(int rawMembers, bool curved, FootprintPartition partition,
        bool candidate = PhysicsBackendWorlds.DefaultIsCandidate)
    {
        if (rawMembers < 1) throw new ArgumentOutOfRangeException(nameof(rawMembers));
        var scene = new SupportFootprintScene(candidate);
        PhysicsShape shape = curved ? new SphereShape(0.25f) : partition switch
        {
            FootprintPartition.Hulls => new ConvexHullShape(Corners(new(2, 1, 2))),
            FootprintPartition.Mesh => new TriangleMeshShape([new(-2, 0, -2), new(2, 0, -2), new(0, 0, 2)], [0, 1, 2]),
            _ => new BoxShape(new(2, 1, 2)),
        };
        Pose pose = Pose.At(new(0, curved ? -0.25f : partition == FootprintPartition.Mesh ? 0 : -1, 0));
        if (partition == FootprintPartition.Compound)
        {
            // Split at the released per-compound leaf limit, keeping the query's 257th pair reachable.
            for (int start = 0; start < rawMembers; start += 128)
            {
                var children = new CompoundChild[Math.Min(128, rawMembers - start)];
                for (int i = 0; i < children.Length; i++) children[i] = new(shape, pose);
                scene.Install(new CompoundShape(children), Pose.Identity);
            }
        }
        else for (int i = 0; i < rawMembers; i++) scene.Install(shape, pose);
        return scene;
    }

    static Vector3[] Corners(Vector3 half)
    {
        var points = new Vector3[8];
        for (int i = 0; i < points.Length; i++)
            points[i] = new((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y,
                (i & 4) == 0 ? -half.Z : half.Z);
        return points;
    }
}
