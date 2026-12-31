using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltShapeInput
{
    private readonly List<khaoz_shape_leaf_desc> _leaves = [];
    private readonly List<khaoz_vec3> _vertices = [];
    private readonly List<uint> _indices = [];

    private readonly List<JoltAuthoredSource> _authored = [];
    internal JoltAuthoredSource[] Authored => _authored.ToArray();

    internal JoltShapeInput(PhysicsShape shape)
    {
        var pending = new Stack<(CompoundChild Child, bool Exit)>();
        var parents = new HashSet<CompoundShape>();
        pending.Push((new CompoundChild(shape, Pose.Identity), false));
        while (pending.TryPop(out var visit))
        {
            CompoundChild child = visit.Child;
            if (visit.Exit)
            {
                parents.Remove((CompoundShape)child.Shape);
                continue;
            }

            ValidatePose(child.Local);
            if (child.Shape is not CompoundShape compound)
            {
                if (parents.Count != 0 && child.Shape is TriangleMeshShape)
                    throw new NotSupportedException("Compound collision children must be convex.");
                AddLeaf(child.Shape, child.Local);
                continue;
            }

            if (compound.Children.Length == 0 || !parents.Add(compound))
                throw new ArgumentException("A compound must have children and cannot own itself.", nameof(shape));
            pending.Push((child, true));
            for (int i = compound.Children.Length - 1; i >= 0; i--)
            {
                CompoundChild part = compound.Children[i];
                ValidatePose(part.Local);
                pending.Push((new CompoundChild(part.Shape, child.Local.Compose(part.Local)), false));
            }
        }
    }

    private static void ValidatePose(Pose pose)
    {
        if (!float.IsFinite(pose.Position.X) || !float.IsFinite(pose.Position.Y) || !float.IsFinite(pose.Position.Z) ||
            !(MathF.Abs(pose.Orientation.LengthSquared() - 1) < 1e-5f))
            throw new ArgumentException("A shape leaf must have a finite rigid pose.", nameof(pose));
    }

    private void AddLeaf(PhysicsShape shape, Pose local)
    {
        int vertex = _vertices.Count;
        int index = _indices.Count;
        var (kind, parameters) = shape switch
        {
            BoxShape box => (khaoz_shape_kind.KHAOZ_SHAPE_BOX, box.HalfExtents),
            SphereShape sphere => (khaoz_shape_kind.KHAOZ_SHAPE_SPHERE, new Vector3(sphere.Radius, 0, 0)),
            CapsuleShape capsule => (khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE, new Vector3(capsule.Radius, capsule.Length, 0)),
            CylinderShape cylinder => (khaoz_shape_kind.KHAOZ_SHAPE_CYLINDER, new Vector3(cylinder.Radius, cylinder.Length, 0)),
            ConvexHullShape hull => (AddHull(hull), Vector3.Zero),
            TriangleMeshShape mesh => (AddMesh(mesh), Vector3.Zero),
            _ => throw new NotSupportedException("This physics shape has no native representation."),
        };
        _authored.Add(JoltAuthoredSource.Capture(shape));
        _leaves.Add(new khaoz_shape_leaf_desc
        {
            kind = (uint)kind,
            first_vertex = (uint)vertex,
            vertex_count = (uint)(_vertices.Count - vertex),
            first_index = (uint)index,
            index_count = (uint)(_indices.Count - index),
            pose = PhysicsBatch.Pose(local),
            parameters = PhysicsBatch.Vector(parameters),
        });
    }

    private khaoz_shape_kind AddHull(ConvexHullShape hull)
    {
        foreach (Vector3 point in hull.Points)
            _vertices.Add(PhysicsBatch.Vector(point));
        return khaoz_shape_kind.KHAOZ_SHAPE_HULL;
    }

    private khaoz_shape_kind AddMesh(TriangleMeshShape mesh)
    {
        Vector3[] vertices = mesh.Vertices;
        int[] indices = mesh.Indices;
        foreach (Vector3 point in vertices)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                throw new ArgumentException("A triangle mesh vertex must be finite.", nameof(mesh));
            _vertices.Add(PhysicsBatch.Vector(point));
        }
        if (indices.Length % 3 != 0)
            throw new ArgumentException("A triangle mesh must provide complete index triples.", nameof(mesh));
        foreach (int index in indices)
        {
            if ((uint)index >= (uint)vertices.Length)
                throw new ArgumentOutOfRangeException(nameof(mesh), "A triangle index is outside the vertex array.");
            _indices.Add((uint)index);
        }
        return khaoz_shape_kind.KHAOZ_SHAPE_MESH;
    }

    internal unsafe int Install(NativeWorldHandle world, khaoz_body_install* body, khaoz_installed_shape* result,
        khaoz_operation_error* error, khaoz_rigid_motion* motion = null)
    {
        fixed (khaoz_shape_leaf_desc* leaves = CollectionsMarshal.AsSpan(_leaves))
        fixed (khaoz_vec3* vertices = CollectionsMarshal.AsSpan(_vertices))
        fixed (uint* indices = CollectionsMarshal.AsSpan(_indices))
        {
            var desc = new khaoz_shape_desc
            {
                leaves = leaves,
                vertices = vertices,
                indices = indices,
                leaf_count = (uint)_leaves.Count,
                vertex_count = (uint)_vertices.Count,
                index_count = (uint)_indices.Count,
            };
            int status = motion == null
                ? KhaozNative.khaoz_physics_install_shape(world.Token, &desc, body, result, error)
                : KhaozNative.khaoz_physics_install_dynamic(world.Token, &desc, body, motion, result, error);
            GC.KeepAlive(world);
            return status;
        }
    }
}
