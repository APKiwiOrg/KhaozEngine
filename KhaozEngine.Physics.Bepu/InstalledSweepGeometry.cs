using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace KhaozEngine.Physics.Bepu;

/// <summary>Private installation topology or query-private triangle scratch.
/// Published installation poses change only under the writer.</summary>
internal sealed class InstalledSweepGeometry
{
    readonly Vector3[]? _installedPoints;
    readonly HullVertexIndex[]? _installedIndices;
    readonly InstalledSweepGeometry? _native;
    internal RepresentedSweepTopology Topology { get; }
    internal InstalledSweepGeometry[]? Children { get; }
    internal int ChildIndex { get; } = -1;
    internal Shapes Owner { get; private set; }
    internal TypedIndex Root { get; private set; }
    internal TypedIndex Shape { get; private set; }
    internal RigidPose LocalPose { get; private set; }
    internal InstalledMeshSweepGeometry? Mesh { get; }
    internal bool IsTriangle => Topology.IsTriangle;
    internal SupportCurvedShape? Curved => Topology.Curved;
    internal float Radius => Topology.Radius;
    internal float HalfLength => Topology.HalfLength;
    internal InstalledSweepGeometry? SweepCompanion { get; set; }
    internal bool IsHull => _installedPoints is not null;
    internal Vector3 Half => Topology.Half;
    internal int VertexCount => Mesh is { } mesh ? mesh.Count * 3 : Topology.VertexCount;
    internal int FaceCount => Topology.FaceCount;
    internal CapsuleSweepPruningBounds PruningMetrics { get; set; }
    internal (Vector3 Min, Vector3 Max)? PruningBounds { get; set; }
    internal RigidPose LeafPose { get; private set; }
    internal RigidPose ParentPose => _pose;
    RigidPose _pose;
    InstalledPoseOperator _operator;
    bool _posed;
    int _registrationId = -1;
    long _installationGeneration;
    internal bool IsInstallationBound => _registrationId >= 0;

    internal void BindInstallation(int registrationId, long generation)
    {
        if (_registrationId != -1 || registrationId < 0 || generation <= 0)
            throw new InvalidOperationException("Sweep topology must bind once to a live installation.");
        _registrationId = registrationId; _installationGeneration = generation;
    }

    /// <summary>Lets CertifiedCompoundSweepLifetimeTests change only the captured installation generation.</summary>
    internal long InstallationGenerationForTests
    {
        get => _installationGeneration;
        set => _installationGeneration = value;
    }

    /// <summary>Lets CertifiedCompoundSweepLifetimeTests change only the captured registration identity.</summary>
    internal int RegistrationIdForTests
    {
        get => _registrationId;
        set => _registrationId = value;
    }

