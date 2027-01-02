using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.Tests.WorldData.MapScenes;

public enum DamagedName { None, NoWall, WallOfItself, WallsOfEachOther, StairsOnALink, WallOnARoom }

/// <summary>The public map "ledge" with records in its far patch that no editor writes, beside a whole wall over the shore. A window over the shore reads that patch for the space around the shore alone.</summary>
internal static class MapScenesDamagedNames
{
    internal const string Map = "ledge";
    const string Far = """{"surfaceId":"far","slotX":"20","slotZ":"0"}""";
    const string Whole = """{"type":"strip","id":"far-wall","lowerChain":{"id":"far-low","anchor":{"surfaceId":"floor","slotX":"0","slotZ":"0"}},"upperChain":{"id":"far-high","anchor":{"surfaceId":"far-vault","slotX":"20","slotZ":"0"}},"facing":2,"materialId":1}""";

    internal static MapSceneScope Beside { get; } = MapScenesWindow.Create(-2, -2, 4, 4);
    internal static MapSceneScope Over { get; } = MapScenesWindow.Create(1281, -4, 1284, -1);

    static string Records(DamagedName damage) => damage switch
    {
        DamagedName.None => Whole,
        DamagedName.NoWall => "",
        DamagedName.WallOfItself => Wall("far-wall", "far-wall"),
        DamagedName.WallsOfEachOther => Wall("far-wall", "far-wall-2") + "," + Wall("far-wall-2", "far-wall"),
        DamagedName.StairsOnALink => Stairs("far-stairs", "far-steps") + "," + Stairs("far-steps", "far-edge") + "," + Whole,
        DamagedName.WallOnARoom => Wall("far-wall", "world"),
        _ => throw new ArgumentOutOfRangeException(nameof(damage), damage, null),
    };

    internal static string[] Broken(DamagedName damage) => damage switch
    {
        DamagedName.WallOfItself or DamagedName.WallOnARoom => ["far-wall"],
        DamagedName.WallsOfEachOther => ["far-wall", "far-wall-2"],
        DamagedName.StairsOnALink => ["far-stairs", "far-steps"],
        _ => [],
    };

    static string Text(string text, DamagedName damage)
    {
        int at = text.IndexOf(Whole, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("The wall is not in this text.");
        string[] records = [Records(damage), Wall("rail", "rail-low", "rail-high"), Line("rail-high", 350), Line("rail-low", 100)];
        return text[..at] + string.Join(',', records.Where(row => row.Length != 0)) + text[(at + Whole.Length)..];
    }

    internal static (MapDocument Document, MapAssetClosure Assets) Build(DamagedName damage)
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, Map);
        MapDocument document = MapDocumentFile.LoadText(Text(File.ReadAllText(Path.Combine(folder, MapScenesStorage.Monolithic)), damage));
        return (document, MapScenesStorage.ReadAssets(folder, document));
    }

    static string Named(string id) => $$"""{"id":"{{id}}","anchor":{{Far}}}""";
    static string Wall(string id, string line) => Wall(id, line, line);
    static string Wall(string id, string lower, string upper) => $$"""{"type":"strip","id":"{{id}}","lowerChain":{{Named(lower)}},"upperChain":{{Named(upper)}},"facing":2,"materialId":1}""";
    static string Line(string id, int height) => $$"""{"type":"chain","id":"{{id}}","kind":1,"sourcePatch":null,"vertices":[{{Corner(1, height)}},{{Corner(3, height)}}]}""";
    static string Corner(int x, int height) => $$$"""{"vertex":{"surfaceId":"floor","address":{"x":"{{{x}}}","z":"0","d":1}},"heightUnits":{{{height}}}}""";
    static string Stairs(string id, string carrier) => $$"""{"type":"link","id":"{{id}}","upperSpace":{{Named("world")}},"lowerSpace":{{Named("world")}},"openings":[],"portals":[],"geometryOwners":[{{Named(carrier)}}]}""";
}
