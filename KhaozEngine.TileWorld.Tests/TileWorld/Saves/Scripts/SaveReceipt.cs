using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>A save that is about to start: the key of its answer, its folder, and the world or the prefab that it saves.</summary>
internal sealed record StartedSave(string Key, string Folder, object? Saved, bool Force,
    string? File, WriteLocation? Refusal);

internal sealed record WriteLocation(RegionCoord? Region, string? Field = null);

internal sealed record ObservedWorldSave(string Key, string Folder, string[] Before, bool AllowsLateRefusal = false);

internal enum WalkEditKind { Execute, Undo, Redo }

internal sealed record ObservedWalkEdit(string Walk, string Key, WalkEditKind Kind, string? Label,
    TileEditingDocument Editor, bool Applied, Exception? Refusal);

/// <summary>The answers of one run over saved worlds, one for each key, from several cases at a time.</summary>
internal sealed class SaveReceipt(Action<string, byte[]>? keep = null)
{
    /// <summary>The last part of a key whose answer belongs to one operating system.</summary>
    public const string OwnSystem = "@system";

    readonly SortedDictionary<string, string> _answers = new(StringComparer.Ordinal);
    readonly List<string> _unavailable = [];
    readonly ConcurrentQueue<ObservedWorldSave> _worldSaves = new();

    public IReadOnlyDictionary<string, string> Answers => _answers;

    public IEnumerable<ObservedWorldSave> WorldSaves => _worldSaves.OrderBy(save => save.Folder, StringComparer.Ordinal);

    public void ObserveWorld(ObservedWorldSave save) => _worldSaves.Enqueue(save);

    public Action<Exception?>? StartSave(StartedSave save) => Observer?.Invoke(save);

    /// <summary>Sees every save before it starts. What it gives back runs after the save, with why it was refused or null.</summary>
    public Func<StartedSave, Action<Exception?>>? Observer { get; init; }
    internal Action<string, TileEditingDocument>? WalkStarted { get; init; }
    internal Action<ObservedWalkEdit>? WalkEdited { get; init; }
    public bool RecordUnreadableManifest { get; init; }

    /// <summary>Cases that this system cannot build, so that the rows below them stay open.</summary>
    public IReadOnlyList<string> Unavailable => _unavailable;

    public void Add(string key, string answer)
    {
        lock (_answers)
            if (!_answers.TryAdd(Escape(key), Escape(answer))) throw new InvalidOperationException($"{key} is answered twice");
    }

    /// <summary>The scripts that broke off, whose later rows nobody has.</summary>
    public static string[] Stopped(IReadOnlyDictionary<string, string> answers) => [.. answers.Keys.Where(key => key.EndsWith("/" + SaveCase.Stopped, StringComparison.Ordinal))];

    public void CannotAnswer(string key) => _unavailable.Add(Escape(key));

    public string Digest(byte[] bytes)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        keep?.Invoke(hash, bytes);
        return hash;
    }

    /// <summary>What a fixture holds: every row, but one digest for each step of a walk.</summary>
    public static SortedDictionary<string, string> ForFixture(IReadOnlyDictionary<string, string> answers)
    {
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in answers.Where(row => !row.Key.EndsWith("/" + OwnSystem, StringComparison.Ordinal)).GroupBy(row => FixtureKey(row.Key), StringComparer.Ordinal))
            rows.Add(step.Key, step.Key.StartsWith("walks/", StringComparison.Ordinal)
                ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(step.Select(row => $"{row.Key}\t{row.Value}\n")))))[..32]
                : step.Single().Value);
        return rows;
    }

    internal static string FixtureKey(string key) =>
        key.StartsWith("walks/", StringComparison.Ordinal) ? string.Join('/', key.Split('/').Take(3)) : key;

    /// <summary>Text as a row holds it, in ASCII and on one line.</summary>
    public static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
            if (c == '\\') escaped.Append(@"\\");
            else if (c is >= ' ' and < '\u007f') escaped.Append(c);
            else escaped.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
        return escaped.ToString();
    }
}
