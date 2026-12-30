using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Checks each walk's history and the first step where it leaves the frozen answers.</summary>
internal sealed class WalkSaveHistory(string table)
{
    readonly Dictionary<string, Cut> _cuts = ReadCuts(table);
    readonly ConcurrentDictionary<string, State> _walks = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Outcome> _checked = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<string> _errors = new();

    internal void Start(string walk, TileEditingDocument editor)
    {
        if (!_walks.TryAdd(walk, new(Capture(editor.Document))))
            throw new InvalidOperationException($"Walk {walk} started twice.");
    }

    internal void Observe(ObservedWalkEdit edit)
    {
        State state = _walks[edit.Walk];
        TileEditHistory history = edit.Editor.History;
        byte[] content = Capture(edit.Editor.Document);
        int undo = history.UndoDepth, redo = history.RedoDepth;
        bool executing = edit.Kind == WalkEditKind.Execute;
        if (edit.Refusal is not null || !edit.Applied)
        {
            Require(undo == state.Undo && redo == state.Redo && content.AsSpan().SequenceEqual(state.Positions[state.Undo]),
                edit, "A refused or empty edit changed content or stack depth.");
            Require(executing || edit.Refusal is null, edit, "History refused with no writes past the stack.");
            if (!executing)
                Require((edit.Kind == WalkEditKind.Undo ? state.Undo : state.Redo) == 0,
                    edit, "Replay returned without using its available entry.");
        }
        else if (executing)
        {
            Require(undo > 0 && (undo == state.Undo || undo == state.Undo + 1) && redo == 0,
                edit, "Execute changed the stack depths unexpectedly.");
            state.Positions.RemoveRange(undo, state.Positions.Count - undo);
            state.Positions.Add(content);
        }
        else
        {
            int change = edit.Kind == WalkEditKind.Undo ? -1 : 1;
            Require(undo == state.Undo + change && redo == state.Redo - change && (uint)undo < (uint)state.Positions.Count,
                edit, "Replay changed the stack depths unexpectedly.");
            Require(content.AsSpan().SequenceEqual(state.Positions[undo]), edit, "Replay did not restore the remembered content.");
        }

        state.Undo = undo;
        state.Redo = redo;
        string operation = edit.Refusal is not null ? "refusal" : edit.Kind.ToString().ToLowerInvariant();
        string? detail = edit.Refusal is TileWorldException tile ? tile.Reason.ToString() :
            edit.Refusal?.GetType().Name ?? edit.Label;
        bool eligible = edit.Refusal is not null || (!executing && edit.Applied);
        if (!_checked.TryAdd(edit.Key, new(operation, detail, eligible)))
            throw new InvalidOperationException($"Walk step {edit.Key} was observed twice.");
    }

    internal bool AfterCut(string key, bool includeCut = true)
    {
        string step = SaveReceipt.FixtureKey(key);
        return _cuts.TryGetValue(WalkOf(step), out Cut? cut) &&
            string.CompareOrdinal(step, cut.Key) >= (includeCut ? 0 : 1);
    }

    internal void RequireComplete(IEnumerable<string> frozenKeys, IEnumerable<string> observedKeys)
    {
        Assert.True(_errors.IsEmpty, string.Join('\n', _errors.Order(StringComparer.Ordinal)));
        Assert.Equal(frozenKeys.Order(StringComparer.Ordinal), _checked.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(frozenKeys.Order(StringComparer.Ordinal), observedKeys.Order(StringComparer.Ordinal));
    }

    internal void VerifyFirstDifferences(IEnumerable<SaveDifference> differences)
    {
        var first = differences.GroupBy(row => WalkOf(row.Key), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (string walk in first.Keys.Union(_cuts.Keys).Order(StringComparer.Ordinal))
        {
            first.TryGetValue(walk, out string? found);
            _cuts.TryGetValue(walk, out Cut? cut);
            if (found is null)
            {
                failures.Add($"{cut!.Key}: the listed divergence did not occur.");
                continue;
            }

            Outcome outcome = _checked[found];
            if (!outcome.Eligible)
                failures.Add($"{found}: first difference is an unconfirmed {outcome.Operation} ({outcome.Detail}).");
            else if (found != cut?.Key || outcome.Operation != cut.Operation)
                failures.Add($"{found}: confirmed {outcome.Operation} ({outcome.Detail}), expected {cut?.Key ?? "no divergence"} ({cut?.Operation}).");
        }
        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    private void Require(bool condition, ObservedWalkEdit edit, string problem)
    {
        if (condition) return;
        string failure = $"{edit.Key} {edit.Kind} ({edit.Label}): {problem}";
        _errors.Enqueue(failure);
        throw new InvalidOperationException(failure);
    }

    private static byte[] Capture(TileWorldDocument document) =>
        FrozenSavedWorldEncoder.Manifest(document, new Dictionary<RegionCoord, string>(), includeAllocator: false);

    private static string WalkOf(string step) => step[..step.LastIndexOf('/')];

    private static Dictionary<string, Cut> ReadCuts(string path) =>
        File.ReadLines(path).Where(line => line.Length != 0 && line[0] != '#').Select(line =>
        {
            string[] cells = line.Split('\t');
            if (cells.Length != 3 || cells[1] is not ("undo" or "redo" or "refusal") || string.IsNullOrWhiteSpace(cells[2]))
                throw new InvalidDataException($"Invalid walk divergence: {line}");
            return new Cut(cells[0], cells[1]);
        }).ToDictionary(cut => WalkOf(cut.Key), StringComparer.Ordinal);

    private sealed record Cut(string Key, string Operation);
    private sealed record Outcome(string Operation, string? Detail, bool Eligible);

    private sealed class State(byte[] initial)
    {
        internal List<byte[]> Positions { get; } = [initial];
        internal int Undo { get; set; }
        internal int Redo { get; set; }
    }
}
