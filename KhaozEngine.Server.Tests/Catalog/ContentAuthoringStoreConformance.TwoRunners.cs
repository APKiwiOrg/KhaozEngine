using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>Two upgrade runners on one catalog, each interleaving forced once at a named step.</summary>
public abstract partial class ContentAuthoringStoreConformance
{
    /// <summary>Which of two runners on one draft fails before its commit, and whether its fault passes.</summary>
    public static TheoryData<bool, bool> RunnerFaults => new()
    {
        { true, true },
        { true, false },
        { false, true },
        { false, false },
    };

    /// <summary>The steps at which a runner's process can end.</summary>
    public static TheoryData<UpgradeRunnerStep> RunnerDeaths =>
    [
        UpgradeRunnerStep.DraftWritten,
        UpgradeRunnerStep.Frozen,
        UpgradeRunnerStep.Commit,
        UpgradeRunnerStep.Committed,
    ];

    /// <summary>A runner still on version 1 cannot break the freeze of one that already publishes version 3.</summary>
    [Fact]
    public virtual Task ARunnerThatFellBehindLeavesALaterPublishAlone() => FallBehindAsync(null);

    /// <summary>The same with the version both runners were given, where the late one has to accept the other's work.</summary>
    [Fact]
    public virtual Task ARunnerThatFellBehindAcceptsItsRivalsVersionsAsItsBaseline() => FallBehindAsync(1);

