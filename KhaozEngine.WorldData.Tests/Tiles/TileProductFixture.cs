using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Worlds for product reads, the managed twins of native/tests/tiles_product_fixture.hpp. Every call builds a fresh one.</summary>
internal static class TileProductFixture
{
    /// <summary>Soil on key 9, water on key 4 and a two by one archetype "oak" with a deck behind a null surface slot.</summary>
    internal static TileWorldCatalogs Catalogs()
    {
        var catalogs = TileWorldCatalogs.LoadJson("""
            {"materials":[{"id":9,"name":"soil","color":"#ffffff"},{"id":4,"name":"water","color":"#ffffff"}],
             "archetypes":[{"id":"oak","name":"tree","meshRef":"tree.glb"}]}
            """, "fixture");
        catalogs.Materials[4].Kind = GroundMaterialKind.Water;
        var oak = catalogs.Archetypes["oak"];
        oak.SizeX = 2;
        oak.CollisionKind = TileCollisionKind.Solid;
        oak.WalkSurfaces = [null!, new() { Height = 2f }];
        return catalogs;
    }

    /// <summary>Two planes, residents (2,0), (-1,0) and (0,0) in that order, (0,1) known but unloaded and one clearance rule.</summary>
    internal static TileWorldDocument Complete()
    {
        const int marked = TileRegion.Size + 1;
        var document = new TileWorldDocument { PlaneCount = 2 };
        document.UnloadedRegionHashes.Add(new(0, 1), "AbC");
        document.SetClearance(new("meshes", rules: [new("trees", ["tree"], ["wall"])]));
        foreach (int rx in (int[])[2, -1, 0])
        {
            var region = document.GetOrCreateRegion(new(rx, 0));
            var ground = region.Planes[0];
            Array.Fill(ground.Heights = new short[TileRegion.TileCount], (short)25);
            Array.Fill(ground.Underlay = new ushort[TileRegion.TileCount], (ushort)9);
            ground.Settings = new byte[TileRegion.TileCount];
            ground.Heights[marked] = -40;
            ground.Underlay[marked] = 4;
            ground.Settings[marked] = (byte)TileSettings.Blocked;
            region.Objects.Add(new() { Id = 100 + rx, ArchetypeId = "oak", X = region.Coord.OriginX + 3, Z = 4, Rotation = 5 });
        }
        return document;
    }

    /// <summary>The step 7008 shape: one height, one settings byte too many and a present overlay shape with no elements.</summary>
    internal static TileWorldDocument ShortLayers()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var plane = document.GetOrCreateRegion(default).Planes[0];
        plane.Heights = [1];
        plane.Settings = new byte[TileRegion.TileCount + 1];
        plane.OverlayShape = [];
        return document;
    }

    /// <summary>The step 7009 shape, a null object and a null marker, over one valid height layer.</summary>
    internal static TileWorldDocument NullSlots()
    {
        var document = new TileWorldDocument { PlaneCount = 1 };
        var region = document.GetOrCreateRegion(default);
        Array.Fill(region.Planes[0].Heights = new short[TileRegion.TileCount], (short)12);
        region.Objects.Add(null!);
        region.Markers.Add(null!);
        return document;
    }

    internal static TileNativeRead Read(TileWorldDocument document, TileWorldCatalogs? catalogs) =>
        TileNativeMirror.Read(document, catalogs, TileReadScope.Full);

    /// <summary>Compares a live managed failure with a native outcome by exception type and parameter name.</summary>
    internal static void AssertSameFailure(Action live, in khaoz_tiles_product_outcome outcome)
    {
        var expected = Record.Exception(live);
        var actual = TileProductOutcome.Read(outcome).ToException();
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal((expected as ArgumentException)?.ParamName, (actual as ArgumentException)?.ParamName);
    }

    /// <summary>Runs one attempt on a borrow, which no lambda can capture, and returns its failure.</summary>
    internal static T Refused<T>(in TileNativeRead read, Action<TileNativeRead> attempt) where T : Exception
    {
        try
        {
            attempt(read);
        }
        catch (T error)
        {
            return error;
        }
        throw new Xunit.Sdk.XunitException($"Expected {typeof(T).Name}.");
    }
}
