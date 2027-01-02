using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

internal static class StripSlopeTopologyScene
{
    internal static (ContactTerrainDropCertificate? Certificate, List<MovementSurfaceFeatureKey> NarrowFaces) Bake(bool walkableBridge)
    {
        const int width = 6;
        const float upper = 4;
        const float allowance = 6;
        const double split = 0.25;
        const double narrow = 1d / 256;
        const float drift = 1f / 128;
        var tuning = ContactTerrainFixture.Tuning with { CapsuleRadius = 0.2f };
        var options = new PhysicsNavBakeOptions(0, 0, width, 1, 1, 10, 14, tuning.MaxSlopeRadians, 64, 256);
        var grid = NavGrid.FromBlockedSurfaces(width, 1, 1, 0, 0,
            [true, false, true, true, false, true], [0, upper, 0, 0, 0, 0]).WithRestingHeights([0, upper, 0, 0, 0, 0]);
        var space = NavSpace.Single(grid);
        var traversal = new NavTraversalLayer(width, 1, [false, true, false, false, true, false], new byte[width]);
        var columns = new PhysicsNavColumns(options, width, 1, [0, 0, 1, 1, 1, 2, 2], [new(upper, 10, 0), new(0, 10, 0)], []);
        var ground = new NavAreaFootprint(columns, options, tuning, default);
        var nav = new GroundNavigation(new NavTraversalGraph(space, tuning.CapsuleRadius, 2 * tuning.CapsuleHalfHeight, [traversal], []),
            tuning, ground);

        var faces = new List<DescentFace>();
        var triangles = new List<PhysicsEvidencePoint[]>();
        var narrowFaces = new List<MovementSurfaceFeatureKey>();
        var refs = new List<DescentColumnFace>();
        var starts = new int[width + 1];
        for (int x = 0; x < width; x++)
        {
            starts[x] = refs.Count;
            if (x == 1 && walkableBridge)
            {
                const double near = 1.5, far = 1.875;
                Rectangle(1, near - narrow, 0, split);
                Rectangle(near - narrow, near, 0, split, drift);
                Rectangle(far, 2, 0, split);
                Rectangle(1, near - narrow, split, 1);
                Rectangle(near - narrow, near, split, 1);
                Rectangle(near, far, split, 1);
                Rectangle(far, 2, split, 1);

                var a = Point(near, 0);
                var b = Point(far, 0);
                var c = Point(far, split);
                var d = Point(near, split);
                var recess = new PhysicsEvidencePoint((near + far) / 2, upper - 0.375, split / 2);
                Add(a, b, recess);
                Add(b, c, recess);
                Add(c, d, recess);
                Add(d, a, recess);
            }
            else if (x == 3 && !walkableBridge)
            {
                Rectangle(3, 3 + narrow, 0, split, drift);
                Rectangle(3, 3 + narrow, split, 1, drift);
                Rectangle(3 + narrow, 4, 0, split);
                Rectangle(3 + narrow, 4, split, 1);
            }
            else
            {
                Rectangle(x, x + 1, 0, split);
                Rectangle(x, x + 1, split, 1);
            }
        }
        starts[width] = refs.Count;

        int[][] joins = triangles.Select((face, i) => triangles.Select((other, j) => (other, j))
            .Where(pair => pair.j != i && face.Intersect(pair.other).Count() == 2).Select(pair => pair.j).ToArray()).ToArray();
        const int sourceX = 1, targetX = 4;
        var from = ContactDropProof.Feet(grid, sourceX, 0);
        var to = ContactDropProof.Feet(grid, targetX, 0);
        var raw = new[] { Binding(sourceX, from), Binding(targetX, to) };
        var evidence = new PhysicsNavDescentEvidence(options, width, 1, faces.ToArray(), starts, refs.ToArray(),
            Enumerable.Repeat(DescentCoverage.Complete, width).ToArray(), raw, joins, drifted: true);
        var sources = new ContactTerrainProfileEvidence(evidence, nav);
        var link = new NavLink(0, sourceX, 0, 0, targetX, 0) { Kind = NavLinkKind.Drop };
        var certificate = ContactTerrainDropCertificate.Create(evidence, sources, ground, tuning, space, link, from, to, allowance);
        return (certificate, narrowFaces);

        DescentRawBinding Binding(int x, System.Numerics.Vector3 feet)
        {
            int index = Enumerable.Range(starts[x], starts[x + 1] - starts[x])
                .First(i => DescentGeometry.Contains(triangles[i], feet.X, feet.Z));
            return new(x, 0, 0, BitConverter.SingleToInt32Bits(feet.Y), index);
        }

        static PhysicsEvidencePoint Point(double x, double z) => new(x, Math.Clamp(2 * (4 - x), 0, upper), z);

        void Rectangle(double x0, double x1, double z0, double z1, float audit = 0)
        {
            var a = Point(x0, z0);
            var b = Point(x1, z0);
            var c = Point(x1, z1);
            var d = Point(x0, z1);
            Add(a, b, c, audit);
            Add(a, c, d, audit);
        }

        void Add(PhysicsEvidencePoint a, PhysicsEvidencePoint b, PhysicsEvidencePoint c, float audit = 0)
        {
            int index = faces.Count;
            var key = new MovementSurfaceFeatureKey("terrain", index, 0);
            PhysicsEvidencePoint[] points = [a, c, b];
            faces.Add(new(key, new("world", "terrain"), true, PhysicsEvidenceKind.Triangle, points, default, 0, 0)
            {
                AuthoredDriftMetres = audit,
                Installed = new(0, index, points),
            });
            triangles.Add(points);
            refs.Add(new(index, 0));
            if (audit != 0) narrowFaces.Add(key);
        }
    }
}
