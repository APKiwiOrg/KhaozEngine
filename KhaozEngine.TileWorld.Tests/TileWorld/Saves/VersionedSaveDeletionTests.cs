using System.IO;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

public sealed class VersionedSaveDeletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Committing_a_prepared_save_does_not_revive_a_deleted_region(bool loadRegion)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var kept = new RegionCoord(0, 0);
        var deleted = new RegionCoord(1, 0);
        TilePendingSave.WithVersionWriterForTests(() =>
        {
            var original = new TileWorldDocument { Id = "deletion", PlaneCount = 1 };
            original.GetOrCreateRegion(kept);
            original.GetOrCreateRegion(deleted);
            original.SetMarker("exit", kept.OriginX, 1, 0);
            original.SetMarker("gate", deleted.OriginX, 1, 0);
            TileWorldFile.Save(original, path);

            TileWorldSource source = TileWorldSource.Open(path);
            if (loadRegion) Assert.NotNull(source.EnsureLoaded(deleted));
            else Assert.Null(source.Document.GetRegion(deleted));
            using (var lease = TileSaveLock.Acquire(path, create: false))
            using (var pending = TilePendingSave.Prepare(source.Document, lease, TileNativeVersionSave.Instance,
                       force: false, replace: false))
            {
                Assert.True(source.Document.DeleteRegion(deleted));
                Assert.Equal(TileWorldSaveOutcome.Saved, pending.Commit());
            }

            string payload = TileWorldFile.RegionPath(path, deleted);
            Assert.True(File.Exists(payload));
            Assert.Null(source.EnsureLoaded(deleted));
            Assert.Null(source.FindMarker("gate"));
            Assert.NotNull(source.EnsureLoaded(kept));
            Assert.NotNull(source.FindMarker("exit"));

            TileWorldFile.Save(source.Document, path);

            Assert.False(File.Exists(payload));
            TileWorldSource reopened = TileWorldSource.Open(path);
            Assert.False(reopened.IsKnown(deleted));
            Assert.Null(reopened.FindMarker("gate"));
        });
    }
}
