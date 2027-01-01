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
        document.SetUnderlay(10, 3, 0, 1);
        document.SetSettings(10, 3, 0, TileSettings.NoDraw);
        document.SetCornerHeightCm(10, 3, 0, 200);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        var before = TileNativeBlock.UsageForTests();
        Assert.True(before.Buffers >= 12);
        // The snapshot holds one version of its world, which shares every layer.
        var snapshot = TileMovementSnapshot.Capture(document, regions);
        var held = (before.Buffers, before.Bytes, Holders: before.Holders + 12);
        Assert.Equal(held, TileNativeBlock.UsageForTests());

        // One height layer gets a buffer of its own. The snapshot keeps the one that both had.
        document.SetCornerHeightCm(3, 3, 0, 500);
        var written = (held.Buffers + 1, held.Bytes + TileRegion.TileCount * sizeof(short), held.Holders + 1);
        Assert.Equal(written, TileNativeBlock.UsageForTests());

        // Drawn ground, a tile without an underlay and one that is not drawn.
        Assert.Equal((1f, 0.5f, 2f), (snapshot.Height(3, -3), snapshot.Height(2.5f, -3), snapshot.Height(10, -3)));
        Assert.Equal(written, TileNativeBlock.UsageForTests());
        Assert.Equal(5f, document.HeightAt(3, -3, 0));
        GC.KeepAlive(snapshot);
    }
}
