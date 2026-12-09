using System;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal static class ContactTerrainBoundaryBaseline
{
    private static readonly (int Feature, double MinX)[] Entries =
    [
        (0, 0), (1, 0), (2, 1), (3, 1), (4, 2),
        (5, 2), (6, 3), (7, 3), (8, 4), (9, 4),
        (10, 0), (11, 0), (12, 1), (13, 1), (14, 2),
        (15, 2), (16, 3), (17, 3), (18, 4), (19, 4),
        (20, 0), (21, 0), (22, 1), (23, 1), (24, 2),
        (25, 2), (26, 3), (27, 3), (28, 4), (29, 4),
    ];

    internal static ReadOnlySpan<(int Feature, double MinX)> Features => Entries;
}