    internal bool MatchesInstallation(int registrationId, long generation) =>
        _registrationId == registrationId && _installationGeneration == generation && generation > 0;

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, Vector3 half)
    {
        Owner = owner; Root = Shape = root;
        LocalPose = new(Vector3.Zero, Quaternion.Identity);
        Topology = new(half);
    }

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, TypedIndex shape, RigidPose local,
        CapsuleFeaturePolyhedron topology, Vector3[] installedPoints, HullVertexIndex[] indices)
    {
        Owner = owner; Root = root; Shape = shape; LocalPose = local;
        _installedPoints = installedPoints; _installedIndices = indices;
        var edges = new (int, int)[topology.Edges.Length];
        for (int i = 0; i < edges.Length; i++) edges[i] = (topology.Edges[i].A, topology.Edges[i].B);
        Topology = new(topology.LocalVertices, topology.Faces, edges, isHull: true);
    }

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, InstalledMeshSweepGeometry mesh)
    {
        Owner = owner; Root = Shape = root; Mesh = mesh;
        LocalPose = new(Vector3.Zero, Quaternion.Identity);
        Topology = new([], [], []);
    }

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, in Triangle triangle, RigidPose? local = null)
    {
        Owner = owner; Root = Shape = root;
        LocalPose = local ?? new RigidPose(Vector3.Zero, Quaternion.Identity);
        Topology = new(triangle.A, triangle.B, triangle.C);
    }

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, TypedIndex shape, RigidPose local,
        SupportCurvedShape curved, float radius, float halfLength)
    {
        Owner = owner; Root = root; Shape = shape; LocalPose = local;
        Topology = new(curved, radius, halfLength);
    }

    internal InstalledSweepGeometry(Shapes owner, TypedIndex root, InstalledSweepGeometry[] children)
    {
        Owner = owner; Root = Shape = root; Children = children;
        LocalPose = new(Vector3.Zero, Quaternion.Identity);
        Topology = new([], [], []);
    }

    internal InstalledSweepGeometry(InstalledSweepGeometry native, TypedIndex root, RigidPose local, int childIndex)
    {
        _native = native; Owner = native.Owner; Root = root; Shape = native.Shape;
        LocalPose = local; ChildIndex = childIndex; Topology = native.Topology;
        _installedPoints = native._installedPoints; _installedIndices = native._installedIndices;
    }

    internal Vector3 Vertex(int index) => Mesh is { } mesh ? mesh.Vertex(index) : Topology.Vertex(index);
    internal void SetTriangle(Shapes owner, TypedIndex root, in Triangle triangle, RigidPose local)
    {
        Owner = owner; Root = Shape = root; LocalPose = local;
        Topology.SetTriangle(triangle.A, triangle.B, triangle.C);
    }

    internal int FaceVertex(int face, int index) => Topology.FaceVertex(face, index);
    internal int InteriorFaceSize(int face) => Topology.InteriorFaceSize(face);

    internal InstalledSweepLeaf ProofLeaf(RigidPose pose, InstalledPoseOperator map) =>
        new(Topology, new Pose(pose.Position, pose.Orientation), map, new Pose(ParentPose.Position, ParentPose.Orientation),
            new Pose(LocalPose.Position, LocalPose.Orientation), BepuSweepSource.TryCreate, InstalledSweepBounds.TryOperationalError);

    internal void PublishPose(RigidPose pose, RigidPose leafPose, InstalledPoseOperator map)
    {
        _posed = false;
        if (Children is { } children)
            foreach (var child in children)
            {
                if (!child.TryComposePose(pose, out var composed) || !BepuInstalledPose.TryCreate(composed, out var childMap)) return;
                child.PublishPose(pose, composed, childMap);
            }
        _pose = pose; LeafPose = leafPose; _operator = map; _posed = true;
    }
    internal bool TryComposePose(RigidPose parent, out RigidPose leaf)
    {
        leaf = parent;
        if (Children is not null || Root.Type != default(Compound).TypeId) return true;
        Compound.GetWorldPose(LocalPose, parent, out leaf);
        return BepuPoseComposition.ProveComposition(LocalPose, parent, leaf);
    }

    internal bool Matches(Shapes shapes, TypedIndex root)
    {
        if (!ReferenceEquals(Owner, shapes) || root.Type != Root.Type || root.Index != Root.Index) return false;
        if (Children is { } children)
        {
            if (root.Type != default(Compound).TypeId) return false;
            ref Compound compound = ref shapes.GetShape<Compound>(root.Index);
            if (!compound.Children.Allocated || compound.Children.Length != children.Length) return false;
            foreach (var child in children) if (!child.Matches(shapes, root)) return false;
            return true;
        }
        if (_native is { } native)
        {
            ref Compound compound = ref shapes.GetShape<Compound>(root.Index);
            if (!compound.Children.Allocated || (uint)ChildIndex >= (uint)compound.Children.Length) return false;
            var child = compound.Children[ChildIndex];
            return child.ShapeIndex == Shape && child.LocalPose.Position == LocalPose.Position &&
                child.LocalPose.Orientation == LocalPose.Orientation && native.Matches(shapes, Shape);
        }
        if (Mesh is { } mesh) return mesh.Matches(shapes, root);
        if (Curved.HasValue) return CapsuleCurvedGeometry.Matches(this, shapes, root);
        if (!IsHull) return CapsuleSweepGeometry.TryReadIdentityBox(shapes, root,
            new RigidPose(Vector3.Zero, Quaternion.Identity), out Box box) &&
            new Vector3(box.HalfWidth, box.HalfHeight, box.HalfLength) == Half;
        if (root.Type == default(Compound).TypeId)
        {
            ref Compound compound = ref shapes.GetShape<Compound>(root.Index);
            if (!compound.Children.Allocated || compound.Children.Length != 1) return false;
            var child = compound.Children[0];
            if (child.ShapeIndex.Type != Shape.Type || child.ShapeIndex.Index != Shape.Index ||
                child.LocalPose.Position != LocalPose.Position || child.LocalPose.Orientation != LocalPose.Orientation) return false;
        }
        ref ConvexHull hull = ref shapes.GetShape<ConvexHull>(Shape.Index);
        if (!CapsuleSweepGeometry.HullBuffersValid(hull) ||
            hull.Points.Length * Vector<float>.Count != _installedPoints!.Length ||
            hull.FaceToVertexIndicesStart.Length != FaceCount || hull.FaceVertexIndices.Length != _installedIndices!.Length) return false;
        int offset = 0;
        for (int face = 0; face < FaceCount; face++)
        {
            if (hull.FaceToVertexIndicesStart[face] != offset) return false;
            offset += Topology.InteriorFaceSize(face);
        }
        for (int i = 0; i < _installedIndices.Length; i++)
            if (hull.FaceVertexIndices[i].BundleIndex != _installedIndices[i].BundleIndex ||
                hull.FaceVertexIndices[i].InnerIndex != _installedIndices[i].InnerIndex) return false;
        for (int i = 0; i < _installedPoints.Length; i++)
        {
            hull.GetPoint(i, out Vector3 point);
            Vector3 expected = _installedPoints[i];
            if (BitConverter.SingleToInt32Bits(point.X) != BitConverter.SingleToInt32Bits(expected.X) ||
                BitConverter.SingleToInt32Bits(point.Y) != BitConverter.SingleToInt32Bits(expected.Y) ||
                BitConverter.SingleToInt32Bits(point.Z) != BitConverter.SingleToInt32Bits(expected.Z)) return false;
        }
        return true;
    }
    internal bool TryPose(RigidPose pose, out InstalledPoseOperator map)
    {
        map = default;
        if (!_posed || pose.Position != _pose.Position || pose.Orientation != _pose.Orientation) return false;
        map = _operator;
        return map.IsResolved;
    }
}
