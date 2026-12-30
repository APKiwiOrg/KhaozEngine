using System;
using System.IO;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileSaveStateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Saves_remember_each_copy_independently_of_the_home_clock(bool copyAFirst)
    {
        using var tmp = new TempDir();
        var home = new TileFolderId(1, 1, 0);
        var a = new TileFolderId(1, 2, 0);
        var b = new TileFolderId(1, 3, 0);
        var initial = new TileSavedManifest(default, null, at: 1);
        var firstCopy = new TileSavedManifest(default, null, at: 2);
        var secondCopy = new TileSavedManifest(default, null, at: 3);
        var newHome = new TileSavedManifest(default, null, at: 4);
        string homePath = tmp.Sub("home");
        string aPath = tmp.Sub("a");
        string bPath = tmp.Sub("b");

        TileSaveState state = Commit(TileSaveState.Empty, homePath, home, initial);
        state = copyAFirst
            ? Commit(Commit(state, aPath, a, firstCopy), bPath, b, secondCopy)
            : Commit(Commit(state, bPath, b, secondCopy), aPath, a, firstCopy);

        Assert.Same(initial, state.HomeBaseline!.Known);
        Assert.Equal(initial.At, state.SavedAt);
        state = Commit(state, homePath, home, newHome);
        Assert.Same(newHome, state.HomeBaseline!.Known);
        Assert.Equal(newHome.At, state.SavedAt);
        Assert.Same(firstCopy, Target(state, aPath, a).Baseline!.Known);
        Assert.Same(secondCopy, Target(state, bPath, b).Baseline!.Known);
    }

    [Fact]
    public void Uncertain_first_copy_keeps_the_observed_and_attempted_revisions()
    {
        using var tmp = new TempDir();
        var home = new TileFolderId(1, 1, 0);
        var copy = new TileFolderId(1, 2, 0);
        var initial = new TileSavedManifest(default, null, at: 1);
        var previous = new TileSavedManifest(default, TileManifestRows.Stage(new(), ""));
        var next = new TileSavedManifest(default, null, at: 2);
        string copyPath = tmp.Sub("copy");
        var state = TileSaveState.Opened(tmp.Sub("home"), home, initial);

        var pending = state.Prepare(Target(state, copyPath, copy), previous, next);
        var retry = Target(pending.Uncertain, copyPath, copy);
        Assert.Same(previous, retry.Baseline!.Known);
        Assert.Same(next, retry.Baseline.Attempted);
        Assert.Same(initial, pending.Uncertain.HomeBaseline!.Known);
        Assert.Equal(initial.At, pending.Uncertain.SavedAt);
        Assert.Null(Target(pending.Committed, copyPath, copy).Baseline!.Attempted);
        Assert.Null(Target(state, copyPath, copy).Baseline);
    }

    [Fact]
    public void Physical_home_is_recognized_through_an_alias_under_the_lock()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("home");
        TileWorldFile.Save(TileWorldTestData.FlatWorld(), path);
        var source = TileWorldSource.Open(path);
        var state = source.Document.SaveState;
        string alias = tmp.Sub("alias");
        Directory.CreateSymbolicLink(alias, path);

        using var lease = TileSaveLock.Acquire(alias, create: false);
        var target = Target(state, alias, lease.Folder);
        Assert.True(target.AtHome);
        Assert.Equal(TileWorldHash.OfRegionBytes(File.ReadAllBytes(TileWorldFile.ManifestPath(path))),
            target.Baseline!.Known.Hash);
    }

    [Fact]
    public void A_new_copy_folder_with_a_reused_number_does_not_inherit_the_deleted_copy()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("home");
        string oldCopy = tmp.Sub("old-copy");
        var doc = TileWorldTestData.FlatWorld();
        doc.DisplayName = "Home";
        TileWorldFile.Save(doc, home);
        var homeIdentity = doc.SaveState.Home;
        Assert.NotNull(homeIdentity);
        TileWorldFile.Save(doc, oldCopy);

        TileFolderId deleted;
        using (var lease = TileSaveLock.Acquire(oldCopy, create: false))
            deleted = lease.Folder;
        Directory.Delete(oldCopy, recursive: true);

        string newCopy = tmp.Sub("new-copy");
        Directory.CreateDirectory(newCopy);
        var reused = new khaoz_tiles_folder_id
        {
            volume = deleted.Volume, file_id_low = deleted.Low, file_id_high = deleted.High ^ 1UL,
        };
        doc.DisplayName = "New copy";
        using (var lease = TileSaveLock.Acquire(newCopy, create: false, identityOverride: reused))
        using (var pending = TilePendingSave.Prepare(doc, lease, TileNativeVersionSave.Instance,
                   force: false, replace: false, copyOnly: true))
            pending.ThrowIfFailed(pending.Commit());

        Assert.Equal("New copy", TileWorldFile.Load(newCopy).DisplayName);
        Assert.Equal("Home", TileWorldFile.Load(home).DisplayName);
        Assert.Equal(homeIdentity, doc.SaveState.Home);
    }

    [Fact]
    public void Replaced_directory_remains_a_tracked_destination_even_with_force()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("home");
        var home = new TileFolderId(1, 1, 0);
        var replacement = new TileFolderId(1, 2, 0);
        var state = TileSaveState.Opened(path, home, new(default, null));

        var target = state.Destination(path, path, replacement, force: true, replace: false);
        Assert.True(target.AtHome);
        Assert.True(target.ReplacedFolder);
        Assert.Same(state.HomeBaseline, target.Baseline);
    }

    static TileSaveDestination Target(TileSaveState state, string path, TileFolderId folder) =>
        state.Destination(path, path, folder, force: false, replace: false);

    static TileSaveState Commit(TileSaveState state, string path, TileFolderId folder, TileSavedManifest next) =>
        state.Prepare(Target(state, path, folder), new(default, null), next).Committed;
}
