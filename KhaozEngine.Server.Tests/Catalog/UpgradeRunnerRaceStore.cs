using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog;

/// <summary>The points at which a race case stops one upgrade runner.</summary>
public enum UpgradeRunnerStep
{
    /// <summary>The runner has read the active version.</summary>
    VersionRead,

    /// <summary>The runner has read the upgrade ledger.</summary>
    LedgerRead,

    /// <summary>The runner is about to open its draft.</summary>
    DraftOpening,

    /// <summary>The runner's edits are in the draft.</summary>
    DraftWritten,

    /// <summary>The runner hands its draft to the store's publish, which has not frozen and compared it yet.</summary>
    Publishing,

    /// <summary>The publish has compared and frozen the draft.</summary>
    Frozen,

    /// <summary>The pack is written and the version is not committed.</summary>
    Commit,

    /// <summary>The version is committed and nothing after it has run.</summary>
    Committed,

    /// <summary>The publish failed and is about to release its freeze.</summary>
    Releasing,

    /// <summary>The runner is about to discard a draft.</summary>
    Discard,
}

/// <summary>One pause that a case arms, awaits and lifts, so an interleaving is forced instead of hoped for.</summary>
internal sealed class RunnerHold
{
    readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _lifted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Reached => _reached.Task;

    public Task PauseAsync()
    {
        _reached.TrySetResult();
        return _lifted.Task;
    }

    public void Lift() => _lifted.TrySetResult();
}

/// <summary>The end of a runner's process. No runner handles it, and its store takes no call afterwards.</summary>
internal sealed class RunnerDeath() : Exception("the runner's process ended here.");

