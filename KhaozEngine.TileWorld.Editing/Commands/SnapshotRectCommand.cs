using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Runs a mutation and records its effects throughout the world.</summary>
public sealed class SnapshotRectCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly Action<TileWorldDocument> _mutate;

    /// <summary>Creates a command with a declared rect on the specified planes.</summary>
    public SnapshotRectCommand(string label, TileRect rect, IReadOnlyList<int> planes, Action<TileWorldDocument> mutate)
        : base(label)
    {
        ArgumentNullException.ThrowIfNull(planes);
        ArgumentNullException.ThrowIfNull(mutate);
        if (rect.IsEmpty) throw new ArgumentException("A snapshot needs a nonempty rect.", nameof(rect));
        if (planes.Count == 0) throw new ArgumentException("A snapshot needs at least one plane.", nameof(planes));
        _runner = new(this);
        Rect = rect;
        Planes = Array.AsReadOnly(planes.ToArray());
        _mutate = mutate;
        foreach (int plane in Planes) Dirty.Add(new(rect, plane));
    }

    /// <summary>The rect this command declares for rebuilds.</summary>
    public TileRect Rect { get; }

    /// <summary>The planes on which the command declares its rect.</summary>
    public IReadOnlyList<int> Planes { get; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, _mutate);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);
}
