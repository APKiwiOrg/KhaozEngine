using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Places or moves a uniquely named marker.</summary>
public sealed class SetMarkerCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly string _name;
    readonly int _x, _z, _plane;
    readonly List<string>? _tags;

    /// <summary>Creates a marker write at the specified tile and plane.</summary>
    public SetMarkerCommand(string name, int x, int z, int plane, IEnumerable<string>? tags = null) : base("Set marker")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _runner = new(this);
        _name = name;
        _x = x;
        _z = z;
        _plane = plane;
        _tags = tags?.ToList();
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Set);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Set(TileWorldDocument doc) => doc.SetMarker(_name, _x, _z, _plane, _tags);
}

/// <summary>Deletes a named marker.</summary>
public sealed class RemoveMarkerCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly string _name;

    /// <summary>Creates the removal of the specified marker.</summary>
    public RemoveMarkerCommand(string name) : base("Remove marker")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _runner = new(this);
        _name = name;
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Remove);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Remove(TileWorldDocument doc)
    {
        if (!doc.RemoveMarker(_name))
            throw new TileWorldException(TileWorldRefusal.MarkerMissing, $"Marker '{_name}' does not exist.")
            { MarkerName = _name };
    }
}
