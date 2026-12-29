using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void NativeCellKeysAndDomainsMatchTheManagedGrid()
    {
        var rows = new List<string> { "tile\tx\tz\ty\troof\tanswer" };
        foreach (float tile in new[] { .3f, 1.0f, 16.0f, 40.0f, 65536.0f })
        {
            double edge = 64.0 * tile;
            double divisions = Math.Ceiling(edge / 1024);
            foreach (int index in new[] { -500, -3, -1, 0, 1, 3, 499 })
            {
                double x = edge * index / divisions;
                double z = edge * (-index - 1L) / divisions;
                Add(tile, double.BitDecrement(x), double.BitIncrement(z), -531, index < 0);
                Add(tile, x, z, 9223372036854775806, index < 0);
                Add(tile, double.BitIncrement(x), double.BitDecrement(z), 0, index < 0);
            }
        }
        Add(1, -137438953472, 0, 0, false);
        Add(1, 137438953472, 0, 0, true);
        Add(float.MaxValue, -800.0e9, 0, 0, true);
        Add(0, 0, 0, 0, false);
        Add(float.NaN, 0, 0, 0, true);
        Add(1, double.PositiveInfinity, 0, 0, false);

        Compare("placement-cell-keys.tsv", rows);

        void Add(float tile, double x, double z, long y, bool roof)
        {
            string input = FormattableString.Invariant($"{BitConverter.SingleToUInt32Bits(tile)}\t{Bits(x)}\t{Bits(z)}\t{y}\t{(roof ? 1 : 0)}\t");
            try
            {
                PropClusterKey key = MapPlacementCells.Key("props", new MapEffectiveTransform(x, 0, z, 0, 1), tile, roof);
                var (anchor, local) = MapPlacementCells.Domain(key, tile, y);
                var box = MapPlacementCells.Coverage(key, tile);
                rows.Add(input + FormattableString.Invariant($"{key.X},{key.Z},{key.Plane},{key.Cohort},{anchor.X},{anchor.Y},{anchor.Z},{BitConverter.SingleToUInt32Bits(local.MinX)},{BitConverter.SingleToUInt32Bits(local.MinZ)},{BitConverter.SingleToUInt32Bits(local.MaxX)},{BitConverter.SingleToUInt32Bits(local.MaxZ)},{Bits(box.MinX)},{Bits(box.MinZ)},{Bits(box.MaxX)},{Bits(box.MaxZ)}"));
            }
            catch (MapRenderAssetRefusal refused)
            {
                rows.Add(input + refused.Status);
            }
            catch (MapDocumentException refused)
            {
                rows.Add(input + FormattableString.Invariant($"{refused.Reason},{refused.FieldPath}"));
            }
        }
    }

    static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);

    static void Compare(string fixture, List<string> rows)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, fixture), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", fixture)), rows);
    }
}
