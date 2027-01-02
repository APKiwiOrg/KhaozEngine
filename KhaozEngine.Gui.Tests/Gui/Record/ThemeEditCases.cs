using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Gui.Styles;

namespace KhaozEngine.Tests.Gui;

/// <summary>A complete theme in which one value at a time is changed, with the answer of the reader.</summary>
internal static class ThemeEditCases
{
    private const string Whole = """
        {
          "format": 1,
          "colors": { "sea": "#1c7a92", "pale": "$sea" },
          "sizes": { "one": 1, "two": "$one", "compact": { "one": 2 } },
          "fonts": { "plain": { "file": "plain.ttf" } },
          "icons": { "font": "plain", "names": { "close": "0058" } },
          "pictures": {
            "a": { "file": "a.png", "density": 1, "parts": 9, "cut": [1, 1, 1, 1], "over": [0, 1, 0, 1], "middle": "repeat", "frames": { "count": 2, "columns": 1, "per.second": 4 } },
            "b": { "file": "b.png", "parts": 3, "cut": [1, 0, 1, 0] }
          },
          "texts": {
            "text": { "font": "plain", "size": 16, "line": 1.25, "color": "#ffffff" },
            "more": { "parent": "text", "spacing": 1, "thicken": 1, "outline": { "width": 1, "color": "$sea" }, "shadow": [{ "offset": [1, 2], "soft": 1, "color": "$sea" }], "figures": "equal", "wrap": true, "end": "dots" }
          },
          "styles": {
            "box": {},
            "probe": { "parent": "box", "text": "more", "radius": [1, 2, 3, 4], "pad": 2, "gap": 1, "min": [1, 2], "ink": "$sea", "change": 50, "pulse": { "low": 0.25, "high": 0.75, "time": 900 },
              "steps": { "come": 100, "from": [1, 2], "go": 50, "stay": 200, "flare": 20 },
              "rest": { "shadow": { "offset": [1, 2], "soft": 3, "spread": 4, "color": "$sea" }, "fill": { "from": "left", "stops": [[0, "$sea"], [1, "#00000080"]] }, "inner": "none",
                "picture": { "name": "a", "over": [1, 2, 3, 4], "move": [1, 2], "opacity": 0.5 }, "border": { "width": 1, "color": "$sea", "sides": ["left"], "outside": 1 }, "cover": { "name": "b", "at": "top" }, "light": "a" },
              "hover": { "move": [1, 2], "content": { "tint": "$sea", "grey": 0.5, "bright": 0.5, "opacity": 0.5 }, "fill": "none" } }
          }
        }
        """;

    private static IEnumerable<string> Ways(JsonNode? node, string way)
    {
        if (way.Length > 0) yield return way;
        if (node is JsonObject fields)
            foreach (var (key, value) in fields)
            foreach (string inner in Ways(value, way.Length == 0 ? key : way + "/" + key)) yield return inner;
        if (node is JsonArray items)
            for (int i = 0; i < items.Count; i++)
            foreach (string inner in Ways(items[i], way + "/" + i.ToString(CultureInfo.InvariantCulture))) yield return inner;
    }

    private static string Changed(string way, string? value)
    {
        JsonNode root = JsonNode.Parse(Whole)!;
        JsonNode at = root;
        string[] keys = way.Split('/');
        foreach (string key in keys[..^1]) at = at is JsonArray list ? list[int.Parse(key, CultureInfo.InvariantCulture)]! : at[key]!;
        JsonNode? next = value is null ? null : JsonNode.Parse(value);
        if (at is JsonArray items)
        {
            int index = int.Parse(keys[^1], CultureInfo.InvariantCulture);
            if (value is null) items.RemoveAt(index);
            else items[index] = next;
        }
        else if (value is null) at.AsObject().Remove(keys[^1]);
        else at[keys[^1]] = next;
        return root.ToJsonString();
    }

