using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    const int PreparedBytes = 15;

    /// <summary>What a window counts for stairs on shared ground grows with the stairs and the ground alone.</summary>
    [Fact]
    public void Scene_windows_over_ways_to_far_patches()
    {
        var trace = new StringBuilder();
        MapSceneStatus At(string label, string json) => Beside(trace, MapScenesWays.Map, json, [(label, MapScenesWays.Shore)]).Single();
        Assert.Equal(MapSceneStatus.CompleteForScope, At("two-stairs", MapScenesWays.SharedGround(stairs: 2, patches: 16)));
        Assert.Equal(MapSceneStatus.CompleteForScope, At("ten-stairs", MapScenesWays.SharedGround(stairs: 10, patches: 16)));
        long[] counted = trace.ToString().Split('\n').Where(row => row.StartsWith("W\t", System.StringComparison.Ordinal)).Select(row => long.Parse(row.Split('\t')[PreparedBytes], CultureInfo.InvariantCulture)).ToArray();
        Assert.InRange(counted[1], counted[0], 5 * counted[0]);
        Compare("scene-windows-ways.tsv", trace);
    }
}
