using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal sealed class FrozenSaveAnswers(string fixtures, string group, WalkSaveHistory? walks = null)
{
    private readonly Dictionary<string, string> _frozen = SaveComparison.ReadAnswers(Path.Combine(fixtures, group + ".tsv"));
    private readonly string _p3a = Path.Combine(fixtures, "wanted.tsv");

    internal WantedDifference[] Wanted { get; } =
        [.. VersionedSaveJudge.ReadWanted(fixtures, group).Where(row => walks?.AfterCut(row.Key) != true)];
    internal WalkSaveHistory? Walks => walks;

    internal Dictionary<string, string> WitnessAnswers()
    {
        var answers = new Dictionary<string, string>(_frozen, StringComparer.Ordinal);
        foreach (var row in P3aRows()) answers[row.Key] = row.Candidate;
        foreach (var row in Wanted) answers[row.Key] = row.Control;
        return answers;
    }

    internal SortedDictionary<string, string> Verify(IReadOnlyDictionary<string, string> native, SaveReceipt receipt)
    {
        var previous = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in native) previous.Add(key, value);
        foreach (var row in Wanted)
        {
            if (row.Control == "no answer") previous.Remove(row.Key);
            else previous[row.Key] = row.Control;
        }

        var locks = SaveComparison.ReadWantedFiles(_p3a);
        var overrides = Wanted.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var (_, wrongFiles) = SaveComparison.TakeWantedFiles(native, receipt.WorldSaves, locks);
        var unexpectedFiles = wrongFiles.Where(row => !overrides.Contains(row.Key)).ToArray();
        Assert.True(unexpectedFiles.Length == 0, string.Join('\n', unexpectedFiles.Take(20)));

        var filtered = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in previous)
            if (!locks.Any(name => key.EndsWith("/" + name, StringComparison.Ordinal) && SaveComparison.IsEmptyFile(value)))
                filtered.Add(key, value);
        var condensed = SaveReceipt.ForFixture(filtered);
        if (walks is null)
        {
            var baseline = SaveComparison.Between(_frozen, condensed, P3aRows(), receipt.Unavailable);
            Assert.True(baseline.Length == 0, $"{baseline.Length} frozen save rows differ:\n{string.Join('\n', baseline.Take(20))}");
        }
        else
        {
            walks.RequireComplete(_frozen.Keys, condensed.Keys.Where(key => !key.EndsWith("/" + SaveCase.Stopped, StringComparison.Ordinal)));
            var baseline = SaveComparison.Between(ThroughCut(_frozen), ThroughCut(condensed),
                P3aRows().Where(row => !walks.AfterCut(row.Key, includeCut: false)), receipt.Unavailable);
            walks.VerifyFirstDifferences(baseline);
            foreach (string key in previous.Keys.Where(key => walks.AfterCut(key)).ToArray()) previous.Remove(key);

            Dictionary<string, string> ThroughCut(IReadOnlyDictionary<string, string> rows) =>
                rows.Where(row => !walks.AfterCut(row.Key, includeCut: false))
                    .ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        }
        return previous;
    }

    private IEnumerable<WantedDifference> P3aRows() => SaveComparison.ReadWanted(_p3a)
        .Where(row => row.Key.StartsWith(group + "/", StringComparison.Ordinal));

}
