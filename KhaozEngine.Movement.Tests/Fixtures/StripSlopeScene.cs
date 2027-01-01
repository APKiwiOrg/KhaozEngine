using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

internal sealed class StripSlopeScene : IDisposable, IMovementAnalyticSupportSource, IMovementAnalyticCaptureSource
{
    const float Upper = 2.5f;
    readonly List<MovementSurfaceFeature> _faces = [];
    readonly Func<float, float, float> _height;
    readonly Func<float, float, Vector3> _normal;
    readonly OrdinaryContactScene _scene;
    readonly GroundMoveContext _context;

    internal StripSlopeScene(float neighbourReach)
    {
        for (int x = -7; x < 7; x++)
            for (int z = -7; z < 7; z++)
                Tile(x, z);
        Tile(50, 53);

        _height = (x, z) =>
        {
            var face = _faces[Find(x, z)];
            return face.A.Y - (face.Normal.X * (x - face.A.X) + face.Normal.Z * (z - face.A.Z)) / face.Normal.Y;
        };
        _normal = (x, z) => _faces[Find(x, z)].Normal;

        Vector3[] corners = [.. _faces.SelectMany(f => new[] { f.A, f.B, f.C })];
        Vector3 min = corners.Aggregate(Vector3.Min), max = corners.Aggregate(Vector3.Max);
        Vector3 room = new(1, 12, 1);
        var boundary = MovementBoundary.Rectangle(min.X, min.Z, max.X, max.Z);
        _scene = new(ContactTerrainFixture.Tuning, _height, _normal,
            extent: new(min - room, max + room, -10, Upper + 10), boundary: boundary, install: (world, builder) =>
            {
                var handle = world.AddStatic(new TriangleMeshShape(corners, [.. Enumerable.Range(0, corners.Length)]), Pose.Identity);
                builder.Add(handle, 0, _faces.Count - 1, new("world", "terrain"), min, max);
                builder.Exclude(handle);
                builder.WithAnalyticSupport(this);
            });
        _context = new(_scene.Height, _scene.Normal, _scene.World, null, null, null, null, _scene.Registration, boundary);
        var options = new PhysicsNavBakeOptions(-3, -2, 5, 3, 0.25f, Upper + 6, Upper + 10,
            ContactTerrainFixture.Tuning.MaxSlopeRadians, 2048, 8192) { CaptureTerrainDescentEvidence = true };
        Capture = PhysicsNavBake.Capture(_context, options, _ => 0);

        void Tile(int x, int z)
        {
            Vector3 a = Corner(x, z), b = Corner(x + 1, z), c = Corner(x + 1, z + 1), d = Corner(x, z + 1);
            Add(a, b, c);
            Add(a, c, d);
        }

        Vector3 Corner(int x, int z)
        {
            float height = x > 0 ? 0 : x < 0 || z < 1 ? Upper : z == 1 ? Upper - 0.2f : 0;
            float reach = z == 1 && x is 0 or -1 ? neighbourReach : 0;
            return new(x, height, z - reach);
        }
    }

    internal PhysicsNavBake Capture { get; }

    internal static bool BesideNeighbour(GroundNavigation navigation, NavLink link) =>
        link.Kind == NavLinkKind.Drop &&
        navigation.Graph.Space.Layers[link.FromLayer].CellCenter(link.FromX, link.FromZ).Y == 0.375f &&
        navigation.Graph.Space.Layers[link.ToLayer].CellCenter(link.ToX, link.ToZ).Y == 0.375f;

    void Add(Vector3 a, Vector3 b, Vector3 c)
    {
        if (Vector3.Cross(b - a, c - a).Y > 0) (b, c) = (c, b);
        _faces.Add(new(new("terrain", _faces.Count, 0), new("world", "terrain"), a, b, c,
            Vector3.Normalize(Vector3.Cross(c - a, b - a))));
    }

    int Find(float x, float z)
    {
        int best = 0;
        double most = double.NegativeInfinity;
        for (int i = 0; i < _faces.Count; i++)
        {
            var face = _faces[i];
            var (a, b, c) = (face.A, face.B, face.C);
            if (x < a.X - 1.5f || x > a.X + 1.5f || z < a.Z - 1.5f || z > a.Z + 1.5f) continue;
            double bx = b.X - (double)a.X, bz = b.Z - (double)a.Z;
            double cx = c.X - (double)a.X, cz = c.Z - (double)a.Z;
            double px = x - (double)a.X, pz = z - (double)a.Z;
            double area = bx * cz - bz * cx;
            double u = (px * cz - pz * cx) / area, v = (bx * pz - bz * px) / area;
            double inside = Math.Min(Math.Min(u, v), 1d - u - v);
            if (inside >= 0) return i;
            if (inside > most) (most, best) = (inside, i);
        }
        return best;
    }

    public bool Matches(Func<float, float, float> height, Func<float, float, Vector3>? normal, OrdinaryGroundSpace space) =>
        height == _height && normal == _normal && space == OrdinaryGroundSpace.World;

    public MovementAvailability Describe(Vector2 axis, out MovementSurfaceFeature feature) =>
        GetFeature(new("terrain", Find(axis.X, axis.Y), 0), out feature);

    public MovementAvailability GetFeature(MovementSurfaceFeatureKey key, out MovementSurfaceFeature feature)
    {
        feature = default;
        if (key.Source != "terrain" || key.Part != 0 || key.Address < 0 || key.Address >= _faces.Count)
            return MovementAvailability.Unresolved;
        feature = _faces[(int)key.Address];
        return MovementAvailability.Known;
    }

    public bool AreAdjacent(MovementSurfaceFeatureKey first, MovementSurfaceFeatureKey second) =>
        GetFeature(first, out var a) == MovementAvailability.Known &&
        GetFeature(second, out var b) == MovementAvailability.Known &&
        Shared(a.A, b) + Shared(a.B, b) + Shared(a.C, b) == 2;

    static int Shared(Vector3 point, in MovementSurfaceFeature face) =>
        point == face.A || point == face.B || point == face.C ? 1 : 0;

    public MovementAvailability VisitCaptureCandidates(MovementSupportKey owner, int feature,
        MovementAnalyticSupportCandidateVisitor visitor)
    {
        if (owner != new MovementSupportKey("world", "terrain") || (uint)feature >= _faces.Count)
            return MovementAvailability.Unresolved;
        return visitor(_faces[feature].Key) ? MovementAvailability.Known : MovementAvailability.CapacityExceeded;
    }

    public void Dispose()
    {
        Capture.Dispose();
        _context.Dispose();
        _scene.Dispose();
    }
}
