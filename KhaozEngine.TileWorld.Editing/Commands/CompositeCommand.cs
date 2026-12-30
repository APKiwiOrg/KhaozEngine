using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Runs a list of commands as one edit, in apply order.</summary>
public sealed class CompositeCommand : ITileCommand
{
    readonly TileEditRunner _runner;

    /// <summary>Creates a composite from the specified children.</summary>
    public CompositeCommand(string label, IReadOnlyList<ITileCommand> commands)
    {
        Label = label ?? throw new ArgumentNullException(nameof(label));
        Commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _runner = new(this);
    }

    /// <inheritdoc/>
    public string Label { get; }

    /// <summary>The children in apply order.</summary>
    public IReadOnlyList<ITileCommand> Commands { get; }

    /// <summary>Every rect the children declare.</summary>
    public IEnumerable<TileDirtyRect> DirtyRects => Commands.SelectMany(command => command.DirtyRects);

    /// <inheritdoc/>
    public void Apply(TileWorldDocument doc) => _runner.ApplyParts(doc, Commands);

    /// <inheritdoc/>
    public void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    /// <summary>Composites represent deliberate edit steps and always stay separate.</summary>
    public bool TryMerge(ITileCommand next) => false;
}
