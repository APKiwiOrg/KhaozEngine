using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal sealed record CorpusFixture(GroundNavigation Map, MoveTuning Tuning);

internal static class CorpusFixtures
{
    internal const uint Area = 4;
    internal static readonly string[] Names =
        ["flat", "marked", "two-layers", "three-layers", "drop", "terrain-descent", "negative-origin", "separated",
            "directed", "companion", "resting-height", "aquatic"];

    internal static CorpusFixture Create(string name) => name switch
    {
        "flat" => Flat(16, 13),
        "marked" => Flat(12, 9, (x, z) => (x, z) is (4, 2) or (7, 5) ? Area : 0),
        "two-layers" => Layered(2),
        "three-layers" => Layered(3),
        "drop" => Drop(),
        "terrain-descent" => Terrain(),
        "negative-origin" => Negative(),
        "separated" => Flat(9, 5, allowsEdge: (x, _, nx, _) => (x <= 2) == (nx <= 2)),
        "directed" => Flat(5, 5, allowsEdge: (x, z, nx, nz) => nx - x == 1 && nz - z == 1),
        "companion" => Flat(8, 8, (x, z) => (x, z) == (5, 3) ? Area : 0, radius: 0.6f),
        "resting-height" => CloseLayers(),
        "aquatic" => Aquatic(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static CorpusFixture Flat(int width, int height, Func<int, int, uint>? areas = null,
        Func<int, int, int, int, bool>? allowsEdge = null, float radius = 0.25f)
    {
        return new(SegmentAdmissionFixture.Flat(width, height, radius, areas, allowsEdge),
            MoveTuning.Default with { CapsuleRadius = radius });
    }

    private static CorpusFixture Negative()
    {
        var tuning = MoveTuning.Default with { CapsuleRadius = 0.5f };
        var options = NavAreaFootprintRowsTests.Options(-11, -7);
        var footprint = NavAreaFootprintRowsTests.Footprint(NavAreaFootprintRowsTests.Columns(options), tuning);
        return new(SegmentAdmissionFixture.Build(footprint, tuning), tuning);
    }

    private static CorpusFixture Layered(int layers)
    {
        var tuning = MoveTuning.Default with { CapsuleRadius = 0.25f };
        var options = NavAreaFootprintRowsTests.Options();
        var columns = NavAreaFootprintRowsTests.Columns(options, lowHeadroom: layers == 2 ? (6, 6) : null);
        if (layers == 3) columns = AddUpperSurface(columns);
        var footprint = new NavAreaFootprint(columns, options, tuning, default, surfaceReach: 2.125d);
        NavLink[] stairs = layers == 2 ? [new(0, 3, 2, 1, 4, 2), new(1, 4, 2, 0, 3, 2)]
            : [new(0, 3, 2, 1, 4, 2), new(1, 4, 2, 0, 3, 2), new(1, 7, 3, 2, 8, 3),
                new(2, 8, 3, 1, 7, 3), new(0, 5, 5, 2, 8, 5) { Kind = NavLinkKind.Hop }];
        float[] heights = layers == 2 ? [0f, 4f] : [0f, 4f, 8f];
        return new(SegmentAdmissionFixture.BuildLayers(footprint, tuning, heights, stairs), tuning);
    }

    private static PhysicsNavColumns AddUpperSurface(PhysicsNavColumns columns)
    {
        int cells = columns.Width * columns.Height;
        var starts = new int[cells + 1];
        var surfaces = new PhysicsNavSurface[3 * cells];
        for (int i = 0; i < cells; i++)
        {
            var stacked = columns.GetColumn(i % columns.Width, i / columns.Width);
            starts[i] = 3 * i;
            surfaces[3 * i] = stacked[0];
            surfaces[3 * i + 1] = stacked[1] with { Headroom = 4f };
            surfaces[3 * i + 2] = new(8f, float.PositiveInfinity, 0);
        }
        starts[^1] = surfaces.Length;
        return PhysicsNavColumns.Own(columns.Options, columns.Width, columns.Height, starts, surfaces, []);
    }

    private static CorpusFixture CloseLayers()
    {
        var flat = Flat(5, 5);
        return new(SegmentAdmissionFixture.BuildLayers(flat.Map.Footprint, flat.Tuning, [-0.125f, 0.125f],
            restingHeights: [0f, 0.25f]), flat.Tuning);
    }

    private static CorpusFixture Aquatic()
    {
        using var world = AquaticProfileTests.ChannelWorld();
        using var context = new GroundMoveContext(AquaticProfileTests.ChannelGround, physics: world,
            medium: AquaticProfileTests.ChannelMedium);
        using var capture = PhysicsNavBake.Capture(context, AquaticProfileTests.Wet, _ => 0u);
        var tuning = SwimTraversalProbeTests.Duck;
        return new(capture.BuildProfile(tuning, default, new GroundProfileOptions { Aquatic = true }), tuning);
    }

    private static CorpusFixture Drop()
    {
        using var fixture = new ContactDropFixture();
        var tuning = ContactDropFixture.Tuning;
        return new(fixture.Capture.BuildProfile(tuning, default, ContactDropBakeTests.DropOptions(6)), tuning);
    }

    private static CorpusFixture Terrain()
    {
        using var fixture = new ContactTerrainFixture(4, terrainEvidence: true,
            classify: p => p.X is > 0 and < 1 && p.Z is > 0.5f or < -0.5f ? Area : 0);
        var tuning = ContactTerrainFixture.Tuning;
        return new(fixture.Capture.BuildProfile(tuning, default,
            new GroundProfileOptions { MaxDropMetres = 6, AllowTerrainDescents = true }), tuning);
    }

    internal static Vector3 Feet(GroundNavigation nav, int layer, int x, int z)
    {
        var grid = nav.Graph.Space.Layers[layer];
        return ContactDropProof.Feet(grid, x, z);
    }

    internal static Vector3[] AcceptedFeet(GroundNavigation nav)
    {
        var feet = new List<Vector3>();
        for (int layer = 0; layer < nav.Graph.Layers.Count; layer++)
        {
            var grid = nav.Graph.Space.Layers[layer];
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++)
                    if (nav.Graph.IsNodePassable(layer, x, z)) feet.Add(Feet(nav, layer, x, z));
        }
        return feet.Where(nav.Footprint.Accepts).ToArray();
    }
}