/// <summary>One runner's own view of a shared store, publishing over itself, with one-shot actions at named steps.</summary>
internal sealed class UpgradeRunnerRaceStore : ForwardingContentAuthoringStore,
    IContentTextAuthoringStore, IContentDraftFreezeStore, IContentExpectedDraftFreeze, IContentUpgradeLedger
{
    readonly Lock _gate = new();
    readonly List<(UpgradeRunnerStep Step, string? UpgradeId, Func<Task> Action)> _actions = [];
    readonly ContentPublishCommit _commit;
    volatile bool _dead;

    public UpgradeRunnerRaceStore(IContentAuthoringStore inner, ContentTypeRegistry registry) : base(inner)
        => _commit = new ContentPublishCommit(
            this, inner.PackStore!, new ContentPublisher(this, (IContentIdPersistence)inner, registry));

    IContentTextAuthoringStore Text => (IContentTextAuthoringStore)Inner;

    /// <summary>Runs an action the next time this runner reaches a step, for one upgrade when an id is given.</summary>
    public void Once(UpgradeRunnerStep step, Func<Task> action, string? upgradeId = null)
    {
        lock (_gate)
        {
            _actions.Add((step, upgradeId, action));
        }
    }

    /// <summary>Ends this runner at a step the way a killed process ends, with no cleanup of its own.</summary>
    public void DieAt(UpgradeRunnerStep step, string upgradeId)
        => Once(
            step,
            () =>
            {
                _dead = true;
                throw new RunnerDeath();
            },
            step == UpgradeRunnerStep.Frozen ? null : upgradeId);

    Task AtAsync(UpgradeRunnerStep step, string? upgradeId = null)
    {
        Func<Task>? action = null;
        lock (_gate)
        {
            int found = _actions.FindIndex(armed => armed.Step == step
                && (armed.UpgradeId is null || string.Equals(armed.UpgradeId, upgradeId, StringComparison.Ordinal)));
            if (found >= 0)
            {
                action = _actions[found].Action;
                _actions.RemoveAt(found);
            }
        }

        return action?.Invoke() ?? Task.CompletedTask;
    }

    void RequireAlive()
    {
        if (_dead)
        {
            throw new RunnerDeath();
        }
    }

    public override async Task<int> GetActiveVersionAsync(CancellationToken cancellationToken = default)
    {
        int active = await base.GetActiveVersionAsync(cancellationToken);
        await AtAsync(UpgradeRunnerStep.VersionRead);
        return active;
    }

    public override async Task<ContentDraft> OpenUpgradeDraftAsync(
        ContentUpgradeStamp stamp,
        ContentAuthoringChanges changes,
        int expectedVersion,
        string actor,
        string operatorId,
        string note,
        CancellationToken cancellationToken = default)
    {
        await AtAsync(UpgradeRunnerStep.DraftOpening, stamp.Id);
        ContentDraft opened = await base.OpenUpgradeDraftAsync(
            stamp, changes, expectedVersion, actor, operatorId, note, cancellationToken);
        await AtAsync(UpgradeRunnerStep.DraftWritten, stamp.Id);
        return opened;
    }

    public override Task ClearDraftFreezeAsync(CancellationToken cancellationToken = default)
    {
        RequireAlive();
        return base.ClearDraftFreezeAsync(cancellationToken);
    }

    public async Task ClearDraftFreezeAsync(int expectedBaseVersion, CancellationToken cancellationToken = default)
    {
        RequireAlive();
        await AtAsync(UpgradeRunnerStep.Releasing);
        await ((IContentDraftFreezeStore)Inner).ClearDraftFreezeAsync(expectedBaseVersion, cancellationToken);
    }

    public override async Task<ContentPublishResult> PublishAsync(
        ContentPublishRequest request, CancellationToken cancellationToken = default)
    {
        await AtAsync(UpgradeRunnerStep.Publishing, request.Upgrade?.Id);
        return await _commit.PublishAsync(request, cancellationToken);
    }

    public async Task<ContentVersionRecord> CommitTextPublishAsync(
        ContentTextPublishPlan plan,
        ContentPublishRequest request,
        IPackVersionPointerStore? pointers,
        CancellationToken cancellationToken = default)
    {
        await AtAsync(UpgradeRunnerStep.Commit, request.Upgrade?.Id);
        ContentVersionRecord record = await Text.CommitTextPublishAsync(plan, request, pointers, cancellationToken);
        await AtAsync(UpgradeRunnerStep.Committed, request.Upgrade?.Id);
        return record;
    }

    public async Task<IReadOnlyList<ContentUpgradeRecord>> ListUpgradesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ContentUpgradeRecord> records = await ((IContentUpgradeLedger)Inner).ListUpgradesAsync(cancellationToken);
        await AtAsync(UpgradeRunnerStep.LedgerRead);
        return records;
    }

    public Task RecordUpgradeAsync(
        ContentUpgradeStamp stamp,
        ContentUpgradeDisposition disposition,
        string actor,
        string operatorId,
        CancellationToken cancellationToken = default)
        => ((IContentUpgradeLedger)Inner).RecordUpgradeAsync(stamp, disposition, actor, operatorId, cancellationToken);

    public Task<ContentDraft> ApplyChangesAsync(
        ContentAuthoringChanges changes, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => Text.ApplyChangesAsync(changes, actor, operatorId, note, cancellationToken);

    public Task<ContentTextPublishSnapshot> FreezeChangesAsync(
        int expectedBaseVersion, CancellationToken cancellationToken = default)
        => Text.FreezeChangesAsync(expectedBaseVersion, cancellationToken);

    public async Task<ContentTextPublishSnapshot> FreezeExpectedChangesAsync(
        int expectedBaseVersion, string expectedDraftHash, CancellationToken cancellationToken)
    {
        ContentTextPublishSnapshot snapshot = await ((IContentExpectedDraftFreeze)Inner)
            .FreezeExpectedChangesAsync(expectedBaseVersion, expectedDraftHash, cancellationToken);
        await AtAsync(UpgradeRunnerStep.Frozen);
        return snapshot;
    }

    public Task<ContentVersionTextSnapshot> ReadTextSnapshotAsync(
        int versionNumber, CancellationToken cancellationToken = default)
        => Text.ReadTextSnapshotAsync(versionNumber, cancellationToken);

    public async Task<bool> TryDiscardChangesAsync(
        ContentDraft expected, string actor, string operatorId, CancellationToken cancellationToken = default)
    {
        await AtAsync(UpgradeRunnerStep.Discard);
        return await Text.TryDiscardChangesAsync(expected, actor, operatorId, cancellationToken);
    }

    public Task<ContentPublishResult> ImportTextBundleAsync(
        ContentBundle bundle, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => Text.ImportTextBundleAsync(bundle, actor, operatorId, note, cancellationToken);

    public Task<ContentDraft> RollbackTextToAsync(
        int targetVersion, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => Text.RollbackTextToAsync(targetVersion, actor, operatorId, note, cancellationToken);
}

/// <summary>A clock whose waits end at once and are counted, so no case waits in real time.</summary>
internal sealed class CountedWaits : TimeProvider
{
    readonly Lock _gate = new();
    readonly List<TimeSpan> _waits = [];
    RunnerHold? _hold;

    public IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. _waits];
            }
        }
    }

    /// <summary>Keeps the next wait open until the case lifts it.</summary>
    public RunnerHold HoldNext()
    {
        var hold = new RunnerHold();
        lock (_gate)
        {
            _hold = hold;
        }

        return hold;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        RunnerHold? hold;
        lock (_gate)
        {
            _waits.Add(dueTime);
            (hold, _hold) = (_hold, null);
        }

        _ = FireAsync(callback, state, hold);
        return new SpentTimer();
    }

    static async Task FireAsync(TimerCallback callback, object? state, RunnerHold? hold)
    {
        await Task.Yield();
        if (hold is not null)
        {
            await hold.PauseAsync();
        }

        callback(state);
    }

    sealed class SpentTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
