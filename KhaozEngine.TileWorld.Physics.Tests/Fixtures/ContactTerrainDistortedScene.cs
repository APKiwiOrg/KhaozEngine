using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal sealed class ContactTerrainDistortedScene : IDisposable, IMovementAnalyticSupportSource, IMovementAnalyticCaptureSource
{
    internal static readonly MovementSupportKey Owner = new("probe-world", "authored-terrain");
    readonly MovementSurfaceFeature[] _authored;
    readonly Dictionary<MovementSupportKey, int> _leafParts = [];
    readonly Func<Vector2, MovementSurfaceFeature, MovementSurfaceFeature>? _describe;
    readonly bool _joined;
    readonly bool _authoritative;
    readonly Func<int, int, bool>? _adjacency;
    readonly IPhysicsWorld _world;
    readonly GroundMoveContext _context;
    readonly Func<float, float, float> _height = (_, _) => 0;
    readonly Func<float, float, Vector3> _normal = (_, _) => Vector3.UnitY;
    readonly IPhysicsStaticEvidence _evidence;

    internal ContactTerrainDistortedScene(MovementSurfaceFeature[] authored, Vector3[] represented, float drift,
        bool joined = true, bool authoritative = false, bool originalInterfaceOnly = false, Func<int, int, bool>? adjacency = null,
        float[]? leafDrifts = null, float? unlistedHeight = null,
        Func<Vector2, MovementSurfaceFeature, MovementSurfaceFeature>? describe = null, string? reread = null,
        IPhysicsWorld? world = null)
    {
        _world = world ?? PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        _authored = authored;
        _describe = describe;
        _joined = joined;
        _authoritative = authoritative;
        _adjacency = adjacency;
        var builder = OrdinaryMovementRegistration.CreateBuilder(Owner.WorldId, _world,
            new(new(-8, -8, -8), new(8, 8, 8), -8, 8))
            .WithAnalyticSupport(originalInterfaceOnly ? new OriginalSource(this) : this);
        Dictionary<StaticHandle, float>? audits = null;
        StaticHandle firstLeaf = default;
        if (leafDrifts is null)
        {
            var mesh = new TriangleMeshShape(represented, Enumerable.Range(0, represented.Length).ToArray());
            var handle = _world.AddStatic(mesh, Pose.Identity);
            builder.Add(handle, 0, authored.Length - 1, Owner, new(-2), new(2)).Exclude(handle);
        }
        else
        {
            audits = [];
            for (int i = 0; i < leafDrifts.Length; i++)
            {
                var mesh = new TriangleMeshShape(represented.AsSpan(3 * i, 3).ToArray(), [0, 1, 2]);
                var handle = _world.AddStatic(mesh, Pose.Identity);
                var owner = new MovementSupportKey(Owner.WorldId, $"leaf/{i}");
                builder.Add(handle, 0, 0, owner, new(-2), new(2)).Exclude(handle);
                _leafParts.Add(owner, i);
                audits.Add(handle, leafDrifts[i]);
                if (i == 0) firstLeaf = handle;
            }
        }
        if (unlistedHeight is { } y)
        {
            var mesh = new TriangleMeshShape([new(-1, y, -1), new(1, y, -1), new(0, y, 1)], [0, 1, 2]);
            var handle = _world.AddStatic(mesh, Pose.Identity);
            audits?.Add(handle, 0);
        }
        OrdinaryMovementRegistration registration;
        using (var lease = ((IPhysicsQueryLeaseSource)_world).AcquireQueryReadLease()) registration = builder.Build(lease);
        _context = new(_height, _normal, _world, null, null, null, null, registration, null);
        _evidence = new DriftEvidence((IPhysicsStaticEvidence)_world, drift, audits, firstLeaf, reread);
    }

    internal static IPhysicsWorld CreateBepuControl() => PhysicsBackendWorlds.Create(PhysicsBackend.Bepu, Vector3.Zero);

    internal static MovementSurfaceFeature Feature(int part, Vector3 a, Vector3 b, Vector3 c) =>
        new(new("authored", 0, part), Owner, a, b, c, Vector3.UnitY);

    internal MovementSurfaceFeatureKey AuthoredKey(int part) => _authored[part].Key;

    internal static Vector3[] Represented(MovementSurfaceFeature feature, Vector3 drift) =>
        [feature.C + drift, feature.B + drift, feature.A + drift];

    internal PhysicsNavDescentEvidence Capture(PhysicsNavBakeOptions options)
    {
        using var bake = PhysicsNavBake.Capture(_context, options, _ => 0);
        return PhysicsNavDescentCapture.Capture(bake, _evidence);
    }

    internal PhysicsNavBake CapturePublic(PhysicsNavBakeOptions options) =>
        PhysicsNavBake.Capture(_context, options with { CaptureTerrainDescentEvidence = true }, _ => 0);

    public bool Matches(Func<float, float, float> height, Func<float, float, Vector3>? normal, OrdinaryGroundSpace space) =>
        height == _height && normal == _normal && space == OrdinaryGroundSpace.World;

    public MovementAvailability Describe(Vector2 axis, out MovementSurfaceFeature feature)
    {
        for (int i = _authored.Length - 1; i >= 0; i--)
        {
            var candidate = _authored[i];
            if (!DescentGeometry.Contains(DescentAnalyticIdentity.AuthoredPoints(candidate), axis.X, axis.Y)) continue;
            feature = _describe?.Invoke(axis, candidate) ?? candidate;
            return MovementAvailability.Known;
        }
        feature = default;
        return MovementAvailability.Unresolved;
    }

    public MovementAvailability GetFeature(MovementSurfaceFeatureKey key, out MovementSurfaceFeature feature)
    {
        foreach (var candidate in _authored)
        {
            if (candidate.Key != key) continue;
            feature = candidate;
            return MovementAvailability.Known;
        }
        feature = default;
        return MovementAvailability.Unresolved;
    }

    public bool AreAdjacent(MovementSurfaceFeatureKey first, MovementSurfaceFeatureKey second) =>
        _joined && first != second && (_adjacency is null || _adjacency(first.Part, second.Part));

    public MovementAvailability VisitCaptureCandidates(MovementSupportKey installedOwner, int feature,
        MovementAnalyticSupportCandidateVisitor visitor)
    {
        if (_leafParts.TryGetValue(installedOwner, out int part) && feature == 0) feature = part;
        else if (installedOwner != Owner || (uint)feature >= _authored.Length) return MovementAvailability.Unresolved;
        if (_authoritative) return visitor(_authored[feature].Key) ? MovementAvailability.Known : MovementAvailability.CapacityExceeded;
        foreach (var authored in _authored)
            if (!visitor(authored.Key)) return MovementAvailability.CapacityExceeded;
        return MovementAvailability.Known;
    }

    public void Dispose() { _context.Dispose(); _world.Dispose(); }

    private sealed class OriginalSource(IMovementAnalyticSupportSource source) : IMovementAnalyticSupportSource
    {
        public bool Matches(Func<float, float, float> height, Func<float, float, Vector3>? normal, OrdinaryGroundSpace space) =>
            source.Matches(height, normal, space);

        public MovementAvailability Describe(Vector2 axis, out MovementSurfaceFeature feature) => source.Describe(axis, out feature);

        public MovementAvailability GetFeature(MovementSurfaceFeatureKey key, out MovementSurfaceFeature feature) =>
            source.GetFeature(key, out feature);

        public bool AreAdjacent(MovementSurfaceFeatureKey first, MovementSurfaceFeatureKey second) =>
            source.AreAdjacent(first, second);
    }

    private sealed class DriftEvidence(IPhysicsStaticEvidence source, float drift, Dictionary<StaticHandle, float>? leafDrifts,
        StaticHandle firstLeaf, string? reread) : IPhysicsStaticEvidence
    {
        int _captures;

        public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
            int maximumFeatures, PhysicsEvidenceVisitor visitor)
        {
            if (leafDrifts is null)
                return source.CaptureStaticEvidence(lease, minimum, maximum, maximumFeatures, Visit);
            bool again = ++_captures > 1 && reread is not null;
            var margin = new Vector3(leafDrifts.Values.Max());
            int admitted = 0;
            return source.CaptureStaticEvidence(lease, minimum - margin, maximum + margin, int.MaxValue, Admit);

            bool Admit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
            {
                float audit = leafDrifts[face.Static];
                var points = vertices.ToArray();
                if (points.Max(p => p.X) < (double)minimum.X - audit || points.Min(p => p.X) > (double)maximum.X + audit ||
                    points.Max(p => p.Z) < (double)minimum.Z - audit || points.Min(p => p.Z) > (double)maximum.Z + audit)
                    return true;
                var row = face with { AuthoredDriftMetres = audit };
                if (!again || face.Static != firstLeaf) return ++admitted <= maximumFeatures && visitor(row, vertices);
                PhysicsEvidencePoint[] changed = reread switch
                {
                    "rotated-once" => [points[1], points[2], points[0]],
                    "rotated-twice" => [points[2], points[0], points[1]],
                    "reversed" => [points[2], points[1], points[0]],
                    "moved" => [points[0] with { X = points[0].X - audit / 4 }, points[1], points[2]],
                    _ => points,
                };
                if (++admitted > maximumFeatures || !visitor(row, changed)) return false;
                return reread != "duplicated" || ++admitted <= maximumFeatures && visitor(row, changed);
            }

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
                visitor(face with { AuthoredDriftMetres = drift }, vertices);
        }
    }
}
