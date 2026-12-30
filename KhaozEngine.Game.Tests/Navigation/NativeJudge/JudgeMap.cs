using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Dungeon;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation.NativeJudge;

/// <summary>One map on which the managed grid search judges the native one. Every map comes from a fixed seed.</summary>
internal sealed record JudgeMap(NavSpace Space, NavTraversalGraph? Graph = null)
{
    const float Step = 0.4f;
    const float Floor = 3f;

    internal static readonly string[] Names =
    [
        "flat", "hops", "two layers", "three layers", "other cell size", "other origin", "other yaw", "all frames",
        "turned", "turned back", "dungeon", "guarded", "guarded frames", "far", "rounding", "pages", "pages guarded",
    ];

    /// <summary>Cells so small and so far out that their centres round into other cells.</summary>
    internal bool Rounds { get; private init; }

    internal bool HasHeights => Space.Layers.All(grid => grid.HasSurfaceHeights);

    internal static JudgeMap Create(string name)
    {
        var random = new Random(71 + Array.IndexOf(Names, name));
        return name switch
        {
            "flat" => new(NavSpace.Single(Rooms())),
            "hops" => Hops(random),
            "two layers" => Stacked(random, new Frame(), new Frame()),
            "three layers" => Stacked(random, new Frame(), new Frame(), new Frame()),
            "other cell size" => Stacked(random, new Frame(), new Frame { Size = 0.8f }),
            "other origin" => Stacked(random, new Frame(), new Frame { X = 1.3f, Z = -2.1f }),
            "other yaw" => Stacked(random, new Frame(), new Frame { Yaw = 0.35f }),
            "all frames" => Stacked(random, new Frame { Yaw = -0.2f }, new Frame { Size = 0.7f, X = 2.2f, Yaw = 0.4f },
                new Frame { Size = 0.35f, Z = 1.9f, Yaw = 1.3f }),
            "turned" => Stacked(random, new Frame { X = 4f, Z = -9f, Yaw = 0.6f }),
            "turned back" => Stacked(random, new Frame { X = -3f, Z = 5f, Yaw = -1.1f }),
            "dungeon" => new(Dungeon()),
            "guarded" => Guarded(random, Stacked(random, new Frame(), new Frame()).Space),
            "guarded frames" => Guarded(random, Stacked(random, new Frame(), new Frame { Size = 0.8f, Yaw = 0.35f }).Space),
            "far" => Stacked(random, new Frame { Size = 0.1f, X = 100_000.3f, Z = -80_000.7f }),
            "rounding" => Stacked(random, new Frame { Size = 0.006f, X = 100_000.3f, Z = -80_000.7f }) with { Rounds = true },
            "pages" => new(Pages(random)),
            "pages guarded" => Guarded(random, Pages(random)),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    /// <summary>The same cells with a floor at zero, which a region goal needs. The search over it is the same.</summary>
    internal NavSpace WithFloors()
        => HasHeights ? Space : new NavSpace(Space.Layers.Select(grid =>
        {
            var blocked = new bool[grid.Width * grid.Height];
            for (int i = 0; i < blocked.Length; i++) blocked[i] = grid.ClearanceAt(i % grid.Width, i / grid.Width) == 0;
            return NavGrid.FromBlockedSurfaces(grid.Width, grid.Height, grid.CellSize, grid.OriginX, grid.OriginZ, blocked,
                new float[blocked.Length], grid.YMin, grid.YMax, grid.YawRadians);
        }).ToArray(), Space.Links);

    readonly record struct Frame()
    {
        internal float Size { get; init; } = 0.5f;
        internal float X { get; init; }
        internal float Z { get; init; }
        internal float Yaw { get; init; }
    }

    // Three walls whose gaps are one, two and three cells wide, and posts in the rooms between them.
    static NavGrid Rooms() => NavGrid.FromWalkable(34, 26, 0.5f, -4f, 7f, (x, z) => x switch
    {
        8 => z == 4,
        17 => z is 19 or 20,
        26 => z is >= 8 and <= 10,
        _ => (x * 7 + z * 11) % 23 != 0,
    });

    // Plateaus whose rims the step rule closes, so only a hop reaches them.
    static JudgeMap Hops(Random random)
    {
        var plateaus = Enumerable.Range(0, 7).Select(_ => (X: random.Next(26), Z: random.Next(26), Side: random.Next(4, 8),
            Height: random.Next(2) == 0 ? 0.8f : 1.1f)).ToArray();
        NavGrid grid = NavGrid.FromSurfaces(32, 32, 0.5f, 2f, -6f, (x, z) =>
        {
            float height = 0f;
            foreach (var at in plateaus)
                if (x >= at.X && x < at.X + at.Side && z >= at.Z && z < at.Z + at.Side) height = at.Height;
            return new NavSurfaceSample((x * 5 + z * 13) % 29 != 0, height, 3f);
        }, Step, 1.8f);
        return new(new NavSpace([grid], NavHopLinks.Generate(grid, Step, 1.2f, 3)));
    }

    // Stairs, some of them on closed cells, hops, drops, and one hop far cheaper than its distance.
    static JudgeMap Stacked(Random random, params Frame[] frames)
    {
        const int width = 26, height = 22;
        var layers = new NavGrid[frames.Length];
        for (int i = 0; i < layers.Length; i++)
        {
            float floor = i * Floor;
            Frame at = frames[i];
            layers[i] = NavGrid.FromSurfaces(width, height, at.Size, at.X, at.Z,
                (_, _) => new NavSurfaceSample(random.NextDouble() >= 0.2, floor + (random.Next(5) == 0 ? 0.25f : 0f), 2f),
                Step, 1.8f, floor - 0.5f, floor + 2f, at.Yaw);
        }

        var links = new List<NavLink>();
        (int X, int Z) Any(int margin = 0) => (random.Next(width - margin), random.Next(height));
        (int X, int Z) Open(int layer)
        {
            while (true)
                if (Any() is var at && layers[layer].IsPassable(at.X, at.Z, 0f)) return at;
        }
        for (int upper = 1; upper < layers.Length; upper++)
        {
            for (int i = 0; i < 5; i++)
            {
                var (x, z) = Any();
                links.Add(new(upper - 1, x, z, upper, x, z));
                links.Add(new(upper, x, z, upper - 1, x, z));
            }
            for (int i = 0; i < 4; i++)
            {
                var from = Open(upper);
                var to = Open(upper - 1);
                links.Add(new(upper, from.X, from.Z, upper - 1, to.X, to.Z) { Kind = NavLinkKind.Drop });
            }
        }
        for (int layer = 0; layer < layers.Length; layer++)
            for (int i = 0; i < 6; i++)
            {
                var (x, z) = Any(2);
                links.Add(new(layer, x, z, layer, x + 2, z) { Kind = NavLinkKind.Hop });
            }
        if (layers.Length > 1)
            links.Add(new(0, Open(0).X, 3, 0, Open(0).X, 18) { Kind = NavLinkKind.Hop });
        return new(new NavSpace(layers, links));
    }

    // The native map holds its cells in squares of 64. Each layer is wider than two of them and has one that is closed,
    // and the hops cross their borders.
    static NavSpace Pages(Random random)
    {
        const int width = 130, height = 90, page = 64;
        NavGrid Layer(float floor, int closed) => NavGrid.FromSurfaces(width, height, 0.5f, 3f, -7f,
            (x, z) => new NavSurfaceSample((x < closed || x >= closed + page || z >= page) && random.NextDouble() >= 0.04, floor, 2f),
            Step, 1.8f, floor - 0.5f, floor + 2f);
        NavGrid[] layers = [Layer(0f, page), Layer(Floor, 0)];
        var links = new List<NavLink>();
        for (int i = 0; i < 24; i++)
        {
            int x = random.Next(width), z = random.Next(height);
            links.Add(new(0, x, z, 1, x, z));
            links.Add(new(1, x, z, 0, x, z));
            (int layer, int along) = (random.Next(2), random.Next(height));
            links.Add(new(layer, page - 1, along, layer, page + 1, along) { Kind = NavLinkKind.Hop });
            (layer, along) = (random.Next(2), random.Next(width));
            links.Add(new(layer, along, page + 1, layer, along, page - 1) { Kind = NavLinkKind.Hop });
            (int X, int Z) from = (page + random.Next(width - page), random.Next(height)), to = (random.Next(page), random.Next(height));
            if (layers[1].IsPassable(from.X, from.Z, 0f) && layers[0].IsPassable(to.X, to.Z, 0f))
                links.Add(new(1, from.X, from.Z, 0, to.X, to.Z) { Kind = NavLinkKind.Drop });
        }
        return new(layers, links);
    }

    static NavSpace Dungeon()
    {
        var config = new DungeonConfig { MaxFloors = 3, RoomCountTarget = 14, PlotWidthTiles = 40, PlotDepthTiles = 36, CorridorMaxWidth = 2 };
        return DungeonNav.BakeTransformed(DungeonGenerator.Generate(config, 20261230), new DungeonPlotTransform(30f, -12f, 2f, 0.35f));
    }

    static JudgeMap Guarded(Random random, NavSpace space)
    {
        const float radius = 0.25f;
        var layers = space.Layers.Select(grid =>
        {
            var accepted = new bool[grid.Width * grid.Height];
            var exits = new byte[accepted.Length];
            // A few accepted cells are blocked, which a graph may hold and the search must still refuse.
            for (int i = 0; i < accepted.Length; i++)
                accepted[i] = grid.IsPassable(i % grid.Width, i / grid.Width, radius) ? random.Next(20) != 0 : random.Next(20) == 0;
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++)
                    for (int i = 0; i < 8; i++)
                    {
                        int nx = x + NavTraversalLayer.NeighborX(i), nz = z + NavTraversalLayer.NeighborZ(i);
                        if (accepted[z * grid.Width + x] && grid.InBounds(nx, nz) && accepted[nz * grid.Width + nx] && random.Next(12) != 0)
                            exits[z * grid.Width + x] |= (byte)(1 << i);
                    }
            return new NavTraversalLayer(grid.Width, grid.Height, accepted, exits);
        }).ToArray();
        NavLink[] links = space.Links.Where(link => layers[link.FromLayer].IsAccepted(link.FromX, link.FromZ) &&
            layers[link.ToLayer].IsAccepted(link.ToX, link.ToZ)).ToArray();
        return new(space, new NavTraversalGraph(space, radius, 1.8f, layers, links));
    }
}
