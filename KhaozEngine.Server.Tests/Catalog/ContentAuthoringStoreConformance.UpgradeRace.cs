using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>Whose draft stands in the one draft's place while an upgrade runner works, forced once at a named step.</summary>
public abstract partial class ContentAuthoringStoreConformance
{
    /// <summary>The id of the first definition of the race set.</summary>
    protected const string RaceFirstId = "conformance-race-adds-two";

    /// <summary>The id of the second definition of the race set, which plans on the first one's result.</summary>
    protected const string RaceSecondId = "conformance-race-adds-three";

    const string RaceBothId = "conformance-race-adds-both";

    const string OperatorNote = "an operator's own afternoon";

    /// <summary>Where an operator edits the runner's own draft, and whether the commit fault before it passes.</summary>
    public static TheoryData<UpgradeRunnerStep, bool> OperatorEdits => new()
    {
        { UpgradeRunnerStep.DraftWritten, false },
        { UpgradeRunnerStep.Discard, true },
        { UpgradeRunnerStep.Discard, false },
    };

    /// <summary>A runner whose rival published everything before it opened its draft writes no edit, and a draft opened since then is not in its way.</summary>
    public virtual async Task ARunnerThatOpensItsDraftTooLateWritesNothing(bool anOperatorDraftStands)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold beforeOpen = race.Hold();
        race.First.Once(UpgradeRunnerStep.DraftOpening, beforeOpen.PauseAsync);

        await race.StartFirstUntilAsync(beforeOpen);
        ContentUpgradeReport second = await race.SecondReportAsync();
        if (anOperatorDraftStands)
        {
            await store.ApplyEditsAsync([OperatorEdit], "a-human-operator", "oid:operator", OperatorNote);
        }

        int edits = await AuditCountAsync(store, ContentAuditActions.DraftEdit);
        beforeOpen.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();

