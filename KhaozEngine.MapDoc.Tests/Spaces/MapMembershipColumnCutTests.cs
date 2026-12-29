using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipColumnCutTests
{
    [Fact]
    public void ColumnComparisonsGrowWithPartsAlongAParentChain()
    {
        int small = Ask(32);
        int large = Ask(64);
        Assert.InRange(large, 1, 3 * small);

        static int Ask(int count)
        {
            var spaces = Enumerable.Range(0, count).Select(i => Space(i, i - 1, -1)).ToArray();
            var raw = spaces.Select((space, i) => Part(space.Id, space.Id, i, 0, 1)).ToList();
            var (cuts, pieces) = Carve(spaces, raw);
            Assert.Equal(raw[^1], Assert.Single(pieces));
            return cuts.Comparisons;
        }
    }

    [Theory]
    [InlineData(679)]
    [InlineData(385)]
    public void IndexedColumnsMatchTheOrderedPairs(int seed)
    {
        var random = new Random(seed);
        for (int trial = 0; trial < 300; trial++)
        {
            int count = random.Next(5, 16);
            var spaces = Enumerable.Range(0, count).Select(i => Space(i, random.Next(-1, i),
                random.Next(3) == 0 ? random.Next(-1, i) : -1)).ToArray();
            var rows = spaces.ToDictionary(space => space.Id);
            var raw = Enumerable.Range(0, 2 * count).Select(i =>
            {
                var space = spaces[random.Next(count)];
                int low = random.Next(-4, 4);
                return Part(space.Id, Owner(space), i, low, random.Next(4) == 0 ? null : random.Next(low + 1, 7));
            }).ToList();

            var (_, pieces) = Carve(spaces, raw);
            Assert.Equal(raw.SelectMany(Pairs), pieces);

            IEnumerable<MapSpaceBoundsPart> Pairs(MapSpaceBoundsPart part)
            {
                var cursor = part.Lower;
                var boundary = part.LowerBoundary!;
                var cuts = raw.Where(cut => cut.Owner != part.Owner && Ancestor(part.SpaceId, cut.SpaceId))
                    .OrderBy(cut => cut.Lower).ThenBy(cut => cut.SpaceId, StringComparer.Ordinal);
                foreach (var cut in cuts)
                {
                    if (cut.Upper is { } end && end.CompareTo(cursor) <= 0) continue;
                    if (part.Upper is { } top && cut.Lower.CompareTo(top) >= 0) break;
                    if (cut.Lower.CompareTo(cursor) > 0)
                        yield return part with
                        {
                            Lower = cursor, LowerBoundaryId = boundary.OwnerId, LowerBoundary = boundary,
                            Upper = cut.Lower, UpperBoundaryId = cut.LowerBoundaryId, UpperBoundary = cut.LowerBoundary
                        };
                    if (cut.Upper is not { } high) yield break;
                    cursor = high;
                    boundary = cut.UpperBoundary!;
                }
                if (part.Upper is not { } upper || cursor.CompareTo(upper) < 0)
                    yield return part with { Lower = cursor, LowerBoundaryId = boundary.OwnerId, LowerBoundary = boundary };
            }

            bool Ancestor(string ancestor, string child)
            {
                var row = rows[child];
                while (row.Parent is { } parent)
                {
                    row = rows[parent.Id];
                    if (Owner(row) == ancestor) return true;
                }
                return false;
            }

            string Owner(MapSpaceDoc row)
            {
                while (row.AliasOf is { } alias) row = rows[alias.Id];
                return row.Id;
            }
        }
    }

    static (MapMembershipColumnCuts, List<MapSpaceBoundsPart>) Carve(MapSpaceDoc[] spaces, List<MapSpaceBoundsPart> parts)
    {
        var cuts = new MapMembershipColumnCuts(new MapMembershipSpaceTree(spaces), parts);
        var pieces = new List<MapSpaceBoundsPart>();
        foreach (var part in parts) cuts.Carve(null!, part, pieces.Add);
        return (cuts, pieces);
    }

    static MapSpaceBoundsPart Part(string space, string owner, int rank, int lower, int? upper)
    {
        string lowId = $"lower-{rank}", highId = $"upper-{rank}";
        return new(space, owner, new(lower, 1), upper is int end ? new MapExactValue(end, 1) : null, lowId, highId, false)
        {
            LowerBoundary = new(lowId, "floor", ""),
            UpperBoundary = new(highId, "ceiling", "")
        };
    }

    static MapSpaceDoc Space(int row, int parent, int alias) =>
        new($"space-{row}", MapSpaceKind.Cave, parent >= 0 ? new($"space-{parent}", default) : null,
            alias >= 0 ? new($"space-{alias}", default) : null, [], [], [], []);
}
