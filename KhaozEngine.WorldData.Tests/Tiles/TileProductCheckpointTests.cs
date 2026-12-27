using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Holds one borrow and what was made from it over an edit that every product shows.</summary>
public sealed class TileProductCheckpointTests
{
    private const int Size = TileRegion.Size;
    private const ushort Soil = 9, Water = 4;

    /// <summary>Every product that the shore has an answer for, by name.</summary>
    private static readonly string[] Families =
    [
        "bake", "bilinear height", "cells", "clearance", "corners", "drawn height", "flag map", "ground mesh", "ground ray", "lattice positions",
        "lowest corner", "movement", "path", "physics rows", "placed boxes", "placements", "rebake", "single boxes", "walk height", "walk ray",
        "walk rows", "water", "water mask", "water tiles",
    ];

    private static TileWorldCatalogs Stock() => TileWorldCatalogs.LoadJson("""
        {"materials":[{"id":9,"name":"soil","color":"#887755"},{"id":4,"name":"water","color":"#3355aa","kind":"Water"}],
         "archetypes":[
          {"id":"bridge","name":"Bridge","meshRef":"bridge.glb","sizeX":3,"sizeZ":2,"walkSurfaces":[{"height":1.5}]},
          {"id":"hut","name":"Hut","meshRef":"hut.glb","sizeX":2,"sizeZ":2,"yawOffsetDegrees":45,"collisionKind":"Solid",
           "collisionBoxes":[{"minX":-1,"maxX":1,"maxY":2,"minZ":-0.5,"maxZ":0.5}]},
          {"id":"tree","name":"Tree","meshRef":"tree.glb","tags":["tree"]},
          {"id":"wall","name":"Wall","meshRef":"wall.glb","collisionKind":"Wall","tags":["wall"]}]}
        """, "stock");

    /// <summary>Soil with a ramp, a pool across the seam of two regions with two bridges, a hut, and a tree in the first of two walls.</summary>
    private static TileWorldDocument Shore()
    {
        var document = new TileWorldDocument { Id = "shore", PlaneCount = 2 };
        foreach (var key in (RegionCoord[])[new(-1, 0), default])
        {
            var ground = document.GetOrCreateRegion(key).Planes[0];
            for (int i = 0; i < TileRegion.TileCount; i++)
            {
                (int x, int z) = (key.OriginX + i % Size, i / Size);
                ground.HeightsOrAlloc()[i] = (short)(100 + 25 * Math.Max(0, x - 40));
                ground.UnderlayOrAlloc()[i] = z == 30 && x >= -10 ? Water : Soil;
            }
        }
        // A save sorts the objects by Z, X and id, and a product names an object by its slot.
        foreach (var (archetype, x, z, turn) in ((string, int, int, int)[])
            [("bridge", -5, 29, 1), ("hut", 30, 10, 0), ("bridge", 20, 29, 1), ("wall", 10, 50, 0), ("tree", 10, 50, 0), ("wall", 18, 50, 0)])
            document.AddObject(archetype, x, z, 0, turn);
        document.SetClearance(new("meshes", 0.25f, rules: [new("trunk", ["tree"], ["wall"])]));
        return document;
    }

    /// <summary>Raises the ground, widens the pool, blocks a column and puts the tree in the other wall, all by direct writes.</summary>
    private static void Edit(TileWorldDocument document)
    {
        // The ground and the water keep their counts, so a fill from another publication would fit the counted arrays.
        var region = document.GetRegion(default)!;
        var ground = region.Planes[0];
        for (int i = 0; i < TileRegion.TileCount; i++) ground.Heights![i] += 20;
        for (int along = 0; along < Size; along++)
        {
            ground.Underlay![31 * Size + along] = Water;
            ground.SettingsOrAlloc()[along * Size + 6] = (byte)TileSettings.Blocked;
        }
        region.Objects.Single(placed => placed.ArchetypeId == "tree").X = 18;
    }

