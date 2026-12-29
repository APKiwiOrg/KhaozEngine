namespace KhaozEngine.TileWorld;

/// <summary>Reasons that join <see cref="TileWorldRefusal"/>.</summary>
internal enum TileWorldRefusalAdded
{
    /// <summary>Refuses a save, a publication, a call of the history or a write into its collision map from inside a command.</summary>
    StepRunning,
    /// <summary>Refuses an undo or a redo because something that the step changed was changed past the history since. Carries what it is: Region with Tile and LayerName, with ObjectId or with MarkerName, LayerId for foliage, Field for the header and the clearance.</summary>
    EditConflict,
}
