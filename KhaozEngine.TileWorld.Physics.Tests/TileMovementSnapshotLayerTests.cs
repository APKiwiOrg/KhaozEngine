using System;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

// Runs alone, because the native counts cover the whole process.
[Collection("AllocSensitive")]
public class TileMovementSnapshotLayerTests
{
    [Fact]
    public void AMovementSnapshotSharesItsLayersUntilTheWorldIsWritten()
    {
        RegionCoord[] regions = [new(0, 0), new(1, 0)];
        var document = new TileWorldDocument { PlaneCount = 1 };
        foreach (RegionCoord region in regions)
        {
            document.GetOrCreateRegion(region);
            document.SetCornerHeightCm(region.OriginX + 3, 3, 0, 100);
            document.SetUnderlay(region.OriginX + 3, 3, 0, 1);
            document.SetOverlay(region.OriginX + 3, 3, 0, 2);
            document.SetOverlayShape(region.OriginX + 3, 3, 0, TileOverlayShape.DiagonalHalf);
            document.SetOverlayRotation(region.OriginX + 3, 3, 0, 1);
            document.SetSettings(region.OriginX + 3, 3, 0, TileSettings.Indoors);
        }
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        var before = TileLayerBuffer.UsageForTests();
        Assert.True(before.Buffers >= 12);
        var snapshot = new TileMovementSnapshot(document, regions);
        Assert.Equal(before, TileLayerBuffer.UsageForTests());

        // One height layer gets a buffer of its own. The snapshot keeps the one that both had.
        document.SetCornerHeightCm(3, 3, 0, 500);
        Assert.Equal((before.Buffers + 1, before.Bytes + TileRegion.TileCount * sizeof(short), before.Holders + 1), TileLayerBuffer.UsageForTests());
        Assert.Equal((1f, 5f), (snapshot.Height(3, -3), document.HeightAt(3, -3, 0)));
        GC.KeepAlive(snapshot);
    }
}
