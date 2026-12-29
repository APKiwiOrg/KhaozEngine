using System;
using System.IO;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

public sealed class VersionedSaveDeletionTests
{
    [Theory]
    [InlineData("delete", true, false)]
    [InlineData("delete", false, false)]
    [InlineData("unload", true, true)]
    [InlineData("load", false, true)]
    [InlineData("add", false, true)]
    [InlineData("recreate", true, true)]
    public void Changed_region_membership_refuses_a_prepared_save(string operation, bool loadRegion, bool survives)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var kept = new RegionCoord(0, 0);
        var subject = new RegionCoord(1, 0);
        var changed = operation == "add" ? new RegionCoord(2, 0) : subject;
        TilePendingSave.WithVersionWriterForTests(() =>
        {
            var original = new TileWorldDocument { Id = "deletion", PlaneCount = 1 };
            original.GetOrCreateRegion(kept);
            original.GetOrCreateRegion(subject);
            original.SetMarker("exit", kept.OriginX, 1, 0);
            original.SetMarker("gate", subject.OriginX, 1, 0);
            TileWorldFile.Save(original, path);

            TileWorldSource source = TileWorldSource.Open(path);
            TileWorldDocument doc = source.Document;
            if (loadRegion) Assert.NotNull(source.EnsureLoaded(subject));
            doc.DisplayName = "Edited";
            string manifest = TileWorldFile.ManifestPath(path);
            string payload = TileWorldFile.RegionPath(path, subject);
            byte[] beforeManifest = File.ReadAllBytes(manifest);
            byte[] beforePayload = File.ReadAllBytes(payload);
            var saved = doc.SaveState;
            using (var lease = TileSaveLock.Acquire(path, create: false))
            {
                using (var pending = TilePendingSave.Prepare(doc, lease, TileNativeVersionSave.Instance,
                    force: false, replace: false))
                {
                    switch (operation)
                    {
                        case "delete": Assert.True(doc.DeleteRegion(subject)); break;
                        case "unload": Assert.True(source.Unload(subject)); break;
                        case "load": Assert.NotNull(source.EnsureLoaded(subject)); break;
                        case "add": doc.GetOrCreateRegion(changed); break;
                        case "recreate":
                            Assert.True(doc.DeleteRegion(subject));
                            doc.GetOrCreateRegion(subject);
                            break;
                    }
                    var currentRegion = doc.GetRegion(changed);
                    bool known = source.IsKnown(changed);
                    Assert.Throws<InvalidOperationException>(() => pending.Commit());
                    Assert.Same(saved, doc.SaveState);
                    Assert.Same(currentRegion, doc.GetRegion(changed));
                    Assert.Equal(known, source.IsKnown(changed));
                    Assert.Equal(beforeManifest, File.ReadAllBytes(manifest));
                    Assert.Equal(beforePayload, File.ReadAllBytes(payload));
                }

                using var retry = TilePendingSave.Prepare(doc, lease, TileNativeVersionSave.Instance,
                    force: false, replace: false);
                Assert.Equal(TileWorldSaveOutcome.Saved, retry.Commit());
            }

            Assert.Equal(survives, source.EnsureLoaded(changed) is not null);
            Assert.Equal(survives, File.Exists(TileWorldFile.RegionPath(path, changed)));
            Assert.NotNull(source.FindMarker("exit"));
            Assert.Equal(operation is not ("delete" or "recreate"), source.FindMarker("gate") is not null);
            TileWorldSource reopened = TileWorldSource.Open(path);
            Assert.Equal(survives, reopened.IsKnown(changed));
            Assert.Equal("Edited", reopened.Document.DisplayName);
        });
    }
}
