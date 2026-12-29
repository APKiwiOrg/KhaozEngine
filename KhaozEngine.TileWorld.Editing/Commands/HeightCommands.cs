using System;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>Writes a rectangle of corner heights over loaded regions.</summary>
public sealed class SetCornerHeightsCommand : TileCommandBase, ITileEngineCommand
{
    readonly TileEditRunner _runner;
    readonly TileRect _cornerRect;
    readonly int _plane;
    readonly short[] _newCm;

    /// <summary>Creates the write, with one new height per corner of the rect in row-major order (z outer).</summary>
    public SetCornerHeightsCommand(TileRect cornerRect, int plane, short[] newCm)
        : base("Set heights")
    {
        ArgumentNullException.ThrowIfNull(newCm);
        int expected = cornerRect.IsEmpty ? 0 : cornerRect.Width * cornerRect.Height;
        if (newCm.Length != expected)
            throw new ArgumentException(
                $"the corner rect covers {expected} corners, {newCm.Length} heights were given.", nameof(newCm));
        _runner = new(this);
        _cornerRect = cornerRect;
        _plane = plane;
        // Copied, so a caller reusing its scratch buffer for the next brush stroke cannot rewrite what this
        // command will replay on redo.
        _newCm = (short[])newCm.Clone();
        if (!cornerRect.IsEmpty)
            Dirty.Add(new TileDirtyRect(
                TileRect.FromCorners(cornerRect.X - 1, cornerRect.Z - 1, cornerRect.X1 - 1, cornerRect.Z1 - 1),
                plane));
    }

    /// <summary>Corners the rect covers, whether or not the world holds a region for each of them.</summary>
    public int CornerCount => _cornerRect.IsEmpty ? 0 : _cornerRect.Width * _cornerRect.Height;

    /// <summary>Corners the last <see cref="Apply"/> actually wrote, which is below <see cref="CornerCount"/>
    /// when the rect reached space no region holds, so a tool can report how much of a brush or an imported
    /// heightmap fell outside the world. Zero before the first apply.</summary>
    public int WrittenCount { get; private set; }

    /// <inheritdoc/>
    public override void Apply(TileWorldDocument doc) => _runner.Apply(doc, Write);

    /// <inheritdoc/>
    public override void Revert(TileWorldDocument doc) => _runner.Revert(doc);

    void Write(TileWorldDocument doc)
    {
        WrittenCount = 0;
        if (_cornerRect.IsEmpty) return;
        int i = 0;
        for (int z = _cornerRect.Z; z < _cornerRect.Z1; z++)
            for (int x = _cornerRect.X; x < _cornerRect.X1; x++, i++)
                if (doc.TrySetCornerHeightCm(x, z, _plane, _newCm[i])) WrittenCount++;
    }
}