        Assert.True(second.Success, Lines(second));
        Assert.True(first.Success, Lines(first));
        Assert.Empty(race.FirstWaits.Waits);
        Assert.Equal(edits, await AuditCountAsync(store, ContentAuditActions.DraftEdit));
        Assert.Equal(anOperatorDraftStands, await store.GetOpenDraftAsync() is not null);
        await AssertLedgerAsync(store, (RaceFirstId, 2), (RaceSecondId, 3));
    }

    /// <summary>An edit another writer puts into the runner's draft is never published or discarded, and the run names the draft.</summary>
    public virtual async Task AnOperatorEditInTheRunnersDraftSurvivesAndIsNamed(UpgradeRunnerStep step, bool faultPasses)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        bool failedCommit = step == UpgradeRunnerStep.Discard;
        if (failedCommit)
        {
            race.First.Once(
                UpgradeRunnerStep.Commit, () => throw (faultPasses ? Deadlock() : new IOException("the disk is full.")), RaceFirstId);
        }

        race.First.Once(step, () => store.ApplyEditsAsync([OperatorEdit], "a-human-operator", "oid:operator", string.Empty));

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(
            failedCommit && !faultPasses ? ContentUpgradeOutcome.Failed : ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        AssertNamesTheDraft(report, UpgradeActor, ContentUpgradeRunner.NoteFor(RaceFirstId));
        Assert.Empty(race.FirstWaits.Waits);
        Assert.Single(await store.ListVersionsAsync());
        Assert.Empty(await Ledger(store).ListUpgradesAsync());
        ContentDraft draft = await DraftAsync(store);
        Assert.Equal(["two", "one"], draft.Changes.Edits.Select(edit => edit.Key.ToString()));
        Assert.False(draft.IsFrozen, "the operator cannot edit or discard a draft the run left frozen.");
    }

    /// <summary>A person's own draft survives although its opener is the runner's identity and the run planned every edit in it.</summary>
    [Fact]
    public virtual async Task AnOperatorsOwnDraftOfPlannedEditsSurvivesTheRunnersDiscard()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw Deadlock(), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, async () =>
        {
            await store.DiscardDraftAsync(UpgradeActor, "oid:operator");
            await store.ApplyEditsAsync(
                [RaceEdit(2, "two", 22), RaceEdit(3, "three", 33)], UpgradeActor, "oid:operator", OperatorNote);
        });

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        AssertNamesTheDraft(report, UpgradeActor, OperatorNote);
        ContentDraft draft = await DraftAsync(store);
        Assert.Equal(OperatorNote, draft.Note);
        Assert.Equal(2, draft.EditCount);
        Assert.Single(await store.ListVersionsAsync());
    }

    /// <summary>A runner whose publish failed leaves the draft that its rival has opened for the next upgrade.</summary>
    [Fact]
    public virtual async Task ARivalsNextDraftSurvivesTheRunnersDiscard()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold beforeCommit = race.Hold();
        RunnerHold beforeDiscard = race.Hold();
        RunnerHold rivalsNext = race.Hold();
        race.First.Once(UpgradeRunnerStep.Commit, beforeCommit.PauseAsync, RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, beforeDiscard.PauseAsync);
        race.Second.Once(UpgradeRunnerStep.DraftWritten, rivalsNext.PauseAsync, RaceSecondId);

        await race.StartFirstUntilAsync(beforeCommit);
        await race.StartSecondUntilAsync(rivalsNext);
        beforeCommit.Lift();
        await race.FirstReachesAsync(beforeDiscard);
        beforeDiscard.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();
        rivalsNext.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();

        Assert.True(first.Success, Lines(first));
        Assert.True(second.Success, Lines(second));
        Assert.DoesNotContain(first.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen);
        Assert.Equal(0, await AuditCountAsync(store, ContentAuditActions.DraftDiscard));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A changed draft that another publisher holds stays frozen, and the report says how to open it.</summary>
    [Fact]
    public virtual async Task AChangedDraftThatAnotherPublisherHoldsStaysFrozenAndTheReportSaysHowToOpenIt()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Publishing, async () =>
        {
            await store.ApplyEditsAsync([OperatorEdit], "a-human-operator", "oid:operator", string.Empty);
            await store.FreezeDraftAsync(1);
        });

        ContentUpgradeReport first = await race.FirstReportAsync();
        ContentUpgradeReport next = await race.SecondReportAsync();

        Assert.True((await DraftAsync(store)).IsFrozen);
        Assert.All([first, next], report =>
        {
            Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
            Assert.Contains(
                nameof(IContentAuthoringStore.ClearDraftFreezeAsync),
                Assert.Single(report.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen).Message,
                StringComparison.Ordinal);
        });
    }

    /// <summary>A publish that is cancelled or breaks off under its freeze leaves a draft that a person can edit and discard.</summary>
    public virtual async Task AFreezeWhosePublishBrokeOffIsReleased(bool cancelled)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Frozen, async () =>
        {
            Assert.True((await DraftAsync(store)).IsFrozen);
            if (cancelled)
            {
                await race.FirstCancel.CancelAsync();
            }

            race.FirstCancel.Token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("a defect no run answers with a report.");
        });

        Exception? ended = await Record.ExceptionAsync(race.FirstReportAsync);

        Assert.True(cancelled ? ended is OperationCanceledException : ended is InvalidOperationException, ended?.ToString());
        await store.ApplyEditsAsync([OperatorEdit], "a-human-operator", "oid:operator", string.Empty);
        Assert.Equal(2, (await DraftAsync(store)).EditCount);
        await store.DiscardDraftAsync("a-human-operator", "oid:operator");
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>A freeze that is in the store although its answer was lost is released, so the runner can discard its draft and finish.</summary>
    [Fact]
    public virtual async Task AFreezeWhoseAnswerWasLostIsReleased()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Frozen, () => throw Deadlock());

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.True(report.Success, Lines(report));
        Assert.Equal(1, await AuditCountAsync(store, ContentAuditActions.DraftDiscard));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A deadlock in the release is repeated, and a release that never works leaves a draft that the next attempt takes over.</summary>
    public virtual async Task AReleaseThatDeadlocksDoesNotLockTheDraftAway(bool forGood)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);
        void Refuse() => race.First.Once(UpgradeRunnerStep.Releasing, () =>
        {
            if (forGood)
            {
                Refuse();
            }

            throw Deadlock();
        });
        Refuse();

        ContentUpgradeReport report = await race.FirstReportAsync();

        if (forGood)
        {
            Assert.True(report.Success, Lines(report));
            await AssertRaceSetPublishedOnceAsync(store);
            return;
        }

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>A draft that replaced the runner's own before its freeze is a person's to keep, or a rival's to finish.</summary>
    public virtual async Task ADraftThatReplacedTheRunnersOwnIsJudgedAnew(bool byAnOperator)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Publishing, async () =>
        {
            ContentDraft own = await DraftAsync(store);
            await store.DiscardDraftAsync(UpgradeActor, "oid:rival");
            await store.ApplyEditsAsync(own.Changes.Edits, byAnOperator ? "a-human-operator" : UpgradeActor, "oid:rival", own.Note);
        });

        ContentUpgradeReport report = await race.FirstReportAsync();

        if (!byAnOperator)
        {
            Assert.True(report.Success, Lines(report));
            await AssertRaceSetPublishedOnceAsync(store);
            return;
        }

        Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        AssertNamesTheDraft(report, "a-human-operator", ContentUpgradeRunner.NoteFor(RaceFirstId));
        Assert.False((await DraftAsync(store)).IsFrozen);
        Assert.Single(await store.ListVersionsAsync());
    }

    /// <summary>A draft that a rival froze again before the runner's discard is left to it, even when the runner's own fault does not pass.</summary>
    [Fact]
    public virtual async Task ADraftThatARivalHoldsAtTheDiscardIsWaitedFor()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, () => store.FreezeDraftAsync(1));

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.True(report.Success, Lines(report));
        Assert.Equal(0, await AuditCountAsync(store, ContentAuditActions.DraftDiscard));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A runner that fails on a dead one's frozen draft discards it like its own.</summary>
    [Fact]
    public virtual async Task ARunnerThatFailsOnATakenOverDraftDiscardsIt()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.DieAt(UpgradeRunnerStep.Frozen, RaceFirstId);
        await Assert.ThrowsAsync<RunnerDeath>(race.FirstReportAsync);
        race.Second.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);

        ContentUpgradeReport report = await race.SecondReportAsync();

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Null(await store.GetOpenDraftAsync());
        Assert.Single(await store.ListVersionsAsync());
    }

    /// <summary>A draft on a later version than the runner planned on is planned again, so the bar for servers that version set never falls.</summary>
    [Fact]
    public virtual async Task ADraftOnALaterVersionIsNotPublishedWithTheOldVersionsMinimums()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.DraftOpening, async () =>
        {
            await ApplyAsync(store, OperatorEdit);
            await store.PublishAsync(Request(1) with { MinimumServerBuild = 9 });
            await store.ApplyEditsAsync(
                [RaceEdit(2, "two", 22)], UpgradeActor, "oid:rival", ContentUpgradeRunner.NoteFor(RaceFirstId));
        });

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.True(report.Success, Lines(report));
        await AssertLedgerRowsAsync(store, (RaceFirstId, 3), (RaceSecondId, 4));
        Assert.All(
            (await store.ListVersionsAsync()).Where(version => version.VersionNumber > 1),
            version => Assert.Equal(9, version.MinimumServerBuild));
    }

    /// <summary>A draft whose runner is alive between open and freeze is published once, and neither run takes the other for dead.</summary>
    [Fact]
    public virtual async Task ADraftTakenOverFromALivingRivalIsPublishedOnce()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold beforeOpen = race.Hold();
        RunnerHold rivalsDraft = race.Hold();
        race.First.Once(UpgradeRunnerStep.DraftOpening, beforeOpen.PauseAsync);
        race.Second.Once(UpgradeRunnerStep.DraftWritten, rivalsDraft.PauseAsync, RaceFirstId);

        await race.StartFirstUntilAsync(beforeOpen);
        await race.StartSecondUntilAsync(rivalsDraft);
        beforeOpen.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();
        rivalsDraft.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();

        Assert.All([first, second], report =>
        {
            Assert.True(report.Success, Lines(report));
            Assert.DoesNotContain(
                report.Diagnostics, line => line.Code is ContentUpgradeCodes.DraftRecovered or ContentUpgradeCodes.OperatorDraftOpen);
        });
        Assert.Empty(race.FirstWaits.Waits);
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A deadlock in the runner's own discard is repeated, and a discard that never works leaves the draft for the next run.</summary>
    public virtual async Task ADiscardThatDeadlocksIsRepeatedForTheRunnersPatience(bool forGood)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw Deadlock(), RaceFirstId);
        void Refuse() => race.First.Once(UpgradeRunnerStep.Discard, () =>
        {
            if (forGood)
            {
                Refuse();
            }

            throw Deadlock();
        });
        Refuse();

        ContentUpgradeReport first = await race.FirstReportAsync();

        if (forGood)
        {
            Assert.Equal(ContentUpgradeOutcome.Failed, first.Outcome);
            Assert.Contains(first.Diagnostics, line => line.Code == ContentUpgradeCodes.PublishFailed);
            Assert.Equal(
                TimeSpan.FromSeconds(30.5), race.FirstWaits.Waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait));
            Assert.NotNull(await store.GetOpenDraftAsync());
            ContentUpgradeReport next = await race.SecondReportAsync();
            Assert.True(next.Success, Lines(next));
        }
        else
        {
            Assert.True(first.Success, Lines(first));
        }

        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A draft whose opening was never confirmed is finished, by the same run when the fault passes and else by the next one.</summary>
    public virtual async Task ADraftWhoseOpeningWasNotConfirmedIsFinished(bool faultPasses)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(
            UpgradeRunnerStep.DraftWritten, () => throw (faultPasses ? Deadlock() : new IOException("the connection dropped.")));

        ContentUpgradeReport first = await race.FirstReportAsync();

        Assert.Equal(faultPasses ? ContentUpgradeOutcome.Applied : ContentUpgradeOutcome.Failed, first.Outcome);
        if (!faultPasses)
        {
            ContentUpgradeReport next = await race.SecondReportAsync();
            Assert.True(next.Success, Lines(next));
        }

        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>Two builds that begin with different upgrades never share a draft, even where both plans together are a third upgrade's.</summary>
    [Fact]
    public virtual async Task TwoUpgradesNeverShareOneDraft()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(
            this, store, OverlappingSet(RaceFirstId, RaceSecondId), null, OverlappingSet(RaceSecondId, RaceFirstId));
        RunnerHold rivalsGate = race.Hold();
        RunnerHold written = race.Hold();
        RunnerHold rivalWaits = race.Track(race.SecondWaits.HoldNext());
        race.Second.Once(UpgradeRunnerStep.DraftOpening, rivalsGate.PauseAsync);
        race.First.Once(UpgradeRunnerStep.DraftWritten, written.PauseAsync, RaceFirstId);

        await race.StartSecondUntilAsync(rivalsGate);
        await race.StartFirstUntilAsync(written);
        rivalsGate.Lift();
        await race.SecondReachesAsync(rivalWaits);
        ContentEdit only = Assert.Single((await DraftAsync(store)).Changes.Edits);
        Assert.Equal("two", only.Key.ToString());
        written.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();
        rivalWaits.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();

        Assert.True(first.Success, Lines(first));
        Assert.True(second.Success, Lines(second));
        Assert.Equal(["one", "two"], Keys(await RowsAsync(store, 2)));
        Assert.Equal(["one", "two", "three"], Keys(await RowsAsync(store)));
        Assert.Equal(
            [(RaceFirstId, ContentUpgradeDisposition.Applied), (RaceSecondId, ContentUpgradeDisposition.Applied), (RaceBothId, ContentUpgradeDisposition.Adopted)],
            (await Ledger(store).ListUpgradesAsync()).Select(record => (record.Id, record.Disposition)));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    static void AssertNamesTheDraft(ContentUpgradeReport report, string openedBy, string note)
    {
        ContentUpgradeDiagnostic named = Assert.Single(
            report.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen);
        Assert.Contains(openedBy, named.Message, StringComparison.Ordinal);
        Assert.Contains(note, named.Message, StringComparison.Ordinal);
    }

    static async Task<int> AuditCountAsync(IContentAuthoringStore store, string action)
        => (await store.ListAuditAsync(default, 0, 0, 500)).Count(entry => entry.Action == action);

    static ContentEdit OperatorEdit => ContentEdit.Update(Thing, 1, new ContentKey("one"), CatalogFixtures.Fields(77));

    static ContentEdit RaceEdit(int id, string key, int value)
        => ContentEdit.Import(Thing, id, new ContentKey(key), CatalogFixtures.Fields(value));

    /// <summary>Three upgrades, of which the last plans exactly what the first two plan together, until one of them is published.</summary>
    static ContentUpgradeSet OverlappingSet(string first, string second)
    {
        (ContentEdit Edit, string Id)[] rows = [(RaceEdit(2, "two", 22), RaceFirstId), (RaceEdit(3, "three", 33), RaceSecondId)];
        return new ContentUpgradeSet(
            Definition(first, 1, [.. rows.Where(row => row.Id == first).Select(row => row.Edit)]),
            Definition(second, 2, [.. rows.Where(row => row.Id == second).Select(row => row.Edit)]),
            Definition(RaceBothId, 3, [.. rows.Select(row => row.Edit)]));

        static ContentUpgradeDefinition Definition(string id, int order, ContentEdit[] edits) => new(
            id, order, "adds rows the catalog does not hold",
            context => edits.Any(edit => context.Baseline.Rows.Any(row => row.Key == edit.Key))
                ? ContentUpgradePlan.AlreadySatisfied("a row is already there.")
                : ContentUpgradePlan.Changes(edits, ["adds rows"]));
    }

    /// <summary>The two definitions the race ships, each adding one row of the committed target bundle.</summary>
    protected ContentUpgradeSet RaceSet()
    {
        ContentBundle target = UpgradeTarget(
            new ContentBundleRow(Thing, 1, new ContentKey("one"), false, null, CatalogFixtures.Fields(11)),
            new ContentBundleRow(Thing, 2, new ContentKey("two"), false, null, CatalogFixtures.Fields(22)),
            new ContentBundleRow(Thing, 3, new ContentKey("three"), false, null, CatalogFixtures.Fields(33)));
        return new ContentUpgradeSet(
            new ContentUpgradeDefinition(
                RaceFirstId,
                1,
                "adds the fixture type's second row",
                context => new ContentUpgradePlanBuilder(context, target)
                    .AddRow(Thing, new ContentKey("two"))
                    .Build()),
            new ContentUpgradeDefinition(
                RaceSecondId,
                2,
                "adds the fixture type's third row",
                context => new ContentUpgradePlanBuilder(context, target)
                    .AddRow(Thing, new ContentKey("three"))
                    .Build()));
    }
}
