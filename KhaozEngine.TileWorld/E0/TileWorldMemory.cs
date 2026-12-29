using System;

namespace KhaozEngine.TileWorld;

/// <summary>Which ids and names the regions of an edited world had, so that no undo makes a second one. Starts with the first step.</summary>
internal sealed class TileWorldMemory
{
    /// <summary>Notes what each loaded region has. Called once, before the first step changes anything.</summary>
    internal static TileWorldMemory Begin(TileRegionTable.Loop regions) => throw null!;

    /// <summary>Notes what a region brought when its file comes for the first time since the first step, and forgets what it had when it left.</summary>
    internal void Arrived(TileRegion region) => throw null!;

    /// <summary>Notes that a region was made here, so that it never counts as one that brought something.</summary>
    internal void Made(RegionCoord region) => throw null!;

    /// <summary>Notes what a region has when it leaves and its file stays. The room is taken before the region goes.</summary>
    internal void Left(TileRegion region) => throw null!;

    /// <summary>Forgets what a region had when it left. What it brought stays.</summary>
    internal void Deleted(RegionCoord region) => throw null!;

    /// <summary>How often regions that are not loaded hold this id or name, and one of them.</summary>
    internal (int Count, RegionCoord Region) Unloaded(long id) => throw null!;
    internal (int Count, RegionCoord Region) Unloaded(string name) => throw null!;

    /// <summary>How often the files brought this id or name, with repeats in one list. Looks through all notes, so it is asked only after a second one was found.</summary>
    internal int Brought(long id) => throw null!;
    internal int Brought(string name) => throw null!;
}
