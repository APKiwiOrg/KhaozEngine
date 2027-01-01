using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KhaozEngine.Gui.Styles;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class CanvasWidgetRecordTests
{
    private static readonly (string Widget, string Part, Action<CanvasRecordScene> Draw)[] Widgets =
    [
        ("Button", "", CanvasWidgetCases.Button),
        ("ChatBox", "", CanvasWidgetCases.ChatBox),
        ("ContextMenu", "", CanvasWidgetCases.ContextMenu),
        ("DraggableBottomSheet", "", CanvasWidgetCases.Sheet),
        ("Dropdown", "", CanvasWidgetCases.Dropdown),
        ("GuiDragContext", "", CanvasWidgetCases.Drag),
        ("GuiSurface", "", CanvasWidgetCases.GuiSurface),
        ("Label", "", CanvasWidgetCases.Label),
        ("ListRow", "", CanvasWidgetCases.ListRow),
        ("NumberField", "", CanvasWidgetCases.NumberField),
        ("Panel", "", CanvasWidgetCases.Panel),
        ("PanelFrame", "", CanvasWidgetCases.PanelFrame),
        ("PopupPanel", "", CanvasWidgetCases.PopupPanel),
        ("ProgressBar", "", CanvasWidgetCases.ProgressBar),
        ("RadialMenu", "", CanvasWidgetCases.RadialMenu),
        ("Ribbon", "", CanvasWidgetCases.Ribbon),
        ("ScrollablePanel", "", CanvasWidgetCases.ScrollablePanel),
        ("Slider", "", CanvasWidgetCases.Slider),
        ("SlotGrid", "", CanvasWidgetCases.SlotGrid),
        ("TabBar", "", CanvasWidgetCases.TabBar),
        ("TextArea", "", CanvasWidgetCases.TextArea),
        ("TextInput", "", CanvasWidgetCases.TextInput),
        ("ThemeDraw", "Box", CanvasWidgetCases.ThemeDrawBox),
        ("ThemeDraw", "Icon", CanvasWidgetCases.ThemeDrawIcon),
        ("ThemeDraw", "Key", CanvasWidgetCases.ThemeDrawKey),
        ("ThemeDraw", "Label", CanvasWidgetCases.ThemeDrawLabel),
        ("ThemeDraw", "Picture", CanvasWidgetCases.ThemeDrawPicture),
        ("ThemeDraw", "Text", CanvasWidgetCases.ThemeDrawText),
        ("ToastView", "", CanvasWidgetCases.ToastView),
        ("Toggle", "", CanvasWidgetCases.Toggle),
        ("Tooltip", "", CanvasWidgetCases.Tooltip),
        ("WindowStack", "", CanvasWidgetCases.WindowStack),
    ];

    private static readonly (string Name, WidgetState State, bool Focus, int Turn)[] States =
    [
        ("rest", WidgetState.Rest, false, 0),
        ("hover", WidgetState.Hover, false, 0),
        ("pressed", WidgetState.Pressed, false, 0),
        ("selected", WidgetState.Selected, false, 0),
        ("selected-hover", WidgetState.SelectedHover, false, 0),
        ("disabled", WidgetState.Disabled, false, 0),
        ("focus", WidgetState.Selected, true, 0),
        ("forward", WidgetState.Hover, false, 1),
        ("reverse", WidgetState.Rest, false, -1),
    ];

    private static IEnumerable<CanvasCase> Cases()
    {
        for (int state = 0; state < States.Length; state++)
        for (int content = 0; content < 6; content++)
        {
            var (name, visual, focus, turn) = States[state];
            int pair = state + content;
            var baseline = new CanvasCase($"{name}/{content}", pair % 4, visual, content, focus, turn,
                Steady: pair % 3 == 1, Reduce: pair % 3 == 2, Motion: state % 2 != 0,
                Time: content % 2 == 0 ? 240 : 480);
            yield return baseline;
            if ((state + 3 * content) % 4 == 0)
            {
                ThemePass pass = (state + content / 2) % 2 == 0 ? ThemePass.Points : ThemePass.Design;
                yield return baseline with { Name = $"{baseline.Name}/{pass}", Screen = (state / 2 + content) % 4, Pass = pass };
            }
        }
    }

    private static readonly Lazy<SortedDictionary<string, string>> Records = new(() => Draw(reverse: false));

    public static IEnumerable<object[]> WidgetNames() =>
        Widgets.Select(entry => entry.Widget).Distinct(StringComparer.Ordinal).Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(WidgetNames))]
    public void Themed_widgets_match_their_render_submission(string widget)
    {
        string? difference = RecordGolden.Check(widget, Records.Value[widget]);
        Assert.True(difference is null, difference);
    }

    [Fact]
    public void Submissions_are_independent_of_case_order_and_the_previous_recording()
    {
        var failures = Records.Value.Select(pair => RecordGolden.Difference(pair.Key, pair.Value, DrawReverse.Value[pair.Key]))
            .OfType<string>().ToArray();
        Assert.True(failures.Length == 0, string.Join("\n", failures));
    }

    private static readonly Lazy<SortedDictionary<string, string>> DrawReverse = new(() => Draw(reverse: true));

    [Fact]
    public void The_record_theme_exercises_the_reader_field_vocabulary()
    {
        using var source = CanvasRecordFixture.Open("theme.json");
        var theme = JsonNode.Parse(source)!.AsObject();
        HashSet<string> fields = ["format", "extends", "colors", "sizes", "compact", "fonts", "icons", "pictures", "texts", "styles"];
        var parserFiles = new[] { "StyleReader.cs", "ThemeDocumentReader.cs", "ThemeMotion.cs", "ThemePulse.cs" };
        foreach (var state in Enum.GetValues<StyleState>()) fields.Add(StyleStates.Name(state));
        foreach (string file in parserFiles)
        {
            string rules = File.ReadAllText(Path.Combine(CanvasRecordSources.Gui, "Styles", file));
            foreach (Match match in Regex.Matches(rules, "case \"([^\"]+)\""))
                fields.Add(match.Groups[1].Value);
        }
        using var fixture = new CanvasRecordFixture();
        foreach (var (parent, name) in VocabularyPlaces(theme).ToArray())
        {
            if (!fields.Contains(name)) continue;
            JsonNode? value = parent[name];
            parent[name] = null;
            try
            {
                fixture.Theme.WriteTheme(theme);
                _ = ThemeReader.Read(fixture.Theme.Library, ThemeFixture.Main);
            }
            catch (ThemeRefusedException error) when (error.Reason == ThemeRefusal.ValueKind)
            {
                fields.Remove(name);
            }
            finally { parent[name] = value; }
        }
        Assert.Empty(fields.Order(StringComparer.Ordinal));
    }

    private static IEnumerable<(JsonObject Parent, string Name)> VocabularyPlaces(JsonNode? node)
    {
        if (node is JsonObject values)
        {
            foreach (var (name, value) in values)
            {
                yield return (values, name);
                foreach (var place in VocabularyPlaces(value)) yield return place;
            }
        }
        else if (node is JsonArray list)
            foreach (JsonNode? entry in list)
            foreach (var place in VocabularyPlaces(entry))
                yield return place;
    }

    [Fact]
    public void The_widget_roster_tracks_every_themed_entry_point()
    {
        var expected = Widgets.Select(widget => widget.Widget).ToHashSet(StringComparer.Ordinal);
        expected.Add(nameof(KhaozEngine.Gui.TabStrip));
        var actual = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(CanvasRecordSources.Gui, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(CanvasRecordSources.Gui, path).Split(Path.DirectorySeparatorChar);
            if (relative.Any(segment => segment is "Styles" or "bin" or "obj")) continue;
            string source = File.ReadAllText(path);
            if (!path.EndsWith(".Theme.cs", StringComparison.Ordinal) && !source.Contains("WidgetPaint", StringComparison.Ordinal)) continue;
            var types = Regex.Matches(source, @"\bpublic\s+(?:(?:sealed|static|partial|abstract)\s+)*class\s+(\w+)");
            for (int i = 0; i < types.Count; i++)
            {
                int start = types[i].Index;
                int end = i + 1 < types.Count ? types[i + 1].Index : source.Length;
                if (path.EndsWith(".Theme.cs", StringComparison.Ordinal) ||
                    source.AsSpan(start, end - start).Contains("WidgetPaint", StringComparison.Ordinal))
                    actual.Add(types[i].Groups[1].Value);
            }
        }
        actual.Add(nameof(ThemeDraw));
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
        string[] methods = typeof(ThemeDraw).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Box", "Box", "Icon", "Key", "Label", "Picture", "Picture", "Text" }, methods);
    }

    private static SortedDictionary<string, string> Draw(bool reverse)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { return DrawCases(reverse); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static SortedDictionary<string, string> DrawCases(bool reverse)
    {
        using var fixture = new CanvasRecordFixture();
        var results = new Dictionary<string, SortedDictionary<string, string>>();
        foreach (int screen in Enumerable.Range(0, 4))
        {
            using var scene = new CanvasRecordScene(fixture, screen);
            IEnumerable<CanvasCase> cases = Cases().Where(variant => variant.Screen == screen);
            if (reverse) cases = cases.Reverse();
            foreach (var variant in cases)
            foreach (var widget in reverse ? Widgets.Reverse() : Widgets)
            {
                var output = new StringBuilder();
                string name = widget.Part.Length == 0 ? variant.Name : widget.Part + "/" + variant.Name;
                scene.Record(variant with { Name = name }, output, widget.Draw);
                if (!results.TryGetValue(widget.Widget, out var lines))
                    results.Add(widget.Widget, lines = new(StringComparer.Ordinal));
                lines.Add($"{variant.Screen}/{name}", output.ToString());
            }
        }
        var snapshots = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (widget, records) in results)
        {
            string output = string.Concat(records.Values);
            if (!output.Contains("\nkind=", StringComparison.Ordinal))
                throw new InvalidOperationException($"{widget} never submitted a native row.");
            snapshots.Add(widget, "canvas-record-v1\n" + output);
        }
        return snapshots;
    }
}
