using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    private sealed partial class JoltEvidencePublisher(JoltPhysicsWorld owner)
    {
        private const int MaximumStockHullPoints = 256;
        private readonly object _sync = new();
        private readonly Dictionary<ulong, InstalledShape> _shapes = [];
        private readonly Dictionary<ulong, JoltAuthoredSource[]> _sources = [];
        private readonly HashSet<ulong> _shapeTokens = [];
        private readonly Dictionary<(ulong Body, uint Leaf), ExpectedLeaf> _expected = [];
        private readonly RebaseInventory _rebaseInventory = new();
        private PhysicsEvidenceSnapshot _staging = PhysicsEvidenceSnapshot.CreateStaging(owner);
        private khaoz_leaf_evidence[] _pendingBounds = [];
        private float _stagedStaticDriftMetres, _liveStaticDriftMetres;

        private long _liveGeneration = -1;
        private PhysicsEvidenceSnapshot _liveSnapshot = PhysicsEvidenceSnapshot.CreateStaging(owner);
        private bool _liveAvailable;

        private sealed record InstalledShape(ulong Revision, InstalledFeature[] Features);
        private sealed record InstalledFeature(PhysicsShape Shape, int[][]? Faces, ReadOnlyMemory<int> FaceIds = default,
            AuthoredHullAddresses? HullAddresses = null, AuthoredMeshInventory? MeshInventory = null,
            PhysicsAabb? LocalBounds = null)
        {
            internal AdmittedColliderLeaf Admitted;
            internal khaoz_leaf_bounds Placement;
            internal JoltRebasedLeafPlacement RebasePlacement;
        }
        internal void RegisterSource(ulong shape, JoltAuthoredSource[] source)
        {
            if (source.Any(leaf => leaf.Hull is not null || leaf.Mesh is not null)) _sources.Add(shape, source);
        }

        internal void Retire(ulong shape)
        {
            _sources.Remove(shape);
            _shapes.Remove(shape);
            InvalidateLiveCapture();
        }

        internal void InvalidateCaptureForTests()
        {
            _shapes.Clear();
            InvalidateLiveCapture();
        }

        private void InvalidateLiveCapture()
        {
            _liveAvailable = false;
            _liveGeneration = -1;
            _liveSnapshot.Stage(0, 0);
            _staging.Stage(0, 0);
            _expected.Clear();
            _rebaseInventory.Invalidate();
        }
        private readonly record struct ExpectedLeaf(ColliderLeafKey Key, ulong Token, InstalledFeature Feature,
            uint Mobility, bool Root);

        internal bool TryStage(ulong pendingTick, long generation, [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot) =>
            TryStageRows(owner.CopyPendingLeafEvidence(pendingTick, ref _pendingBounds), generation, out snapshot);

        internal bool TryStageRebase(Vector3 origin, long generation, ref JoltRebaseProfile profile,
            [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot, out JoltRebaseWork work)
        {
            var rows = owner.CopyRebaseLeafEvidence(origin, ref _pendingBounds);
            profile.Previewed = profile.Timestamp();
            if (_liveAvailable && _liveGeneration == generation - 1 &&
                _rebaseInventory.TryReuse(rows, generation, out var inventory, out var order))
            {
                profile.MatchedInventory = profile.Timestamp();
                return TryStageReusedRows(rows, inventory, order, generation, ref profile, out snapshot, out work);
            }
            profile.MatchedInventory = profile.Timestamp();
            return TryStageRows(rows, generation, out snapshot, out work, rebasing: true);
        }

        internal PhysicsProofInput ReadLive(in PhysicsSelection selection) => ReadLive(selection, out _);

        internal PhysicsProofInput ReadLive(in PhysicsSelection selection, out float staticDriftMetres)
        {
            long generation = selection.Generation;
            lock (_sync)
            {
                if (_liveGeneration != generation)
                    CompleteLive(generation, StageLive(generation));
                staticDriftMetres = _liveStaticDriftMetres;
                return new(_liveAvailable ? _liveSnapshot : null, selection);
            }
        }

        private PhysicsEvidenceSnapshot? StageLive(long generation)
        {
            ReadOnlySpan<khaoz_leaf_evidence> rows;
            try { rows = owner.CopyLiveLeafEvidence(ref _pendingBounds); }
            catch (PhysicsWorldException exception) when (exception.Reason == PhysicsWorldFailureReason.StaleHandle)
            {
                return null;
            }
            return TryStageRows(rows, generation, out var snapshot) ? snapshot : null;
        }

        internal bool ReplaceLivePlacementForTests(StaticHandle target, int leafId, ulong shape,
            long generation, Pose pose, in PhysicsAabb bounds)
        {
            var rows = owner.CopyLiveLeafEvidence();
            foreach (ref var evidence in rows.AsSpan())
            {
                ref var row = ref evidence.bounds;
                if (row.logical_id != (ulong)target.Value || row.leaf_id != (uint)leafId ||
                    row.shape != shape || row.generation != (ulong)generation) continue;
                row.pose = PhysicsBatch.Pose(pose);
                row.minimum = PhysicsBatch.Vector(bounds.Lower);
                row.maximum = PhysicsBatch.Vector(bounds.Upper);
                bool admitted = TryStageRows(rows, generation, out var staged);
                CompleteLive(generation, staged);
                return admitted;
            }
            throw new ArgumentOutOfRangeException(nameof(leafId), "The installed static has no such live leaf.");
        }

        private void CompleteLive(long generation, PhysicsEvidenceSnapshot? snapshot)
        {
            if (snapshot is not null)
            {
                Published(generation, snapshot);
                return;
            }
            _liveSnapshot.Stage(0, 0);
            _rebaseInventory.Invalidate();
            _liveAvailable = false;
            _liveGeneration = generation;
            _liveStaticDriftMetres = 0;
        }

        internal void Published(long generation, PhysicsEvidenceSnapshot snapshot)
        {
            lock (_sync)
            {
                _staging = _liveSnapshot;
                _liveGeneration = generation;
                _liveSnapshot = snapshot;
                _liveAvailable = true;
                _liveStaticDriftMetres = _stagedStaticDriftMetres;
                _rebaseInventory.Publish();
            }
        }

        internal int ReservedIndexLeaves => _liveSnapshot.Index.ReservedLeaves + _staging.Index.ReservedLeaves;

        internal void Clear()
        {
            _shapes.Clear();
            _sources.Clear();
            _expected.Clear();
            _shapeTokens.Clear();
            _rebaseInventory.Release();
            _staging.Release();
            _pendingBounds = [];
            _liveSnapshot.Release();
            _liveAvailable = false;
            _liveGeneration = -1;
        }

        internal bool TryStageRows(ReadOnlySpan<khaoz_leaf_evidence> rows, long generation,
            [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot) =>
            TryStageRows(rows, generation, out snapshot, out _);

        private bool TryStageRows(ReadOnlySpan<khaoz_leaf_evidence> rows, long generation,
            [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot, out JoltRebaseWork work, bool rebasing = false)
        {
            work = default;
            int fullPlacements = 0;
            snapshot = null;
            if (generation < 0) return false;
            const uint stationary = (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC;
            _shapeTokens.Clear();
            _expected.Clear();
            foreach (var (id, install) in owner.InstalledStatics)
                if (!Register(id, install, stationary, generation)) return false;
            foreach (var (id, installed) in owner.InstalledDynamics)
                if (!Register(id, installed.Shape, installed.Mobility, generation)) return false;
            if (rows.Length != _expected.Count) return false;

            _liveSnapshot.Reserve(rows.Length);
            var leaves = _staging.Stage(generation, rows.Length);
            var inventory = _rebaseInventory.Stage(rows.Length);
            bool ordered = true;
            float maximumDrift = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                ref readonly var row = ref rows[i].bounds;
                if (row.generation != (ulong)generation ||
                    !_expected.Remove((row.logical_id, row.leaf_id), out var installed) ||
                    installed.Token != row.shape || installed.Mobility != row.mobility ||
                    !TryPlace(installed, rows[i], out leaves[i], ref fullPlacements, rebasing))
                    return false;
                maximumDrift = MathF.Max(maximumDrift, leaves[i].AuthoredDriftMetres);
                inventory[i] = installed;
                if (i > 0 && ordered)
                    ordered = rows[i - 1].bounds.logical_id < row.logical_id ||
                        rows[i - 1].bounds.logical_id == row.logical_id && rows[i - 1].bounds.leaf_id < row.leaf_id;
            }
            if (!ordered)
            {
                _staging.SortStagedLeaves();
                _rebaseInventory.SortPending();
            }
            _staging.Index.Prepare(_liveSnapshot.Index);
            _stagedStaticDriftMetres = maximumDrift;
            work = new(fullPlacements, rows.Length);
            snapshot = _staging;
            return true;
        }

        private bool Register(int id, khaoz_installed_shape install, uint mobility, long generation)
        {
            if (id < 0 || install.generation > (ulong)generation || !_shapeTokens.Add(install.shape)) return false;
            if (!_shapes.TryGetValue(install.shape, out var geometry))
            {
                if (!TryCapture(install, out geometry)) return false;
                _shapes.Add(install.shape, geometry);
            }

            bool dynamic = mobility != (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC;
            bool mesh = geometry.Features[0].Shape is TriangleMeshShape;
            for (int leaf = 0; leaf < geometry.Features.Length; leaf++)
            {
                var feature = geometry.Features[leaf];
                if (!dynamic && (feature.Shape is TriangleMeshShape) != mesh) return false;
                var key = new ColliderLeafKey(id, leaf, checked((long)geometry.Revision), dynamic);
                if (!_expected.TryAdd(((ulong)id, (uint)leaf), new(key, install.shape, feature, mobility,
                    geometry.Features.Length == 1))) return false;
            }
            return true;
        }

        private bool TryPlace(in ExpectedLeaf installed, in khaoz_leaf_evidence evidence, out AdmittedColliderLeaf leaf,
            ref int fullPlacements, bool rebasing)
        {
            var feature = installed.Feature;
            ref readonly var row = ref evidence.bounds;
            float drift = evidence.authored_drift;
            if (!(drift >= 0) || (installed.Key.Dynamic && drift != 0))
            {
                leaf = default;
                return false;
            }
            if (feature.Admitted.Represented is not null && SamePlacement(feature.Placement, row))
            {
                leaf = feature.Admitted with { AuthoredDriftMetres = drift };
                feature.Admitted = leaf;
                return true;
            }
            var placement = ToLeaf(installed.Key, row, feature, installed.Root, drift);
            if (!rebasing || feature.LocalBounds is not { } local ||
                !feature.RebasePlacement.TryPlace(placement, feature.Admitted, local, out leaf))
            {
                fullPlacements++;
                if (!PhysicsEvidenceSnapshot.TryAdmitPlacement(placement, feature.Admitted, out leaf))
                    return false;
            }
            leaf = leaf with
            {
                SupportFormCache = leaf.Dynamic ? null : feature.Admitted.SupportFormCache ?? new(),
                ContactMesh = leaf.Represented is SnapshotMeshShape ? feature.Admitted.ContactMesh ?? new() : null,
                PlacementVersion = checked(feature.Admitted.PlacementVersion + 1),
            };
            feature.Admitted = leaf;
            feature.Placement = row;
            return true;
        }

        private static bool SamePlacement(in khaoz_leaf_bounds a, in khaoz_leaf_bounds b) =>
            Same(a.pose.position, b.pose.position) && Same(a.minimum, b.minimum) && Same(a.maximum, b.maximum) &&
            Bits(a.pose.orientation.x) == Bits(b.pose.orientation.x) &&
            Bits(a.pose.orientation.y) == Bits(b.pose.orientation.y) &&
            Bits(a.pose.orientation.z) == Bits(b.pose.orientation.z) &&
            Bits(a.pose.orientation.w) == Bits(b.pose.orientation.w);

        private static bool Same(khaoz_vec3 a, khaoz_vec3 b) =>
            Bits(a.x) == Bits(b.x) && Bits(a.y) == Bits(b.y) && Bits(a.z) == Bits(b.z);

        private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

        private bool TryCapture(khaoz_installed_shape install, [NotNullWhen(true)] out InstalledShape? shape)
        {
            shape = null;
            var manifest = owner.CopyShapeManifest(install.shape);
            var rows = owner.CopyShapeLeaves(install.shape);
            if (manifest.Length == 0 || rows.Length != manifest.Length) return false;
            var faces = owner.CopyShapeFaces(install.shape).AsSpan();
            var vertices = owner.CopyShapeVertices(install.shape).AsSpan();
            var triangles = owner.CopyShapeTriangles(install.shape).AsSpan();
            var features = new InstalledFeature[rows.Length];
            var source = _sources.GetValueOrDefault(install.shape);
            if (source is not null && source.Length != rows.Length) return false;
            int vertexBase = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var count = manifest[i];
                if (row.leaf_id != i || count.leaf_id != i || row.kind != count.kind ||
                    !float.IsFinite(row.max_vertex_error) || row.max_vertex_error is < 0 or > PhysicsCandidateIndex.MaximumError)
                    return false;
                var p = Vector(row.parameters);
                PhysicsShape? primitive = (khaoz_shape_kind)row.kind switch
                {
                    khaoz_shape_kind.KHAOZ_SHAPE_BOX when row.convex_radius == 0 && count.feature_count == 6 =>
                        new BoxShape(p),
                    khaoz_shape_kind.KHAOZ_SHAPE_SPHERE when row.convex_radius == p.X && count.feature_count == 1 =>
                        new SphereShape(p.X),
                    khaoz_shape_kind.KHAOZ_SHAPE_CAPSULE when row.convex_radius == p.X && count.feature_count == 1 =>
                        new CapsuleShape(p.X, p.Y),
                    khaoz_shape_kind.KHAOZ_SHAPE_CYLINDER when row.convex_radius == 0 && count.feature_count == 3 =>
                        new CylinderShape(p.X, p.Y),
                    _ => null,
                };
                if (primitive is not null && count.vertex_entries == 0)
                {
                    var localBounds = primitive is BoxShape box
                        ? new PhysicsAabb(-box.HalfExtents, box.HalfExtents)
                        : (PhysicsAabb?)null;
                    features[i] = new(primitive, null, LocalBounds: localBounds);
                }
                else if (row.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_HULL && row.convex_radius == 0 &&
                    count.feature_count <= faces.Length && count.vertex_entries <= vertices.Length)
                {
                    int faceCount = (int)count.feature_count, vertexCount = (int)count.vertex_entries;
                    if (!TryHull(i, vertexBase, faces[..faceCount], vertices[..vertexCount], source?[i].Hull, out var hull))
                        return false;
                    features[i] = hull;
                    faces = faces[faceCount..];
                    vertices = vertices[vertexCount..];
                    vertexBase += vertexCount;
                }
                else if (row.kind == (uint)khaoz_shape_kind.KHAOZ_SHAPE_MESH && row.convex_radius == 0 &&
                    count.feature_count == triangles.Length && count.vertex_entries == 0)
                {
                    if (count.feature_count != triangles.Length || !TryMesh(i, triangles, source?[i].Mesh, out var mesh))
                        return false;
                    features[i] = mesh;
                    triangles = [];
                }
                else return false;
            }

            if (!faces.IsEmpty || !vertices.IsEmpty || !triangles.IsEmpty) return false;
            shape = new(install.generation, features);
            return true;
        }

        private static bool TryHull(int leaf, int vertexBase, ReadOnlySpan<khaoz_geometry_face> faces,
            ReadOnlySpan<khaoz_geometry_vertex> vertices, AuthoredHullInventory? inventory, [NotNullWhen(true)] out InstalledFeature? hull)
        {
            hull = null;
            var points = new List<Vector3>();
            var ids = new Dictionary<uint, int>();
            var loops = new int[faces.Length][];
            int entry = 0;
            for (int i = 0; i < faces.Length; i++)
            {
                var face = faces[i];
                if (face.leaf_id != leaf || face.feature_id != i || face.first_vertex != vertexBase + entry ||
                    face.vertex_count < 3 || face.vertex_count > vertices.Length - entry)
                    return false;
                var loop = loops[i] = new int[face.vertex_count];
                for (int j = 0; j < loop.Length; j++)
                {
                    var row = vertices[entry++];
                    Vector3 point = Vector(row.position);
                    if (!ids.TryGetValue(row.feature_id, out int index))
                    {
                        index = points.Count;
                        points.Add(point);
                        ids.Add(row.feature_id, index);
                    }
                    else if (point != points[index]) return false;
                    loop[j] = index;
                }
            }
            if (entry != vertices.Length || points.Count < 4 || faces.Length < 4) return false;
            bool supported = faces.Length <= CapsuleFeatureTopology.MaximumFaces &&
                points.Count <= MaximumStockHullPoints && entry <= CapsuleFeatureTopology.MaximumFaceEntries;
            var ordered = new Vector3[points.Count];
            var remap = new int[points.Count];
            var sourceVertices = new int[points.Count];
            int rank = 0;
            foreach (var pair in ids.OrderBy(pair => pair.Key))
            {
                ordered[rank] = points[pair.Value];
                sourceVertices[rank] = checked((int)pair.Key);
                remap[pair.Value] = rank++;
            }
            foreach (int[] loop in loops)
                for (int i = 0; i < loop.Length; i++)
                    loop[i] = remap[loop[i]];
            var addresses = inventory is null ? null : new AuthoredHullAddresses(inventory, loops, sourceVertices, sortedEdges: true, represented: ordered);
            hull = supported ? new(new ConvexHullShape(ordered), loops, Enumerable.Range(0, loops.Length).ToArray(), addresses)
                : new(new ConvexHullShape(ordered), null, HullAddresses: addresses);
            return true;
        }

        private static bool TryMesh(int leaf, ReadOnlySpan<khaoz_geometry_triangle> rows,
            AuthoredMeshInventory? inventory, [NotNullWhen(true)] out InstalledFeature? mesh)
        {
            mesh = null;
            if (rows.IsEmpty || rows.Length > int.MaxValue / 3) return false;
            var points = new Vector3[rows.Length * 3];
            var indices = new int[points.Length];
            int[]? featureIds = rows[^1].feature_id == rows.Length - 1 ? null : new int[rows.Length];
            Vector3 minimum = Vector(rows[0].a), maximum = minimum;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row.leaf_id != leaf || row.feature_id > int.MaxValue ||
                    (i > 0 && row.feature_id <= rows[i - 1].feature_id) ||
                    (inventory is not null && row.feature_id >= inventory.Faces)) return false;
                if (featureIds is not null) featureIds[i] = (int)row.feature_id;
                int first = i * 3;
                points[first] = Vector(row.a);
                points[first + 1] = Vector(row.b);
                points[first + 2] = Vector(row.c);
                minimum = Vector3.Min(minimum, Vector3.Min(points[first], Vector3.Min(points[first + 1], points[first + 2])));
                maximum = Vector3.Max(maximum, Vector3.Max(points[first], Vector3.Max(points[first + 1], points[first + 2])));
                indices[first] = first;
                indices[first + 1] = first + 1;
                indices[first + 2] = first + 2;
            }
            mesh = new(new TriangleMeshShape(points, indices), null, featureIds, MeshInventory: inventory,
                LocalBounds: new(minimum, maximum));
            return true;
        }

        private static InstalledColliderLeaf ToLeaf(ColliderLeafKey key, in khaoz_leaf_bounds row,
            InstalledFeature feature, bool root, float drift)
        {
            var pose = PoseOf(row.pose);
            RepresentedBasis? basis = pose.Orientation == Quaternion.Identity ? null : JoltRepresentedBasis.From(pose.Orientation);
            bool certified = feature.Shape is not ConvexHullShape || feature.Faces is not null;
            if (feature.Shape is SphereShape or CapsuleShape or CylinderShape)
                certified &= InstalledPoseOperator.TryCreateRepresented(pose,
                    basis ?? new(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), out var map) &&
                    SupportCurvedGeometry.RepresentedColumn(map.Y, map.RepresentedY, out _);

            Vector3 lower = Vector(row.minimum), upper = Vector(row.maximum);
            bool localSweep = root && feature.Shape is BoxShape && basis is { } rotation &&
                JoltSweepCorrespondence.IsPermutation(rotation);
            return new(key.LogicalBodyId, key.LeafId, key.ShapeRevision, pose, feature.Shape, feature.FaceIds,
                lower, upper, 0, certified)
            {
                Dynamic = key.Dynamic,
                AuthoredDriftMetres = drift,
                Basis = basis,
                HullFaces = feature.Faces,
                HullAddresses = feature.HullAddresses,
                MeshInventory = feature.MeshInventory,
                SweepSample = localSweep ? JoltSweepCorrespondence.Sample : null,
                SweepError = localSweep ? JoltSweepCorrespondence.Error : null,
            };
        }

        internal static Pose PoseOf(khaoz_pose pose) => new(Vector(pose.position),
            new(pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w));

        private static Vector3 Vector(khaoz_vec3 source) => new(source.x, source.y, source.z);
    }
}
