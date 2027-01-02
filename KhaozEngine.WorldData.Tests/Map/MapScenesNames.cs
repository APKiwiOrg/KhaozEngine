using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal enum NameCase { Itself = 1, EachOther, Chain, Missing }

/// <summary>A place of a map that names something, as a made thing that names the next one of its kind. In <see cref="Made"/> and <see cref="Next"/> {n} is the number of a thing and {home} its patch.</summary>
internal sealed record NamePlace(string Name, string Made, string Next, string End, string Nobody, params string[] Edits)
{
    internal string Cases { get; init; } = "1234";
    internal string Home { get; init; } = MapScenesNames.Far;
    internal int Length { get; init; } = 10_000;
    /// <summary>How many of the made things one patch takes, all of those that are no records.</summary>
    internal int EachPatch => Next.Contains("{home}") ? 600_000 / (Made.Length + 2 * Next.Length + 1) : int.MaxValue / 2;
    internal string Row => string.Join('\t', ["P", Name, Cases, $"{Length}", $"{EachPatch}", Home, Made, Next, End, Nobody, .. Edits]);
}

/// <summary>The public map "ledge" without its plants, with things that name themselves, each other, the next one of a long chain, or nothing.</summary>
internal static class MapScenesNames
{
    internal const string Map = "ledge", Far = """{"surfaceId":"far","slotX":"20","slotZ":"0"}""";
    // Native code refuses a longer row of links with MaxIncidenceWork, because each link asks all that follow.
    const int LinkRow = 2_500;
    const string Shore = """{"surfaceId":"floor","slotX":"0","slotZ":"0"}""", Record = """{"id":"at-{n}","anchor":{home}}""", Name = "\"at-{n}\"";
    const string Frame = """{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"}""";
    const string World = """{"type":"space","id":"world","kind":1,"parent":null,"aliasOf":null""", Room = """{"type":"space","id":"shore-room",""";
    const string Hole = """{"type":"opening","id":"hole","patch":{"surfaceId":"far","slotX":"20","slotZ":"0"},"slotCells":[1]},""";
    const string Lights = "\"lights\": []", Groups = "\"roofGroups\": []", Links = "\"roofLinks\": [", Bodies = "\"covers\": [", Placements = "\"placements\": [", Patches = "\"surfacePatches\": [";

    internal static MapSceneScope Beside { get; } = MapScenesWindow.Create(-2, -2, 4, 4);
    internal static MapSceneScope Over { get; } = MapScenesWindow.Create(1281, -4, 1284, -1);
    internal static MapSceneScope Whole { get; } = MapScenesWindow.Create(-260, -260, 1300, 260);

