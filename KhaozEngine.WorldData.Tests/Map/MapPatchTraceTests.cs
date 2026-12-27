using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPatchTraceTests
{
    private static readonly string FixtureFolder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
    private static readonly uint Seed = 0x352eb791;

    [Fact]
    public void DirectedPatchResultsRetainRefusalIdentifiersAndFindingOrder()
    {
        var rows = new List<string> { "case\tresult" };
        foreach (var (name, wire) in MapPatchTraceInputs.Directed(FixtureFolder))
            rows.Add(name + "\t" + MapPatchTraceRow.Evaluate(MapPatchTraceInputs.Bytes(wire), true));
        CompareOrUpdate("patch-cases.tsv", rows);
    }

    [Fact]
    public void SeededPatchGroupsMatchManagedResults()
    {
        var templates = MapPatchTraceInputs.Directed(FixtureFolder).Where(row => row.Name.StartsWith("record-", StringComparison.Ordinal)
            && row.Name is "record-seam" or "record-chain" or "record-strip" or "record-portal" or "record-opening"
                or "record-link" or "record-space" or "record-prism" or "record-footprint")
            .Select(row => row.Wire[(row.Wire.IndexOf("\"records\":[", StringComparison.Ordinal) + 11)..^2]).ToArray();
        Assert.Equal(9, templates.Length);
        var rows = new List<string> { "group\tseed\tcount\tsha256" };
        AddGroup("dimensions", 4096, (i, seed) =>
            Encoding.UTF8.GetBytes(MapPatchTraceInputs.Valid(i % 64 + 1, i / 64 + 1, seed, "")), true);
        AddGroup("records", 16000, (i, seed) =>
            Encoding.UTF8.GetBytes(MapPatchTraceInputs.Valid(i % 4 + 1, i / 4 % 4 + 1, seed, templates[i % templates.Length])), true);
        for (int rule = 0; rule < 10; ++rule)
        {
            int chosen = rule;
            AddGroup("damaged-" + rule.ToString(CultureInfo.InvariantCulture), 20000,
                (_, seed) => MapPatchTraceInputs.Damaged(chosen, seed), false);
        }
        CompareOrUpdate("patch-groups.tsv", rows);

        void AddGroup(string name, int count, Func<int, uint, byte[]> payload, bool valid)
        {
            var output = new StringBuilder();
            uint seed = Seed;
            for (int i = 0; i < count; ++i)
            {
                seed = MapPatchTraceInputs.Next(seed);
                string row = MapPatchTraceRow.Evaluate(payload(i, seed), valid);
                if (valid && !row.StartsWith("ok|", StringComparison.Ordinal))
                    throw new InvalidOperationException($"{name}/{i} was refused ({row}).");
                output.Append(row).Append('\n');
            }
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(output.ToString())));
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{name}\t{Seed}\t{count}\t{digest}"));
        }
    }

    private static void CompareOrUpdate(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_PATCH_UPDATE");
        if (!string.IsNullOrEmpty(update))
        {
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
            return;
        }

        Assert.Equal(File.ReadAllLines(Path.Combine(FixtureFolder, name)), rows);
    }
}
