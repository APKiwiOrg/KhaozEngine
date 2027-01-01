using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Movement.GroundCorpus;
using Xunit;

namespace KhaozEngine.Tests.Movement;

[Collection("AllocSensitive")]
public sealed class GroundStandTests
{
    public static TheoryData<string> Maps => new(CorpusFixtures.Names);

    [Theory]
    [MemberData(nameof(Maps))]
    public void EveryPlaceInTheSquareIsListedByRowColumnAndHeight(string name)
    {
        GroundNavigation map = CorpusFixtures.Create(name).Map;
        using var pieces = new PathWorldLoader(map).LoadAll();
        NavGrid grid = map.Graph.Space.Layers[0];
        var feet = new List<Vector3> { new(9f, 9f, 9f) };
        int listed = 0, stacked = 0;
        for (int z = -1; z <= grid.Height; z++)
            for (int x = -1; x <= grid.Width; x++)
                foreach (float cells in new[] { 0f, 0.5f, 2.25f })
                {
                    Vector2 middle = grid.CellCenter(x, z);
                    var centre = new Vector3(middle.X + 0.2f * grid.CellSize, 1f, middle.Y - 0.3f * grid.CellSize);
                    List<Vector3> expected = Expected(map, centre, cells * grid.CellSize);
                    foreach (GroundNavigation asked in new[] { map, pieces.Navigation })
                    {
                        Assert.Equal(GroundMapCoverage.Whole, asked.FindStands(centre, cells * grid.CellSize, feet));
                        Assert.Equal(expected, feet);
                    }
                    listed += feet.Count;
                    stacked += feet.GroupBy(at => (at.X, at.Z)).Count(column => column.Count() > 1);
                }
        map.FindStands(Vector3.One, float.MaxValue, feet);
        Assert.Equal(Expected(map, Vector3.One, float.MaxValue), feet);
        Assert.True(listed > 0);
        if (name is "two-layers" or "three-layers") Assert.True(stacked > 0);
    }

    [Fact]
    public void ASquareOverAMissingBlockListsTheLoadedGroundAndSaysSo()
    {
        GroundNavigation map = CorpusFixtures.Create("two-layers").Map;
        NavGrid grid = map.Graph.Space.Layers[0];
        using var pieces = new PathWorldLoader(map);
        NavBlockPlace gone = pieces.Blocks[1];
        pieces.Load([.. pieces.Blocks.Where(block => block != gone)]);
        var feet = new List<Vector3>();
        var coverages = new HashSet<GroundMapCoverage>();
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
                foreach (float cells in new[] { 0f, 1.25f, 3f })
                {
                    Vector2 middle = grid.CellCenter(x, z);
                    var centre = new Vector3(middle.X, 1f, middle.Y);
                    List<Vector3> all = Expected(map, centre, cells * grid.CellSize);
                    List<Vector3> there = [.. all.Where(at => pieces.BlockAt(at) != gone)];
                    GroundMapCoverage coverage = pieces.Navigation.FindStands(centre, cells * grid.CellSize, feet);
                    Assert.Equal(there, feet);
                    // Each column of this map has a stand, so a place is lost exactly where the square reaches the block.
                    Assert.Equal(there.Count == all.Count ? GroundMapCoverage.Whole : GroundMapCoverage.Partial, coverage);
                    coverages.Add(coverage);
                }

        Assert.Equal(2, coverages.Count);
    }

    [Fact]
    public void AViewLeavesOutThePlacesThatItsAreasClose()
    {
        GroundNavigation map = CorpusFixtures.Create("marked").Map;
        GroundNavigation view = map.ExcludingAreas(CorpusFixtures.Area);
        var all = new List<Vector3>();
        var open = new List<Vector3>();
        map.FindStands(Vector3.Zero, 100f, all);
        view.FindStands(Vector3.Zero, 100f, open);

        Assert.Equal(all.Where(at => view.AllowsSegment(at, at)), open);
        Assert.True(open.Count < all.Count);
    }

    [Fact]
    public void AnImpossibleSquareIsRefused()
    {
        GroundNavigation map = CorpusFixtures.Create("flat").Map;
        var feet = new List<Vector3>();
        Assert.Throws<ArgumentNullException>("feet", () => map.FindStands(default, 1f, null!));
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, -0.1f })
            Assert.Throws<ArgumentOutOfRangeException>("halfExtent", () => map.FindStands(default, bad, feet));
        Assert.Throws<ArgumentOutOfRangeException>("centre", () => map.FindStands(new(float.NaN, 0f, 0f), 1f, feet));
    }

    [Fact]
    public void ASecondEqualQuestionAllocatesNothing()
    {
        GroundNavigation map = CorpusFixtures.Create("three-layers").Map;
        var feet = new List<Vector3>();
        map.FindStands(new(4f, 0f, 4f), 6f, feet);
        long before = GC.GetAllocatedBytesForCurrentThread();
        map.FindStands(new(4f, 0f, 4f), 6f, feet);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.NotEmpty(feet);
    }

    private static List<Vector3> Expected(GroundNavigation map, Vector3 centre, float halfExtent)
    {
        var found = new List<(int X, int Z, Vector3 Feet)>();
        for (int layer = 0; layer < map.Graph.Space.Layers.Count; layer++)
        {
            NavGrid grid = map.Graph.Space.Layers[layer];
            (int X, int Z) own = grid.CellOf(centre.X, centre.Z);
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (grid.ClearanceAt(x, z) == 0 || !map.Graph.IsNodePassable(layer, x, z)) continue;
                    Vector2 at = grid.CellCenter(x, z);
                    if ((x, z) != own && (Math.Abs((double)at.X - centre.X) > halfExtent ||
                        Math.Abs((double)at.Y - centre.Z) > halfExtent)) continue;
                    found.Add((x, z, new(at.X, grid.RestingHeightAt(x, z) ?? grid.SurfaceHeightAt(x, z)!.Value, at.Y)));
                }
        }
        return found.OrderBy(cell => cell.Z).ThenBy(cell => cell.X).ThenBy(cell => cell.Feet.Y).Select(cell => cell.Feet).ToList();
    }
}
