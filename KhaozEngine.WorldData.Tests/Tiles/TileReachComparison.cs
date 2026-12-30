using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using Footprint = KhaozEngine.Tests.WorldData.Tiles.Oracle.ReachOracle.Footprint;
using Scene = KhaozEngine.Tests.WorldData.TileReachScenes.Scene;
using Tile = KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle.Tile;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Asks one way of answering reach about every target of a scene and compares it with the frozen rules.</summary>
internal static class TileReachComparison
{
    internal const int AllSizes = 5, AllPolicies = 4;

    internal delegate IReadOnlyList<TileCoord> AnchorsOf(TileCollisionMap map, TileRect target, int plane, int size, byte policy);

    internal delegate bool Holds(TileCollisionMap map, TileRect target, int plane, TileCoord from, int size, byte policy);

    internal delegate bool Nearest(TileCollisionMap map, TileRect target, int plane, TileCoord from, int size, int radius,
        byte policy, TilePathfinderScratch? scratch, out TileCoord chosen, out TilePath path);

    internal static void AnchorsKeepTheirOrder(string name, AnchorsOf ask, int sizes = AllSizes, int policies = AllPolicies)
    {
        Scene scene = TileReachScenes.Build(name);
        int found = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= sizes; size++)
                for (byte policy = 0; policy < policies; policy++)
                {
                    var question = (name, target.X, target.Z, size, policy);
                    string expected = Answer(() => Text(ReachOracle.Set(scene.Frozen, target, scene.Plane, size, policy), ref found));
                    Assert.Equal((question, expected),
                        (question, Answer(() => Text(ask(scene.Product, Rect(target), scene.Plane, size, policy)))));
                }
        Assert.True(found > 0, "The scene asks for no anchor.");
    }

    internal static void TilesAreInReach(string name, Holds ask, int sizes = AllSizes, int policies = AllPolicies)
    {
        Scene scene = TileReachScenes.Build(name);
        int inside = 0, outside = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= sizes; size++)
            {
                List<Tile> froms = Around(target, size + 1, scene.Plane);
                froms.Add(new(target.X, target.Z, scene.Plane + 1));
                for (byte policy = 0; policy < policies; policy++)
                    foreach (Tile from in froms)
                    {
                        var question = (name, target.X, target.Z, size, policy, from.X, from.Z, from.Plane);
                        bool? frozen = null;
                        string expected = Answer(() =>
                        {
                            frozen = ReachOracle.Contains(scene.Frozen, target, scene.Plane, from, size, policy);
                            return frozen.ToString()!;
                        });
                        if (frozen == true) inside++;
                        if (frozen == false) outside++;
                        Assert.Equal((question, expected), (question, Answer(() =>
                            ask(scene.Product, Rect(target), scene.Plane, Coord(from), size, policy).ToString())));
                    }
            }
        Assert.True(inside > 0 && outside > 0, "The scene gives only one answer.");
    }

    /// <summary>With a scratch the counters of the searches have to agree too.</summary>
    internal static void TheNearestAnchorAndItsWalkAgree(string name, Nearest ask, TilePathfinderScratch? scratch,
        int policies = AllPolicies)
    {
        Scene scene = TileReachScenes.Build(name);
        long expanded = 0;
        int searches = 0, walks = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= AllSizes; size++)
                for (byte policy = 0; policy < policies; policy++)
                    foreach ((Tile from, int radius) in Starts(target, size, policy, scene.Plane))
                    {
                        var question = (name, target.X, target.Z, size, policy, from.X, from.Z, from.Plane, radius);
                        string expected = Answer(() =>
                        {
                            bool reached = ReachOracle.TryNearest(scene.Frozen, target, scene.Plane, from, size, radius, policy,
                                out Tile chosen, out var path, out var counters);
                            expanded += counters.CellsExpanded;
                            searches += counters.SearchesRun;
                            if (reached) walks++;
                            return $"{reached} ({chosen.X},{chosen.Z},{chosen.Plane}) {path.Reached} " + Text(path.Tiles);
                        });
                        Assert.Equal((question, expected), (question, Answer(() =>
                        {
                            bool reached = ask(scene.Product, Rect(target), scene.Plane, Coord(from), size, radius, policy, scratch,
                                out TileCoord chosen, out TilePath path);
                            return $"{reached} ({chosen.X},{chosen.Z},{chosen.Plane}) {path.Reached} " + Text(path.Tiles);
                        })));
                        if (scratch is not null)
                            Assert.Equal((question, expanded, searches), (question, scratch.CellsExpanded, scratch.SearchesRun));
                    }
        Assert.True(walks > 0, "No case walks to an anchor.");
    }

    /// <summary>Starts around the target, at the two sides of the distance that is refused and at the ends of an int.</summary>
    private static IEnumerable<(Tile From, int Radius)> Starts(Footprint target, int size, byte policy, int plane)
    {
        int x = target.X, z = target.Z;
        yield return (new(unchecked(x - 3), unchecked(z - 4), plane), 8);
        yield return (new(unchecked(x + 5), unchecked(z + 2), plane), 8);
        yield return (new(x, z, plane), 8);
        yield return (new(unchecked(x - 8 - size), z, plane), 8);
        yield return (new(unchecked(x - 9 - size), z, plane), 8);
        yield return (new(unchecked(x - 1), unchecked(z - 1), plane + 1), 8);
        if (size == 1 + policy) yield return (new(unchecked(x + 9), unchecked(z - 11), plane), 64);
    }

    private static List<Tile> Around(Footprint target, int margin, int plane)
    {
        var tiles = new List<Tile>();
        for (int dz = -margin; dz < Math.Max(target.Height, 0) + margin; dz++)
            for (int dx = -margin; dx < Math.Max(target.Width, 0) + margin; dx++)
                tiles.Add(new(unchecked(target.X + dx), unchecked(target.Z + dz), plane));
        return tiles;
    }

    internal static string Answer(Func<string> ask)
    {
        try
        {
            return ask();
        }
        catch (ArgumentOutOfRangeException refused)
        {
            return "range:" + refused.ParamName;
        }
        catch (InvalidOperationException)
        {
            return "far edge";
        }
    }

    private static string Text(List<Tile> tiles, ref int found)
    {
        found += tiles.Count;
        return Text(tiles.ToArray());
    }

    private static string Text(Tile[] tiles) => string.Join(' ', tiles.Select(t => $"{t.X},{t.Z},{t.Plane}"));

    private static string Text(IReadOnlyList<TileCoord> tiles) => string.Join(' ', tiles.Select(t => $"{t.X},{t.Z},{t.Plane}"));

    private static TileRect Rect(Footprint target) => new(target.X, target.Z, target.Width, target.Height);

    private static TileCoord Coord(Tile tile) => new(tile.X, tile.Z, tile.Plane);
}