    internal static IReadOnlyList<NamePlace> Places { get; } =
    [
        InFar("wall-line", """{"type":"strip","id":"at-{n}","lowerChain":{next},"upperChain":{next},"facing":2,"materialId":1}""", In("far-edge")),
        InFar("link-carrier", Link(carriers: "{next}"), In("far-edge")) with { Length = LinkRow },
        new("link-shared", Link(carriers: "{next}") + "," + Link(carriers: "{next}").Replace("at-{n}", "on-{n}"), Record + "," + Record.Replace("at-", "on-"), In("far-edge"), In("nobody"), Before, Made + "," + Before) { Cases = "13", Length = 40 },
        InFar("link-opening", Link(openings: "{next}"), In("hole"), Hole) with { Length = LinkRow },
        InFar("link-portal", Link(portals: "{next}"), In("far-edge")) with { Length = LinkRow },
        InFar("link-room", Link(room: "{next}", carriers: In("far-edge")), In("world")),
        InFar("room-parent", Space(parent: "{next}"), "null") with { Edits = [World, World.Replace("\"parent\":null", "\"parent\":" + In("at-0")), Before, Made + "," + Before] },
        InFar("room-alias", Space(alias: "{next}"), "null") with { Edits = [World, World.Replace("\"aliasOf\":null", "\"aliasOf\":" + In("at-0")), Before, Made + "," + Before] },
        InFar("room-wall", Space(walls: """{"record":{next},"side":0}"""), In("far-wall")),
        InFar("room-portal", Space(portals: """{"record":{next},"side":0}"""), In("far-wall")),
        InFar("room-link", Space(links: "{next}"), In("far-wall")),
        InFar("portal-room", Portal("{next}", In("far-edge")), In("world")),
        InFar("portal-band", Portal(In("world"), "{next}"), In("far-edge")),
        InFar("cells-room", Cells("{next}"), In("world")),
        InFar("cells-opening", Cells(In("world"), lower: """{"kind":2,"surfaceId":null,"opening":{next}}"""), In("hole"), Hole),
        new("ring", Space(kind: 2, parent: "{next}") + ",{\"type\":\"prism\",\"id\":\"at-{n}-ring\",\"payloadVersion\":1,\"space\":" + Record + ",\"parent\":{next},\"instanceId\":\"\",\"storeyId\":\"lower-storey\",\"footprint\":{\"frame\":" +
            Frame + ",\"rects\":[{\"minX\":\"0\",\"minZ\":\"0\",\"maxX\":\"1\",\"maxZ\":\"1\"}],\"rings\":[]},\"lowerY\":0,\"upperY\":3}", Record, In("outside", Shore), In("nobody", Shore), Room, Made + "," + Room) { Home = Shore },
        new("paint", "{\"id\":\"at-{n}\",\"frame\":" + Frame + ",\"role\":\"PaintOverride\",\"presencePolicy\":\"Native\",\"paintTargetSurfaceId\":{next},\"semanticSha256\":\"" + new string('0', 64) + "\"}",
            Name, "\"floor\"", "\"nobody\"", "\"surfaces\": [", "\"surfaces\": [" + Made + ",", "\"id\": \"upper\",", "\"id\": \"upper\", \"paintTargetSurfaceId\":\"at-0\","),
        new("corner-owner", """{"key":{"surfaceId":"steps","slotX":"{n}","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"ZAAAAGQAAABkAAAAZAAAAA==","cells":"AQAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[{"cornerX":1,"cornerZ":0,"owner":{"patch":{next},"address":{"x":"1","z":"0","d":1}}}],"edgeSubdivisions":[],"records":[]}""",
            """{"surfaceId":"steps","slotX":"{n}","slotZ":"0"}""", Shore, """{"surfaceId":"steps","slotX":"999","slotZ":"0"}""", Patches, Patches + Made + ",", "\"surfaces\": [",
            "\"surfaces\": [{\"id\":\"steps\",\"frame\":" + Frame + ",\"role\":\"SupportFloor\",\"presencePolicy\":\"Native\",\"semanticSha256\":\"" + new string('0', 64) + "\"},") { Length = 200 },
        Lone("line-patch", """{"type":"chain","id":"at-{n}","kind":0,"sourcePatch":{next},"vertices":[{"vertex":{"surfaceId":"far","address":{"x":"1281","z":"0","d":1}},"heightUnits":null},{"vertex":{"surfaceId":"far","address":{"x":"1283","z":"0","d":1}},"heightUnits":null}]}""", Elsewhere),
        Lone("opening-patch", """{"type":"opening","id":"at-{n}","patch":{next},"slotCells":[1]}""", Elsewhere),
        Lone("cells-patch", """{"type":"footprint","id":"at-{n}","space":{"id":"world","anchor":{home}},"lattice":{next},"slotCells":[1],"lower":{"kind":0,"surfaceId":"far","opening":null},"upper":{"kind":3,"surfaceId":null,"opening":null}}""", Elsewhere),
        Lone("cells-floor", Cells(In("world"), lower: """{"kind":0,"surfaceId":{next},"opening":null}"""), "\"nobody\""),
        new("floor-room", "", "", "", In("nobody"), "\"id\": \"upper\",", "\"id\": \"upper\", \"indoorSpan\":{\"id\":\"span\",\"parentSpace\":{next},\"lowerOffsetUnits\":0,\"upperOffsetUnits\":300,\"domainTags\":[]},") { Cases = "4" },
        new("light-on-light", Light("Light"), Name, "\"at-0\"", "\"nobody\"", Lights, "\"lights\": [" + Made + "]"),
        new("light-owner", Light("Placement"), Name, "", "\"nobody\"", Lights, "\"lights\": [" + Made + "]") { Cases = "4" },
        new("group-in-group", """{"id":"at-{n}","rooms":[{"scope":"World","kind":"RoofGroup","id":{next}}]}""", Name, "\"at-0\"", "\"nobody\"", Groups, "\"roofGroups\": [" + Made + "]"),
        new("group-room", """{"id":"at-{n}","rooms":[{"scope":"World","kind":"Record","id":{next}}]}""", Name, "", "\"nobody\"", Groups, "\"roofGroups\": [" + Made + "]") { Cases = "4" },
        new("roof-group", RoofLink("RoofLink"), Name, "\"at-0\"", "\"nobody\"", Links, Links + Made + ","),
        new("roof-room", RoofLink("RoofGroup"), Name, "", "\"nobody\"", Links, Links + Made + ",") { Cases = "4" },
        new("seat-floor", Seat("""{"kind":"Surface","surfaceId":{next}}"""), Name, "", "\"nobody\"", Placements, Placements + Made + ",", Highest, "\"numericIdHighWaterMark\": \"3\"") { Cases = "4" },
        new("seat-room", Seat("""{"kind":"Space","spaceId":{next},"referenceY":1,"searchBelow":1,"searchAbove":1}"""), Name, "", "\"nobody\"", Placements, Placements + Made + ",", Highest, "\"numericIdHighWaterMark\": \"3\"") { Cases = "4" },
        new("water-room", "", "", "", In("nobody"), Bodies, Bodies + "{next},") { Cases = "4" },
    ];

    const string Made = "<made>", Before = """{"type":"strip","id":"far-wall",""", Elsewhere = """{"surfaceId":"far","slotX":"99","slotZ":"0"}""", Highest = "\"numericIdHighWaterMark\": \"2\"";
    const string OpenTop = """{"kind":3,"surfaceId":null,"opening":null}""";

