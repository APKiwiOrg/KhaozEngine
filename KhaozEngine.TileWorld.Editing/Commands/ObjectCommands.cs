using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Places an object from a catalog archetype.</summary>
public sealed class PlaceObjectCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly string _archetypeId;
    readonly int _x, _z, _plane, _rotation;
    readonly List<string>? _tags;

    /// <summary>Creates a placement of a catalog archetype at the specified tile and rotation.</summary>
    public PlaceObjectCommand(TileWorldCatalogs catalogs, string archetypeId, int x, int z, int plane, int rotation,
        IEnumerable<string>? tags = null) : base("Place object")
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentException.ThrowIfNullOrWhiteSpace(archetypeId);
        TileObjectArchetype archetype = catalogs.Archetype(archetypeId)
            ?? throw new TileWorldException(TileWorldRefusal.CatalogArchetypeMissing, $"Archetype '{archetypeId}' is not in the catalogs.")
            { ArchetypeId = archetypeId };
        _runner = new(this);
        _archetypeId = archetypeId;
        _x = x;
        _z = z;
        _plane = plane;
        _rotation = rotation & 3;
        _tags = tags?.ToList();
        Dirty.Add(new(TileFootprint.Of(archetype, x, z, _rotation), plane));
    }

    /// <summary>The last id this command gave, or null before it has placed an object.</summary>
    public long? ObjectId { get; private set; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Place);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    internal void ReportObjectId(long id) => ObjectId = id;

    void Place(TileWorldDocument doc)
    {
        var frame = (TileEditFrame)doc.Step!.Context!;
        TileObject placed;
        if (frame.NextIds(this) is { } replay)
        {
            long id = replay[0];
            if (doc.FindObject(id) is not null)
                throw new TileWorldException(TileWorldRefusal.EditConflict,
                    $"Object {id} is already in use.") { ObjectId = id };
            placed = doc.AddObjectWithId(id, _archetypeId, _x, _z, _plane, _rotation, _tags);
        }
        else
            placed = doc.AddObject(_archetypeId, _x, _z, _plane, _rotation, _tags);
        frame.Give(this, placed.Id);
        ReportObjectId(placed.Id);
    }
}

/// <summary>Moves an object to another anchor and plane.</summary>
public sealed class MoveObjectCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileWorldCatalogs _catalogs;
    readonly int _x, _z, _plane;

    /// <summary>Creates a move of the specified object to the destination tile and plane.</summary>
    public MoveObjectCommand(TileWorldCatalogs catalogs, long id, int x, int z, int plane) : base("Move object")
    {
        _runner = new(this);
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        ObjectId = id;
        _x = x;
        _z = z;
        _plane = plane;
    }

    /// <summary>The object this command moves.</summary>
    public long ObjectId { get; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Move);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    /// <summary>Moves are grouped by the history into gestures.</summary>
    public override bool TryMerge(ITileCommand next) => false;

    void Move(TileWorldDocument doc)
    {
        TileObject item = TileObjectEdit.Require(doc, ObjectId);
        TileRect before = TileObjectEdit.Footprint(_catalogs, item, item.X, item.Z, item.Rotation);
        int previousPlane = item.Plane;
        doc.MoveObject(ObjectId, _x, _z, _plane);
        TileRect after = TileObjectEdit.Footprint(_catalogs, item, _x, _z, item.Rotation);
        Dirty.Clear();
        Dirty.Add(new(before, previousPlane));
        Dirty.Add(new(after, _plane));
    }
}

/// <summary>Turns an object in place.</summary>
public sealed class RotateObjectCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileWorldCatalogs _catalogs;
    readonly long _id;
    readonly int _rotation;

    /// <summary>Creates a turn to the specified clockwise quarter turn, masked into 0 through 3.</summary>
    public RotateObjectCommand(TileWorldCatalogs catalogs, long id, int rotation) : base("Rotate object")
    {
        _runner = new(this);
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _id = id;
        _rotation = rotation & 3;
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Rotate);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Rotate(TileWorldDocument doc)
    {
        TileObject item = TileObjectEdit.Require(doc, _id);
        Dirty.Clear();
        Dirty.Add(new(TileObjectEdit.Footprint(_catalogs, item, item.X, item.Z, item.Rotation), item.Plane));
        Dirty.Add(new(TileObjectEdit.Footprint(_catalogs, item, item.X, item.Z, _rotation), item.Plane));
        item.Rotation = _rotation;
        TileObjectEdit.MarkRegionDirty(doc, item);
    }
}

/// <summary>Deletes one object.</summary>
public sealed class RemoveObjectCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileWorldCatalogs _catalogs;
    readonly long _id;

    /// <summary>Creates the removal of the specified object.</summary>
    public RemoveObjectCommand(TileWorldCatalogs catalogs, long id) : base("Remove object")
    {
        _runner = new(this);
        _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
        _id = id;
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Remove);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Remove(TileWorldDocument doc)
    {
        TileObject item = TileObjectEdit.Require(doc, _id);
        Dirty.Clear();
        Dirty.Add(new(TileObjectEdit.Footprint(_catalogs, item, item.X, item.Z, item.Rotation), item.Plane));
        doc.RemoveObject(_id);
    }
}

/// <summary>Replaces one object's authoring tags.</summary>
public sealed class SetObjectTagsCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly long _id;
    readonly List<string>? _tags;

    /// <summary>Creates a tag write, with null removing the tag list.</summary>
    public SetObjectTagsCommand(long id, IEnumerable<string>? tags) : base("Set object tags")
    {
        _runner = new(this);
        _id = id;
        _tags = tags?.ToList();
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, SetTags);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void SetTags(TileWorldDocument doc)
    {
        TileObject item = TileObjectEdit.Require(doc, _id);
        item.Tags = _tags?.ToList();
        TileObjectEdit.MarkRegionDirty(doc, item);
    }
}

static class TileObjectEdit
{
    internal static TileObject Require(TileWorldDocument doc, long id) =>
        doc.FindObject(id) ?? throw new TileWorldException(TileWorldRefusal.ObjectMissing, $"Object {id} does not exist.")
        { ObjectId = id };

    internal static TileRect Footprint(TileWorldCatalogs catalogs, TileObject item, int x, int z, int rotation) =>
        catalogs.Archetype(item.ArchetypeId) is { } archetype ? TileFootprint.Of(archetype, x, z, rotation) : new(x, z, 1, 1);

    internal static void MarkRegionDirty(TileWorldDocument doc, TileObject item)
    {
        if (doc.RegionAt(item.X, item.Z) is { } region) region.Dirty = true;
    }
}
