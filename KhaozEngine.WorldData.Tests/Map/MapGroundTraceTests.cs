using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapGroundTraceTests
{
    private static readonly string FixtureFolder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void DirectedGroundCasesKeepShapesAnswersAndRefusals()
    {
        var words = new MapGroundWords();
        var rows = new List<string> { "case\tsurface\trequest\tqueries\twire\tresult" };
        foreach (MapGroundDirectedCase row in MapGroundDirected.Cases())
            rows.Add(Line(row, words));
        foreach (MapGroundTheme theme in Enum.GetValues<MapGroundTheme>())
        {
            if (theme is MapGroundTheme.Sizes or MapGroundTheme.Large) continue;
            for (int i = 0, kept = 0; kept < 32; i++)
            {
                var input = MapGroundCase.Make(theme, i);
                if (input.Width * input.Depth > 12 || input.Edges.Count > 6) continue;
                kept++;
                rows.Add(Line(new(string.Create(CultureInfo.InvariantCulture, $"{theme}-{i}"), input, []), words));
            }
        }
        rows.Add("shared-vertex\t-\t-\t-\t-\t" + MapGroundDirected.SharedVertex());
        CompareOrUpdate("ground-cases.tsv", rows);
    }

    private static string Line(MapGroundDirectedCase row, MapGroundWords words) => string.Join('\t', row.Name,
        MapGroundDirected.Surface(row.Input), MapGroundDirected.Request(row.Input), MapGroundDirected.Text(row.Queries),
        System.Text.Encoding.UTF8.GetString(row.Input.Wire()), MapGroundDirected.Result(row, words));

    [Fact]
    public void SeededGroundGroupsMatchManagedResults()
    {
        var words = new MapGroundWords();
        var rows = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        int shapes = 0;
        foreach (var (theme, count) in new[]
        {
            (MapGroundTheme.Mixed, 6000), (MapGroundTheme.Legacy, 3000), (MapGroundTheme.Divided, 4000),
            (MapGroundTheme.Sizes, 4096), (MapGroundTheme.Large, 8), (MapGroundTheme.Far, 1500),
            (MapGroundTheme.Heights, 1000), (MapGroundTheme.Masks, 1000), (MapGroundTheme.Refusals, 600),
        })
        {
            var group = new MapGroundGroup();
            long faces = 0;
            for (int i = 0; i < count; i++)
            {
                MapGroundShape shape = MapGroundTraceRow.Compile(MapGroundCase.Make(theme, i));
                words.Clear();
                if (shape.Refusal is { } refusal) words.Add(MapGroundTraceRow.Refused(refusal));
                else faces += MapGroundTraceRow.Write(shape, words);
                group.Add(words.Digest(), shape.Refusal?.Reason);
            }
            shapes += group.Count;
            rows.Add(group.Row("shapes-" + theme, faces));
        }

        long points = 0;
        foreach (var (theme, count, each) in new[]
        {
            (MapGroundTheme.Mixed, 2600, 90), (MapGroundTheme.Legacy, 1200, 80), (MapGroundTheme.Divided, 1800, 80),
            (MapGroundTheme.Far, 900, 70), (MapGroundTheme.Heights, 700, 70),
        })
        {
            var group = new MapGroundGroup();
            long asked = 0;
            for (int i = 0; i < count; i++)
            {
                MapGroundShape shape = MapGroundTraceRow.Compile(MapGroundCase.Make(theme, i));
                if (shape.Compiled is null) continue;
                words.Clear();
                asked += new MapGroundPointTrace(shape).Run(each, 0x706f696e74UL + (ulong)theme, i, words, group);
                group.Add(words.Digest());
            }
            points += asked;
            rows.Add(group.Row("points-" + theme, asked));
        }

        rows.Add(MapGroundFrameTrace.Frames(20000, words));
        rows.Add(MapGroundFrameTrace.Legacy(20000, words));
        rows.Add(MapGroundFrameTrace.Tables(20000, words));
        Assert.True(shapes >= 20000, "too few patches");
        Assert.True(points >= 500000, "too few points");
        CompareOrUpdate("ground-groups.tsv", rows);
    }

    private static void CompareOrUpdate(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_GROUND_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
            return;
        }

        Assert.Equal(File.ReadAllLines(Path.Combine(FixtureFolder, name)), rows);
    }
}
