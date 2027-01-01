using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public sealed class ContactTerrainStripCandidateTests
{
    [Theory]
    [InlineData(0, 1d / 256, true)]
    [InlineData(1, 1d / 256, true)]
    [InlineData(1, 1d / 16, false)]
    public void ACornerFaceCanVetoTheDirectionOnlyWhenItReachesIn(int uphill, double reach, bool offered)
    {
        const int width = 5;
        const float upper = 4.5f;
        var tuning = ContactTerrainFixture.Tuning;
        var options = new PhysicsNavBakeOptions(0, 0, width, 1, 1, 10, 14, tuning.MaxSlopeRadians, 64, 256);
        var grid = NavGrid.FromBlockedSurfaces(width, 1, 1, 0, 0, [false, true, true, true, false], [upper, 0, 0, 0, 0])
            .WithRestingHeights([upper, 0, 0, 0, 0]);
        var traversal = new NavTraversalLayer(width, 1, [true, false, false, false, true], new byte[width]);
        var columns = new PhysicsNavColumns(options, width, 1, [0, 1, 1, 1, 1, 2], [new(upper, 10, 0), new(0, 10, 0)], []);
        var navigation = new GroundNavigation(new NavTraversalGraph(NavSpace.Single(grid), tuning.CapsuleRadius,
            2 * tuning.CapsuleHalfHeight, [traversal], []), tuning, new(columns, options, tuning, default));

        var faces = new List<DescentFace>();
        var pointsByFace = new List<PhysicsEvidencePoint[]>();
        var refs = new List<DescentColumnFace>();
        var starts = new int[width + 1];
        for (int x = 0; x < width; x++)
        {
            starts[x] = refs.Count;
            var a = SlopePoint(x, 0);
            var b = SlopePoint(x + 1, 0);
            var c = SlopePoint(x + 1, 1);
            var d = SlopePoint(x, 1);
            if (x == 1)
            {
                var neighbour = SlopePoint(x + reach, 0);
                var corner = SlopePoint(x, reach);
                var tip = a with { Y = neighbour.Y - uphill * 1.5 * reach };
                Add([tip, neighbour, corner], drift: 1f / 128);
                Add([neighbour, b, c]);
                Add([neighbour, c, d]);
                Add([neighbour, d, corner]);
            }
            else
            {
                Add([a, b, c]);
                Add([a, c, d]);
            }
        }

        starts[width] = refs.Count;
        int[][] joins = pointsByFace.Select((face, i) => pointsByFace.Select((other, j) => (other, j))
            .Where(pair => pair.j != i && face.Intersect(pair.other).Count() == 2).Select(pair => pair.j).ToArray()).ToArray();
        var evidence = new PhysicsNavDescentEvidence(options, width, 1, faces.ToArray(), starts, refs.ToArray(),
            Enumerable.Repeat(DescentCoverage.Complete, width).ToArray(),
            [new(0, 0, 0, BitConverter.SingleToInt32Bits(upper), starts[0]), new(width - 1, 0, 0, 0, starts[width - 1])],
            joins, drifted: true);
        var sources = new ContactTerrainProfileEvidence(evidence, navigation);

        var candidate = new NavLink(0, 0, 0, 0, width - 1, 0) { Kind = NavLinkKind.Drop };
        var candidates = ContactTerrainDropCandidates.Generate(navigation, evidence, sources, tuning, 6, (0, 0, 0));

        if (offered) Assert.Contains(candidate, candidates);
        else Assert.DoesNotContain(candidate, candidates);

        static PhysicsEvidencePoint SlopePoint(double x, double z) => new(x, Math.Clamp((4 - x) * 1.5, 0, upper), z);

        void Add(PhysicsEvidencePoint[] triangle, float drift = 0)
        {
            int id = faces.Count;
            (triangle[1], triangle[2]) = (triangle[2], triangle[1]);
            var owner = new MovementSupportKey("world", "terrain");
            faces.Add(new(new("terrain", id, 0), owner, true, PhysicsEvidenceKind.Triangle, triangle, default, 0, 0)
            {
                AuthoredDriftMetres = drift,
                Installed = new(0, id, triangle),
            });
            pointsByFace.Add(triangle);
            refs.Add(new(id, 0));
        }
    }
}
