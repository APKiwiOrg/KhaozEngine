using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal readonly record struct ThemeAtlasRect(int X, int Y, int Width, int Height)
{
    internal int Right => X + Width;
    internal int Bottom => Y + Height;
    internal bool Fits(int width, int height) => width <= Width && height <= Height;

    internal Vector4 Uv(int width, int height) =>
        new((X + 1f) / width, (Y + 1f) / height, (Width - 2f) / width, (Height - 2f) / height);
}

internal sealed class ThemeAtlasPage(int side)
{
    private int _width = Math.Min(32, side), _height = Math.Min(32, side);
    private List<ThemeAtlasRect> _free = [new(0, 0, Math.Min(32, side), Math.Min(32, side))];

    internal int Width { get; private set; }
    internal int Height { get; private set; }

    internal bool TryPlace(ReadOnlySpan<ThemeAtlasRect> cards, Span<ThemeAtlasRect> placements, bool grow,
        int growthBudget = int.MaxValue)
    {
        List<ThemeAtlasRect> previousFree = _free;
        int previousWidth = Width, previousHeight = Height;
        var spaces = new List<ThemeAtlasRect>(_free);
        int width = _width, height = _height;
        while (!Place(spaces, cards, placements))
        {
            if (!grow || width == side && height == side) return false;
            if (width <= height && width < side || height == side)
            {
                int next = Math.Min(side, width * 2);
                spaces.Add(new(width, 0, next - width, height));
                width = next;
            }
            else
            {
                int next = Math.Min(side, height * 2);
                spaces.Add(new(0, height, width, next - height));
                height = next;
            }
            if (Width == 0)
            {
                spaces.Clear();
                spaces.Add(new(0, 0, width, height));
            }
        }
        if (Width * Height - previousWidth * previousHeight > growthBudget)
        {
            _free = previousFree;
            Width = previousWidth;
            Height = previousHeight;
            return false;
        }
        _width = width;
        _height = height;
        return true;
    }

    private bool Place(List<ThemeAtlasRect> spaces, ReadOnlySpan<ThemeAtlasRect> cards, Span<ThemeAtlasRect> placements)
    {
        var free = new List<ThemeAtlasRect>(spaces);
        int width = Width, height = Height;
        for (int i = 0; i < cards.Length; i++)
        {
            ThemeAtlasRect card = cards[i];
            int best = Find(free, card);
            if (best < 0) return false;
            ThemeAtlasRect space = free[best], put = new(space.X, space.Y, card.Width, card.Height);
            free.RemoveAt(best);
            int across = space.Width - put.Width, down = space.Height - put.Height;
            if (across > 0) free.Add(new(put.Right, space.Y, across, across > down ? space.Height : put.Height));
            if (down > 0) free.Add(new(space.X, put.Bottom, across > down ? put.Width : space.Width, down));
            placements[i] = put;
            width = Math.Max(width, put.Right);
            height = Math.Max(height, put.Bottom);
        }
        _free = free;
        Width = width;
        Height = height;
        return true;
    }

    private static int Find(List<ThemeAtlasRect> free, ThemeAtlasRect card)
    {
        int best = -1, waste = int.MaxValue;
        for (int i = 0; i < free.Count; i++)
        {
            ThemeAtlasRect space = free[i];
            int area = space.Width * space.Height;
            if (area >= waste || !space.Fits(card.Width, card.Height)) continue;
            best = i;
            waste = area;
        }
        return best;
    }
}
