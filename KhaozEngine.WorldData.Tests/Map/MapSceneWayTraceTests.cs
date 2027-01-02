using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    const int PeakBytes = 15;

    /// <summary>Stairs that wait for the same ground wait once for each patch, so what the window counts grows with the stairs and the ground alone, and its limit counts the patches on the shortest way, not the names.</summary>
    [Fact]
    public void Scene_windows_over_ways_to_far_patches()
    {
        var trace = new StringBuilder();
        MapSceneStatus At(string label, string json) => Beside(trace, MapScenesWays.Map, json, [(label, MapScenesWays.Shore)]).Single();
        Assert.Equal(MapSceneStatus.CompleteForScope, At("two-stairs", MapScenesWays.SharedGround(stairs: 2, patches: 24)));
        Assert.Equal(MapSceneStatus.CompleteForScope, At("ten-stairs", MapScenesWays.SharedGround(stairs: 10, patches: 24)));
        Assert.Equal(MapSceneStatus.CompleteForScope, At("twenty-spaces-in-one-patch", MapScenesWays.Nested(20, 2)));
        Assert.Equal(MapSceneStatus.CompleteForScope, At("eight-patches", MapScenesWays.Nested([.. Enumerable.Repeat(3, 8)])));
        Assert.Equal(MapSceneStatus.CapacityExceeded, At("nine-patches", MapScenesWays.Nested([.. Enumerable.Repeat(1, 9)])));
        Assert.Equal(MapSceneStatus.CompleteForScope, At("short-way-of-many-names", MapScenesWays.TwoWays(patches: 7, names: 12)));
        long[] counted = trace.ToString().Split('\n').Where(row => row.StartsWith("W\t", System.StringComparison.Ordinal)).Select(row => long.Parse(row.Split('\t')[PeakBytes], CultureInfo.InvariantCulture)).ToArray();
        Assert.InRange(counted[1], counted[0], 5 * counted[0]);
        Compare("scene-windows-ways.tsv", trace);
    }
}
