using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.Tests.WorldData.MapScenes;

/// <summary>The public map "river" whose space stands in spaces of patches far away. Every map here can be saved.</summary>
internal static class MapScenesWays
{
    internal const string Map = "river";
    internal static MapSceneScope Shore { get; } = MapScenesWindow.Create(-2, -2, 2, 2);

    const string Outside = """{"type":"space","id":"outside","kind":1,"parent":null,""";
    const string Frame = """{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"}""";

    /// <summary>Stairs of one far patch that all stand on the same lines, one line in each of the patches behind it.</summary>
    internal static string SharedGround(int stairs, int patches) => Text(
        [[Space("beyond", "null", string.Join(',', Enumerable.Range(0, stairs).Select(n => Named($"stairs-{n}", 0)))), .. Enumerable.Range(0, stairs).Select(n => Stairs(n, patches))],
            .. Enumerable.Range(1, patches).Select(patch => new[] { Line(patch) })], "beyond");

    /// <summary>Spaces inside each other, each row in a patch of its own.</summary>
    internal static string Nested(params int[] patches) => Text(Rows("deep", patches, "null", 0), "deep-0-0");

    /// <summary>Two ways to one patch, and one patch behind it: over <paramref name="patches"/> patches with one space each, and over one patch with more names.</summary>
    internal static string TwoWays(int patches, int names)
    {
        string end = Named("end", patches + 1);
        return Text([.. Rows("long", [.. Enumerable.Repeat(1, patches)], end, 0), [.. Rows("short", [names], end, patches).Single()],
            [Space("end", Named("behind", patches + 2))], [Space("behind", "null")]], "long-0-0",
            "," + Space("bank", Named($"short-{patches}-0", patches)));
    }

    static IEnumerable<string[]> Rows(string name, int[] patches, string end, int first) => patches.Select((count, patch) => Enumerable.Range(0, count).Select(n =>
        Space($"{name}-{first + patch}-{n}", n + 1 < count ? Named($"{name}-{first + patch}-{n + 1}", first + patch)
            : patch + 1 < patches.Length ? Named($"{name}-{first + patch + 1}-0", first + patch + 1) : end)).ToArray());

    static string Text(IEnumerable<string[]> patches, string parent, string near = "")
    {
        string map = File.ReadAllText(Path.Combine(MapScenesStorage.Fixtures, Map, MapScenesStorage.Monolithic));
        int at = map.IndexOf(Outside, StringComparison.Ordinal), end = map.IndexOf('}', at) + 1;
        if (at < 0) throw new InvalidOperationException("The space is not in this map.");
        map = map[..at] + map[at..end].Replace("\"parent\":null", "\"parent\":" + Named(parent, 0)) + near + map[end..];
        map = map.Replace("\"surfaces\": [", "\"surfaces\": [{\"id\":\"away\",\"frame\":" + Frame + ",\"role\":\"SupportFloor\",\"presencePolicy\":\"Native\",\"semanticSha256\":\"" + new string('0', 64) + "\"},")
            .Replace("\"surfacePatches\": [", "\"surfacePatches\": [" + string.Concat(patches.Select((records, patch) => "{\"key\":" + Patch(patch) +
                ",\"cellMinX\":0,\"cellMinZ\":0,\"width\":1,\"depth\":1,\"heights\":\"ZAAAAGQAAABkAAAAZAAAAA==\",\"cells\":\"AQAAAAAAAAA=\",\"presence\":\"AQAAAAAAAAA=\",\"cornerDependencies\":[],\"edgeSubdivisions\":[],\"records\":[" +
                string.Join(',', records) + "]},")));
        return JsonNode.Parse(MapDocumentFile.SaveText(MapDocumentFile.LoadText(map)))!.ToJsonString();
    }

    static string Patch(int patch) => $$"""{"surfaceId":"away","slotX":"{{20 + patch}}","slotZ":"0"}""";
    static string Named(string id, int patch) => $$"""{"id":"{{id}}","anchor":{{Patch(patch)}}}""";
    static string Space(string id, string parent, string links = "") => $$"""{"type":"space","id":"{{id}}","kind":1,"parent":{{parent}},"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[{{links}}]}""";
    static string Stairs(int n, int patches) => $$"""{"type":"link","id":"stairs-{{n}}","upperSpace":{{Named("beyond", 0)}},"lowerSpace":{{Named("beyond", 0)}},"openings":[],"portals":[],"geometryOwners":[{{string.Join(',', Enumerable.Range(1, patches).Select(patch => Named($"line-{patch}", patch)))}}]}""";
    static string Line(int patch) => $$"""{"type":"chain","id":"line-{{patch}}","kind":1,"sourcePatch":null,"vertices":[{{Corner(patch, 0)}},{{Corner(patch, 1)}}]}""";
    static string Corner(int patch, int x) => $$$"""{"vertex":{"surfaceId":"away","address":{"x":"{{{(20 + patch) * 64 + x}}}","z":"0","d":1}},"heightUnits":100}""";
}
