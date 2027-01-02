using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

public sealed class MapCellBlockTests
{
    static readonly MapPatchKey Key = new("ground", -2, 3);

    [Theory]
    [InlineData("full", 1)]
    [InlineData("hole", 24)]
    [InlineData("stairs", 64)]
    [InlineData("end of a row and start of the next", 2)]
    [InlineData("backwards", 4096)]
    [InlineData("repeated", 3)]
    [InlineData("none", 0)]
    public void Blocks_CoverTheCellsAndNothingElse(string shape, int count)
    {
        int[] cells = Cells(shape);
        var blocks = MapSurfaceRanges.Blocks(Key, cells).ToArray();
        Assert.Equal(count, blocks.Length);
        var covered = blocks.SelectMany(b => from z in Range(b.MinZ, b.MaxZExclusive) from x in Range(b.MinX, b.MaxXExclusive) select (x, z));
        Assert.Equal(cells.Select(c => (Key.SlotX * 64 + c % 64, Key.SlotZ * 64 + c / 64)).ToHashSet(), covered.ToHashSet());
    }

    /// <summary>The window finds a room by the bounds of all its cells, turned ground included.</summary>
    [Theory]
    [InlineData("hole", 0, 1)]
    [InlineData("stairs", 0.371, 1.2)]
    [InlineData("stairs", 2.5, 0.7)]
    [InlineData("backwards", -1.1, 3)]
    public void TheBoundsOfARoom_AreThoseOfItsCells(string shape, double yaw, double scale)
    {
        int[] cells = Cells(shape);
        MapEffectiveContext context = Context(new(1234.5, 0, -77.25, yaw, scale), cells);
        var expected = MapEffectiveGeometry.Bounds(cells.SelectMany(c => MapEffectiveGeometry.CellPolygon(context, Key, c)));
        Assert.Equal(expected, Assert.Single(new MapEffectiveSurfaceSource(context).RecordsForTests).Bounds);
    }

    /// <summary>A scale this small rounds some cells to nothing and leaves others. The refusal names the first one that is lost.</summary>
    [Fact]
    public void APoseThatCollapsesALaterCell_IsRefused()
    {
        MapEffectiveContext context = Context(new(0, 0, 0, 0, 0.0000007), Cells("full"));
        int lost = Enumerable.Range(0, 4096).First(c => MapEffectiveGeometry.Area(MapEffectiveGeometry.CellPolygon(context, Key, c)).Sign == 0);
        Assert.NotEqual(0, lost);
        var refusal = Assert.Throws<MapDocumentException>(() => new MapEffectiveSurfaceSource(context));
        Assert.Equal((MapDocumentRefusal.GeometryNotRepresentable, (int?)(lost % 64), (int?)(lost / 64)), (refusal.Reason, (int?)refusal.CellX, (int?)refusal.CellZ));
    }

    /// <summary>The corners of this row are exact and a cell between them is not, because only the even ones can be reduced.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroundSoFarAwayThatACellOverflows_IsRefused(bool opening)
    {
        var key = new MapPatchKey("ground", long.MaxValue / 3 / 64, 0);
        var set = new MapSurfaceSet();
        set.Refs.Add(new(key.SurfaceId, new(new(3, 2), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0), MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        MapSurfacePatch patch = MixedResolutionFixtures.Patch(key, 44, 1, (_, _) => 0);
        if (opening)
        {
            Array.Clear(patch.Presence);
            patch.Records.Add(new MapHorizontalOpening("hole", key, Enumerable.Range(0, 44).ToArray()));
        }
        set.Patches.Add(key, patch);
        Assert.Throws<MapExactOverflowException>(() => new MapEffectiveSurfaceSource(new(set, new Dictionary<string, MapEffectiveTransform>(), new string('a', 64))));
        if (opening) Assert.Throws<MapExactOverflowException>(() => new MapSurfaceIncidence(set));
    }

    static MapEffectiveContext Context(MapEffectiveTransform pose, int[] cells)
    {
        var set = new MapSurfaceSet();
        set.Refs.Add(new(Key.SurfaceId, MapLatticeFrame.ImportedMetreCentimetre, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        MapSurfacePatch patch = MixedResolutionFixtures.Patch(Key, 64, 64, (_, _) => 0);
        patch.Records.Add(new MapSpaceFootprint("room-cells", new("room", Key), Key, cells, new(MapBoundKind.SupportFloor, Key.SurfaceId, null), new(MapBoundKind.OpenTop, null, null)));
        set.Patches.Add(Key, patch);
        return new(set, new Dictionary<string, MapEffectiveTransform> { [MapEffectiveContext.Key(MapPrefabChildKind.Surface, Key.SurfaceId)] = pose }, new string('a', 64));
    }

    static IEnumerable<long> Range(long from, long to) { for (long i = from; i < to; i++) yield return i; }
    static int[] Cells(string shape)
    {
        var all = Enumerable.Range(0, 4096);
        return shape switch
        {
            "full" => all.ToArray(),
            "hole" => all.Where(c => c / 64 is < 10 or > 20 || c % 64 is < 5 or > 9).ToArray(),
            "stairs" => all.Where(c => c % 64 <= c / 64).ToArray(),
            "end of a row and start of the next" => [63, 64],
            "backwards" => all.Reverse().ToArray(),
            "repeated" => [5, 6, 6, 7, 5],
            "none" => [],
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
    }
}
