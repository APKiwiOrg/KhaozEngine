using System;

namespace KhaozEngine.TileWorld.Editing;

internal static class TileHeightArea
{
    internal static int SampleCount(TileRect cornerRect, int margin = 0)
    {
        if (cornerRect.IsEmpty) return 0;
        long width = cornerRect.Width + 2L * margin, height = cornerRect.Height + 2L * margin;
        long count = width * height;
        if (count > Array.MaxLength)
            throw new ArgumentOutOfRangeException(nameof(cornerRect), cornerRect, "The height samples exceed the array length limit.");
        return (int)count;
    }

    internal static TileRect DirtyRect(TileRect cornerRect) =>
        TileRect.FromWideCorners((long)cornerRect.X - 1, (long)cornerRect.Z - 1, cornerRect.X1 - 1L, cornerRect.Z1 - 1L);
}
