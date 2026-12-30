using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>The opening of an upgrade's own draft, rows and text together.</summary>
public abstract partial class ContentAuthoringTextStoreConformance
{
    const string UpgradeNote = "content upgrade adds-sword";

    static readonly ContentUpgradeStamp Upgrade = new("adds-sword", 1);

    /// <summary>The returned draft holds the changes and nothing else, and carries the opening time the store kept, so it can be discarded exactly.</summary>
    [Fact]
    public virtual async Task AnUpgradesDraftHoldsExactlyItsChangesAndIsReturnedAsStored()
    {
        DateTimeOffset finerThanAnyColumn = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)).AddTicks(1_234_567);
        IContentTextAuthoringStore store = await OpenAsync(() => finerThanAnyColumn);

        ContentDraft opened = await OpenUpgradeDraftAsync(store, 0);

        Assert.Equal("sword", Assert.Single(opened.Changes.Edits).Key.ToString());
        Assert.Equal("Sword", Assert.Single(opened.TextState!.Edits).Value);
        Assert.Equal("en-us", Assert.Single(opened.TextState.Introductions).Language);
        Assert.Equal((0, Actor, UpgradeNote, false), (opened.BaseVersion, opened.OpenedBy, opened.Note, opened.IsFrozen));
        Assert.True(ContentTextCompatibility.SameDraft(opened, (await store.GetOpenDraftAsync())!));
        Assert.True(await store.TryDiscardChangesAsync(opened, Actor, Operator));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>Each refusal names its reason, an unknown field before everything else, and leaves the draft, the audit, the version and the ledger as they were.</summary>
    [Fact]
    public virtual async Task AnUpgradesDraftIsRefusedWholeWhenTheCatalogIsNotReadyForIt()
    {
        IContentTextAuthoringStore store = await OpenAsync();
        await ApplyAsync(store, null);
        ContentAuthoringException empty = await AssertOpeningRefusedAsync(store, 0, ContentAuthoringRefusal.DraftOpen);
        Assert.Equal((0, 0, 0), (empty.RowEditCount, empty.TextEditCount, empty.LanguageIntroductionCount));

        await ApplyAsync(store, [Add("shield")], Set("shield", NameField, "fr", "Bouclier"));
        ContentAuthoringException held = await AssertOpeningRefusedAsync(store, 0, ContentAuthoringRefusal.DraftOpen);
        Assert.Equal((1, 1, 1), (held.RowEditCount, held.TextEditCount, held.LanguageIntroductionCount));
        Assert.Equal(nameof(IContentUpgradeLedger.OpenUpgradeDraftAsync), held.MemberName);

        await store.FreezeChangesAsync(0);
        await AssertOpeningRefusedAsync(store, 0, ContentAuthoringRefusal.DraftOpen);
        await AssertOpeningRefusedAsync(
            store, 0, ContentAuthoringRefusal.FieldUnknown, ContentEdit.Add(Item, new ContentKey("bow"), [new ContentFieldEdit("nowhere", Value(1)[0].Value)]));

        await store.PublishAsync(Request(0) with { Upgrade = Upgrade });
        ContentAuthoringException moved = await AssertOpeningRefusedAsync(store, 0, ContentAuthoringRefusal.BaseVersionMoved);
        Assert.Equal((0, 1), (moved.ExpectedBaseVersion, moved.ActualBaseVersion));

        ContentAuthoringException recorded = await AssertOpeningRefusedAsync(store, 1, ContentAuthoringRefusal.UpgradeAlreadyRecorded);
        Assert.Equal(Upgrade.Id, recorded.UpgradeId);
    }

    /// <summary>A person's text in the draft of an upgrade that has none is a person's edit like any other.</summary>
    [Fact]
    public virtual async Task APersonsTextInARowOnlyUpgradesDraftIsLeftAndNamed()
    {
        IContentTextAuthoringStore store = await OpenAsync();
        await ApplyAsync(store, [Add("sword")], Set("sword", NameField, "en", "Sword"));
        await store.PublishAsync(Request(0));
        var runner = new UpgradeRunnerRaceStore(store, TextRegistry());
        runner.Once(UpgradeRunnerStep.Publishing, () => store.ApplyChangesAsync(
            new ContentAuthoringChanges([], [Set("sword", DescriptionField, "en", "A person's words")]),
            "person",
            "oid:person",
            string.Empty));

        ContentUpgradeReport report = await ContentUpgradeRunner.RunAsync(
            runner,
            TextRegistry(),
            new ContentUpgradeSet(new ContentUpgradeDefinition(
                "adds-shield", 1, "adds a shield", _ => ContentUpgradePlan.Changes([Add("shield")], ["adds a shield"]))),
            new ContentUpgradeOptions(ContentUpgradeMode.Apply, Actor, Operator, 0, 0));

        Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        Assert.Equal(1, await store.GetActiveVersionAsync());
        ContentDraft draft = (await store.GetOpenDraftAsync())!;
        Assert.Equal((1, 1, false), (draft.EditCount, draft.TextEditCount, draft.IsFrozen));
    }

    static Task<ContentDraft> OpenUpgradeDraftAsync(IContentTextAuthoringStore store, int expectedVersion, params ContentEdit[] more)
        => ((IContentUpgradeLedger)store).OpenUpgradeDraftAsync(
            Upgrade,
            new ContentAuthoringChanges([Add("sword"), .. more], [Set("sword", NameField, "EN-us", "Sword")]),
            expectedVersion,
            Actor,
            Operator,
            UpgradeNote);

    static async Task<ContentAuthoringException> AssertOpeningRefusedAsync(
        IContentTextAuthoringStore store, int expectedVersion, ContentAuthoringRefusal refusal, params ContentEdit[] more)
    {
        ContentDraft? draft = await store.GetOpenDraftAsync();
        (int, int, int) before = await CountsAsync(store);

        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => OpenUpgradeDraftAsync(store, expectedVersion, more));

        Assert.Equal(refusal, refused.Refusal);
        Assert.Equal(before, await CountsAsync(store));
        ContentDraft? after = await store.GetOpenDraftAsync();
        Assert.True(draft is null ? after is null : after is not null && ContentTextCompatibility.SameDraft(draft, after));
        return refused;
    }

    static async Task<(int Active, int Audit, int Ledger)> CountsAsync(IContentTextAuthoringStore store)
        => (await store.GetActiveVersionAsync(), (await AuditAsync(store)).Count, (await ((IContentUpgradeLedger)store).ListUpgradesAsync()).Count);
}
