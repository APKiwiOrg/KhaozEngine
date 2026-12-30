using System;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Replaces the world's whole clearance declaration as one reversible edit. The settings are immutable, so
/// every clearance verb builds the next settings and lands through this one command. Clearance is authoring metadata
/// that nothing draws or collides with, so the command reports no dirty rects.</summary>
public sealed class SetClearanceCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileClearanceSettings? _settings;

    /// <summary>Creates a clearance replacement, with null removing the settings.</summary>
    public SetClearanceCommand(TileWorldDocument doc, TileClearanceSettings? settings)
        : base("Set clearance")
    {
        ArgumentNullException.ThrowIfNull(doc);
        _runner = new(this);
        _settings = settings;
    }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Set);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Set(TileWorldDocument doc) => doc.SetClearance(_settings);
}
