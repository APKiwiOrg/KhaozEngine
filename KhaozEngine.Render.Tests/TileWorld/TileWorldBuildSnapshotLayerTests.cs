using System;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

// Runs alone, because the native counts cover the whole process.
[Collection("AllocSensitive")]
public sealed class TileWorldBuildSnapshotLayerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABuildSnapshotSharesItsLayersUntilTheWorldIsWritten(bool interiors)
    {
        var (document, _) = TileCoverTestWorld.Create();
        int x = TileCoverTestWorld.Region.OriginX, z = TileCoverTestWorld.Region.OriginZ;
        short old = document.CornerHeightCm(x, z, 0);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        var before = TileLayerBuffer.UsageForTests();
        Assert.True(before.Buffers >= 36);
        TileWorldDocument snapshot = interiors
            ? TileWorldBuildSnapshot.CaptureInteriors(document, InteriorWindow.Centred(Vector2.Zero, 0.25f, 2048))
            : TileWorldBuildSnapshot.CaptureGround(document, TileCoverTestWorld.Region);
        Assert.Equal(before, TileLayerBuffer.UsageForTests());

        // One height layer gets a buffer of its own. The snapshot keeps the one that both had.
        document.SetCornerHeightCm(x, z, 0, (short)(old + 700));
        Assert.Equal((before.Buffers + 1, before.Bytes + TileRegion.TileCount * sizeof(short), before.Holders + 1), TileLayerBuffer.UsageForTests());
        Assert.Equal((old, old + 700), (snapshot.CornerHeightCm(x, z, 0), document.CornerHeightCm(x, z, 0)));
        GC.KeepAlive(snapshot);
    }
}