    private static string Answer(ThemeFixture fixture, string json)
    {
        try
        {
            ThemeDocument document = ThemeDocumentReader.Read(Encoding.UTF8.GetBytes(json), new ThemeFolder(ThemeFixture.Main, fixture.Folder()));
            ThemeReader.Build(document, ThemeFixture.Main, false);
            return "taken";
        }
        catch (ThemeRefusedException error)
        {
            object?[] values = [error.Reason, error.File, error.Part, error.Name, error.State, error.Field, error.Value, error.Limit, error.Minimum, error.Maximum, error.Found];
            return string.Join('|', values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture)));
        }
    }

    private static ThemeFixture Files()
    {
        var fixture = new ThemeFixture();
        fixture.WriteFile("plain.ttf", "font"u8);
        fixture.WritePicture("a.png", 6, 12);
        fixture.WritePicture("b.png", 6, 6);
        return fixture;
    }

    private static void Edits(StringBuilder output)
    {
        using var fixture = Files();
        output.Append("whole\t").Append(Answer(fixture, Whole)).Append('\n');
        foreach (string way in Ways(JsonNode.Parse(Whole), ""))
        foreach (string? value in (string?[])[null, "true", "99999", "-99999", "0.3", "\"x y\"", "\"$no\"", "[]", "{}"])
            output.Append(way).Append(' ').Append(value ?? "gone").Append('\t').Append(Answer(fixture, Changed(way, value))).Append('\n');
    }

    private static void Borders(StringBuilder output)
    {
        using var fixture = Files();
        void Try(string way, params string[] values)
        {
            foreach (string value in values) output.Append(way).Append(' ').Append(value).Append('\t').Append(Answer(fixture, Changed(way, value))).Append('\n');
        }
        Try("format", "0", "2", "-5", "1.0", "1e300", "1e400", "1.5");
        Try("icons/names/close", "\"058\"", "\"0058\"", "\"00058\"", "\"000058\"", "\"0000058\"", "\"d800\"", "\"10ffff\"", "\"110000\"", "\" 058\"", "\"+058\"", "\"00aF\"", "\"00g8\"");
        Try("colors/sea", "\"#1c7a9\"", "\"#1c7a92f\"", "\"#1c7a92ff\"", "\"#1C7A92\"", "\"11c7a92\"", "\"#1c7a9g\"", "\"#1c7a92fff\"", "\"#+c7a92\"", "\"$pale\"");
        Try("pictures/a/parts", "1", "2", "3", "0", "10", "1.5");
        Try("pictures/a/middle", "\"stretch\"", "\"Repeat\"");
        Try("pictures/a/cut", "[1,1,1]", "[1,1,1,1,1]", "[3,1,3,1]", "[2.5,1,2.5,1]", "[2.6,1,2.5,1]", "[1,3,1,3]", "[1,2.5,1,2.5]", "[1,2.6,1,2.5]", "[3.1,1,3,1]", "[1,3,1,3.1]", "[1,0,1,0]");
        Try("pictures/a/over", "[1.5,0,0,0]", "[0,1.5,0,0]", "[0,0,1.5,0]", "[0,0,0,1.5]");
        Try("pictures/b/cut", "[2,0,0,2]", "[0,2,0,1]", "[2,0,1,0]");
        Try("pictures/a/frames/count", "1", "3", "1024", "1025", "1.5");
        Try("pictures/a/frames/columns", "2", "3", "4");
        Try("pictures/b", "{\"file\":\"b.png\",\"density\":1,\"over\":[3,0,3,0]}", "{\"file\":\"b.png\",\"density\":1,\"over\":[3,0,2.9,0]}", "{\"file\":\"b.png\",\"density\":1,\"over\":[0,3,0,3]}", "{\"file\":\"b.png\",\"density\":1,\"over\":[0,3,0,2.9]}",
            "{\"file\":\"b.png\",\"density\":1,\"over\":[2,1,1,2],\"middle\":\"repeat\"}", "{\"file\":\"b.png\",\"density\":8,\"over\":[0.3,0,0,0]}", "{\"file\":\"B.png\"}");
        Try("styles/probe/pulse", "{\"low\":0.5,\"high\":0.5,\"time\":800}", "{\"low\":0.6,\"high\":0.5,\"time\":800}", "{\"low\":0,\"high\":1,\"time\":799}", "\"none\"", "{\"high\":1,\"time\":900}", "{\"low\":1,\"time\":900}", "{\"low\":0,\"high\":1}");
        Try("styles/probe/rest/fill", "{\"from\":\"left\",\"stops\":[[0,\"$sea\"]]}", "{\"from\":\"left\",\"stops\":[[0.5,\"$sea\"],[0.4,\"$sea\"]]}", "{\"from\":\"left\",\"stops\":[[0.5,\"$sea\"],[0.5,\"$sea\"]]}",
            "{\"from\":\"top\",\"stops\":[[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"],[0,\"$sea\"]]}");
        Try("styles/probe/rest/shadow", "[{\"color\":\"$sea\"},{\"color\":\"$sea\"}]", "[{\"color\":\"$sea\"},{\"color\":\"$sea\"},{\"color\":\"$sea\"}]", "[]");
        Try("styles/probe/rest/light", "[\"a\",\"a\",\"a\",\"a\"]", "[\"a\",\"a\",\"a\",\"a\",\"a\"]", "{\"name\":\"a\",\"at\":\"left\",\"over\":[1,0,0,0]}", "{\"name\":\"b\",\"at\":\"left\"}", "{\"name\":\"b\",\"at\":\"top\",\"over\":[0,1,0,0]}", "{\"name\":\"b\",\"at\":\"top\",\"over\":[1,0,0,0]}", "{\"name\":\"a\",\"at\":\"centre\",\"over\":[0,0,0,1]}");
        Try("styles/probe/move", "[1,2]", "[1.5,2]", "[1,2.5]");
        string many = string.Join(',', Enumerable.Range(0, 9).Select(i => $$"""" "f{{i}}": {{{(i == 0 ? "\"wrong\":1" : "\"file\":\"plain.ttf\"")}}} """"));
        Try("fonts", "{" + many + "}");
        Try("pictures", "{" + string.Join(',', Enumerable.Range(0, 501).Select(i => $"\"p{i}\":1")) + "}");
        Try("styles", "{" + string.Join(',', Enumerable.Range(0, 999).Select(i => $"\"s{i}\":1")) + "}", "{" + string.Join(',', Enumerable.Range(0, 998).Select(i => $"\"s{i}\":1")) + "}");
    }

    private static void Pixels(StringBuilder output)
    {
        using var fixture = Files();
        foreach (var (name, sides) in new[] { ("a", new[] { (4096, 4096), (4096, 4096), (4096, 4096), (4096, 3337) }), ("b", [(4096, 4096), (4096, 4096), (4096, 4096), (4096, 3338)]), ("c", [(3337, 4096), (4096, 4096), (4096, 4096), (4096, 4096)]),
            ("d", [(3338, 4096), (4096, 4096), (4096, 4096), (4096, 4096)]), ("e", [(4097, 5)]), ("f", [(5, 4097)]), ("g", [(4096, 1)]), ("h", [(1, 4096)]) })
        {
            var pictures = new JsonObject();
            for (int i = 0; i < sides.Length; i++)
            {
                string file = FormattableString.Invariant($"{name}{i}.png");
                fixture.WritePicture(file, sides[i].Item1, sides[i].Item2);
                pictures["p" + i.ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["file"] = file };
            }
            JsonObject json = ThemeFixture.SmallNode();
            json["pictures"] = pictures;
            output.Append("pixels=").Append(name).Append('\t').Append(Answer(fixture, json.ToJsonString())).Append('\n');
        }
        foreach (int length in (int[])[33, 32, 5000])
        {
            byte[] bytes = new byte[length];
            ThemeFixture.PngStart(6, 12).AsSpan(0, Math.Min(33, length)).CopyTo(bytes);
            fixture.WriteFile("a.png", bytes);
            output.Append(CultureInfo.InvariantCulture, $"length={length}\t").Append(Answer(fixture, Whole)).Append('\n');
        }
    }

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
        [("one value changed at a time", Edits), ("values at their borders", Borders), ("sides and lengths of picture files", Pixels)];
}
