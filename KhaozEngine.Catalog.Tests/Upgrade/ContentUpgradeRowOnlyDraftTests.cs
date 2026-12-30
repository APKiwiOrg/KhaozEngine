using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.Sqlite;
using KhaozEngine.Tests.Catalog.Publish;
using KhaozEngine.Tests.Catalog.Sqlite;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Another writer's edit around a run on a store WITHOUT the text companion, where the run compares and discards in two calls.</summary>
public sealed class ContentUpgradeRowOnlyDraftTests
{
    const string OperatorNote = "an operator's own afternoon";

    /// <summary>A draft that stands before the run could open its own is left alone, even under the runner's own actor and note.</summary>
    [Theory]
    [InlineData("an-operator")]
    [InlineData(UpgradeFixtures.Actor)]
    public Task ADraftOpenedBeforeTheRunsOwnIsLeftAloneAndNamed(string openedBy)
        => OtherWriterRacesAsync(
            DraftRaceMoment.BeforeTheRunOpensIts, sqlite: false, openedBy, ContentUpgradeRunner.NoteFor(UpgradeHarness.FirstId), "operator_row");

    /// <summary>An edit that joins the run's own draft is neither published nor discarded.</summary>
    [Theory]
    [InlineData(DraftRaceMoment.AfterTheRunOpenedIts, false)]
    [InlineData(DraftRaceMoment.AfterTheRunOpenedIts, true)]
    [InlineData(DraftRaceMoment.AfterTheRunsPublishFailed, false)]
    [InlineData(DraftRaceMoment.AfterTheRunsPublishFailed, true)]
    public Task AnOperatorEditInTheRunsOwnDraftSurvivesAndIsNamed(DraftRaceMoment moment, bool sqlite)
        => OtherWriterRacesAsync(moment, sqlite, "an-operator", OperatorNote, "new_row", "operator_row");

    static async Task OtherWriterRacesAsync(
        DraftRaceMoment moment, bool sqlite, string writer, string note, params string[] survivors)
    {
        using var files = new TemporaryCatalogDatabase();
        ContentTypeRegistry registry = PublishFixtures.Registry(PublishFixtures.Thing, PublishFixtures.Other);
        using ContentAuthoringStoreLease lease = await LeaseAsync(files, registry, sqlite);
        var race = new DraftRaceStore(
            lease.Store,
            moment,
            writer,
            note,
            [ContentEdit.Add(UpgradeFixtures.Thing, new ContentKey("operator_row"), PublishFixtures.Fields(77))]);

        ContentUpgradeReport report = await ContentUpgradeRunner.RunAsync(
            race, registry, SetFor(registry), UpgradeFixtures.Apply() with { Time = new SpentWaits() });

        Assert.True(race.Raced, "the other writer's edit never landed, so the interleaving was not exercised.");
        Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        ContentDraft? draft = await lease.Store.GetOpenDraftAsync();
        Assert.NotNull(draft);
        Assert.Equal(survivors, draft.Changes.Edits.Select(edit => edit.Key.ToString()));
        Assert.False(draft.IsFrozen, "the operator cannot edit or discard a draft the run left frozen.");
        ContentUpgradeDiagnostic named = Assert.Single(
            report.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen);
        Assert.Contains(draft.OpenedBy, named.Message, StringComparison.Ordinal);
        Assert.Contains(draft.Note, named.Message, StringComparison.Ordinal);
        Assert.Single(await lease.Store.ListVersionsAsync());
        Assert.Empty(await race.ListUpgradesAsync());
    }

    /// <summary>A clock whose waits end at once, so a run spends its whole patience without real time.</summary>
    sealed class SpentWaits : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    /// <summary>An OLDER catalog at version 1, in memory or on a real SQLite file.</summary>
    static async Task<ContentAuthoringStoreLease> LeaseAsync(
        TemporaryCatalogDatabase files,
        ContentTypeRegistry registry,
        bool sqlite)
    {
        IContentAuthoringStore store = sqlite
            ? new SqliteContentAuthoringStore(files.ConnectionString, registry, files.Pack())
            : new InMemoryContentAuthoringStore(registry, files.Pack());
        await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
        await store.ApplyEditsAsync(
            [ContentEdit.Add(UpgradeFixtures.Thing, new ContentKey("old_row"), PublishFixtures.Fields(11))],
            UpgradeFixtures.Actor,
            UpgradeFixtures.Operator,
            "seed the older catalog");
        await store.PublishAsync(PublishFixtures.Request(0));
        return new ContentAuthoringStoreLease(store);
    }

    /// <summary>The two definitions this build ships, over a registry, with their committed target bundle.</summary>
    static ContentUpgradeSet SetFor(ContentTypeRegistry registry)
    {
        ContentBundle target = UpgradeFixtures.Target(
            registry,
            UpgradeFixtures.Row(UpgradeFixtures.Thing, 1, "old_row", 11),
            UpgradeFixtures.Row(UpgradeFixtures.Other, 1, "new_row", 22),
            UpgradeFixtures.Row(UpgradeFixtures.Other, 2, "second_new_row", 33));
        return new ContentUpgradeSet(
            UpgradeFixtures.Adds(
                UpgradeHarness.FirstId, 1, target, UpgradeFixtures.Identity(UpgradeFixtures.Other, "new_row")),
            UpgradeFixtures.Adds(
                UpgradeHarness.SecondId,
                2,
                target,
                UpgradeFixtures.Identity(UpgradeFixtures.Other, "second_new_row")));
    }
}

/// <summary>One store held for the length of a test, disposed when it owns something disposable.</summary>
/// <param name="store">The store under test.</param>
internal sealed class ContentAuthoringStoreLease(IContentAuthoringStore store) : IDisposable
{
    /// <summary>The store.</summary>
    public IContentAuthoringStore Store => store;

    /// <inheritdoc />
    public void Dispose() => (store as IDisposable)?.Dispose();
}
