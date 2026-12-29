using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Prepares derived editor state and installs it after the edit succeeds.</summary>
interface ITileEditFollower
{
    void Prepare(IReadOnlyList<TileDirtyRect> named, IReadOnlyList<TileChangedArea> changed);
    void Accept();
}
