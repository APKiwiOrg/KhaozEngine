using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private readonly Dictionary<ulong, WearableClothSupport> _clothSupportShapes = [];
    private readonly Dictionary<ulong, ulong> _registeredClothShapes = [];
    private readonly Dictionary<(ulong Shape, uint Leaf), WearableClothSupport> _worldClothShapes = [];

    internal JoltWorldGate.Interval EnterClothMutation()
    {
        var write = _gate.EnterWrite();
        try
        {
            RequireLive();
            return write;
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    internal JoltWorldGate.Interval EnterClothRelease() => _gate.EnterWrite();

    internal ulong ClothWorldToken => _native.Token;
    internal bool IsClothWorldDisposed => _disposed;
    internal void ClothMovedSupports() => _geometryGeneration = checked(_geometryGeneration + 1);

    internal ulong InstallClothSupport(PhysicsShape shape, Pose pose, ulong id, float friction, bool cosmeticOnly = true)
    {
        using var write = EnterClothMutation();
        if (shape is not (BoxShape or CapsuleShape or SphereShape or ConvexHullShape or TriangleMeshShape) ||
            shape is ConvexHullShape { Points.Length: > 64 } || _clothSupportShapes.Count >= 64)
            throw new ArgumentException("Cloth supports require a bounded convex shape.", nameof(shape));

        int rigidId = 0;
        int nextBodyId = _nextBodyId;
        if (!cosmeticOnly)
        {
            if (id == 0 || id >= int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(id), "Rigid cloth supports require a managed body ID.");
            rigidId = (int)id;
            nextBodyId = Math.Max(nextBodyId, rigidId + 1);
            _dynamics.EnsureCapacity(_dynamics.Count + 1);
        }

        var options = new khaoz_body_install
        {
            logical_id = id,
            pose = PhysicsBatch.Pose(pose),
            mobility = (uint)(cosmeticOnly ? khaoz_mobility.KHAOZ_MOBILITY_COSMETIC_SUPPORT :
                khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC),
            layer_mask = 1,
            friction = friction,
        };
        khaoz_installed_shape installed = InstallShape(shape, options);
        _geometryGeneration = checked((long)installed.generation);
        if (!cosmeticOnly)
        {
            _dynamics.Add(rigidId, (installed, options.mobility));
            _nextBodyId = nextBodyId;
        }
        var leaf = CopyShapeLeaves(installed.shape)[0];
        Vector3 size = Vector(leaf.parameters);
        var geometry = (khaoz_shape_kind)leaf.kind switch
        {
            khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE => new WearableClothSupport(installed.body, Pose.Identity,
                Vector3.UnitY * (.5f * size.Y), size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_SPHERE => new WearableClothSupport(installed.body, Pose.Identity,
                Vector3.Zero, size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_BOX => new WearableClothSupport(installed.body, Pose.Identity, size),
            khaoz_shape_kind.KHAOZ_SHAPE_MESH => ReadClothMesh(installed.shape, leaf.leaf_id) with { Body = installed.body },
            _ => ReadClothHull(installed.body, installed.shape, leaf, true),
        };
        _clothSupportShapes.Add(installed.body, geometry);
        _registeredClothShapes.Add(installed.body, installed.shape);
        return installed.body;
    }

    internal void RemoveCosmeticClothSupport(ulong body)
    {
        using var write = EnterClothMutation();
        PhysicsBatch.Check(KhaozNative.khaoz_cloth_remove_support(_native.Token, body));
        _clothSupportShapes.Remove(body);
        _registeredClothShapes.Remove(body);
        ClothMovedSupports();
    }

    internal WearableClothPose WithInstalledClothScene(in WearableClothPose pose, in ClothSweptGeometry.Bounds swept) =>
        WithInstalledClothScene(pose, swept, CopyLiveLeafBounds());

    internal WearableClothPose WithInstalledClothScene(in WearableClothPose pose, in ClothSweptGeometry.Bounds swept,
        ReadOnlySpan<khaoz_leaf_bounds> leaves)
    {
        if (leaves.IsEmpty)
            return pose;

        var supports = new List<WearableClothSupport>(Math.Min(64, pose.Supports.Length + leaves.Length));
        foreach (var support in pose.Supports.Span)
            supports.Add(support);
        foreach (ref readonly var leaf in leaves)
        {
            if (_registeredClothShapes.ContainsValue(leaf.shape))
                continue;
            if (leaf.mobility == (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC &&
                !swept.Overlaps(new ClothSweptGeometry.Bounds(Vector(leaf.minimum), Vector(leaf.maximum))))
                continue;
            if (supports.Count == 64)
                return pose with { SceneOverflow = true };
            var key = (leaf.shape, leaf.leaf_id);
            if (!_worldClothShapes.TryGetValue(key, out var geometry))
            {
                geometry = ReadWorldClothLeaf(leaf);
                _worldClothShapes.Add(key, geometry);
            }

            Pose placement = new(Vector(leaf.pose.position), new(leaf.pose.orientation.x, leaf.pose.orientation.y,
                leaf.pose.orientation.z, leaf.pose.orientation.w));
            supports.Add(geometry with { Pose = placement });
        }
        return pose with { Supports = supports.ToArray() };
    }

    private WearableClothSupport ReadWorldClothLeaf(in khaoz_leaf_bounds bounds)
    {
        var leaf = CopyShapeLeaves(bounds.shape)[bounds.leaf_id];
        Vector3 size = Vector(leaf.parameters);
        ulong token = bounds.shape;
        WearableClothSupport geometry = (khaoz_shape_kind)leaf.kind switch
        {
            khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE => new(token, Pose.Identity, Vector3.UnitY * (.5f * size.Y), size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_SPHERE => new(token, Pose.Identity, Vector3.Zero, size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_BOX => new(token, Pose.Identity, size),
            khaoz_shape_kind.KHAOZ_SHAPE_HULL => ReadClothHull(token, token, leaf, false),
            khaoz_shape_kind.KHAOZ_SHAPE_CYLINDER => ReadClothCylinder(token, size),
            _ => ReadClothMesh(token, bounds.leaf_id),
        };
        return geometry with { Leaf = bounds.leaf_id };
    }

    private WearableClothSupport ReadClothMesh(ulong shape, uint leaf)
    {
        var facets = ImmutableArray.CreateBuilder<ClothSweptGeometry.Triangle>();
        Vector3 extent = Vector3.Zero;
        foreach (var row in CopyShapeTriangles(shape))
        {
            if (row.leaf_id != leaf)
                continue;
            var triangle = new ClothSweptGeometry.Triangle(Vector(row.a), Vector(row.b), Vector(row.c));
            facets.Add(triangle);
            extent = Vector3.Max(extent, Vector3.Max(Vector3.Abs(triangle.Min), Vector3.Abs(triangle.Max)));
        }
        return new(shape, Pose.Identity, extent, Mesh: facets.ToImmutable());
    }

    private static WearableClothSupport ReadClothCylinder(ulong shape, Vector3 size)
    {
        const int sides = 32;
        float radius = size.X / MathF.Cos(MathF.PI / sides);
        float half = .5f * size.Y;
        var vertices = ImmutableArray.CreateBuilder<Vector3>(2 * sides);
        var faces = ImmutableArray.CreateBuilder<WearableClothTriangle>();
        for (int i = 0; i < sides; i++)
        {
            float angle = MathF.Tau * i / sides;
            float x = radius * MathF.Cos(angle), z = radius * MathF.Sin(angle);
            vertices.Add(new(x, -half, z));
            vertices.Add(new(x, half, z));
            int a = 2 * i, b = 2 * ((i + 1) % sides);
            faces.Add(new(a, b, b + 1));
            faces.Add(new(a, b + 1, a + 1));
            if (i > 0 && i + 1 < sides)
            {
                faces.Add(new(0, b, a));
                faces.Add(new(1, a + 1, b + 1));
            }
        }
        return new(shape, Pose.Identity, Vector3.Zero, HullVertices: vertices.MoveToImmutable(), HullFaces: faces.ToImmutable());
    }

    internal WearableClothSupport ClothSupportAt(ulong body, Pose pose)
    {
        using var read = EnterQuery();
        return _clothSupportShapes[body] with { Pose = pose };
    }

    internal bool ValidateClothSupports(ReadOnlySpan<WearableClothSupport> supports)
    {
        if (supports.Length != _clothSupportShapes.Count)
            return false;
        for (int i = 0; i < supports.Length; i++)
        {
            var support = supports[i];
            if (!_clothSupportShapes.TryGetValue(support.Body, out var shape) ||
                !support.Equals(shape with { Pose = support.Pose }))
                return false;
            for (int j = 0; j < i; j++)
                if (supports[j].Body == support.Body)
                    return false;
        }
        return true;
    }

    private WearableClothSupport ReadClothHull(ulong body, ulong shape, khaoz_geometry_leaf leaf, bool includeCenter)
    {
        var vertices = CopyShapeVertices(shape);
        var unique = ImmutableArray.CreateBuilder<Vector3>();
        var ids = new Dictionary<uint, int>();
        var mapped = new int[vertices.Length];
        Vector3 center = includeCenter ? Vector(leaf.pose.position) : Vector3.Zero;
        var triangles = ImmutableArray.CreateBuilder<WearableClothTriangle>();
        foreach (var face in CopyShapeFaces(shape))
        {
            if (face.leaf_id != leaf.leaf_id)
                continue;
            int start = (int)face.first_vertex, end = start + (int)face.vertex_count;
            for (int i = start; i < end; i++)
            {
                uint key = vertices[i].feature_id;
                if (!ids.TryGetValue(key, out int index))
                {
                    index = unique.Count;
                    ids.Add(key, index);
                    unique.Add(center + Vector(vertices[i].position));
                }
                mapped[i] = index;
            }
            for (int i = start + 1; i + 1 < end; i++)
                triangles.Add(new(mapped[start], mapped[i], mapped[i + 1]));
        }

        return new WearableClothSupport(body, Pose.Identity, Vector3.Zero,
            HullVertices: unique.ToImmutable(), HullFaces: triangles.ToImmutable());
    }
}
