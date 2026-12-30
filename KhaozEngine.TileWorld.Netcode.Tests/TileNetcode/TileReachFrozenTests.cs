using KhaozEngine.Tests.WorldData;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Netcode;
using Xunit;

namespace KhaozEngine.Tests.TileNetcode;

/// <summary>Compares TileReach and TileInteractionReach with the frozen reach rules, sizes 1 to 5 and all four policies.</summary>
public sealed class TileReachFrozenTests
{
    public static TheoryData<string> Scenes => [.. TileReachScenes.Names];

    [Theory]
    [MemberData(nameof(Scenes))]
    public void AnchorsAroundATargetKeepTheirOrder(string name)
    {
        TileReachComparison.AnchorsKeepTheirOrder(name, (map, target, plane, size, policy) =>
            TileInteractionReach.Set(map, target, plane, size, (TileInteractionReachPolicy)policy));
        TileReachComparison.AnchorsKeepTheirOrder(name, (map, target, plane, size, _) =>
            TileReach.Set(map, target, plane, size), policies: 1);
        TileReachComparison.AnchorsKeepTheirOrder(name, (map, target, plane, _, _) =>
            TileReach.Set(map, target, plane), sizes: 1, policies: 1);
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void ATileIsInReachAsTheFrozenRuleSays(string name)
    {
        TileReachComparison.TilesAreInReach(name, (map, target, plane, from, size, policy) =>
            TileInteractionReach.Contains(map, target, plane, from, size, (TileInteractionReachPolicy)policy));
        TileReachComparison.TilesAreInReach(name, (map, target, plane, from, size, _) =>
            TileReach.Contains(map, target, plane, from, size), policies: 1);
        TileReachComparison.TilesAreInReach(name, (map, target, plane, from, _, _) =>
            TileReach.Contains(map, target, plane, from), sizes: 1, policies: 1);
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void TheNearestAnchorAndItsWalkStayTheSame(string name)
    {
        TileReachComparison.TheNearestAnchorAndItsWalkAgree(name,
            (TileCollisionMap map, TileRect target, int plane, TileCoord from, int size, int radius, byte policy,
                    TilePathfinderScratch? scratch, out TileCoord chosen, out TilePath path) =>
                TileInteractionReach.TryNearest(map, target, plane, from, size, radius, (TileInteractionReachPolicy)policy,
                    out chosen, out path, scratch), new TilePathfinderScratch());
        TileReachComparison.TheNearestAnchorAndItsWalkAgree(name,
            (TileCollisionMap map, TileRect target, int plane, TileCoord from, int size, int radius, byte _,
                    TilePathfinderScratch? _, out TileCoord chosen, out TilePath path) =>
                TileReach.TryNearest(map, target, plane, from, size, radius, out chosen, out path), scratch: null, policies: 1);
    }

    [Fact]
    public void ARefusedArgumentWinsOverTheTarget()
    {
        var scene = TileReachScenes.Build("open");
        TileRect far = new(900, 900, 1, 1);
        TileCoord elsewhere = new(0, 0, 3);
        foreach (var rule in new[] { TileInteractionReachPolicy.Default, TileInteractionReachPolicy.IncludeOverlap })
            foreach (var (size, radius, parameter) in new[] { (0, 8, "agentSize"), (1, 0, "maxRadius"), (1, 4097, "maxRadius") })
            {
                Assert.Equal($"range:{parameter}", TileReachComparison.Answer(() =>
                    TileInteractionReach.TryNearest(scene.Product, far, 0, elsewhere, size, radius, rule, out _, out _).ToString()));
                Assert.Equal($"range:{parameter}", TileReachComparison.Answer(() =>
                    TileReach.TryNearest(scene.Product, far, 0, elsewhere, size, radius, out _, out _).ToString()));
            }
    }
}
