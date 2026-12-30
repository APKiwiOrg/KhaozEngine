using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapMembershipPointCutTests
{
    [Fact]
    public void PointComparisonsGrowWithThePartsAlongAParentChain()
    {
        int small = Ask(32);
        int large = Ask(64);
        Assert.InRange(large, 1, 3 * small);

        static int Ask(int count)
        {
            var spaces = Enumerable.Range(0, 2 * count - 1).Select(i => Space(i, i - 1)).ToArray();
            var parts = spaces.Where((_, i) => i % 2 == 0)
                .Select(space => new MapMembershipPart(space, space.Id, default, null)).ToArray();
            var input = new Forest(spaces, parts);
            var scratch = AskPoint(input);
            Assert.Equal(MapMembershipStatus.Resolved, scratch.Status);
            Assert.Equal(spaces[^1], scratch.Selected!.Value.Space);
            return input.Comparisons + scratch.CutComparisons;
        }
    }

    [Theory]
    [InlineData(431)]
    [InlineData(901)]
    public void IndexedPointPreservesTheOrderedCutsAndRefusals(int seed)
    {
        var random = new Random(seed);
        for (int trial = 0; trial < 400; trial++)
        {
            int count = random.Next(5, 17);
            var spaces = Enumerable.Range(0, count).Select(i => Space(i, random.Next(-1, i),
                random.Next(3) == 0 ? random.Next(-1, i) : -1)).ToArray();
            if (trial % 3 == 0)
                for (int j = 0; j < trial % 4; j++)
                {
                    int row = random.Next(count);
                    spaces[row] = spaces[row] with { AliasOf = new($"missing-{j}", default) };
                }
            var parts = Enumerable.Range(0, 2 * count).Select(i =>
            {
                var space = spaces[random.Next(count)];
                int low = random.Next(-3, 3);
                return new MapMembershipPart(space, spaces[random.Next(count)].Id, new(low, 1),
                    random.Next(4) == 0 ? null : new MapExactValue(random.Next(low + 1, 5), 1),
                    LowerSource: i, UpperSource: i);
            }).ToArray();
            var input = new Forest(spaces, parts) { PruneAncestors = trial % 2 == 0 };
            var scratch = new MapMembershipPointScratch(parts.Length, 1);
            foreach (int level in new[] { 0, 1, 0 })
            {
                var height = new MapExactValue(level, 1);
                var expected = Capture(() => Pairs(input, height));
                var actual = Capture(() =>
                {
                    MapMembershipPointKernel.Query(input, height, scratch);
                    return (scratch.Status, scratch.Included.Take(scratch.IncludedCount)
                        .Where((_, index) => !scratch.Removed[index]).ToArray());
                });
                Assert.Equal(expected.Error, actual.Error);
                Assert.Equal(expected.Status, actual.Status);
                Assert.Equal(expected.Included, actual.Included);
            }
        }
    }

    static (string? Error, MapMembershipStatus Status, MapMembershipPart[] Included) Capture(
        Func<(MapMembershipStatus Status, MapMembershipPart[] Included)> ask)
    {
        try
        {
            var (status, included) = ask();
            return (null, status, included);
        }
        catch (MapDocumentException error)
        {
            return (error.RecordId, default, []);
        }
    }

    static (MapMembershipStatus, MapMembershipPart[]) Pairs(Forest input, MapExactValue height)
    {
        var parts = input.Parts;
        var kept = new List<MapMembershipPart>();
        foreach (var target in parts.Where(part => Contains(part, height)))
        {
            var cuts = parts.Where(child => target.Owner != child.Owner && input.Ancestor(target.Space.Id, child.Space.Id))
                .OrderBy(child => child.Lower).ThenBy(child => child.Space.Id, StringComparer.Ordinal).ToArray();
            var lower = target.Lower;
            var upper = target.Upper;
            MapMembershipPart? lowCut = null, highCut = null;
            bool removed = false;
            foreach (var cut in cuts)
            {
                if (cut.Upper is { } end && end.CompareTo(lower) <= 0) continue;
                if (upper is { } top && cut.Lower.CompareTo(top) >= 0) break;
                if (cut.Lower.CompareTo(height) > 0)
                {
                    upper = cut.Lower;
                    highCut = cut;
                    break;
                }
                if (Contains(cut, height))
                {
                    removed = true;
                    break;
                }
                lower = cut.Upper!.Value;
                lowCut = cut;
            }
            if (!removed && kept.All(part => part.Owner != target.Owner))
                kept.Add(input.Carve(target, lower, upper, lowCut, highCut));
        }
        if (input.PruneAncestors)
        {
            var ancestors = kept.SelectMany(part => input.Ancestors(part.Space).Skip(1).Select(input.Owner)).ToHashSet();
            kept.RemoveAll(part => ancestors.Contains(part.Owner));
        }
        return (kept.Count switch
        {
            0 => MapMembershipStatus.Outside,
            1 => MapMembershipStatus.Resolved,
            _ => MapMembershipStatus.Ambiguous
        }, kept.ToArray());
    }

    static bool Contains(MapMembershipPart part, MapExactValue height) =>
        part.Lower.CompareTo(height) <= 0 && (part.Upper is not { } end || end.CompareTo(height) > 0);

    static MapSpaceDoc Space(int row, int parent, int alias = -1) =>
        new($"space-{row}", MapSpaceKind.Cave, parent >= 0 ? new($"space-{parent}", default) : null,
            alias >= 0 ? new($"space-{alias}", default) : null, [], [], [], []);

    static MapMembershipPointScratch AskPoint(Forest input)
    {
        var scratch = new MapMembershipPointScratch(input.Parts.Length, 1);
        MapMembershipPointKernel.Query(input, default, scratch);
        return scratch;
    }

    sealed class Forest(MapSpaceDoc[] spaces, MapMembershipPart[] parts) : IMapMembershipPointInput
    {
        readonly Dictionary<string, MapSpaceDoc> _spaces = spaces.ToDictionary(space => space.Id, StringComparer.Ordinal);
        internal MapMembershipPart[] Parts => parts;
        internal int Comparisons { get; private set; }
        public MapPrismDomain[] Prisms { get; } = [null!];
        public int CandidateCount => Parts.Length;
        public int PortalCount => 0;
        public int MaxDepth => 0;
        public bool PruneAncestors { get; init; }
        public MapMembershipStatus FailureStatus => MapMembershipStatus.Resolved;
        public MapMembershipPart? Portal(int index) => null;
        public MapMembershipPart? Candidate(int index) => Parts[index];
        public void ValidatePrism(int index) { }
        public string PrismOwner(int index) => "unused-prism";
        public string PrismParent(int index) => spaces[^1].Id;
        public bool PrismContains(int index) => false;
        public (MapExactValue Lower, MapExactValue Upper) PrismHeights(int index) => throw new NotSupportedException();
        public MapMembershipPart Child(int prism, int parentIndex, MapMembershipPart parent, MapExactValue lower,
            MapExactValue upper, bool parentLow, bool parentHigh) => throw new NotSupportedException();
        public int Direction(MapMembershipPart part, bool upper) => throw new NotSupportedException();
        public bool Ancestor(string ancestor, string child)
        {
            Comparisons++;
            return Ancestors(_spaces[child]).Skip(1).Any(space => Owner(space) == ancestor);
        }
        public MapMembershipSpaceTree SpaceTree() => new(spaces);
        public IReadOnlyList<MapSpaceDoc> Ancestors(MapSpaceDoc space)
        {
            var path = new List<MapSpaceDoc> { space };
            while (space.Parent is { } parent)
            {
                space = Find(parent);
                path.Add(space);
            }
            return path;
        }
        public string Owner(MapSpaceDoc space)
        {
            while (space.AliasOf is { } alias) space = Find(alias);
            return space.Id;
        }
        MapSpaceDoc Find(MapRecordRef reference) => _spaces.TryGetValue(reference.Id, out var space) ? space :
            throw new MapDocumentException(MapDocumentRefusal.ReferenceMissing, "Missing space.") { RecordId = reference.Id };
        public MapMembershipPart Carve(MapMembershipPart part, MapExactValue lower, MapExactValue? upper,
            MapMembershipPart? lowCut, MapMembershipPart? highCut) => part with
            { Lower = lower, Upper = upper, LowerSource = lowCut?.UpperSource ?? part.LowerSource,
                UpperSource = highCut?.LowerSource ?? part.UpperSource };
    }
}
