using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

[Collection("AllocSensitive")]
public sealed class TileSaveCommitMemoryTests
{
    /// <summary>A failure after the files are written would leave a saved world that still counts as edited.</summary>
    [Fact]
    public void A_home_save_needs_no_memory_after_its_files_are_written()
    {
        Save();
        Assert.Equal(0, Save());

        static long Save()
        {
            using var tmp = new TempDir();
            string home = tmp.Sub("home");
            RegionCoord edited = default, untouched = new(1, 0);
            TileWorldDocument doc = TileWorldTestData.FlatWorld(1, edited, untouched);
            doc.SetMarker("gate", TileRegion.Size + 1, 1, 0);
            var editing = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
            editing.Execute(Block(1));
            var backend = new Backend();
            Directory.CreateDirectory(home);
            using var lease = TileSaveLock.Acquire(home, create: true);
            using var pending = TilePendingSave.Prepare(doc, lease, backend, force: false, replace: false, create: true);
            editing.Execute(Block(2));

            TileWorldSaveOutcome outcome = pending.Commit();
            long used = GC.GetAllocatedBytesForCurrentThread() - backend.Plan!.BytesWhenWritten;

            Assert.Equal(TileWorldSaveOutcome.Saved, outcome);
            Assert.False(doc.GetRegion(untouched)!.Dirty);
            Assert.True(doc.GetRegion(edited)!.Dirty);
            Assert.True(editing.IsDirty);
            return used;
        }

        static SetTilesCommand Block(int x) => new(new(x, 1, 1, 1), 0, null, null, null, null, TileSettings.Blocked);
    }

    sealed class Backend : ITileSaveBackend
    {
        internal WatchedSave? Plan { get; private set; }

        public TilePreparedSave Prepare(TileSaveLock lease, TileSaveDestination destination, TileVersionHold version,
            RegionCoord[] changed, bool create) =>
            Plan = new(TileNativeVersionSave.Instance.Prepare(lease, destination, version, changed, create));
    }

    sealed class WatchedSave(TilePreparedSave save) : TilePreparedSave
    {
        internal long BytesWhenWritten { get; private set; }
        internal override TileSavedManifest Previous => save.Previous;
        internal override TileSavedManifest Next => save.Next;
        internal override IReadOnlyDictionary<RegionCoord, string> ResidentHashes => save.ResidentHashes;

        internal override TileWorldSaveOutcome Commit()
        {
            TileWorldSaveOutcome outcome = save.Commit();
            BytesWhenWritten = GC.GetAllocatedBytesForCurrentThread();
            return outcome;
        }

        internal override void ThrowFailure() => save.ThrowFailure();

        public override void Dispose()
        {
            if (RetainedNext) save.RetainSnapshots(RetainedPrevious);
            save.Dispose();
        }
    }
}
