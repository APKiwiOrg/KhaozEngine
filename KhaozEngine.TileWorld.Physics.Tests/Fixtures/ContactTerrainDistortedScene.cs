using System;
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
    readonly bool _joined;
    readonly bool _authoritative;
    readonly Func<int, int, bool>? _adjacency;
    readonly IPhysicsWorld _world = PhysicsBackendWorlds.Create(PhysicsBackend.Bepu, Vector3.Zero);
    readonly GroundMoveContext _context;
    readonly Func<float, float, float> _height = (_, _) => 0;
    readonly Func<float, float, Vector3> _normal = (_, _) => Vector3.UnitY;
    readonly IPhysicsStaticEvidence _evidence;

    internal ContactTerrainDistortedScene(MovementSurfaceFeature[] authored, Vector3[] represented, float drift,
        bool joined = true, bool authoritative = false, bool originalInterfaceOnly = false, Func<int, int, bool>? adjacency = null)
    {
        _authored = authored;
        _joined = joined;
        _authoritative = authoritative;
        _adjacency = adjacency;
        var mesh = new TriangleMeshShape(represented, Enumerable.Range(0, represented.Length).ToArray());
        var handle = _world.AddStatic(mesh, Pose.Identity);
        var builder = OrdinaryMovementRegistration.CreateBuilder(Owner.WorldId, _world,
            new(new(-8, -8, -8), new(8, 8, 8), -8, 8))
            .Add(handle, 0, authored.Length - 1, Owner, new(-2), new(2)).Exclude(handle)
            .WithAnalyticSupport(originalInterfaceOnly ? new OriginalSource(this) : this);
        OrdinaryMovementRegistration registration;
        using (var lease = ((IPhysicsQueryLeaseSource)_world).AcquireQueryReadLease()) registration = builder.Build(lease);
        _context = new(_height, _normal, _world, null, null, null, null, registration, null);
        _evidence = new DriftEvidence((IPhysicsStaticEvidence)_world, drift);
    }

    internal static MovementSurfaceFeature Feature(int part, Vector3 a, Vector3 b, Vector3 c) =>
        new(new("authored", 0, part), Owner, a, b, c, Vector3.UnitY);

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
            feature = candidate;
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
        if (installedOwner != Owner || (uint)feature >= _authored.Length) return MovementAvailability.Unresolved;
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

    private sealed class DriftEvidence(IPhysicsStaticEvidence source, float drift) : IPhysicsStaticEvidence
    {
        public PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
            int maximumFeatures, PhysicsEvidenceVisitor visitor)
        {
            return source.CaptureStaticEvidence(lease, minimum, maximum, maximumFeatures, Visit);

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices) =>
                visitor(face with { AuthoredDriftMetres = drift }, vertices);
        }
    }
}