    [NativeFact]
    public void OneBorrowKeepsEveryProductOnTheSameEdit()
    {
        using var temp = new TileFormatParityTests.ManifestFile([]);
        string root = Path.Combine(temp.Directory, "shore");
        TileWorldFile.Save(Shore(), root, force: true);
        TileWorldDocument control = Shore(), subject = TileWorldFile.Load(root);
        TileWorldCatalogs catalogs = Stock(), selected = Stock();
        using var lifetime = TileVersionReads.Open(subject);
        CompareProducts(control, subject, catalogs, selected);

        var asked = Questions.Of(subject);
        TileCollisionMap map = TileCollisionBaker.Bake(subject, selected), unedited = TileCollisionBaker.Bake(subject, selected);
        using var mapMirror = map.StartNativeMirror();
        using var held = Read(subject, selected);
        using var flags = TileMapMirror.Read(map);
        var earlier = Products(held, flags, asked, selected, subject, map);
        Assert.Equal(Families, earlier.Select(product => product.Name).Order(StringComparer.Ordinal));
        using var baked = new TileBakeParityTests.Baked(TileBakeParityTests.Bake(held, out _));
        using var plan = TileClearanceAdapter.Prepare(held);
        using var result = Check(plan);
        var (collision, findings) = (TileBakeParityTests.Rows(baked.Copy()), Findings(result));

        TileRow[] filled = Filled(held, () => { });
        Assert.Equal([
            .. TileMeshParityTests.MeshRows(TileMeshParityTests.Build(held, subject, default, 0, out _)),
            .. TileWaterParityTests.Rows(TileWaterParityTests.Collect(held, subject, selected, default, 0, out _))], filled);
        Assert.Equal(filled, Filled(held, () =>
        {
            Edit(control);
            Edit(subject);
            TileCollisionBaker.Rebake(map, subject, selected, default(RegionCoord).Rect, 0);
            Read(subject, selected).Dispose();
            TileMapMirror.Read(map).Dispose();
        }));

        using (var next = Read(subject, selected))
        using (var nextFlags = TileMapMirror.Read(map))
        {
            var later = Products(next, nextFlags, asked, selected, subject, map);
            Assert.Equal(earlier.Select(product => product.Name), later.Select(product => product.Name));
            Assert.All(earlier.Zip(later), pair => Assert.NotEqual(pair.First.Rows, pair.Second.Rows));

            // Only the held flags still lack the edit, so only this rebake has something to change.
            var region = default(RegionCoord).Rect;
            using var rebaked = new TileBakeParityTests.Baked(TileBakeParityTests.Rebake(next, flags, region, 0, out _));
            var changed = rebaked.Copy();
            TileRebakeParityTests.AssertLive(unedited, changed, region, 0, subject, selected);
            Assert.NotEqual(TileBakeParityTests.Rows(new(TileMapParityTests.Capture(unedited), [])), TileBakeParityTests.Rows(changed with { Operations = [] }));
        }
        CompareProducts(control, subject, catalogs, selected);

        // The edited region is still clean, so only a forced save writes it.
        TileWorldFile.Save(subject, root);
        CompareSaved(Shore());
        TileWorldFile.Save(subject, root, force: true);
        CompareSaved(control);

        AssertSame(earlier, Products(held, flags, asked, selected));
        lifetime.Dispose();
        Assert.Equal(collision, TileBakeParityTests.Rows(baked.Copy()));
        Assert.Equal(findings, Findings(result));
        using var again = Check(plan);
        Assert.Equal(findings, Findings(again));

        void CompareSaved(TileWorldDocument expected)
        {
            var saved = TileWorldFile.Load(root);
            using var savedLifetime = TileVersionReads.Open(saved);
            CompareProducts(expected, saved, catalogs, selected);
        }
    }

    /// <summary>Counts the ground and the water of one region, runs the step between, and fills both from the same borrow.</summary>
    private static TileRow[] Filled(in TileVersionHold read, Action between)
    {
        ulong lease = read.ProductLease(out var context);
        TileMeshParityTests.Fill(lease, context, default, 0, [], [], out var ground, out _, out _);
        TileWaterParityTests.Fill(lease, context, default, 0, [], [], out var water, out _, out _);
        between();

        lease = read.ProductLease(out context);
        var positions = new khaoz_tiles_vec3[ground.positions_required];
        var indices = new int[ground.indices_required];
        var bodies = new khaoz_tiles_water_body[water.bodies_required];
        var rectangles = new khaoz_tiles_water_rectangle[water.rectangles_required];
        Assert.Equal((int)KHAOZ_OK, TileMeshParityTests.Fill(lease, context, default, 0, positions, indices, out _, out _, out _));
        Assert.Equal((int)KHAOZ_OK, TileWaterParityTests.Fill(lease, context, default, 0, bodies, rectangles, out _, out _, out _));
        return
        [
            .. TileMeshParityTests.MeshRows(new([.. positions.Select(at => new Vector3(at.x, at.y, at.z))], indices)),
            .. TileWaterParityTests.Rows(new([.. rectangles.Select(part => new TileRect(part.x, part.z, part.width, part.height))], bodies)),
        ];
    }

    private static TileStoreHandle Check(TileStoreHandle plan)
    {
        TileAcquiredMesh[] meshes = [.. TileClearanceAdapter.Schedule(plan).Select(Mesh).Select(mesh =>
            new TileAcquiredMesh(khaoz_tiles_acquisition.KHAOZ_TILES_ACQUISITION_LOADED, mesh.Points, mesh.Indices))];
        return TileClearanceAdapter.Run(plan, meshes, TileRuntimeMath.FusedSteps, TileRuntimeMath.SseInverse);
    }

    private static TileRow[] Findings(TileStoreHandle result) =>
        [.. TileClearanceParityTests.Rows(TileClearanceAdapter.Copy(result), report: true)];
}