    /// <summary>The text of the map with the made things of one case.</summary>
    internal static string Text(string map, NamePlace place, NameCase of)
    {
        string text = map[..map.LastIndexOf(',', map.IndexOf("\"foliage\": {", StringComparison.Ordinal))] + "}";
        int count = of switch { NameCase.EachOther => 2, NameCase.Chain => place.Length, _ => 1 };
        int each = place.EachPatch, patches = (count + each - 1) / each;
        string Home(int n) => n < each ? place.Home : $$"""{"surfaceId":"shelf","slotX":"{{20 + n / each}}","slotZ":"0"}""";
        string Named(string with, int n) => with.Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("{home}", Home(n));
        string Next(int n) => of == NameCase.Missing ? place.Nobody : of != NameCase.Chain ? Named(place.Next, (n + 1) % count) : n + 1 < count ? Named(place.Next, n + 1) : place.End;
        string Rows(int patch) => string.Join(',', Enumerable.Range(patch * each, Math.Min(each, count - patch * each)).Select(n => Named(place.Made.Replace("{next}", Next(n)), n)));
        for (int i = 0; i < place.Edits.Length; i += 2)
        {
            string find = place.Edits[i];
            int at = text.IndexOf(find, StringComparison.Ordinal);
            if (at < 0 || text.IndexOf(find, at + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"{place.Name} does not find its one {find}.");
            text = text[..at] + place.Edits[i + 1].Replace(Made, Rows(0)).Replace("{next}", Next(0)) + text[(at + find.Length)..];
        }
        if (patches == 1) return text;
        var shelves = new StringBuilder(Patches);
        for (int patch = 1; patch < patches; patch++)
            shelves.Append($$"""{"key":{{Home(patch * each)}},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"ZAAAAGQAAABkAAAAZAAAAA==","cells":"AQAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[""").Append(Rows(patch)).Append("]},");
        return text.Replace(Patches, shelves.ToString()).Replace("\"surfaces\": [", $$"""
            "surfaces": [{"id":"shelf","frame":{{Frame}},"role":"SupportFloor","presencePolicy":"Native","semanticSha256":"{{new string('0', 64)}}"},
            """);
    }

    internal static string MapText() => File.ReadAllText(Path.Combine(MapScenesStorage.Fixtures, Map, MapScenesStorage.Monolithic));

    static string In(string id, string home = Far) => $$"""{"id":"{{id}}","anchor":{{home}}}""";
    static NamePlace InFar(string name, string made, string end, string first = "") => new(name, made, Record, end, In("nobody"), Before, first + Made + "," + Before);
    static NamePlace Lone(string name, string made, string nobody) => new(name, made, "", "", nobody, Before, Made + "," + Before) { Cases = "4" };
    static string Link(string? room = null, string openings = "", string portals = "", string carriers = "") =>
        $$"""{"type":"link","id":"at-{n}","upperSpace":{{room ?? In("world")}},"lowerSpace":{{room ?? In("world")}},"openings":[{{openings}}],"portals":[{{portals}}],"geometryOwners":[{{carriers}}]}""";
    static string Space(int kind = 1, string parent = "null", string alias = "null", string walls = "", string portals = "", string links = "") =>
        $$"""{"type":"space","id":"at-{n}","kind":{{kind}},"parent":{{parent}},"aliasOf":{{alias}},"domainTags":[],"walls":[{{walls}}],"portals":[{{portals}}],"links":[{{links}}]}""";
    static string Portal(string room, string band) =>
        $$"""{"type":"portal","id":"at-{n}","fromSpace":{{room}},"toSpace":{{room}},"interval":[{{Corner(1281)}},{{Corner(1283)}}],"bandBottom":{{band}},"bandTop":null}""";
    static string Corner(int x) => """{"surfaceId":"far","address":{"x":"X","z":"0","d":1}}""".Replace("X", x.ToString(System.Globalization.CultureInfo.InvariantCulture));
    static string Cells(string room, string lower = """{"kind":0,"surfaceId":"far","opening":null}""") =>
        $$"""{"type":"footprint","id":"at-{n}","space":{{room}},"lattice":{{Far}},"slotCells":[1],"lower":{{lower}},"upper":{{OpenTop}}}""";
    static string Light(string kind) =>
        """{"payloadVersion":1,"id":"at-{n}","owner":{"scope":"World","kind":"K","id":{next}},"position":{"x":1,"y":2,"z":-1},"colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":2,"castShadows":false}""".Replace("\"K\"", $"\"{kind}\"");
    static string RoofLink(string kind) =>
        """{"id":"at-{n}","roof":{"scope":"World","kind":"Placement","id":"roof"},"rooms":[{"scope":"World","kind":"Record","id":"shore-room"}],"groups":[{"scope":"World","kind":"K","id":{next}}],"aboveY":3.5}""".Replace("\"K\"", $"\"{kind}\"");
    static string Seat(string binding) => $$"""{"id":"at-{n}","kind":"tree","x":1,"z":-1,"yaw":0,"scale":1,"tags":[],"supportBinding":{{binding}},"numericId":"3","assetId":"tree"}""";
}
