using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>A difference that a change is meant to make, with the answer each side has to give.</summary>
internal sealed record WantedDifference(string Key, string Control, string Candidate);

/// <summary>A row on which the two sides disagree without anyone wanting it, or a wanted one that did not come.</summary>
internal sealed record SaveDifference(string Key, string Control, string Candidate, WantedDifference? Wanted)
{
    public override string ToString() => $"{Key}\n    control:   {Control}\n    candidate: {Candidate}"
        + (Wanted is null ? "" : $"\n    wanted:    {Wanted.Control} and then {Wanted.Candidate}");
}

/// <summary>Holds the answers of the engine under test against those of the frozen engine.</summary>
internal static class SaveComparison
{
    const string NoAnswer = "no answer", EmptyFile = "empty file", EverySave = "*/";

    static readonly string Empty = $"0 {Convert.ToHexStringLower(SHA256.HashData([]))}";

    public static SaveDifference[] Between(IReadOnlyDictionary<string, string> control, IReadOnlyDictionary<string, string> candidate,
        IEnumerable<WantedDifference> wanted, IEnumerable<string> unavailable)
    {
        Dictionary<string, WantedDifference> listed = wanted.ToDictionary(one => one.Key, StringComparer.Ordinal);
        string[] open = [.. unavailable.Select(key => key + "/")];
        return [.. control.Keys.Union(candidate.Keys).Union(listed.Keys)
            .Where(key => !open.Any(start => key.StartsWith(start, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal)
            .Select(key => new SaveDifference(key, control.GetValueOrDefault(key, NoAnswer), candidate.GetValueOrDefault(key, NoAnswer), listed.GetValueOrDefault(key)))
            .Where(row => row.Wanted is { } want ? (row.Control, row.Candidate) != (want.Control, want.Candidate) : row.Control != row.Candidate)];
    }

    /// <summary>Takes the files that every finished save of a world is meant to leave out of the full rows, and says which are missing, not empty or written again.</summary>
    public static (Dictionary<string, string> Rows, SaveDifference[] Wrong) TakeWantedFiles(IReadOnlyDictionary<string, string> candidate, IEnumerable<string> names)
    {
        var rows = new Dictionary<string, string>(candidate, StringComparer.Ordinal);
        List<SaveDifference> wrong = [];
        foreach (string name in names)
            foreach ((string step, string answer) in candidate)
            {
                string file = $"{step}/{name}";
                bool world = answer == "saved" && candidate.ContainsKey($"{step}/{TileWorldFile.ManifestFileName}");
                if (rows.Remove(file, out string? found) ? found != $"new {Empty}" && found != $"left {Empty}" : world)
                    wrong.Add(new(file, NoAnswer, found ?? NoAnswer, new(file, NoAnswer, EmptyFile)));
            }
        return (rows, [.. wrong]);
    }

    public static Dictionary<string, string> ReadAnswers(string file) => Rows(file, 2).ToDictionary(row => row[0], row => row[1], StringComparer.Ordinal);

    /// <summary>Reads key, control answer and candidate answer. "no answer" stands for a row that one side does not have.</summary>
    public static WantedDifference[] ReadWanted(string file) =>
        [.. Rows(file, 3).Where(row => !row[0].StartsWith(EverySave, StringComparison.Ordinal)).Select(row => new WantedDifference(row[0], row[1], row[2]))];

    /// <summary>Reads the names of the files that every finished save of a world is meant to leave: "*/name", "no answer", "empty file".</summary>
    public static string[] ReadWantedFiles(string file) => [.. Rows(file, 3).Where(row => row[0].StartsWith(EverySave, StringComparison.Ordinal)).Select(row =>
        row[0][EverySave.Length..] is { Length: > 0 } name && !name.Contains('/') && row[1] == NoAnswer && row[2] == EmptyFile ? name
            : throw new InvalidDataException($"{file}: only an empty file directly in the world can be wanted of every save: {row[0]}"))];

    static IEnumerable<string[]> Rows(string file, int columns) => File.ReadLines(file).Where(line => line.Length > 0 && line[0] != '#').Select(line =>
        line.Split('\t') is { } row && row.Length == columns ? row : throw new InvalidDataException($"{file}: expected {columns} columns: {line}"));
}
