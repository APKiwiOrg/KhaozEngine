using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private readonly Dictionary<ulong, WearableClothSupport> _clothSupportShapes = [];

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
        if (shape is not (BoxShape or CapsuleShape or SphereShape or ConvexHullShape) ||
            shape is ConvexHullShape { Points.Length: > 64 } || _clothSupportShapes.Count >= 64)
            throw new ArgumentException("Cloth supports require a bounded convex shape.", nameof(shape));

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
        var leaf = CopyShapeLeaves(installed.shape)[0];
        Vector3 size = Vector(leaf.parameters);
        var geometry = (khaoz_shape_kind)leaf.kind switch
        {
            khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE => new WearableClothSupport(installed.body, Pose.Identity,
                Vector3.UnitY * (.5f * size.Y), size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_SPHERE => new WearableClothSupport(installed.body, Pose.Identity,
                Vector3.Zero, size.X),
            khaoz_shape_kind.KHAOZ_SHAPE_BOX => new WearableClothSupport(installed.body, Pose.Identity, size),
            _ => ReadClothHull(installed, leaf),
        };
        _clothSupportShapes.Add(installed.body, geometry);
        return installed.body;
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

    private WearableClothSupport ReadClothHull(khaoz_installed_shape installed, khaoz_geometry_leaf leaf)
    {
        var vertices = CopyShapeVertices(installed.shape);
        var unique = ImmutableArray.CreateBuilder<Vector3>();
        var ids = new Dictionary<uint, int>();
        var mapped = new int[vertices.Length];
        Vector3 center = Vector(leaf.pose.position);
        for (int i = 0; i < vertices.Length; i++)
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
        var triangles = ImmutableArray.CreateBuilder<WearableClothTriangle>();
        foreach (var face in CopyShapeFaces(installed.shape))
        {
            int start = (int)face.first_vertex;
            for (int i = 1; i + 1 < face.vertex_count; i++)
                triangles.Add(new(mapped[start], mapped[start + i], mapped[start + i + 1]));
        }

        return new WearableClothSupport(installed.body, Pose.Identity, Vector3.Zero,
            HullVertices: unique.ToImmutable(), HullFaces: triangles.ToImmutable());
    }
}
