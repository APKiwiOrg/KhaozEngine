using System;

namespace KhaozEngine.TileWorld;

internal static class TileWorldRowReader
{
    internal static void ReadCorners(TileWorldDocument doc, TileRect rect, int plane, Span<short> heights)
    {
        doc.RequirePlane(plane);
        if (rect.Height <= 0 || rect.Width == 0) return;
        if (rect.Width > 0 && (long)rect.Width * rect.Height <= heights.Length)
        {
            TileLiveHeightQueries.ReadCorners(doc, rect, plane, heights);
            return;
        }
        int lift = plane * doc.PlaneHeightCm;
        for (int row = 0; row < rect.Height; row++)
            ReadCornerRow(doc, rect.X, rect.Z + row, plane, lift, heights.Slice(row * rect.Width, rect.Width));
    }

    internal static void ReadCornerRow(TileWorldDocument doc, int x, int z, int plane, Span<short> heights)
    {
        if (!heights.IsEmpty)
            ReadCorners(doc, new TileRect(x, z, heights.Length, 1), plane, heights);
    }

    private static void ReadCornerRow(TileWorldDocument doc, int x, int z, int plane, int lift, Span<short> heights)
    {
        var runs = new RowRuns(x, z, heights.Length);
        while (runs.MoveNext())
        {
            var target = heights.Slice(runs.Offset, runs.Length);
            if (doc.GetRegion(runs.Region) is { } region)
                ReadOwnedCorners(region, plane, lift, runs.Index, target);
            else
                for (int i = 0; i < target.Length; i++)
                    target[i] = doc.CornerHeightCm(runs.X + i, z, plane);
        }
    }

    private static void ReadOwnedCorners(TileRegion region, int plane, int lift, int index, Span<short> target)
    {
        if (region.Plane(plane).Heights is { } heights)
        {
            CopyLayer(heights, index, target);
        }
        else if (region.Plane(0).Heights is { } ground)
        {
            using var read = ground.Read();
            var source = LayerRow(read.Values, index, target.Length);
            for (int i = 0; i < target.Length; i++)
                target[i] = TileWorldDocument.LiftByCm(source[i], lift);
        }
        else
        {
            target.Fill(TileWorldDocument.LiftByCm(0, lift));
        }
    }

    internal static bool HasAuthoredHeights(TileWorldDocument doc, TileRect rect, int plane)
    {
        doc.RequirePlane(plane);
        for (int row = 0; row < rect.Height; row++)
        {
            int z = rect.Z + row;
            var runs = new RowRuns(rect.X, z, rect.Width);
            while (runs.MoveNext())
            {
                if (doc.GetRegion(runs.Region) is { } region)
                {
                    if (region.Plane(plane).Heights is not null) return true;
                }
                else
                {
                    for (int i = 0; i < runs.Length; i++)
                        if (doc.IsCornerHeightAuthored(runs.X + i, z, plane)) return true;
                }
            }
        }
        return false;
    }

    internal static void ReadTiles<T>(TileWorldDocument doc, TileRect rect, int plane,
        Func<TilePlaneData, TileLayer<T>?> select, Span<T> tiles) where T : unmanaged, IEquatable<T>
    {
        doc.RequirePlane(plane);
        for (int row = 0; row < rect.Height; row++)
        {
            var target = tiles.Slice(row * rect.Width, rect.Width);
            var runs = new RowRuns(rect.X, rect.Z + row, rect.Width);
            while (runs.MoveNext())
            {
                var slice = target.Slice(runs.Offset, runs.Length);
                if (doc.GetRegion(runs.Region) is { } region && select(region.Plane(plane)) is { } layer)
                    CopyLayer(layer, runs.Index, slice);
                else
                    slice.Clear();
            }
        }
    }

    private static void CopyLayer<T>(TileLayer<T> layer, int index, Span<T> target) where T : unmanaged, IEquatable<T>
    {
        using var read = layer.Read();
        LayerRow(read.Values, index, target.Length).CopyTo(target);
    }

    private static ReadOnlySpan<T> LayerRow<T>(ReadOnlySpan<T> values, int index, int length)
    {
        if (index + length > values.Length) throw new IndexOutOfRangeException();
        return values.Slice(index, length);
    }

    private struct RowRuns(int x, int z, int width)
    {
        private int _next;
        internal int Offset { get; private set; }
        internal int Length { get; private set; }
        internal int X => x + Offset;
        internal RegionCoord Region { get; private set; }
        internal int Index { get; private set; }

        internal bool MoveNext()
        {
            if (_next == width) return false;
            Offset = _next;
            int worldX = X;
            int localX = RegionCoord.FloorMod(worldX, TileRegion.Size);
            Region = RegionCoord.Of(worldX, z);
            Index = TilePlaneData.Index(localX, RegionCoord.FloorMod(z, TileRegion.Size));
            Length = Math.Min(width - Offset, TileRegion.Size - localX);
            _next += Length;
            return true;
        }
    }
}
