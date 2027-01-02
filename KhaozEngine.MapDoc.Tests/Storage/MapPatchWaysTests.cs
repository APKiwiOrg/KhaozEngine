using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

public sealed class MapPatchWaysTests
{
    [Fact]
    public void The_shortest_way_to_each_patch_takes_each_way_once()
    {
        const int patches = 1000;
        static MapPatchKey Patch(int slot) => new("ground", slot, 0);
        var ways = new MapPatchWays();
        ways.Reach(Patch(0), 0);
        for (int at = 1; at < patches; at++) ways.Lead(Patch(at - 1), Patch(at), 1);
        ways.Lead(Patch(0), Patch(patches), 1);
        for (int at = 2; at <= patches; at++) ways.Lead(Patch(at), Patch(at - 1), 0);
        Assert.Equal(patches / 2, ways[Patch(patches / 2)]);
        Assert.Equal(2 * patches - 1, ways.Shorten());
        for (int at = 1; at <= patches; at++) Assert.Equal(1, ways[Patch(at)]);
    }
}
