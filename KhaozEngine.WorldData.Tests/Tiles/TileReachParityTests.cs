using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Compares the C++ reach rules with the frozen ones on every platform that runs the native tests.</summary>
public sealed class TileReachParityTests
{
    public static TheoryData<string> Scenes => [.. TileReachScenes.Names];

    [NativeTheory]
    [MemberData(nameof(Scenes))]
    public void AnchorsMatchTheFrozenOrder(string name) => TileReachComparison.AnchorsKeepTheirOrder(name, TileLiveReach.Anchors);

    [NativeTheory]
    [MemberData(nameof(Scenes))]
    public void ReachOfATileMatchesTheFrozenRule(string name) => TileReachComparison.TilesAreInReach(name, TileLiveReach.Contains);

    [NativeTheory]
    [MemberData(nameof(Scenes))]
    public void TheNearestAnchorMatchesTheFrozenWalk(string name) =>
        TileReachComparison.TheNearestAnchorAndItsWalkAgree(name, TileLiveReach.TryNearest, new TilePathfinderScratch());

    [NativeFact]
    public void AVeryWideTargetKeepsTheAnchorsOfALargerBody()
    {
        const int width = 1 << 20;
        var scene = TileReachScenes.Build("open");
        var expected = ReachOracle.Set(scene.Frozen, new(10, 10, width, 1), 0, 2, 0);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.ConvertAll(tile => new TileCoord(tile.X, tile.Z, tile.Plane)),
            TileLiveReach.Anchors(scene.Product, new(10, 10, width, 1), 0, 2, 0));
    }
}
