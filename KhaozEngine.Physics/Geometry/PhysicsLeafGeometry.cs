using System;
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
        CapsuleSweepProofScratch scratch, out RepresentedSweepTopology topology)
    {
        if (leaf.Represented is BoxShape box &&
            InstalledPoseOperator.Within(box.HalfExtents, RepresentedGeometryTransforms.MaximumLocalMagnitude))
        {
            topology = scratch.PrepareBox(box.HalfExtents);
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
        CapsuleFeatureCaptureScratch? scratch, out CapsuleFeaturePolyhedron? polyhedron, bool publishEdges = false)
    {
        if (!SupportReferenceEvaluation.Active && leaf.CachedSolid is { } cached)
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
        geometry.Reset(leaf.Pose, leaf.LeafId, local, world, faces, map, leaf.OwnedFeatureIds);
        geometry.AuthoredTopology = leaf.HullAddresses;
        geometry.AuthoredHullUnresolved = leaf.Represented is SnapshotHullShape && leaf.HullAddresses is null;
        status = geometry.Validate(scratch, publishEdges: publishEdges);
        if (status == CapsuleFeatureStatus.Complete) polyhedron = geometry;
        return status;
    }

    internal static CapsuleFeatureStatus Mesh(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh, bool topologyOnly = false)
    {
        return CapsuleFeatureMeshCapture.Capture(source.Indices.Length / 3, i =>
        {
            var indices = source.Indices.Slice(i * 3, 3);
            return (source.Vertices[indices[0]], source.Vertices[indices[1]], source.Vertices[indices[2]]);
        }, map, out mesh, leaf.LeafId, leaf.OwnedFeatureIds, leaf.MeshInventory, topologyOnly: topologyOnly);
    }
}
