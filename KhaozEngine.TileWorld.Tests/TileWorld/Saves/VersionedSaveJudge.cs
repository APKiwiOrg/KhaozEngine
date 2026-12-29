using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

internal static class VersionedSaveJudge
{
    internal static IEnumerable<WantedDifference> ReadWanted(string fixtures, string group)
    {
        var rows = ReadRows(Path.Combine(fixtures, "versioned-wanted", group + ".tsv"))
            .ToDictionary(row => row.Key, StringComparer.Ordinal);
        string windows = Path.Combine(fixtures, "versioned-wanted-windows", group + ".tsv");
        if (OperatingSystem.IsWindows() && File.Exists(windows))
            foreach (var row in ReadRows(windows)) rows[row.Key] = row;
        return rows.Values;
    }

    private static IEnumerable<WantedDifference> ReadRows(string path)
    {
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            string[] cells = line.Split('\t');
            if (cells.Length != 4 || string.IsNullOrWhiteSpace(cells[3]))
                throw new InvalidDataException("A versioned judge difference needs both answers and its reason.");
            yield return new(cells[0], cells[1], cells[2]);
        }
    }

    internal static void Compare(string group, SaveReceipt native, VersionedSaveWitness witness,
        FrozenSaveAnswers frozen)
    {
        var candidate = new Dictionary<string, string>(native.Answers, StringComparer.Ordinal);
        foreach (var row in native.Answers.Where(row => row.Value.Contains(".tmp", StringComparison.Ordinal)))
            candidate[row.Key] = Regex.Replace(row.Value, "\\.[0-9a-f]{32}\\.tmp", ".one-call.tmp");
        const string barePrefab = "prefabs/a file name and no folder/saved";
        if (candidate.TryGetValue(barePrefab, out string? refusal) && refusal.StartsWith("refused ", StringComparison.Ordinal))
            candidate[barePrefab] = Regex.Replace(refusal, "saves-[0-9a-f]{32}\\.json", "saves-file.json")
                .Replace(SaveReceipt.Escape(Path.TrimEndingDirectorySeparator(Directory.GetCurrentDirectory())),
                    "/current", StringComparison.Ordinal);
        var legacy = frozen.Verify(candidate, native);
        if (Environment.GetEnvironmentVariable("KE_P3B_JUDGE_ROWS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllLines(Path.Combine(folder, group + ".tsv"),
                SaveComparison.Between(legacy, candidate, [], native.Unavailable)
                    .Select(row => $"{row.Key}\t{row.Control}\t{row.Candidate}"));
        }
        Assert.Empty(SaveReceipt.Stopped(native.Answers));
        string[] failures = [.. witness.Failures];
        Assert.True(failures.Length == 0, string.Join('\n', failures.Take(20)));
        var completed = native.WorldSaves.Where(save => legacy.GetValueOrDefault(save.Key) == "saved" &&
            native.Answers.GetValueOrDefault(save.Key) == "saved").Select(save => save.Key).ToHashSet(StringComparer.Ordinal);
        var changedBytes = new List<SaveDifference>();
        foreach (var (key, left) in legacy)
        {
            string? right = native.Answers.GetValueOrDefault(key);
            if (right is null) continue;
            int leftSpace = left.IndexOf(' '), rightSpace = right.IndexOf(' ');
            if (leftSpace < 0 || rightSpace < 0 || left[(leftSpace + 1)..] == right[(rightSpace + 1)..])
                continue;
            if (CompletedPrefab(key, right, legacy, native) ||
                (CompletedWorldFile(key, completed) && !witness.Verified(key)))
                changedBytes.Add(new(key, left, right, null));
        }
        Assert.True(changedBytes.Count == 0,
            $"{changedBytes.Count} finished files differ in bytes:\n{string.Join('\n', changedBytes.Take(20))}");

        if (frozen.Walks is { } walks)
        {
            string[] uncheckedFiles = [.. candidate.Where(row => walks.AfterCut(row.Key) &&
                row.Key.EndsWith(".json", StringComparison.Ordinal) && row.Value is not "deleted" &&
                !witness.Verified(row.Key)).Select(row => row.Key)];
            Assert.True(uncheckedFiles.Length == 0, string.Join('\n', uncheckedFiles.Take(20)));
            candidate = candidate.Where(row => !walks.AfterCut(row.Key))
                .ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        }
        var differences = SaveComparison.Between(legacy, candidate, frozen.Wanted, native.Unavailable);
        Assert.True(differences.Length == 0,
            $"{differences.Length} versioned save rows differ:\n{string.Join('\n', differences.Take(30))}");
    }

    private static bool CompletedWorldFile(string key, HashSet<string> completed)
    {
        if (!key.EndsWith(".json", StringComparison.Ordinal)) return false;
        int cut = key.LastIndexOf("/regions/", StringComparison.Ordinal);
        if (cut < 0) cut = key.LastIndexOf("/world.json", StringComparison.Ordinal);
        return cut >= 0 && completed.Contains(key[..cut]);
    }

    private static bool CompletedPrefab(string key, string answer, IReadOnlyDictionary<string, string> legacy, SaveReceipt native)
    {
        if (!key.StartsWith("prefabs/", StringComparison.Ordinal) ||
            (!answer.StartsWith("written ", StringComparison.Ordinal) && !answer.StartsWith("new ", StringComparison.Ordinal)))
            return false;
        string step = key[..key.LastIndexOf('/')];
        while (!native.Answers.ContainsKey(step))
            step = step[..step.LastIndexOf('/')];
        return legacy.GetValueOrDefault(step) == "saved" && native.Answers.GetValueOrDefault(step) == "saved";
    }
}
