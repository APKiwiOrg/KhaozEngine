using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
        foreach (string map in new[] { "cave", "river", "rooms", "shore", "stacked" })
        {
            foreach ((string form, string file) in new[] { ("document", "whole.json"), ("manifest", "tiled/map.json") })
            {
                byte[] bytes = File.ReadAllBytes(Fixture("maps/" + map + "/" + file));
                answers.Append(map).Append('\t').Append(form).Append('\t').Append(MapRootReference.Answer(bytes, form)).Append('\n');
            }
        }

        Compare("root-public.tsv", answers.ToString());
    }

    const int Documents = 18_000;
    const int Manifests = 5_000;
    const int DamagedDocuments = 182_000;
    const int DamagedManifests = 20_000;
    const int RowStep = 499;
    // Every so many cases the library's own loader and digests answer too.
    const int LibraryStep = 1009;

    sealed class Group
    {
        internal int Count;
        internal int Accepted;
        internal readonly HashSet<string> Answers = new(StringComparer.Ordinal);
        internal readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    [Fact]
    public void GeneratedRootsMatchNativeFixtures()
    {
        var grammar = MapRootGrammar.Load();
        var groups = new SortedDictionary<string, Group>(StringComparer.Ordinal);
        var rows = new StringBuilder();
        var skips = new StringBuilder();
        string? folder = Environment.GetEnvironmentVariable("KE_MAP_ROOT_PLACES");
        var places = string.IsNullOrEmpty(folder) ? null : new Dictionary<string, int>(StringComparer.Ordinal);
        string? tracePath = Environment.GetEnvironmentVariable("KE_MAP_ROOT_FULL_TRACE");
        using var trace = string.IsNullOrEmpty(tracePath) ? null : File.CreateText(tracePath);
        for (int index = 0; index < Documents + Manifests + DamagedDocuments + DamagedManifests; index++)
        {
            bool damaged = index >= Documents + Manifests;
            bool manifest = damaged ? index >= Documents + Manifests + DamagedDocuments : index >= Documents;
            string form = manifest ? "manifest" : "document";
            (byte[] bytes, string made) = grammar.Case((uint)index, form, damaged);
            string answer = MapRootReference.Answer(bytes, form, library: false, out bool wholeCheck, places);
            if (!wholeCheck && index % LibraryStep == 0)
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
        }

        var summary = new StringBuilder();
        foreach ((string name, Group group) in groups)
        {
            summary.Append(FormattableString.Invariant($"{name}\t{group.Count}\t{group.Accepted}\t{group.Answers.Count}\t"))
                .Append(Convert.ToHexStringLower(group.Hash.GetHashAndReset())).Append('\n');
            group.Hash.Dispose();
        }
        Compare("root-groups.tsv", summary.ToString());
        Compare("root-rows.tsv", rows.ToString());
        Compare("root-skips.tsv", skips.ToString());
        WritePlaces(folder, "generated-places.tsv", places);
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
