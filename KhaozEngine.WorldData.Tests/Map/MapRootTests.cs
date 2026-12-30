using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;
using Xunit;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapRootTests
{
    [Fact]
    public void RootAnswersMatchNativeFixture()
    {
        var answers = new StringBuilder();
        string? folder = Environment.GetEnvironmentVariable("KE_MAP_ROOT_PLACES");
        var places = string.IsNullOrEmpty(folder) ? null : new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(Fixture("root-cases.tsv")).Skip(1))
        {
            string[] fields = line.Split('\t', 3);
            answers.Append(fields[0]).Append('\t')
                .Append(MapRootReference.Answer(Expand(fields[2]), fields[1], places)).Append('\n');
        }

        Compare("root-answers.tsv", answers.ToString());
        WritePlaces(folder, "directed-places.tsv", places);
    }

    [Fact]
    public void PublicMapAnswersMatchNativeFixture()
    {
        var answers = new StringBuilder();
        foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked", "yard" })
        {
            foreach ((string form, string file) in new[] { ("document", "whole.json"), ("manifest", "tiled/map.json") })
            {
                byte[] bytes = File.ReadAllBytes(Fixture("maps/" + map + "/" + file));
                answers.Append(map).Append('\t').Append(form).Append('\t').Append(MapRootReference.Answer(bytes, form)).Append('\n');
            }
        }

        Compare("root-public.tsv", answers.ToString());
    }

    [Fact]
    public void OpenMapNamesMatchNativeFixture()
    {
        var names = new StringBuilder();
        foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked", "yard" })
        {
            var whole = MapDocumentSurfaceSource.Capture(MapDocumentFile.Load(Fixture("maps/" + map + "/whole.json")));
            var tiled = MapStoredSurfaceSource.Open(Fixture("maps/" + map + "/tiled"));
            names.Append(map).Append("\tdocument\t").Append(whole.SnapshotId).Append('\t').Append(whole.RootSha256).Append('\n');
            names.Append(map).Append("\tmanifest\t").Append(tiled.SnapshotId).Append('\t').Append(tiled.RootSha256).Append('\n');
        }

        Compare("open-maps.tsv", names.ToString());
    }

    const int Documents = 18_000;
    const int Manifests = 5_000;
    const int DamagedDocuments = 182_000;
    const int DamagedManifests = 20_000;
    const int RowStep = 499;
    const int AcceptedStep = 12;
    const int PathlessStep = 50;

    // Faults that C#'s answer alone does not tell apart: other places that refuse, and ones the native reader once confused.
    static readonly HashSet<int> Kept =
    [
        23412, 23737, 23878, 24284, 24372, 24470, 24603, 24812, 24953, 25339, 25653, 26286, 26889,
        27284, 28270, 28304, 29263, 29382, 29396, 29545, 30801, 30966, 31428, 33047, 33100, 33819,
        33837, 34030, 34230, 34237, 34273, 35070, 37012, 37642, 38232, 38693, 41635, 41852, 42879,
        43206, 43806, 44185, 46018, 48221, 48252, 48627, 49737, 50081, 50889, 51721, 51776, 52556,
        52637, 53359, 53980, 55181, 55421, 55951, 56820, 56853, 57502, 57846, 59828, 61182, 61263,
        63273, 64286, 65921, 67340, 68839, 71672, 72800, 74009, 74806, 76878, 77713, 78156, 78677,
        79648, 81284, 86634, 87529, 88214, 88500, 89093, 89423, 90573, 91295, 91918, 95568, 96939,
        101131, 104225, 105693, 105818, 107349, 110151, 110580, 111308, 112218, 113047, 113184, 113924,
        114244, 115573, 118348, 122791, 124068, 128835, 129543, 130889, 134614, 136664, 137237, 139569,
        140982, 147411, 147578, 148450, 148941, 150943, 151996, 153707, 154042, 154094, 157270, 163732,
        165784, 171976, 174123, 189288, 200059, 205051, 205056, 205090, 205494, 206046, 206132, 206386,
        206541, 210019, 210571, 214142, 215122, 215334, 216550, 216562, 219173, 219568, 219784, 221053,
        221136, 221385, 222101, 222196, 224313, 224326, 224835,
    ];

    sealed class Group
    {
        internal int Count;
        internal int Accepted;
        internal readonly HashSet<string> Answers = new(StringComparer.Ordinal);
        internal readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    sealed record Generated(string Groups, string Rows, string Skips, string Seeds);

    [Fact]
    public void GeneratedRootsMatchNativeFixtures()
    {
        var seeds = File.ReadLines(Fixture("root-seeds.tsv")).Select(line => int.Parse(line, CultureInfo.InvariantCulture));
        Generated run = Generate(seeds, libraryStep: 331);
        Assert.Empty(run.Skips);
        Compare("root-seed-groups.tsv", run.Groups);
        Compare("root-rows.tsv", run.Rows);
    }

    /// <summary>The full run behind root-seeds.tsv.</summary>
    [Fact]
    [Trait("Category", "Diagnostic")]
    public void EveryGeneratedRootMatchesNativeFixtures()
    {
        Generated run = Generate(Enumerable.Range(0, Documents + Manifests + DamagedDocuments + DamagedManifests), libraryStep: 1009);
        Compare("root-groups.tsv", run.Groups);
        Compare("root-skips.tsv", run.Skips);
        Compare("root-seeds.tsv", run.Seeds);
    }

    // Every so many cases the library's own loader and digests answer too.
    static Generated Generate(IEnumerable<int> indexes, int libraryStep)
    {
        var grammar = MapRootGrammar.Load();
        var groups = new SortedDictionary<string, Group>(StringComparer.Ordinal);
        var rows = new StringBuilder();
        var skips = new StringBuilder();
        var seeds = new StringBuilder();
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        string? folder = Environment.GetEnvironmentVariable("KE_MAP_ROOT_PLACES");
        var places = string.IsNullOrEmpty(folder) ? null : new Dictionary<string, int>(StringComparer.Ordinal);
        string? tracePath = Environment.GetEnvironmentVariable("KE_MAP_ROOT_FULL_TRACE");
        using var trace = string.IsNullOrEmpty(tracePath) ? null : File.CreateText(tracePath);
        int cases = 0, accepted = 0, pathless = 0;
        foreach (int index in indexes)
        {
            bool damaged = index >= Documents + Manifests;
            bool manifest = damaged ? index >= Documents + Manifests + DamagedDocuments : index >= Documents;
            string form = manifest ? "manifest" : "document";
            (byte[] bytes, string made) = grammar.Case((uint)index, form, damaged);
            string answer = MapRootReference.Answer(bytes, form, library: false, out bool wholeCheck, places);
            if (!wholeCheck && cases++ % libraryStep == 0)
                Assert.Equal(MapRootReference.Answer(bytes, form), answer);
            if (wholeCheck)
            {
                skips.Append(index).Append('\n');
                continue;
            }
            string name = form + "/" + made;
            if (!groups.TryGetValue(name, out Group? group)) groups.Add(name, group = new Group());
            group.Count++;
            if (answer[0] == 'D') group.Accepted++;
            if (group.Answers.Count < 1000) group.Answers.Add(answer);
            string row = FormattableString.Invariant($"{index}\t{answer}\n");
            group.Hash.AppendData(Encoding.UTF8.GetBytes(row));
            trace?.Write(row);
            if (index % RowStep == 0)
                rows.Append(index).Append('\t').Append(name).Append('\t').Append(answer).Append('\n');
            // One root for each group, reason and field path, the kept ones, and a spread of the rest.
            bool wanted = index % RowStep == 0 || Kept.Contains(index);
            if (answer[0] == 'D') wanted |= accepted++ % AcceptedStep == 0;
            else
            {
                string kind = Kind(answer);
                wanted |= kinds.Add(name + kind);
                if (!kind.Contains("field_path", StringComparison.Ordinal)) wanted |= pathless++ % PathlessStep == 0;
            }
            if (wanted) seeds.Append(index).Append('\n');
        }

        var summary = new StringBuilder();
        foreach ((string name, Group group) in groups)
        {
            summary.Append(FormattableString.Invariant($"{name}\t{group.Count}\t{group.Accepted}\t{group.Answers.Count}\t"))
                .Append(Convert.ToHexStringLower(group.Hash.GetHashAndReset())).Append('\n');
            group.Hash.Dispose();
        }
        WritePlaces(folder, "generated-places.tsv", places);
        return new(summary.ToString(), rows.ToString(), skips.ToString(), seeds.ToString());
    }

    static string Kind(string refusal)
    {
        string[] fields = refusal.Split('|');
        return fields[1] + fields.FirstOrDefault(field => field.StartsWith("field_path=", StringComparison.Ordinal));
    }

    static void WritePlaces(string? folder, string name, Dictionary<string, int>? places)
    {
        if (folder is null || places is null) return;
        var rows = places.OrderByDescending(place => place.Value).ThenBy(place => place.Key, StringComparer.Ordinal)
            .Select(place => FormattableString.Invariant($"{place.Value}\t{place.Key}"));
        File.WriteAllLines(Path.Combine(folder, name), rows);
    }

    static void Compare(string name, string text)
    {
        string? output = Environment.GetEnvironmentVariable("KE_MAP_ROOT_OUTPUT");
        if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, name), text);
        else Assert.Equal(File.ReadAllText(Fixture(name)).ReplaceLineEndings("\n"), text);
    }

    // The same placeholders as the native driver.
    static byte[] Expand(string text)
    {
        if (text == "@EMPTY@") return [];
        text = text.Replace("@HEAD@", "\"formatVersion\":9,\"id\":\"m\",\"bounds\":{\"minX\":0,\"minZ\":0,\"maxX\":64,\"maxZ\":64},\"terrain\":{}", StringComparison.Ordinal)
            .Replace("@H@", new string('a', 64), StringComparison.Ordinal)
            .Replace("@NL@", "\n", StringComparison.Ordinal)
            .Replace("@LONG@", new string('x', 1_100_000), StringComparison.Ordinal)
            .Replace("@ANGLES@", new string('<', 180_000), StringComparison.Ordinal);
        if (text.StartsWith("@UTF16@", StringComparison.Ordinal))
            return [0xff, 0xfe, .. Encoding.Unicode.GetBytes(text[7..])];
        byte[][] pieces = text.Split("@BADUTF8@").Select(Encoding.UTF8.GetBytes).ToArray();
        byte[] bytes = pieces.Skip(1).Aggregate(pieces[0], (all, next) => [.. all, 0xc0, 0xaf, .. next]);
        return text.StartsWith("@BOM@", StringComparison.Ordinal) ? [0xef, 0xbb, 0xbf, .. bytes.AsSpan(5)] : bytes;
    }
}
