using System.Collections.Generic;

namespace KhaozEngine.TileWorld.Editing;

static class TileRegionEdit
{
    internal static void SetPlaneRects(List<TileDirtyRect> dirty, TileWorldDocument doc, RegionCoord coord)
    {
        dirty.Clear();
        for (int plane = 0; plane < doc.PlaneCount; plane++) dirty.Add(new(coord.Rect, plane));
    }
}

/// <summary>Materialises an empty region.</summary>
public sealed class CreateRegionCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;

    /// <summary>Creates a command for the specified region.</summary>
    public CreateRegionCommand(RegionCoord coord) : base("Create region")
    {
        Coord = coord;
        _runner = new(this);
    }

    /// <summary>The region this command creates.</summary>
    public RegionCoord Coord { get; }

    /// <summary>Whether the last apply created a region.</summary>
    public bool Created { get; private set; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Create);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Create(TileWorldDocument doc)
    {
        bool fresh = doc.GetRegion(Coord) is null;
        doc.GetOrCreateRegion(Coord);
        Created = fresh;
        TileRegionEdit.SetPlaneRects(Dirty, doc, Coord);
    }
}

/// <summary>Deletes a loaded region as one edit.</summary>
public sealed class DeleteRegionCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;

    /// <summary>Creates the deletion of the specified region.</summary>
    public DeleteRegionCommand(RegionCoord coord) : base("Delete region")
    {
        Coord = coord;
        _runner = new(this);
    }

    /// <summary>The region this command deletes.</summary>
    public RegionCoord Coord { get; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Delete);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Delete(TileWorldDocument doc)
    {
        if (doc.GetRegion(Coord) is null)
        {
            bool unloaded = doc.UnloadedRegionHashes.ContainsKey(Coord);
            TileWorldRefusal reason = unloaded ? TileWorldRefusal.RegionNotLoaded : TileWorldRefusal.RegionMissing;
            throw new TileWorldException(reason, $"Region {Coord} must be loaded before it can be deleted.")
            { Region = Coord };
        }
        TileRegionEdit.SetPlaneRects(Dirty, doc, Coord);
        doc.DeleteRegion(Coord);
    }
}