    async Task FallBehindAsync(int? expectedVersion)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), expectedVersion);
        RunnerHold beforeFreeze = race.Hold();
        RunnerHold afterFreeze = race.Hold();
        RunnerHold ahead = race.Hold();
        race.Second.Once(UpgradeRunnerStep.Freeze, async () =>
        {
            await beforeFreeze.PauseAsync();
            race.Second.Once(UpgradeRunnerStep.LedgerRead, afterFreeze.PauseAsync);
        });
        race.First.Once(UpgradeRunnerStep.Commit, ahead.PauseAsync, RaceSecondId);

        await race.StartSecondUntilAsync(beforeFreeze);
        await race.StartFirstUntilAsync(ahead);
        beforeFreeze.Lift();
        await race.SecondReachesAsync(afterFreeze);
        ahead.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();
        afterFreeze.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();

        Assert.True(first.Success, Lines(first));
        Assert.True(second.Success, Lines(second));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A runner that fails before its commit takes the shared draft along, and its rival still publishes everything.</summary>
    public virtual async Task ARunnerThatFailsBeforeItsCommitCostsItsRivalNothing(bool firstFails, bool faultPasses)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold firstCommit = race.Hold();
        RunnerHold secondCommit = race.Hold();
        Exception fault = faultPasses
            ? Deadlock()
            : new IOException("the disk is full.");
        ArmCommit(race.First, firstCommit, firstFails ? fault : null);
        ArmCommit(race.Second, secondCommit, firstFails ? null : fault);
        RunnerHold failedWait = race.Track((firstFails ? race.FirstWaits : race.SecondWaits).HoldNext());

        await race.StartFirstUntilAsync(firstCommit);
        await race.StartSecondUntilAsync(secondCommit);
        (firstFails ? firstCommit : secondCommit).Lift();
        if (faultPasses)
        {
            await (firstFails ? race.FirstReachesAsync(failedWait) : race.SecondReachesAsync(failedWait));
        }
        else
        {
            await (firstFails ? race.FirstReportAsync() : race.SecondReportAsync());
        }

        (firstFails ? secondCommit : firstCommit).Lift();
        ContentUpgradeReport rival = await (firstFails ? race.SecondReportAsync() : race.FirstReportAsync());
        failedWait.Lift();
        ContentUpgradeReport failed = await (firstFails ? race.FirstReportAsync() : race.SecondReportAsync());

        Assert.True(rival.Success, Lines(rival));
        Assert.Equal(faultPasses ? ContentUpgradeOutcome.Applied : ContentUpgradeOutcome.Failed, failed.Outcome);
        Assert.Equal(faultPasses ? 2 : 0, failed.Diagnostics.Count(line => line.Code == ContentUpgradeCodes.AppliedConcurrently));
        await AssertRaceSetPublishedOnceAsync(store);

        static void ArmCommit(UpgradeRunnerRaceStore runner, RunnerHold hold, Exception? fault)
            => runner.Once(
                UpgradeRunnerStep.Commit,
                async () =>
                {
                    await hold.PauseAsync();
                    if (fault is not null)
                    {
                        throw fault;
                    }
                },
                RaceFirstId);
    }

    /// <summary>A runner whose start falls between two of its rival's versions reads a live draft, not an operator's.</summary>
    [Fact]
    public virtual async Task ARunnerThatStartsWhileAnotherIsHalfwayFinishesTheSet()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, DependentRaceSet(), 1);
        RunnerHold afterLedger = race.Hold();
        RunnerHold halfway = race.Hold();
        race.Second.Once(UpgradeRunnerStep.LedgerRead, afterLedger.PauseAsync);
        race.First.Once(UpgradeRunnerStep.Commit, halfway.PauseAsync, RaceSecondId);

        await race.StartSecondUntilAsync(afterLedger);
        await race.StartFirstUntilAsync(halfway);
        afterLedger.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();
        halfway.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();

        Assert.True(second.Success, Lines(second));
        Assert.True(first.Success, Lines(first));
        await AssertLedgerAsync(store, (RaceFirstId, 2), (RaceSecondId, 3));
        Assert.Equal(["one", "two"], Keys(await RowsAsync(store)));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>A version read before a rival's commit never goes with a ledger read after it, or the second upgrade would be planned without the first.</summary>
    [Fact]
    public virtual async Task ARunnerWhoseVersionIsOlderThanItsLedgerReadsTheCatalogAgain()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, DependentRaceSet(), null);
        RunnerHold afterVersion = race.Hold();
        RunnerHold halfway = race.Hold();
        race.Second.Once(UpgradeRunnerStep.VersionRead, afterVersion.PauseAsync);
        race.First.Once(UpgradeRunnerStep.Committed, halfway.PauseAsync, RaceFirstId);

        await race.StartSecondUntilAsync(afterVersion);
        await race.StartFirstUntilAsync(halfway);
        afterVersion.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();
        halfway.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();

        Assert.True(second.Success, Lines(second));
        Assert.True(first.Success, Lines(first));
        await AssertLedgerAsync(store, (RaceFirstId, 2), (RaceSecondId, 3));
    }

    /// <summary>A database that ends the runner's own discard as well as its commit is waited out both times.</summary>
    [Fact]
    public virtual async Task ADeadlockInTheRunnersOwnDiscardIsWaitedOut()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw Deadlock(), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, () => throw Deadlock());

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.True(report.Success, Lines(report));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A deadlock in the discard says nothing about the publish, so a fault that lasts still ends the run at once.</summary>
    [Fact]
    public virtual async Task ADeadlockInTheRunnersOwnDiscardDoesNotHideALastingFault()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, () => throw Deadlock());

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.PublishFailed);
        Assert.Null(await store.GetOpenDraftAsync());
        Assert.Empty(await Ledger(store).ListUpgradesAsync());
    }

    /// <summary>Edits written after the rival had published everything are taken back, also when the first discard deadlocks.</summary>
    [Fact]
    public virtual async Task ADraftWrittenTooLateIsTakenBackThroughADeadlock()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Discard, () => throw Deadlock());

        ContentUpgradeReport report = await WriteTooLateAsync(race);

        Assert.True(report.Success, Lines(report));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A run that cannot take its late edits back reports that, and does not try for ever.</summary>
    [Fact]
    public virtual async Task ADiscardThatNeverGetsThroughEndsTheRunAsFailed()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        void Refuse() => race.First.Once(UpgradeRunnerStep.Discard, () =>
        {
            Refuse();
            throw Deadlock();
        });
        Refuse();

        ContentUpgradeReport report = await WriteTooLateAsync(race);

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Equal(3, report.ActiveVersionAfter);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.PublishFailed);
        Assert.Equal(TimeSpan.FromSeconds(30.5), race.FirstWaits.Waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait));
    }

    /// <summary>An edit that joins the late draft before it is taken back is kept, and the run says so instead of reporting success.</summary>
    [Fact]
    public virtual async Task AnEditThatJoinsALateDraftIsKeptAndReported()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Discard, () => JoinAndDeadlockAsync(store));

        ContentUpgradeReport report = await WriteTooLateAsync(race);

        Assert.Equal(ContentUpgradeOutcome.OperatorDraftOpen, report.Outcome);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen);
        Assert.Equal(2, (await store.GetOpenDraftAsync())?.EditCount);
        await AssertLedgerAsync(store, (RaceFirstId, 2), (RaceSecondId, 3));
    }

    /// <summary>A run whose publish failed for good keeps that reason and names the draft it could not take back.</summary>
    [Fact]
    public virtual async Task AnEditThatJoinsAFailedRunsDraftIsKeptAndReported()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, () => JoinAndDeadlockAsync(store));

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.PublishFailed);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.OperatorDraftOpen);
        Assert.Equal(2, (await store.GetOpenDraftAsync())?.EditCount);
        Assert.Empty(await Ledger(store).ListUpgradesAsync());
    }

    /// <summary>A rival whose next upgrade lands in the late draft is no operator, so both runs still finish.</summary>
    [Fact]
    public virtual Task ARivalsNextUpgradeThatJoinsALateDraftStopsNobody() => JoinALateDraftAsync(rivalFinishesFirst: false);

    /// <summary>The same when the rival clears the draft and publishes that upgrade while this run still reads it.</summary>
    [Fact]
    public virtual Task ARivalThatFinishesWhileItsEditsAreReadStopsNobody() => JoinALateDraftAsync(rivalFinishesFirst: true);

    async Task JoinALateDraftAsync(bool rivalFinishesFirst)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold beforeWrite = race.Hold();
        RunnerHold afterWrite = race.Hold();
        RunnerHold rivalBeforeWrite = race.Hold();
        RunnerHold rivalBeforeDiscard = race.Hold();
        OnSecond(race.First, UpgradeRunnerStep.LedgerRead, beforeWrite.PauseAsync);
        race.First.Once(UpgradeRunnerStep.DraftWritten, afterWrite.PauseAsync);
        race.Second.Once(
            UpgradeRunnerStep.Committed,
            () =>
            {
                OnSecond(race.Second, UpgradeRunnerStep.LedgerRead, rivalBeforeWrite.PauseAsync);
                return Task.CompletedTask;
            },
            RaceFirstId);
        race.Second.Once(UpgradeRunnerStep.Discard, rivalBeforeDiscard.PauseAsync);

        await race.StartFirstUntilAsync(beforeWrite);
        await race.StartSecondUntilAsync(rivalBeforeWrite);
        beforeWrite.Lift();
        await race.FirstReachesAsync(afterWrite);
        rivalBeforeWrite.Lift();
        await race.SecondReachesAsync(rivalBeforeDiscard);
        Assert.Equal(2, (await store.GetOpenDraftAsync())?.EditCount);
        if (rivalFinishesFirst)
        {
            RunnerHold whileReading = race.Hold();
            OnSecond(race.First, UpgradeRunnerStep.DraftRead, whileReading.PauseAsync);
            afterWrite.Lift();
            await race.FirstReachesAsync(whileReading);
            rivalBeforeDiscard.Lift();
            await race.SecondReportAsync();
            whileReading.Lift();
        }

        afterWrite.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();
        rivalBeforeDiscard.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();

        Assert.True(first.Success, Lines(first));
        Assert.True(second.Success, Lines(second));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A draft a rival opened in the place of this run's own is the rival's, even with the same edits.</summary>
    [Fact]
    public virtual Task ADraftThatReplacedTheRunnersOwnIsLeftAlone() => ReplaceDuringTheWaitAsync(afterTheWait: false);

    /// <summary>The same when the rival's draft arrives after the wait, right before the discard is repeated.</summary>
    [Fact]
    public virtual Task ADraftThatReplacedTheRunnersOwnAfterTheWaitIsLeftAlone() => ReplaceDuringTheWaitAsync(afterTheWait: true);

    async Task ReplaceDuringTheWaitAsync(bool afterTheWait)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.Once(UpgradeRunnerStep.Commit, () => throw new IOException("the disk is full."), RaceFirstId);
        race.First.Once(UpgradeRunnerStep.Discard, async () =>
        {
            if (afterTheWait)
            {
                OnSecond(race.First, UpgradeRunnerStep.DraftRead, () => ReplaceDraftAsync(store));
            }
            else
            {
                await ReplaceDraftAsync(store);
            }

            throw Deadlock();
        });

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.NotNull(await store.GetOpenDraftAsync());
    }

    /// <summary>A rival that puts its next upgrade in the place of a draft this run is about to discard is no operator.</summary>
    [Fact]
    public virtual async Task ARivalsNextDraftInThePlaceOfADiscardedOneStopsNobody()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        RunnerHold beforeWrite = race.Hold();
        RunnerHold published = race.Hold();
        RunnerHold lateDraft = race.Hold();
        RunnerHold nextDraft = race.Hold();
        OnSecond(race.First, UpgradeRunnerStep.LedgerRead, beforeWrite.PauseAsync);
        race.First.Once(UpgradeRunnerStep.DraftWritten, () =>
        {
            race.First.Once(UpgradeRunnerStep.DraftWritten, nextDraft.PauseAsync);
            return lateDraft.PauseAsync();
        });
        race.Second.Once(UpgradeRunnerStep.Committed, published.PauseAsync, RaceFirstId);
        race.Second.Once(UpgradeRunnerStep.Discard, () =>
        {
            lateDraft.Lift();
            return race.FirstReachesAsync(nextDraft);
        });

        await race.StartFirstUntilAsync(beforeWrite);
        await race.StartSecondUntilAsync(published);
        beforeWrite.Lift();
        await race.FirstReachesAsync(lateDraft);
        published.Lift();
        ContentUpgradeReport second = await race.SecondReportAsync();
        nextDraft.Lift();
        ContentUpgradeReport first = await race.FirstReportAsync();

        Assert.True(second.Success, Lines(second));
        Assert.True(first.Success, Lines(first));
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>Lets the second runner publish everything between the first one's last ledger read and its write.</summary>
    static async Task<ContentUpgradeReport> WriteTooLateAsync(RunnerRace race)
    {
        RunnerHold beforeWrite = race.Hold();
        OnSecond(race.First, UpgradeRunnerStep.LedgerRead, beforeWrite.PauseAsync);
        await race.StartFirstUntilAsync(beforeWrite);
        ContentUpgradeReport rival = await race.SecondReportAsync();
        Assert.True(rival.Success, Lines(rival));
        beforeWrite.Lift();
        return await race.FirstReportAsync();
    }

    /// <summary>Runs an action the second time from now that a runner reaches a step.</summary>
    static void OnSecond(UpgradeRunnerRaceStore runner, UpgradeRunnerStep step, Func<Task> action)
        => runner.Once(step, () =>
        {
            runner.Once(step, action);
            return Task.CompletedTask;
        });

    /// <summary>Puts a rival's draft with the same edits in the place of the open one.</summary>
    static async Task ReplaceDraftAsync(IContentAuthoringStore store)
    {
        ContentDraft own = Assert.IsType<ContentDraft>(await store.GetOpenDraftAsync());
        ContentDraft rivals;
        do
        {
            await store.DiscardDraftAsync(own.OpenedBy, string.Empty);
            rivals = await store.ApplyEditsAsync(own.Changes.Edits, own.OpenedBy, string.Empty, own.Note);
        }
        while (rivals.OpenedAtUtc == own.OpenedAtUtc);
    }

    static async Task JoinAndDeadlockAsync(IContentAuthoringStore store)
    {
        await store.ApplyEditsAsync(
            [ContentEdit.Add(Thing, new ContentKey("four"), CatalogFixtures.Fields(44))], "an-operator", string.Empty, string.Empty);
        throw Deadlock();
    }

    /// <summary>A run that begins after its rival's first version still counts from the version it was given.</summary>
    [Fact]
    public virtual async Task AnExpectedVersionAcceptsVersionsThatOnlyShippedUpgradesPublished()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentUpgradeSet set = RaceSet();
        await RunAsync(store, new ContentUpgradeSet(set.Definitions[0]), null);

        ContentUpgradeReport report = await RunAsync(store, set, 1);

        Assert.True(report.Success, Lines(report));
        ContentUpgradeDiagnostic adopted = Assert.Single(
            report.Diagnostics, line => line.Code == ContentUpgradeCodes.AppliedConcurrently);
        Assert.Contains(RaceFirstId, adopted.Message, StringComparison.Ordinal);
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A version published by hand moved the baseline, whatever shipped upgrades stand around it.</summary>
    [Fact]
    public virtual async Task AnExpectedVersionRefusesAHandPublishedVersionBetweenShippedUpgrades()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentUpgradeSet set = RaceSet();
        await RunAsync(store, new ContentUpgradeSet(set.Definitions[0]), null);
        await PublishAsync(store, ContentEdit.Update(Thing, 1, new ContentKey("one"), CatalogFixtures.Fields(77)));
        await RunAsync(store, set, null);
        ContentUpgradeSet later = new([.. set.Definitions, new ContentUpgradeDefinition(
            "conformance-race-adds-four", 3, "adds the fixture type's fourth row",
            _ => ContentUpgradePlan.Changes(
                [ContentEdit.Add(Thing, new ContentKey("four"), CatalogFixtures.Fields(44))], ["adds four"]))]);

        await AssertBaselineMovedAsync(store, later, unexplained: 3);
    }

    /// <summary>An upgrade that was only recorded published nothing, so its row explains no version.</summary>
    [Fact]
    public virtual async Task AnExpectedVersionIsNotExplainedByAnAdoptedUpgrade()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        ContentUpgradeSet set = RaceSet();
        await PublishAsync(store, ContentEdit.Add(Thing, new ContentKey("two"), CatalogFixtures.Fields(22)));
        await RunAsync(store, new ContentUpgradeSet(set.Definitions[0]), null);
        Assert.Equal(
            ContentUpgradeDisposition.Adopted, Assert.Single(await Ledger(store).ListUpgradesAsync()).Disposition);

        await AssertBaselineMovedAsync(store, set, unexplained: 2);
    }

    async Task AssertBaselineMovedAsync(IContentAuthoringStore store, ContentUpgradeSet set, int unexplained)
    {
        (int versions, int audit, int ledger) before = await FootprintAsync(store);

        ContentUpgradeReport report = await RunAsync(store, set, 1);

        Assert.Equal(ContentUpgradeOutcome.BaselineMoved, report.Outcome);
        ContentUpgradeDiagnostic moved = Assert.Single(
            report.Diagnostics, line => line.Code == ContentUpgradeCodes.BaselineMoved);
        Assert.Contains(FormattableString.Invariant($"version {unexplained}"), moved.Message, StringComparison.Ordinal);
        Assert.Equal(before, await FootprintAsync(store));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    /// <summary>The next runner finishes a dead one's work without a wait and without a person.</summary>
    public virtual async Task ADeadRunnersWorkIsFinishedByTheNextOne(UpgradeRunnerStep step)
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        race.First.DieAt(step, RaceFirstId);
        await Assert.ThrowsAsync<RunnerDeath>(race.FirstReportAsync);

        ContentUpgradeReport next = await race.SecondReportAsync();

        Assert.True(next.Success, Lines(next));
        Assert.Empty(race.SecondWaits.Waits);
        await AssertRaceSetPublishedOnceAsync(store);
    }

    /// <summary>A runner the store refuses for good gives up on a catalog that stands still, and leaves no draft.</summary>
    [Fact]
    public virtual async Task ARunnerGivesUpOnlyAfterItsWholePatienceAndLeavesNoDraft()
    {
        IContentAuthoringStore store = await RaceCatalogAsync();
        await using var race = new RunnerRace(this, store, RaceSet(), null);
        void Refuse() => race.First.Once(UpgradeRunnerStep.Commit, () =>
        {
            Refuse();
            throw Deadlock();
        });
        Refuse();

        ContentUpgradeReport report = await race.FirstReportAsync();

        Assert.Equal(ContentUpgradeOutcome.Failed, report.Outcome);
        Assert.Contains(report.Diagnostics, line => line.Code == ContentUpgradeCodes.PublishFailed);
        Assert.Equal(TimeSpan.FromSeconds(30.5), race.FirstWaits.Waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait));
        Assert.Null(await store.GetOpenDraftAsync());
        Assert.Empty(await Ledger(store).ListUpgradesAsync());
    }

    async Task<IContentAuthoringStore> RaceCatalogAsync()
    {
        IContentAuthoringStore store = await ResetToEmptyAsync();
        await PublishAsync(store, ContentEdit.Add(Thing, new ContentKey("one"), CatalogFixtures.Fields(11)));
        return store;
    }

    async Task<ContentUpgradeReport> RunAsync(IContentAuthoringStore store, ContentUpgradeSet set, int? expectedVersion)
        => await ContentUpgradeRunner.RunAsync(
            store, Registry, set, UpgradeOptions(ContentUpgradeMode.Apply) with { ExpectedVersion = expectedVersion });

    static async Task AssertRaceSetPublishedOnceAsync(IContentAuthoringStore store)
    {
        await AssertLedgerAsync(store, (RaceFirstId, 2), (RaceSecondId, 3));
        ContentRowPage rows = await RowsAsync(store);
        Assert.Equal(["one", "two", "three"], Keys(rows));
        Assert.Equal([1, 2, 3], Ids(rows));
        Assert.Null(await store.GetOpenDraftAsync());
    }

    static async Task AssertLedgerAsync(IContentAuthoringStore store, params (string Id, int Version)[] applied)
    {
        IReadOnlyList<ContentUpgradeRecord> ledger = await Ledger(store).ListUpgradesAsync();
        Assert.Equal(applied, ledger.Select(record => (record.Id, record.VersionNumber)));
        Assert.All(ledger, record => Assert.Equal(ContentUpgradeDisposition.Applied, record.Disposition));
        Assert.Equal(applied.Length + 1, (await store.ListVersionsAsync()).Count);
    }

    static ContentAuthoringException Deadlock()
        => new(
            ContentAuthoringRefusal.TransactionContended, "the database chose this transaction as the victim.",
            default, 0, ContentAuthoringException.BaseVersionMovedReason);

    /// <summary>A set whose second upgrade finds nothing to do until the first one's row is published.</summary>
    ContentUpgradeSet DependentRaceSet() => new(
        RaceSet().Definitions[0],
        new ContentUpgradeDefinition(
            RaceSecondId,
            2,
            "reprices the row the first upgrade adds",
            context => context.Baseline.Rows.Any(row => row.Key == new ContentKey("two"))
                ? ContentUpgradePlan.Changes(
                    [ContentEdit.Update(Thing, 2, new ContentKey("two"), CatalogFixtures.Fields(55))], ["reprices two"])
                : ContentUpgradePlan.AlreadySatisfied("there is no row to reprice.")));

    static string Lines(ContentUpgradeReport report) => string.Join(" | ", report.Lines);

    /// <summary>Two runners with the same actor, set and expected version over one store, as two replicas of a build are.</summary>
    sealed class RunnerRace : IAsyncDisposable
    {
        readonly List<RunnerHold> _holds = [];
        readonly Func<UpgradeRunnerRaceStore, CountedWaits, Task<ContentUpgradeReport>> _run;
        Task<ContentUpgradeReport>? _first;
        Task<ContentUpgradeReport>? _second;

        public RunnerRace(
            ContentAuthoringStoreConformance owner, IContentAuthoringStore store, ContentUpgradeSet set, int? expectedVersion)
        {
            First = new UpgradeRunnerRaceStore(store, owner.Registry);
            Second = new UpgradeRunnerRaceStore(store, owner.Registry);
            _run = (runner, waits) => Task.Run(() => ContentUpgradeRunner.RunAsync(
                runner,
                owner.Registry,
                set,
                UpgradeOptions(ContentUpgradeMode.Apply) with { ExpectedVersion = expectedVersion, Time = waits }));
        }

        public UpgradeRunnerRaceStore First { get; }

        public UpgradeRunnerRaceStore Second { get; }

        public CountedWaits FirstWaits { get; } = new();

        public CountedWaits SecondWaits { get; } = new();

        public RunnerHold Hold() => Track(new RunnerHold());

        public RunnerHold Track(RunnerHold hold)
        {
            _holds.Add(hold);
            return hold;
        }

        public Task<ContentUpgradeReport> FirstReportAsync() => _first ??= _run(First, FirstWaits);

        public Task<ContentUpgradeReport> SecondReportAsync() => _second ??= _run(Second, SecondWaits);

        public Task StartFirstUntilAsync(RunnerHold hold) => FirstReachesAsync(hold);

        public Task StartSecondUntilAsync(RunnerHold hold) => SecondReachesAsync(hold);

        public Task FirstReachesAsync(RunnerHold hold) => ReachAsync(hold, FirstReportAsync());

        public Task SecondReachesAsync(RunnerHold hold) => ReachAsync(hold, SecondReportAsync());

        static async Task ReachAsync(RunnerHold hold, Task<ContentUpgradeReport> run)
        {
            if (await Task.WhenAny(hold.Reached, run) != hold.Reached)
            {
                Assert.Fail("The runner ended before the held step. " + Lines(await run));
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (RunnerHold hold in _holds)
            {
                hold.Lift();
            }

            foreach (Task<ContentUpgradeReport>? run in new[] { _first, _second })
            {
                if (run is not null)
                {
                    await Task.WhenAny(run);
                }
            }
        }
    }
}
