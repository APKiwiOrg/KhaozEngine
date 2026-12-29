using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Render3D;

internal static class WaterOpticsTriangleParityCases
{
    internal readonly record struct Input(Vector2 Size, int Columns, int Rows,
        WaterOpticsTriangle[] Triangles, WaterOpticsRectangle[] Rectangles);

    internal static Input Grid(int width, int height, bool cutTiles)
    {
        var random = new Random(451);
        var vertices = new Vector3[width + 1, height + 1];
        for (int z = 0; z <= height; z++)
        for (int x = 0; x <= width; x++)
            vertices[x, z] = new(x, random.Next(-64, 65) * (1f / 2048), z);

        var triangles = new List<WaterOpticsTriangle>();
        for (int z = 0; z < height; z++)
        for (int x = 0; x < width; x++)
        {
            Vector3 sw = vertices[x, z], se = vertices[x + 1, z];
            Vector3 nw = vertices[x, z + 1], ne = vertices[x + 1, z + 1];
            if (cutTiles && (x + z) % 3 == 0)
            {
                Vector3 split = (sw + se) * .5f;
                Vector3 center = (sw + ne) * .5f;
                triangles.Add(new(sw, split, center));
                triangles.Add(new(split, se, center));
                triangles.Add(new(se, ne, center));
                triangles.Add(new(sw, center, nw));
                triangles.Add(new(center, ne, nw));
            }
            else if ((x + z) % 2 == 0)
            {
                triangles.Add(new(sw, se, ne));
                triangles.Add(new(sw, ne, nw));
            }
            else
            {
                triangles.Add(new(sw, se, nw));
                triangles.Add(new(se, ne, nw));
            }
        }
        var size = new Vector2(width, height);
        return new(size, width + 1, height + 1, [.. triangles], [new(Vector2.Zero, size)]);
    }

