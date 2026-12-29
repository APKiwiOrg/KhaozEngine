namespace KhaozEngine.TileWorld.Editing;

/// <summary>A committed undo position and the data that can move it in either direction.</summary>
sealed record TileEditEntry(TileEditRecord Record, TileDirtyRect[] Areas, object Before, object After);
