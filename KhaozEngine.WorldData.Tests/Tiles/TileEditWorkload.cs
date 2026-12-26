using System;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileWorkloadRows;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Times what an editor, a loader and a builder do with the layers of one world, and the publications that follow a change.</summary>
internal sealed class TileEditWorkload(TileWorkloadWorld world, TileWorkloadRows rows)
{
    private readonly TileWorldCatalogs _catalogs = world.Catalogs;
    private readonly (int X, int Z)[] _spots = world.Spots();

    internal void Run()
    {
        Walks();
        Writes();
        Strokes();
        Interiors();
        Regions();
        Raster();
    }

    private void Publish(TileWorldDocument document) => TileNativeMirror.Read(document, _catalogs, TileReadScope.Full).Dispose();

    /// <summary>One value of a layer, by its index and through the enumerator.</summary>
    private void Walks()
    {
        var layers = world.Document.Regions.Values.Where(region => region.Planes[0].Underlay is not null).Select(region => region.Planes[0].Underlay!).ToArray();
        int calls = layers.Sum(layer => layer.Length);
        long byIndex = 0, byEnumerator = 0;
        rows.Add("a value of a layer, by index", ManagedSide, Whole, calls, () => Of(() =>
        {
            byIndex = 0;
            foreach (var layer in layers)
                for (int i = 0; i < layer.Length; i++) byIndex += layer[i];
        }));
        rows.Add("a value of a layer, foreach", ManagedSide, Whole, calls, () => Of(() =>
        {
            byEnumerator = 0;
            foreach (var layer in layers)
                foreach (ushort value in layer) byEnumerator += value;
        }));
        Assert.NotEqual(0, byIndex);
        Assert.Equal(byIndex, byEnumerator);
    }

    /// <summary>The first write after a publication leaves the shared layer behind, and the ones after it do not.</summary>
    private void Writes()
    {
        var document = world.Load();
        using var mirror = document.StartNativeMirror();
        TileRegion[] regions = [.. document.Regions.Values.Where(region => region.Planes[0].Heights is not null)];
        short height = 0;
        rows.Add("first write to a published layer", ManagedSide, Whole, regions.Length, () =>
        {
            Publish(document);
            height++;
            return Of(() =>
            {
                foreach (var region in regions) document.SetCornerHeightCm(region.Coord.OriginX, region.Coord.OriginZ, 0, height);
            });
        });
        rows.Add("next write to that layer", ManagedSide, Whole, _spots.Length, () =>
        {
            height++;
            foreach (var (x, z) in _spots) document.SetCornerHeightCm(x, z, 0, height);
            return Of(() =>
            {
                foreach (var (x, z) in _spots) document.SetCornerHeightCm(x, z, 0, height);
            });
        });
    }

    /// <summary>Twenty steps of a brush that raises four corners and paints one tile, each with its rebakes.</summary>
    private void Strokes()
    {
        const int steps = 20;
        var plain = new TileEditingDocument(world.Load(), _catalogs);
        rows.Add("stroke, one step", ManagedSide, Whole, steps, () => Of(() => Stroke(plain, publish: false)));

        var published = new TileEditingDocument(world.Load(), _catalogs);
        using var mirror = published.Document.StartNativeMirror();
        Publish(published.Document);
        rows.Add("stroke, one step with a publication", NativeSide, Whole, steps, () => Of(() => Stroke(published, publish: true)));

        void Stroke(TileEditingDocument editing, bool publish)
        {
            var document = editing.Document;
            editing.SealGesture();
            for (int i = 0; i < steps; i++)
            {
                var (x, z) = _spots[i];
                short height = (short)(document.CornerHeightCm(x, z, 0) ^ 1);
                editing.Execute(new SetCornerHeightsCommand(new(x, z, 2, 2), 0, [height, height, height, height]));
                editing.Execute(new SetTilesCommand(new(x, z, 1, 1), 0, null, (ushort)(document.GetOverlay(x, z, 0) ^ 1), null, null,
                    document.GetSettings(x, z, 0) ^ TileSettings.Blocked));
                if (publish) Publish(document);
            }
        }
    }

    /// <summary>The rooms and roofs of the whole world for a window of 512 metres. A world without a room gets its lowest storeys made indoors.</summary>
    private void Interiors()
    {
        var document = world.Load();
        if (!document.Regions.Values.Any(region => region.Planes.Any(plane => plane.Settings?.Any(tile => (tile & (byte)TileSettings.Indoors) != 0) == true)))
            foreach (var region in document.Regions.Values.Where(region => region.Planes[1].Underlay is not null))
                for (int i = 0; i < TileRegion.TileCount; i++)
                    if (region.Planes[1].Underlay![i] != 0)
                        region.Planes[0].SettingsOrAlloc()[i] |= (byte)TileSettings.Indoors;
        float cell = TileWorldInteriors.CellSizeFor(document.TileSize);
        var (x, z) = _spots[_spots.Length / 2];
        var window = InteriorWindow.Centred(new Vector2(x, -z) * document.TileSize, cell, InteriorWindow.CellsFor(512f, cell));
        var source = new TileWorldInteriors(document, _catalogs, world.Meshes());
        InteriorSourceResult? result = null;
        rows.Add("interiors", ManagedSide, Whole, 1, () => Of(() => result = source.Collect(window)));
        Assert.NotEmpty(result!.Volumes);
    }

    /// <summary>Every region from its file, and the publication after one that came or went.</summary>
    private void Regions()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tile-workload-" + Guid.NewGuid().ToString("N"));
        try
        {
            var saved = world.Load();
            if (saved.Id.Length == 0) saved.Id = "workload";
            TileWorldFile.Save(saved, folder, force: true);
            var source = TileWorldSource.Open(folder);
            RegionCoord[] known = [.. source.KnownRegions];
            rows.Add("region from its file", ManagedSide, Whole, known.Length, () =>
            {
                foreach (var key in known) source.Unload(key);
                return Of(() =>
                {
                    foreach (var key in known) source.EnsureLoaded(key);
                });
            });
            using var mirror = source.Document.StartNativeMirror();
            foreach (bool comes in (bool[])[true, false])
                rows.Add(comes ? "open, one region loaded" : "open, one region unloaded", NativeSide, Open, 1, () =>
                {
                    if (comes) source.Unload(known[0]);
                    else source.EnsureLoaded(known[0]);
                    Publish(source.Document);
                    if (comes) source.EnsureLoaded(known[0]);
                    else source.Unload(known[0]);
                    return Of(() => Publish(source.Document));
                });
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The largest foliage raster goes along with each publication.</summary>
    private void Raster()
    {
        var document = world.Load();
        string plant = _catalogs.Archetypes.Keys.First();
        document.SetFoliageLayer(new("raster", 0, 0, 0, 1, 4096, 4096, new byte[TileFoliageLayer.MaxDensitySamples], 1, 1, 1, 1, 0, [new(plant, 1)]));
        using var mirror = document.StartNativeMirror();
        var (x, z) = _spots[0];
        rows.Add("open, one corner edited beside the largest raster", NativeSide, Open, 1, () =>
        {
            Publish(document);
            document.SetCornerHeightCm(x, z, 0, (short)(document.CornerHeightCm(x, z, 0) ^ 1));
            return Of(() => Publish(document));
        });
        rows.Add("open, one object placed beside the largest raster", NativeSide, Open, 1, () =>
        {
            Publish(document);
            document.AddObject(plant, x, z, 0, 0);
            return Of(() => Publish(document));
        });
    }
}
