using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TileWaterBodies cuts of a mask, whole and by component, over a payload of X-fast masks.</summary>
internal static class WaterMaskOracle
{
    internal const int CoverOperation = 1;

    internal readonly record struct Rect(int X, int Z, int Width, int Height);

    internal readonly record struct Cell(int X, int Z);

    internal static TileCommand[] Cases() =>
    [
        Case(21001, Bare(0, 0), Bare(3, 0), Bare(0, 3), Rows("...", "..."), Rows("####", "####"), Rows("....", "...#", "....")),
        Case(21002,
            Rows(".##...", ".##...", ".###..", ".##...", "..##..", "...#.."),
            Rows("..#..", ".###.", "#####", ".###.", "..#.."),
            Rows("##.", "...", "##."),
            Rows("##.##", "##.##", "#####", "##.##")),
        Case(21003,
            Rows("#.#.#"),
            Rows("....#", "#...#", "#..##"),
            Rows("#..#.", "##.#.", "...#.", "#..##")),
        Case(21004,
            Rows("#.#", "#.#", "###"),
            Rows("#.#.#", "#...#", "#####"),
            Rows("#.#.#", "#.###", "###.."),
            Rows("#####", "....#", "###.#", "#...#", "#####")),
        Case(21005,
            Rows("####", "#..#", "####"),
            Rows("#####", "#...#", "#.#.#", "#...#", "#####"),
            Rows("..#", "#.."),
            Rows("#.#", ".#.", "#.#")),
        Case(21006, Rows(".##..", "...#.", "..#..")),
        Case(21007, Rows(".##..", "..##.", "..#..")),
    ];

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        if (LatticeOracle.Next(input, ref at) != CoverOperation) throw new InvalidOperationException();
        var rows = new List<TileRow>();
        for (int masks = LatticeOracle.Next(input, ref at); masks > 0; masks--)
        {
            bool[,] mask = ReadMask(input, ref at);
            AddRectangles(rows, [Rectangles(mask)]);
            rows.Add(new(6, TileFieldType.U32, 0));

            Rect[][] bodies = Components(mask);
            AddRectangles(rows, bodies);
            rows.Add(new(6, TileFieldType.U32, (uint)bodies.Length));
            for (int body = 0, offset = 0; body < bodies.Length; offset += bodies[body++].Length)
            {
                rows.Add(new(7, TileFieldType.U32, (uint)offset));
                rows.Add(new(8, TileFieldType.U32, (uint)bodies[body].Length));
            }
        }
        return rows.ToArray();
    }

    private static bool[,] ReadMask(in TileCommand input, ref int at)
    {
        int width = LatticeOracle.Next(input, ref at), height = LatticeOracle.Next(input, ref at);
        var mask = new bool[width, height];
        for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
                mask[x, z] = LatticeOracle.Next(input, ref at) != 0;
        return mask;
    }

    internal static void AddRectangles(List<TileRow> rows, Rect[][] bodies)
    {
        int count = 0;
        for (int body = 0; body < bodies.Length; body++) count += bodies[body].Length;
        rows.Add(new(1, TileFieldType.U32, (uint)count));
        for (int body = 0; body < bodies.Length; body++)
            for (int i = 0; i < bodies[body].Length; i++)
            {
                Rect rect = bodies[body][i];
                rows.Add(new(2, TileFieldType.I32, (uint)rect.X));
                rows.Add(new(3, TileFieldType.I32, (uint)rect.Z));
                rows.Add(new(4, TileFieldType.I32, (uint)rect.Width));
                rows.Add(new(5, TileFieldType.I32, (uint)rect.Height));
            }
    }

    internal static Rect[][] Components(bool[,] mask)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var seen = new bool[w, h];
        var scratch = new bool[w, h];
        var cells = new List<Cell>();
        var frontier = new Stack<Cell>();
        var result = new List<Rect[]>();

        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++)
            {
                if (!mask[x, z] || seen[x, z]) continue;

                cells.Clear();
                frontier.Clear();
                seen[x, z] = true;
                frontier.Push(new(x, z));
                while (frontier.Count > 0)
                {
                    Cell c = frontier.Pop();
                    cells.Add(c);
                    scratch[c.X, c.Z] = true;
                    Visit(mask, seen, frontier, c.X - 1, c.Z, w, h);
                    Visit(mask, seen, frontier, c.X + 1, c.Z, w, h);
                    Visit(mask, seen, frontier, c.X, c.Z - 1, w, h);
                    Visit(mask, seen, frontier, c.X, c.Z + 1, w, h);
                }

                result.Add(Rectangles(scratch));
                for (int i = 0; i < cells.Count; i++) scratch[cells[i].X, cells[i].Z] = false;
            }

        return result.ToArray();
    }

    private static Rect[] Rectangles(bool[,] mask)
    {
        int w = mask.GetLength(0), h = mask.GetLength(1);
        var rects = new List<Rect>();
        var open = new List<int>();
        var next = new List<int>();

        for (int z = 0; z < h; z++)
        {
            next.Clear();
            int x = 0;
            while (x < w)
            {
                if (!mask[x, z]) { x++; continue; }
                int start = x;
                while (x < w && mask[x, z]) x++;
                int width = x - start;

                int match = -1;
                for (int i = 0; i < open.Count; i++)
                {
                    Rect candidate = rects[open[i]];
                    if (candidate.X == start && candidate.Width == width) { match = i; break; }
                }

                if (match >= 0)
                {
                    int index = open[match];
                    rects[index] = rects[index] with { Height = rects[index].Height + 1 };
                    open.RemoveAt(match);
                    next.Add(index);
                }
                else
                {
                    rects.Add(new(start, z, width, 1));
                    next.Add(rects.Count - 1);
                }
            }
            (open, next) = (next, open);
        }

        return rects.ToArray();
    }

    private static void Visit(bool[,] mask, bool[,] seen, Stack<Cell> frontier, int x, int z, int w, int h)
    {
        if (x < 0 || x >= w || z < 0 || z >= h || !mask[x, z] || seen[x, z]) return;
        seen[x, z] = true;
        frontier.Push(new(x, z));
    }

    private static uint[] Bare(int width, int height) => MapOracle.Join([[(uint)width, (uint)height], new uint[width * height]]);

    /// <summary>A mask drawn row by row from z 0, with # for a covered cell.</summary>
    private static uint[] Rows(params string[] rows)
    {
        uint[] mask = Bare(rows[0].Length, rows.Length);
        for (int z = 0, at = 2; z < rows.Length; z++)
            for (int x = 0; x < rows[z].Length; x++) mask[at++] = rows[z][x] == '#' ? 1u : 0u;
        return mask;
    }

    private static TileCommand Case(uint step, params uint[][] masks) =>
        TileOracleInput.Water(step, LatticeOracle.Payload(CoverOperation, masks, new uint[0]));
}
