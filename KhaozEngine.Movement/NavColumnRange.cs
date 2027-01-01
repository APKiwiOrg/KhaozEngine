namespace KhaozEngine.Movement;

/// <summary>A rectangle of columns, with the last ones in it.</summary>
internal readonly record struct NavColumnRange(int X0, int X1, int Z0, int Z1)
{
    internal int Width => X1 - X0 + 1;
    internal int Height => Z1 - Z0 + 1;
}