    internal static Input Case(string name) => name switch
    {
        "cut-grid" => Grid(5, 4, cutTiles: true),
        "equal-edge" => Edge(0f),
        "last-bit-edge" => Edge(MathF.BitIncrement(.25f) - .25f),
        "reversed-last-bit-edge" => Edge(MathF.BitIncrement(.25f) - .25f, reverse: true),
        "over-budget-edge" => Edge(.001f),
        "just-over-budget-strips" => Strips(MathF.ScaleB(-1f, -65)),
        "just-under-budget-strips" => Strips(MathF.ScaleB(-1f, -64)),
        "point-contact" => PointContact(),
        "overlap-equal-planes" => Overlap(.25f, false),
        "overlap-distinct-planes" => Overlap(.25001f, false),
        "overlap-before-gap" => Overlap(.25001f, true),
        "one-ulp-gap" => Gap(false),
        "gap-before-sampler-error" => Gap(true),
        "thin" => Wide(new(1f, MathF.ScaleB(1f, -40)), .25f),
        "subnormal-edge-jump" => new(Vector2.One, 1, 1, WaterOpticsSubnormalBed.Triangles(), [new(Vector2.Zero, Vector2.One)]),
        "subnormal" => Wide(new(MathF.ScaleB(1f, -147)), float.Epsilon),
        "subnormal-and-largest" => MixedCoordinates(),
        "largest-sloped" => Wide(new(float.MaxValue), .25f),
        "subnormal-constant" => SlopedQuad(MathF.ScaleB(1f, -126), MathF.BitIncrement(MathF.ScaleB(1f, -126))),
        "numerator-overflow" => NarrowDiagonal(MathF.ScaleB(1f, 64), 1),
        "division-overflow" => NarrowDiagonal(MathF.ScaleB(1f, 60), MathF.ScaleB(1f, -120)),
        "sum-overflow" => SlopedQuad(float.MaxValue, float.MaxValue / 2),
        "sampler-ceiling" => SlopedQuad(0, 1024),
        "inside-fast-denominator" => Wide(new(1f, MathF.ScaleB(1f, -62)), 0),
        "outside-fast-denominator" => Wide(new(1f, MathF.ScaleB(1f, -63)), 0),
        "inside-fast-numerator" => Wide(new(MathF.ScaleB(1f, 62), 1f), 0),
        "outside-fast-numerator" => Wide(new(MathF.ScaleB(1f, 63), 1f), 0),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static Input Edge(float jump, bool reverse = false)
    {
        var sw = new Vector3(0, .25f, 0);
        var se = new Vector3(1, .25f, 0);
        var ne = new Vector3(1, .25f, 1);
        var nw = new Vector3(0, .26f, 1);
        var shift = new Vector3(0, jump, 0);
        WaterOpticsTriangle upper = reverse ? new(nw, ne + shift, sw + shift) : new(sw + shift, ne + shift, nw);
        return new(Vector2.One, 3, 5, [new(sw, se, ne), upper],
            [new(Vector2.Zero, Vector2.One)]);
    }

    private static Input Strips(float lastDepth)
    {
        var size = new Vector2(3, 1);
        var left = Quad(Vector2.Zero, Vector2.One, .0001f);
        var middle = Quad(new(1, 0), new(2, 1), BitConverter.UInt32BitsToSingle(0xABB1C433));
        var right = Quad(new(2, 0), size, lastDepth);
        return new(size, 1, 1, [.. left, .. middle, .. right], [new(Vector2.Zero, size)]);
    }

    private static Input PointContact()
    {
        var size = new Vector2(2);
        WaterOpticsTriangle[] left = Quad(Vector2.Zero, Vector2.One, .25f);
        WaterOpticsTriangle[] right = Quad(Vector2.One, size, MathF.BitIncrement(.25f));
        return new(size, 3, 3, [.. left, .. right],
            [new(Vector2.Zero, Vector2.One), new(Vector2.One, size)]);
    }

    private static Input Overlap(float depth, bool hole)
    {
        Input square = Wide(Vector2.One, 0);
        Vector3 a = new(0, .25f, 0), b = new(1, .25f, 0), c = new(1, .25f, 1);
        WaterOpticsTriangle lower = new(a, b, c);
        WaterOpticsTriangle upper = new(a, c, new(0, .25f, 1));
        WaterOpticsTriangle overlapping = new(new(.125f, depth, .125f), new(.875f, depth, .125f), new(.75f, depth, .5f));
        return square with { Triangles = hole ? [lower, overlapping] : [lower, upper, overlapping] };
    }

    private static Input Gap(bool alsoUnrepresentable)
    {
        var size = new Vector2(4, 4);
        var leftEnd = new Vector2(2, 4);
        var rightStart = new Vector2(MathF.BitIncrement(leftEnd.X), 0);
        WaterOpticsTriangle[] left = Quad(Vector2.Zero, leftEnd, 0);
        WaterOpticsTriangle[] right = Quad(rightStart, size, alsoUnrepresentable ? float.MaxValue : 0);
        if (alsoUnrepresentable)
            right[1] = right[1] with { C = new(right[1].C.X, -float.MaxValue, right[1].C.Z) };
        return new(size, 4, 4, [.. left, .. right],
            [new(new(0, 2), size), new(Vector2.Zero, size)]);
    }

    private static Input Wide(Vector2 size, float rise)
    {
        WaterOpticsTriangle[] triangles = Quad(Vector2.Zero, size, .25f);
        Vector3 sw = triangles[0].A;
        Vector3 nw = triangles[1].C;
        triangles[0] = triangles[0] with { A = new(sw.X, sw.Y - rise, sw.Z) };
        triangles[1] = triangles[1] with
        {
            A = triangles[0].A, C = new(nw.X, nw.Y - rise, nw.Z)
        };
        if (rise == float.Epsilon)
            triangles = Quad(Vector2.Zero, size, rise);
        return new(size, 3, 5, triangles, [new(Vector2.Zero, size)]);
    }

    private static Input MixedCoordinates()
    {
        var size = new Vector2(float.MaxValue, 1);
        WaterOpticsTriangle[] triangles = Quad(Vector2.Zero, size, .25f);
        float split = float.Epsilon;
        WaterOpticsTriangle small = new(new(0, .25f, 0), new(split, .25f, 0), new(0, .25f, 1));
        return new(size, 3, 5, [.. triangles, small], [new(Vector2.Zero, size)]);
    }

    private static Input SlopedQuad(float left, float right)
    {
        var sw = new Vector3(0, left, 0);
        var se = new Vector3(1, right, 0);
        var ne = new Vector3(1, right, 1);
        var nw = new Vector3(0, left, 1);
        return new(Vector2.One, 1, 1, [new(sw, se, ne), new(sw, ne, nw)], [new(Vector2.Zero, Vector2.One)]);
    }

    private static Input NarrowDiagonal(float span, float height)
    {
        // The determinant is span * height, but the numerator bound includes terms of span squared.
        WaterOpticsTriangle triangle = new(Vector3.Zero, new(span, .25f, span), new(0, 0, height));
        WaterOpticsRectangle certificate = new(new(0, height / 2), new(height / 4, height * .75f));
        return new(new(span), 1, 1, [triangle], [certificate]);
    }

    private static WaterOpticsTriangle[] Quad(Vector2 lo, Vector2 hi, float depth)
    {
        Vector3 sw = new(lo.X, depth, lo.Y), se = new(hi.X, depth, lo.Y);
        Vector3 nw = new(lo.X, depth, hi.Y), ne = new(hi.X, depth, hi.Y);
        return [new(sw, se, ne), new(sw, ne, nw)];
    }
}
