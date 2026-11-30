using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class PhysicsLeafGeometry
{
    internal static bool TryMap(in AdmittedColliderLeaf leaf, out InstalledPoseOperator map)
    {
        map = default;
        if (leaf.ExactMap is { } exact)
        {
            if (!exact.IsResolved || !exact.Translation.SameExact(FeaturePoint.Exact(leaf.Pose.Position))) return false;
            map = exact;
            return true;
        }
        if (leaf.Basis is not { } basis)
        {
            if (leaf.Pose.Orientation != Quaternion.Identity) return false;
            basis = new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        }
        return InstalledPoseOperator.TryCreateRepresented(leaf.Pose, basis, out map);
    }

    internal static bool TryCurved(PhysicsShape shape, out SupportCurvedShape kind, out float radius, out float half)
    {
        (kind, radius, half) = shape switch
        {
            SphereShape sphere => (SupportCurvedShape.Sphere, sphere.Radius, 0),
            CapsuleShape capsule => (SupportCurvedShape.Capsule, capsule.Radius, capsule.Length * 0.5f),
            CylinderShape cylinder => (SupportCurvedShape.Cylinder, cylinder.Radius, cylinder.Length * 0.5f),
            _ => default
        };
        return radius > 0;
    }

    internal static bool TryTopology(in AdmittedColliderLeaf leaf, in InstalledPoseOperator map,
        out RepresentedSweepTopology topology)
    {
        if (leaf.Represented is BoxShape box &&
            InstalledPoseOperator.Within(box.HalfExtents, RepresentedGeometryTransforms.MaximumLocalMagnitude))
        {
            topology = new(box.HalfExtents);
            return true;
        }
        if (TryCurved(leaf.Represented, out var kind, out float radius, out float half) && radius <= 64f && half <= 64f)
        {
            topology = new(kind, radius, half);
            return true;
        }
        if (Polyhedron(leaf, map, null, out var polyhedron) == CapsuleFeatureStatus.Complete)
        {
            var edges = new (int, int)[polyhedron!.Edges.Length];
            for (int i = 0; i < edges.Length; i++) edges[i] = (polyhedron.Edges[i].A, polyhedron.Edges[i].B);
            topology = new(polyhedron.LocalVertices, polyhedron.Faces, edges, isHull: true);
            return true;
        }
        topology = null!;
        return false;
    }

    internal static CapsuleFeatureStatus Polyhedron(in AdmittedColliderLeaf leaf, in InstalledPoseOperator map,
        CapsuleFeatureCaptureScratch? scratch, out CapsuleFeaturePolyhedron? polyhedron)
    {
        if (!SupportReferenceEvaluation.Active && leaf.SupportForm?.Solid is { } cached)
        {
            polyhedron = cached;
            return CapsuleFeatureStatus.Complete;
        }
        polyhedron = null;
        Vector3[] local;
        int[][] faces;
        if (leaf.Represented is BoxShape box)
        {
            local = CapsuleFeatureTopology.BoxVertices(box.HalfExtents, scratch);
            faces = CapsuleFeatureTopology.BoxFaces;
        }
        else if (leaf.Represented is SnapshotHullShape { FaceCount: > 0 } hull)
        {
            int vertices = hull.Points.Length;
            if (vertices > CapsuleFeatureTopology.MaximumVertices) return CapsuleFeatureStatus.CapacityExceeded;
            local = scratch?.Locals(vertices) ?? new Vector3[vertices];
            hull.Points.CopyTo(local);
            faces = scratch?.Faces(hull.FaceCount) ?? new int[hull.FaceCount][];
            for (int i = 0; i < faces.Length; i++)
            {
                var face = hull.Face(i);
                faces[i] = scratch?.Indices(face.Length) ?? new int[face.Length];
                face.CopyTo(faces[i]);
            }
        }
        else return CapsuleFeatureStatus.Unsupported;
        var world = scratch?.Points(local.Length) ?? new FeaturePoint[local.Length];
        var status = CapsuleFeatureTopology.TransformVertices(local, map, world);
        if (status != CapsuleFeatureStatus.Complete) return status;
        var geometry = scratch?.Leaf() ?? new CapsuleFeaturePolyhedron();
        geometry.Reset(leaf.Pose, leaf.LeafId, local, world, faces, map, leaf.AuthoredFeatureIds.ToArray());
        geometry.AuthoredTopology = leaf.HullAddresses;
        geometry.AuthoredHullUnresolved = leaf.Represented is SnapshotHullShape && leaf.HullAddresses is null;
        status = geometry.Validate(scratch);
        if (status == CapsuleFeatureStatus.Complete) polyhedron = geometry;
        return status;
    }

    internal static CapsuleFeatureStatus Mesh(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh)
    {
        mesh = null;
        int count = source.Indices.Length / 3;
        if (count > CapsuleFeatureMesh.MaximumTriangles) return CapsuleFeatureStatus.CapacityExceeded;
        var local = new List<Vector3>();
        var ids = new Dictionary<Vector3, int>();
        var faces = new int[count][];
        for (int i = 0; i < count; i++)
        {
            faces[i] = new int[3];
            for (int j = 0; j < 3; j++)
            {
                Vector3 point = source.Vertices[source.Indices[3 * i + j]];
                if (!InstalledPoseOperator.Within(point, 64)) return CapsuleFeatureStatus.Unsupported;
                if (!ids.TryGetValue(point, out int index))
                {
                    index = local.Count;
                    ids.Add(point, index);
                    local.Add(point);
                }
                faces[i][j] = index;
            }
        }
        Vector3[] positions = local.ToArray();
        var world = new FeaturePoint[positions.Length];
        var status = CapsuleFeatureTopology.TransformVertices(positions, map, world);
        if (status != CapsuleFeatureStatus.Complete) return status;
        var captured = new CapsuleFeatureMesh(positions, world, faces, map, leaf.LeafId, leaf.AuthoredFeatureIds.ToArray(), leaf.MeshInventory);
        status = captured.Validate();
        if (status == CapsuleFeatureStatus.Complete) mesh = captured;
        return status;
    }
}
