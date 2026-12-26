using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
    const string NoAnswer = "no answer";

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

    public static Dictionary<string, string> ReadAnswers(string file) => Rows(file, 2).ToDictionary(row => row[0], row => row[1], StringComparer.Ordinal);

    /// <summary>Reads key, control answer and candidate answer. "no answer" stands for a row that one side does not have.</summary>
    public static WantedDifference[] ReadWanted(string file) => [.. Rows(file, 3).Select(row => new WantedDifference(row[0], row[1], row[2]))];

    static IEnumerable<string[]> Rows(string file, int columns) => File.ReadLines(file).Where(line => line.Length > 0 && line[0] != '#').Select(line =>
        line.Split('\t') is { } row && row.Length == columns ? row : throw new InvalidDataException($"{file}: expected {columns} columns: {line}"));
}
