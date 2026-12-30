using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>What a freeze guards when a second publisher of the same base version is at work.</summary>
public abstract partial class ContentAuthoringStoreConformance
{
    /// <summary>A freeze for a version the store has left is refused, and the marker standing there stays.</summary>
    [Fact]
    public virtual async Task AFreezeForAnEarlierVersionIsRefusedAndLeavesTheMarkerStanding()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await ApplyAsync(store, ContentEdit.Update(Thing, 1, new ContentKey("one"), CatalogFixtures.Fields(22)));
        await store.FreezeDraftAsync(1);

        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => store.FreezeDraftAsync(0));

        Assert.Equal(ContentAuthoringRefusal.BaseVersionMoved, refused.Refusal);
        Assert.Equal(ContentAuthoringException.BaseVersionMovedReason, refused.Reason);
        Assert.Equal(0, refused.ExpectedBaseVersion);
        Assert.Equal(1, refused.ActualBaseVersion);
        Assert.Equal(1, (await DraftAsync(store)).FrozenForBaseVersion);
    }

    /// <summary>A row-only commit never publishes over an edit that replaced one of its own.</summary>
    [Fact]
    public virtual async Task ARowOnlyCommitRefusesADraftThatWasEditedUnderIt()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentAuthoringException refused = await CommitRowsOverAsync(store, async () =>
        {
            await store.ClearDraftFreezeAsync();
            await ApplyAsync(store, ContentEdit.Update(Thing, 1, new ContentKey("one"), CatalogFixtures.Fields(99)));
            await store.FreezeDraftAsync(1);
        });

        Assert.Equal(ContentAuthoringRefusal.FrozenDraftChanged, refused.Refusal);
        Assert.Equal(ContentAuthoringException.FrozenDraftChangedReason, refused.Reason);
        Assert.Equal(1, refused.ExpectedBaseVersion);
        ContentEdit kept = Assert.Single((await DraftAsync(store)).Changes.Edits);
        Assert.Equal(99, Assert.Single(kept.Fields).Value.Number);
        Assert.Equal(1, await store.GetActiveVersionAsync());
    }

    /// <summary>A released draft is open for edits, so a row-only commit no longer trusts it.</summary>
    [Fact]
    public virtual async Task ARowOnlyCommitRefusesADraftWhoseFreezeWasReleased()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentAuthoringException refused = await CommitRowsOverAsync(store, () => store.ClearDraftFreezeAsync());

        Assert.Equal(ContentAuthoringRefusal.FrozenDraftChanged, refused.Refusal);
        Assert.Equal(1, await store.GetActiveVersionAsync());
    }

    /// <summary>A row-only commit whose draft was discarded publishes nothing.</summary>
    [Fact]
    public virtual async Task ARowOnlyCommitRefusesADraftThatIsGone()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentAuthoringException refused = await CommitRowsOverAsync(store, async () =>
        {
            await store.ClearDraftFreezeAsync();
            await store.DiscardDraftAsync(CatalogFixtures.Actor, CatalogFixtures.Operator);
        });

        Assert.Equal(ContentAuthoringRefusal.FrozenDraftLost, refused.Refusal);
        Assert.Equal(ContentAuthoringException.FrozenDraftChangedReason, refused.Reason);
        Assert.Equal(1, await store.GetActiveVersionAsync());
    }

    /// <summary>Publishes through a view with no text companion, with a rival's work between the pack write and the commit.</summary>
    async Task<ContentAuthoringException> CommitRowsOverAsync(IContentAuthoringStore store, System.Func<Task> rival)
    {
        await ApplyAsync(store, ContentEdit.Update(Thing, 1, new ContentKey("one"), CatalogFixtures.Fields(22)));
        var view = new RowOnlyStoreView(store);
        ContentAuthoringException? rivalRefusal = null;
        var commit = new ContentPublishCommit(view, PackOf(store), new ContentPublisher(view, Ids(store), Registry, step =>
        {
            if (step == ContentPublishStep.BeforeCommit)
            {
                rivalRefusal = Refusal(rival);
            }
        }));

        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => commit.PublishAsync(Request(1)));
        Assert.Null(rivalRefusal);
        return refused;
    }

    /// <summary>An ordinary publish that fails or is cancelled during an import leaves the import's draft closed, on either publish route.</summary>
    [Fact]
    public virtual async Task AFailedOrdinaryPublishLeavesARunningImportsDraftClosed()
    {
        IContentAuthoringStore store = await ResetToEmptyAsync();
        ContentAuthoringException? publish = null;
        ContentAuthoringException? rowOnlyPublish = null;
        Exception? cancelled = null;
        ContentAuthoringException? edit = null;
        bool ran = false;
        var view = new RowOnlyStoreView(store);
        var rowOnly = new ContentPublishCommit(view, PackOf(store), new ContentPublisher(view, Ids(store), Registry));
        CatalogFixtures.SetPublishStepHook(store, _ => { }, beforeFreeze: () =>
        {
            if (!ran)
            {
                ran = true;
                publish = Refusal(() => store.PublishAsync(RejectedRequest(0)));
                rowOnlyPublish = Refusal(() => rowOnly.PublishAsync(RejectedRequest(0)));
                cancelled = Record.Exception(
                    () => store.PublishAsync(RejectedRequest(0), new CancellationToken(canceled: true)).GetAwaiter().GetResult());
                edit = Refusal(() => ApplyAsync(
                    store, ContentEdit.Add(Thing, new ContentKey("rival"), CatalogFixtures.Fields(99))));
            }
        });

        await store.ImportBundleAsync(SeedBundle(FamilyKey), CatalogFixtures.Actor, CatalogFixtures.Operator, "seed");

        Assert.Equal(ContentAuthoringRefusal.CandidateRejected, publish?.Refusal);
        Assert.Equal(ContentAuthoringRefusal.CandidateRejected, rowOnlyPublish?.Refusal);
        Assert.NotNull(cancelled);
        AssertImportHeldDraft(edit, nameof(IContentAuthoringStore.ApplyEditsAsync));
        Assert.Equal(["forty", "forty_one"], Keys(await RowsAsync(store, includeRetired: true)));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>A failed first publish gives back its own freeze and leaves a dead one's, and the next publish gets through both.</summary>
    [Fact]
    public virtual async Task AFirstPublishThatDiedKeepsHandEditsOutUntilTheNextPublishSucceeds()
    {
        IContentAuthoringStore store = await ResetToEmptyAsync();
        await ApplyAsync(store, ContentEdit.Add(Thing, new ContentKey("one"), CatalogFixtures.Fields(11)));
        await AssertRejectedAsync(store);
        Assert.False((await DraftAsync(store)).IsFrozen);

        await store.FreezeDraftAsync(0);
        await AssertRejectedAsync(store);
        AssertImportHeldDraft(
            Refusal(() => ApplyAsync(store, ContentEdit.Add(Thing, new ContentKey("two"), CatalogFixtures.Fields(22)))),
            nameof(IContentAuthoringStore.ApplyEditsAsync));

        await store.PublishAsync(Request(0));
        Assert.Equal(["one"], Keys(await RowsAsync(store)));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    static async Task AssertRejectedAsync(IContentAuthoringStore store)
        => Assert.Equal(
            ContentAuthoringRefusal.CandidateRejected,
            (await Assert.ThrowsAsync<ContentAuthoringException>(() => store.PublishAsync(RejectedRequest(0)))).Refusal);

    static ContentPublishRequest RejectedRequest(int expectedBaseVersion)
        => Request(expectedBaseVersion) with { PublishPolicy = new RejectEveryRow(Thing) };
}

/// <summary>A publish policy that no candidate with a row of its type passes.</summary>
internal sealed class RejectEveryRow(ContentTypeId type) : IContentPublishPolicy
{
    public void Validate(
        ContentPublishPolicySnapshot baseline, ContentPublishPolicySnapshot candidate, ICollection<ContentFinding> findings)
    {
        foreach (ContentPublishPolicyRow row in candidate.Rows(type))
        {
            findings.Add(row.Finding("TEST0001", "this policy accepts no row."));
        }
    }
}

/// <summary>A store seen through the row-only seam alone, which is what a wrapper without the text companion publishes by.</summary>
internal sealed class RowOnlyStoreView(IContentAuthoringStore inner) : ForwardingContentAuthoringStore(inner);
