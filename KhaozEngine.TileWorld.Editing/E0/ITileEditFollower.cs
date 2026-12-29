using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>What goes along with a step or not at all: the collision map and the list of rebuilds.</summary>
interface ITileEditFollower
{
    /// <summary>Called inside the step after the command ran. Prepares beside what is visible and takes all room. It may refuse.</summary>
    void Prepare(IReadOnlyList<TileDirtyRect> named, IReadOnlyList<TileChangedArea> changed);

    /// <summary>Called when nothing can fail any more.</summary>
    void Accept();
}

/// <summary>One entry of the history. A failed call leaves it as it is.</summary>
sealed class TileEditEntry
{
    /// <summary>One apply, or a group with the moves of one object in one gesture. The history never lets an engine command absorb another.</summary>
    internal required TileEditRecord Record { get; set; }
    /// <summary>All areas that this entry named or changed when it was applied. An undo and a redo rebake these too.</summary>
    internal IReadOnlyList<TileDirtyRect> Areas { get; set; } = [];
}

public sealed partial class TileEditHistoryPart
{
    internal void Execute(TileWorldDocument doc, ITileCommand command, ITileEditFollower? follower) => throw null!;
    internal ITileCommand? Undo(TileWorldDocument doc, ITileEditFollower? follower) => throw null!;
    internal ITileCommand? Redo(TileWorldDocument doc, ITileEditFollower? follower) => throw null!;

    /// <summary>Forgets every step, for a program that changed the world past the history and got <see cref="TileWorldRefusalAdded.EditConflict"/>.</summary>
    public void Clear() => throw null!;
}
