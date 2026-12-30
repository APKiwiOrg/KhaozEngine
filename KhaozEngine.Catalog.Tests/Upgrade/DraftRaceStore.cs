using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>The moment at which another writer's edit reaches the one draft, relative to the run's own steps.</summary>
public enum DraftRaceMoment
{
    /// <summary>The other writer's edit opens the draft before the run can.</summary>
    BeforeTheRunOpensIts,

    /// <summary>The other writer's edit joins the draft that the run has just opened.</summary>
    AfterTheRunOpenedIts,

    /// <summary>The run's publish failed, and the other writer's edit joins its draft before the run reads it again.</summary>
    AfterTheRunsPublishFailed,
}

/// <summary>A row-only store that lands one edit of another writer at one named moment of a run.</summary>
internal sealed class DraftRaceStore(
    IContentAuthoringStore inner,
    DraftRaceMoment moment,
    string rivalActor,
    string rivalNote,
    IReadOnlyList<ContentEdit> rivalEdits)
    : ForwardingContentAuthoringStore(inner), IContentUpgradeLedger
{
    /// <summary>Whether the edit went in, which a test asserts the interleaving really happened by.</summary>
    internal bool Raced { get; private set; }

    /// <inheritdoc />
    public override async Task<ContentDraft> OpenUpgradeDraftAsync(
        ContentUpgradeStamp stamp,
        ContentAuthoringChanges changes,
        int expectedVersion,
        string actor,
        string operatorId,
        string note,
        CancellationToken cancellationToken = default)
    {
        await RaceAsync(DraftRaceMoment.BeforeTheRunOpensIts, cancellationToken);
        ContentDraft opened = await base.OpenUpgradeDraftAsync(
            stamp, changes, expectedVersion, actor, operatorId, note, cancellationToken);
        await RaceAsync(DraftRaceMoment.AfterTheRunOpenedIts, cancellationToken);
        return opened;
    }

    /// <inheritdoc />
    public override async Task<ContentPublishResult> PublishAsync(
        ContentPublishRequest request, CancellationToken cancellationToken = default)
    {
        if (moment == DraftRaceMoment.AfterTheRunsPublishFailed && !Raced)
        {
            await RaceAsync(DraftRaceMoment.AfterTheRunsPublishFailed, cancellationToken);
            throw new FakeDbException("the catalog database refused the call.", transient: true);
        }

        return await base.PublishAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentUpgradeRecord>> ListUpgradesAsync(CancellationToken cancellationToken = default)
        => ((IContentUpgradeLedger)Inner).ListUpgradesAsync(cancellationToken);

    /// <inheritdoc />
    public Task RecordUpgradeAsync(
        ContentUpgradeStamp stamp,
        ContentUpgradeDisposition disposition,
        string actor,
        string operatorId,
        CancellationToken cancellationToken = default)
        => ((IContentUpgradeLedger)Inner).RecordUpgradeAsync(stamp, disposition, actor, operatorId, cancellationToken);

    async Task RaceAsync(DraftRaceMoment now, CancellationToken cancellationToken)
    {
        if (Raced || now != moment)
        {
            return;
        }

        Raced = true;
        await Inner.ApplyEditsAsync(rivalEdits, rivalActor, "oid:rival", rivalNote, cancellationToken);
    }
}
