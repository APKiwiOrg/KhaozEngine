using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Prepares derived editor state and installs it after the edit succeeds.</summary>
interface ITileEditFollower
{
    IReadOnlyList<TileDirtyRect> PreparedAreas { get; }
    void Prepare(IReadOnlyList<TileDirtyRect> named, TileEditRecord record, TileEditRecord? previous = null);
    /// <summary>Publishes what was prepared. Without a <see cref="Complete"/> the follower takes it back.</summary>
    void Accept();
    void Complete();
}
