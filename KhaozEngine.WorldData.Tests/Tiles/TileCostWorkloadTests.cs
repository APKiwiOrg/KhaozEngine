using System;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.WorldData.TileWorkloadRows;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
[Trait("Category", "Diagnostic")]
public sealed class TileCostWorkloadTests(ITestOutputHelper output)
{
    [Fact]
    public void MeasureTileWorldCosts()
    {
        var world = TileWorkloadWorld.Generate();
        if (Environment.GetEnvironmentVariable("M5_COST_OUT") is not { Length: > 0 } folder)
        {
            using var buffer = new StringWriter();
            MeasureReads(world, new(buffer));
            output.WriteLine(buffer.ToString());
            return;
        }

        Directory.CreateDirectory(folder);
        using var file = new StreamWriter(Path.Combine(folder, "time.tsv"));
        var rows = new TileWorkloadRows(file);
        MeasureReads(world, rows);
#if TILE_COST_PROBE
        TileVersionCostProbe.Run(world, rows, folder);
#endif
    }

    private static void MeasureReads(TileWorkloadWorld world, TileWorkloadRows rows)
    {
        const int passes = 32, spatialQueries = 128;
        var document = world.Document;
        var spots = world.Spots();
        new Random(608).Shuffle(spots.AsSpan());
        var regions = document.Regions.Values.ToArray();
        var layers = regions.Select(region => region.Planes[0].Underlay!).ToArray();
        long[] ids = regions.SelectMany(region => region.Objects.Select(item => item.Id)).ToArray();
        TileRect[] boxes = spots.Take(spatialQueries).Select(spot => new TileRect(spot.X - 4, spot.Z - 4, 8, 8)).ToArray();
        double checksum = 0;
        Add("tile by coordinate", spots.Length, () =>
        {
            foreach (var (x, z) in spots) checksum += document.GetUnderlay(x, z, 0);
        });
        Add("layer by index", layers.Sum(layer => layer.Length), () =>
        {
            foreach (var layer in layers)
                for (int i = 0; i < layer.Length; i++) checksum += layer[i];
        });
        Add("objects by index", ids.Length, () =>
        {
            foreach (var region in regions)
            {
                var objects = region.Objects;
                for (int i = 0; i < objects.Count; i++) checksum += objects[i].Id;
            }
        });
        Add("objects foreach", ids.Length, () =>
        {
            foreach (var region in regions)
                foreach (var item in region.Objects) checksum += item.Id;
        });
        Add("ObjectsIn query", boxes.Length, () =>
        {
            foreach (var box in boxes)
                foreach (var item in document.ObjectsIn(box, 0)) checksum += item.Id;
        });
        Add("FindObject query", ids.Length, () =>
        {
            foreach (long id in ids) checksum += document.FindObject(id)!.Id;
        });
        Add("HeightAt query", spots.Length, () =>
        {
            foreach (var (x, z) in spots)
                checksum += document.HeightAt((x + 0.25f) * document.TileSize, -(z + 0.75f) * document.TileSize, 0);
        });
        GC.KeepAlive(checksum);

        void Add(string name, int calls, Action pass) =>
            rows.Add(name, ManagedSide, Whole, passes * calls, () => Of(() =>
            {
                for (int i = 0; i < passes; i++) pass();
            }));
    }
}
