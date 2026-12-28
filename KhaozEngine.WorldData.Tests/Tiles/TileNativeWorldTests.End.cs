using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeFact]
    public void EndWithShownKnownAndHiddenBodyReopensTheWholeInventory()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
        doc.UnloadedRegionHashes.Add(Far, "AbC");
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var visible = shown.Hold();
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 4);
            using var hidden = world.Ask().Hold();
            Assert.NotEqual(visible.Version.Generation, hidden.Version.Generation);

            world.End();
            Assert.Null(world.Shown);
            var reopened = world.Ask();
            Assert.NotEqual(shown.Lineage, reopened.Lineage);
            var (manifest, loaded) = Manifest(reopened);
            Assert.Equal(new byte[] { 0, 1 }, loaded);
            Assert.Collection(manifest.Regions,
                known => Assert.Equal((Far.Rx, Far.Rz, "AbC"), (known.Rx, known.Rz, known.Hash)),
                resident => Assert.Equal((Home.Rx, Home.Rz, (string?)null), (resident.Rx, resident.Rz, resident.Hash)));
            Assert.Equal(4, ReadRegion(reopened, Home).Plane(0).Underlay![0]);

            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 5);
            var later = world.Publish();
            Assert.Equal(reopened.Lineage, later.Lineage);
            Assert.Equal(5, ReadRegion(later, Home).Plane(0).Underlay![0]);
            Assert.Equal(3, Region(in visible, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal(4, Region(in hidden, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal("AbC", Manifest(in hidden).Manifest.Regions[0].Hash);
        }
        finally { world.End(); }
    }
}
