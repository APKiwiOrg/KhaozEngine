using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Scene;

/// <summary>Four patches in a row, each 64 metres long, with windows that end before, between and inside of them.</summary>
internal static class GroundRowFixtures
{
    internal const string Floor = "ground", Wall = "wall";

    /// <summary>Each patch has the outdoors on its first and last cell or on one in between. The two in the middle carry the same overlay.</summary>
    internal static NativeSceneFixture Create(bool touching)
    {
        var fixture = NativeSceneFixtures.Create("terrain-feather");
        var patches = fixture.Document.Surfaces.Patches;
        var first = patches[new(Floor, 0, 0)];
        first.CellMinX = 0; first.Width = 64;
        first.Heights = Enumerable.Repeat(125, 65 * 2).ToArray();
        first.Cells = Enumerable.Repeat(first.Cells[0], 64).ToArray();
        first.Presence = [ulong.MaxValue];
        for (int slot = 1; slot < 4; slot++)
        {
            var next = first.Clone();
            next.Key = new(Floor, slot, 0);
            if (slot == 3) next.Cells = Enumerable.Repeat(next.Cells[0] with { Underlay = 12, Overlay = 0, Flags = MapCellFlags.None }, 64).ToArray();
            patches.Add(next.Key, next);
        }
        first.Records.Add(new MapSpaceDoc("outside", MapSpaceKind.Exterior, null, null, [], [], [], []));
        foreach (var (key, patch) in patches)
            patch.Records.Add(new MapSpaceFootprint("cells-" + key.SlotX, new("outside", first.Key), key, touching ? [0, 63] : [31],
                new(MapBoundKind.SupportFloor, Floor, null), new(MapBoundKind.OpenTop, null, null)));
        Refresh(fixture);
        return fixture;
    }

    /// <summary>A wall two cells behind the near edge of the third patch. A window over the second patch reads the third for the outdoors.</summary>
    internal static NativeSceneFixture WithWall()
    {
        var fixture = Create(touching: true);
        var patch = fixture.Document.Surfaces.Patches[new(Floor, 2, 0)];
        MapBoundaryChain Chain(string id, int height) => new(id, MapChainKind.Authored, null,
            [new(new(Floor, MapLatticeAddress.Corner(130, 0)), height), new(new(Floor, MapLatticeAddress.Corner(132, 0)), height)]);
        patch.Records.AddRange([Chain("low", 125), Chain("high", 400), new MapWallStrip(Wall, new("low", patch.Key), new("high", patch.Key), MapStripFacing.TwoSided, 10)]);
        Refresh(fixture);
        return fixture;
    }

    internal static void Refresh(NativeSceneFixture fixture)
    {
        var surfaces = fixture.Document.Surfaces;
        var surface = surfaces.Refs[0];
        surfaces.Refs[0] = surface with
        {
            SemanticSha256 = MapSurfaceSemantics.SurfaceDigest(surface,
                surfaces.Patches.Select(p => KeyValuePair.Create(p.Key, MapSurfaceSemantics.PatchDigest(p.Value)))),
        };
    }

    /// <summary>The scene of a narrow window along the row, which may draw further than it reads.</summary>
    internal static MapScopedScene Window(NativeSceneFixture fixture, bool tiled, float west, float east, float drawn = 0)
    {
        var acquired = NativeSceneFixtures.Open(fixture, tiled).Acquire(new(
            new(WorldFrame.Origin, new(west, -.75f), new(east, -.25f), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(west, -1, -.75f, east + drawn, 5, -.25f), MapSceneChannels.Terrain));
        Assert.True(acquired.Witness.CompleteForScope, string.Join("\n", acquired.Findings));
        return Assert.IsType<MapScopedScene>(acquired.Scene);
    }
}
