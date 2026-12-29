using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.WorldData;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Netcode;
using Xunit;
using Footprint = KhaozEngine.Tests.WorldData.Tiles.Oracle.ReachOracle.Footprint;
using Scene = KhaozEngine.Tests.WorldData.TileReachScenes.Scene;
using Tile = KhaozEngine.Tests.WorldData.Tiles.Oracle.PathOracle.Tile;

namespace KhaozEngine.Tests.TileNetcode;

/// <summary>Compares TileReach and TileInteractionReach with the frozen reach rules, sizes 1 to 5 and all four policies.</summary>
public sealed class TileReachFrozenTests
{
    private const int Sizes = 5, Policies = 4;

    public static TheoryData<string> Scenes => [.. TileReachScenes.Names];

    [Theory]
    [MemberData(nameof(Scenes))]
    public void AnchorsAroundATargetKeepTheirOrder(string name)
    {
        Scene scene = TileReachScenes.Build(name);
        int compared = 0, found = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= Sizes; size++)
                for (byte policy = 0; policy < Policies; policy++)
                {
                    var question = (name, target.X, target.Z, size, policy);
                    string expected = Answer(() => Text(ReachOracle.Set(scene.Frozen, target, scene.Plane, size, policy), ref found));
                    var rect = Rect(target);
                    var rule = (TileInteractionReachPolicy)policy;
                    Assert.Equal((question, expected), (question, Answer(() =>
                        Text(TileInteractionReach.Set(scene.Product, rect, scene.Plane, size, rule)))));
                    if (policy != 0) continue;
                    Assert.Equal((question, expected), (question, Answer(() => Text(TileReach.Set(scene.Product, rect, scene.Plane, size)))));
                    if (size == 1)
                        Assert.Equal((question, expected), (question, Answer(() => Text(TileReach.Set(scene.Product, rect, scene.Plane)))));
                    compared++;
                }
        Assert.True(compared > 0 && found > 0, "The scene asks for no anchor.");
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void ATileIsInReachAsTheFrozenRuleSays(string name)
    {
        Scene scene = TileReachScenes.Build(name);
        int inside = 0, outside = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= Sizes; size++)
            {
                List<Tile> froms = Around(target, size + 1, scene.Plane);
                froms.Add(new(target.X, target.Z, scene.Plane + 1));
                for (byte policy = 0; policy < Policies; policy++)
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
                        var (rect, tile, rule) = (Rect(target), Coord(from), (TileInteractionReachPolicy)policy);
                        Assert.Equal((question, expected), (question, Answer(() =>
                            TileInteractionReach.Contains(scene.Product, rect, scene.Plane, tile, size, rule).ToString())));
                        if (policy != 0) continue;
                        Assert.Equal((question, expected), (question, Answer(() =>
                            TileReach.Contains(scene.Product, rect, scene.Plane, tile, size).ToString())));
                        if (size == 1)
                            Assert.Equal((question, expected), (question, Answer(() =>
                                TileReach.Contains(scene.Product, rect, scene.Plane, tile).ToString())));
                    }
            }
        Assert.True(inside > 0 && outside > 0, "The scene gives only one answer.");
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void TheNearestAnchorAndItsWalkStayTheSame(string name)
    {
        Scene scene = TileReachScenes.Build(name);
        var scratch = new TilePathfinderScratch();
        long expanded = 0;
        int searches = 0, walks = 0;
        foreach (var target in scene.Targets)
            for (int size = 1; size <= Sizes; size++)
                for (byte policy = 0; policy < Policies; policy++)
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
                        var (rect, tile, rule) = (Rect(target), Coord(from), (TileInteractionReachPolicy)policy);
                        Assert.Equal((question, expected), (question, Answer(() =>
                        {
                            bool reached = TileInteractionReach.TryNearest(scene.Product, rect, scene.Plane, tile, size, radius, rule,
                                out TileCoord chosen, out TilePath path, scratch);
                            return Walk(reached, chosen, path);
                        })));
                        Assert.Equal((question, expanded, searches), (question, scratch.CellsExpanded, scratch.SearchesRun));
                        if (policy != 0) continue;
                        Assert.Equal((question, expected), (question, Answer(() =>
                        {
                            bool reached = TileReach.TryNearest(scene.Product, rect, scene.Plane, tile, size, radius,
                                out TileCoord chosen, out TilePath path);
                            return Walk(reached, chosen, path);
                        })));
                    }
        Assert.True(walks > 0, "No case walks to an anchor.");
    }

    [Fact]
    public void ARefusedArgumentWinsOverTheTarget()
    {
        Scene scene = TileReachScenes.Build("open");
        TileRect far = new(900, 900, 1, 1);
        TileCoord elsewhere = new(0, 0, 3);
        foreach (var rule in new[] { TileInteractionReachPolicy.Default, TileInteractionReachPolicy.IncludeOverlap })
            foreach (var (size, radius, parameter) in new[] { (0, 8, "agentSize"), (1, 0, "maxRadius"), (1, 4097, "maxRadius") })
            {
                Assert.Equal($"range:{parameter}", Answer(() =>
                    TileInteractionReach.TryNearest(scene.Product, far, 0, elsewhere, size, radius, rule, out _, out _).ToString()));
                Assert.Equal($"range:{parameter}", Answer(() =>
                    TileReach.TryNearest(scene.Product, far, 0, elsewhere, size, radius, out _, out _).ToString()));
            }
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

    private static string Answer(Func<string> ask)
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

    private static string Walk(bool reached, TileCoord chosen, TilePath path) =>
        $"{reached} ({chosen.X},{chosen.Z},{chosen.Plane}) {path.Reached} " + Text(path.Tiles);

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
