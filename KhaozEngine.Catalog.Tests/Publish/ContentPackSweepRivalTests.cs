using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Tests.Catalog.Store;
using KhaozEngine.Tests.Catalog.Upgrade;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Publish;

/// <summary>A sweep must keep what another publisher wrote for a version it has not committed yet.</summary>
public sealed class ContentPackSweepRivalTests
{
    static ContentTypeId Thing => new(PublishFixtures.ThingTypeId);

    [Fact]
    public async Task ASweepBesideAPublisherThatWroteItsFilesDeletesNothing()
    {
        using var root = new TemporaryRoot();
        var rival = await Rival.WithFilesWrittenAsync(root);

        ContentPackSweepResult sweep = await rival.Other.SweepAsync();

        Assert.False(sweep.Ran);
        Assert.Equal(ContentPackSweep.SkippedPublishInProgress, sweep.SkipReason);
        Assert.Equal(0, sweep.Deleted);
        await rival.CommitAsync();
        await rival.AssertItsFilesStandAsync();
    }

    /// <param name="beforeTheListing">Whether the rival commits before or after the sweep reads the file list.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APublisherThatCommitsWhileASweepRunsKeepsItsFiles(bool beforeTheListing)
    {
        using var root = new TemporaryRoot();
        var rival = await Rival.WithFilesWrittenAsync(root);
        KeyValuePair<string, string>[] unused = [new("test.orphan", "unused")];
        string orphan = ContentTextChunkCodec.Hash("en", unused);
        await rival.Packs.PutAsync(orphan, ContentTextChunkCodec.Encode("en", unused));
        if (beforeTheListing)
        {
            rival.Packs.BeforeEnumeration = _ => rival.CommitAsync();
        }
        else
        {
            rival.Packs.AfterEnumeration = _ => rival.CommitAsync();
        }

        ContentPackSweepResult sweep = await rival.Other.SweepAsync();

        Assert.True(sweep.Ran, sweep.SkipReason);
        Assert.False(await rival.Packs.ExistsAsync(orphan));
        await rival.AssertItsFilesStandAsync();
    }

    /// <summary>One published version, and a second publisher stopped between its files and its commit.</summary>
    sealed class Rival(
        InMemoryContentAuthoringStore store,
        ObservedFileSystemPacks packs,
        ContentPublishCommit other,
        ContentPublishPlan plan)
    {
        public ObservedFileSystemPacks Packs => packs;

        public ContentPublishCommit Other => other;

        public static async Task<Rival> WithFilesWrittenAsync(TemporaryRoot root)
        {
            ContentTypeRegistry registry = PublishFixtures.Registry(PublishFixtures.Thing);
            var packs = new ObservedFileSystemPacks(new FileSystemPackStore(root.Path));
            InMemoryContentAuthoringStore store = PublishFixtures.Store(registry, packs);
            await PublishFixtures.ApplyAsync(
                store, ContentEdit.Add(Thing, new ContentKey("one"), PublishFixtures.Fields(11)));
            await store.PublishAsync(PublishFixtures.Request(0));

            await PublishFixtures.ApplyAsync(
                store, ContentEdit.Add(Thing, new ContentKey("two"), PublishFixtures.Fields(22)));
            ContentPublishPlan plan = await PublishFixtures.Publisher(store, registry)
                .PrepareAsync(PublishFixtures.Request(1), await store.ReadPublishBaselineAsync());
            await PublishFixtures.Commit(store, packs, registry).WriteAsync(plan);
            return new Rival(store, packs, PublishFixtures.Commit(store, packs, registry), plan);
        }

        public Task CommitAsync() => store.CommitPublishAsync(plan, PublishFixtures.Request(1), packs);

        public async Task AssertItsFilesStandAsync()
        {
            ContentVersionRecord version = Assert.IsType<ContentVersionRecord>(await store.GetVersionAsync(2));
            IReadOnlyList<string> named = await ContentPackClosure.ReadAsync(
                packs, version.ServerManifestHash, version.ClientManifestHash);
            Assert.NotEmpty(named);
            foreach (string hash in named)
            {
                Assert.True(await packs.ExistsAsync(hash), hash);
            }
        }
    }
}
