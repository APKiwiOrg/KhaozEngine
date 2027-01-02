using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    const int RetainedBytes = 5;

    [GeneratedRegex("[0-9a-f]{64}")]
    private static partial Regex Digests { get; }

    /// <summary>The window beside a broken record gives what it gives without that record, and the window over its patch holds it.</summary>
    [Fact]
    public void Scene_windows_over_damaged_names()
    {
        var trace = new StringBuilder();
        var beside = new Dictionary<DamagedName, string>();
        foreach (DamagedName damage in Enum.GetValues<DamagedName>())
        {
            var (document, assets) = MapScenesDamagedNames.Build(damage);
            using var stored = MapDocumentSource.FromDocument(document);
            MapSceneSource scene = MapScenesWindow.Open(stored, assets);
            string[] broken = MapScenesDamagedNames.Broken(damage);
            string[] Held(string place, MapSceneScope scope) => Window(trace, MapScenesDamagedNames.Map, damage + place, scene, scope).Scene!.SurfaceView
                .Witness.Records.Select(record => record.Id).Where(id => id == "rail" || broken.Contains(id)).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(["rail"], Held("Beside", MapScenesDamagedNames.Beside));
            Assert.Equal([.. broken, "rail"], Held("Over", MapScenesDamagedNames.Over));
            beside.Add(damage, Given(MapSceneTraceRow.Window(scene.Acquire(MapScenesDamagedNames.Beside), 0, full: true)));
        }
        foreach (var (damage, row) in beside.Where(row => MapScenesDamagedNames.Broken(row.Key).Length != 0))
            Assert.Equal(beside[damage == DamagedName.StairsOnALink ? DamagedName.None : DamagedName.NoWall], row);
        Compare("scene-windows-damaged-names.tsv", trace);
    }

    // The digests and the retained bytes are those of the whole patch, whose broken record the window does not give.
    static string Given(string row) => string.Join('\t', Digests.Replace(row.Replace("\\u0022", "\""), "").Split('\t').Where((_, at) => at != RetainedBytes));
}
