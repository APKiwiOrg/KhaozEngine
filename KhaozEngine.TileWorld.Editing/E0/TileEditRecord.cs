using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>One apply of one command. An engine command has its change, a group has its parts, a game's command has the engine commands that it ran.</summary>
sealed record TileEditRecord(ITileCommand Command, TileWorldChange? Change, IReadOnlyList<TileEditRecord> Parts)
{
    /// <summary>For a game's command: all ids that engine commands gave while it was applied.</summary>
    internal IReadOnlyList<TileGivenIds> Given { get; init; } = [];

    /// <summary>Takes the apply back: the change, the parts from the last to the first, or the <c>Revert</c> of a game's command.</summary>
    internal void Undo(TileWorldDocument document) => throw null!;

    /// <summary>Applies again: the change with its ids, the parts in their order, or the <c>Apply</c> of a game's command.</summary>
    /// <returns>This record, or a new one where a game's command ran again.</returns>
    internal TileEditRecord Redo(TileWorldDocument document) => throw null!;
}

/// <summary>What engine commands do while a game's command runs them. It lives on <see cref="TileWorldStep.Context"/>, so it goes with a failed step.</summary>
sealed class TileEditFrame
{
    /// <param name="toRevert">At an undo: what the game's command ran when it was applied.</param>
    /// <param name="before">At a redo: <see cref="Given"/> of the run before.</param>
    internal TileEditFrame(IReadOnlyList<TileEditRecord>? toRevert = null, IReadOnlyList<TileGivenIds>? before = null) => throw null!;

    /// <summary>The ids of each apply in this step that gave some, in their order, also of those that were taken back in it.</summary>
    internal IReadOnlyList<TileGivenIds> Given => throw null!;

    /// <summary>The ids of the next apply of this command in the run before. Null when it has to take new ones.</summary>
    internal long[]? NextIds(ITileCommand command) => throw null!;

    /// <summary>What engine commands applied inside this step and nobody took back in it, in their order.</summary>
    internal IReadOnlyList<TileEditRecord> Made => throw null!;

    internal void Add(TileEditRecord record) => throw null!;

    /// <summary>The newest record of a command that no revert of this step took yet, first from this step and then from the ones to revert.</summary>
    internal TileEditRecord? Newest(ITileCommand command) => throw null!;

    /// <summary>Counts a record as taken, once its revert went through. One that was made in this step is gone from <see cref="Made"/> then.</summary>
    internal void Take(TileEditRecord record) => throw null!;
}

/// <summary>How the public <c>Apply</c> and <c>Revert</c> of an engine command run when somebody else than the history calls them.</summary>
sealed class TileEditRunner(ITileCommand command)
{
    internal ITileCommand Command { get; } = command;

    /// <summary>Runs the edit as a step and hands its record to the frame around it, or keeps it when there is none.</summary>
    internal void Apply(TileWorldDocument document, Action<TileWorldDocument> edit) => throw null!;

    /// <summary>The same for a group, whose parts keep their own records.</summary>
    internal void ApplyParts(TileWorldDocument document, IReadOnlyList<ITileCommand> parts) => throw null!;

    /// <summary>Takes back the newest apply that the frame around it holds, or without one the newest that this runner kept for the document.</summary>
    /// <exception cref="InvalidOperationException">There is none.</exception>
    internal void Revert(TileWorldDocument document) => throw null!;
}

/// <summary>The ids that one apply of a command gave.</summary>
readonly record struct TileGivenIds(ITileCommand Command, long[] Ids);
