using System;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Tests.Catalog.Authoring;
using KhaozEngine.Tests.Catalog.Sqlite;
using KhaozEngine.Tests.Catalog.Store;
using Xunit;
using static KhaozEngine.Tests.Catalog.Authoring.TextAuthoringFixtures;

namespace KhaozEngine.Tests.Catalog.Publish;

/// <summary>A publish that names the draft its caller compared, through a wrapper whose freeze cannot compare it.</summary>
public sealed class ExpectedDraftWrapperTests
{
    static readonly ContentTypeId Thing = new(PublishFixtures.ThingTypeId);

    /// <summary>The wrapper's publish is compared on what it would publish, however late the draft changed.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AWrapperPublishesOnlyTheDraftItsCallerCompared(bool companion, bool changedAtTheFreeze)
    {
        using var root = new TemporaryRoot();
        var pack = new FileSystemPackStore(root.Path);
        ContentTypeRegistry registry = PublishFixtures.Registry(PublishFixtures.Thing);
        InMemoryContentAuthoringStore inner = PublishFixtures.Store(registry, pack);
        await PublishFixtures.ApplyAsync(inner, ContentEdit.Add(Thing, new ContentKey("compared"), PublishFixtures.Fields(1)));
        ContentDraft compared = (await inner.GetOpenDraftAsync())!;
        Task ChangeAsync() => PublishFixtures.ApplyAsync(
            inner, ContentEdit.Add(Thing, new ContentKey("later"), PublishFixtures.Fields(2)));
        Func<Task> atTheFreeze = changedAtTheFreeze ? ChangeAsync : () => Task.CompletedTask;
        IContentAuthoringStore wrapper = companion
            ? new TextStoreDouble(inner) { BeforeFreeze = atTheFreeze }
            : new EditBeforePolicyFreezeStore(inner, atTheFreeze);
        if (!changedAtTheFreeze)
        {
            await ChangeAsync();
        }

        var commit = new ContentPublishCommit(wrapper, pack, new ContentPublisher(wrapper, inner, registry));
        ContentPublishRequest request = PublishFixtures.Request(0);

        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => commit.PublishAsync(request with { ExpectedDraftHash = compared.Hash }));

        Assert.Equal(ContentAuthoringRefusal.FrozenDraftChanged, refused.Refusal);
        Assert.Equal(0, refused.ExpectedBaseVersion);
        Assert.Equal(0, await inner.GetActiveVersionAsync());
        ContentDraft standing = (await inner.GetOpenDraftAsync())!;
        Assert.Equal(2, standing.EditCount);
        Assert.False(standing.IsFrozen);
        Assert.Equal(1, (await commit.PublishAsync(request with { ExpectedDraftHash = standing.Hash })).VersionNumber);
    }

    /// <summary>Text that joined the compared rows is a changed draft, not a route that cannot carry it.</summary>
    [Fact]
    public async Task ARowOnlyWrapperSaysThatTheDraftChangedWhenTextJoinedIt()
    {
        using var files = new TemporaryCatalogDatabase();
        InMemoryContentAuthoringStore inner = TextStore(files.Pack());
        ContentDraft compared = await ApplyAsync(inner, new[] { Add() });
        await ApplyAsync(inner, null, ContentTextEdit.Set(Name, "Sword"));
        var wrapper = new RowOnlyStoreView(inner);
        var commit = new ContentPublishCommit(wrapper, inner.PackStore!, new ContentPublisher(wrapper, inner, TextRegistry()));

        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => commit.PublishAsync(TextAuthoringFixtures.Request(0) with { ExpectedDraftHash = compared.Hash }));

        Assert.Equal(ContentAuthoringRefusal.FrozenDraftChanged, refused.Refusal);
        Assert.False((await inner.GetOpenDraftAsync())!.IsFrozen);
    }
}
