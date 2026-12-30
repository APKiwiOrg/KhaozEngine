using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Finite runner observations for a known two-definition script.</summary>
internal class ScriptedUpgradeStore(IContentAuthoringStore inner, int draftBound) : ForwardingUpgradeStore(inner)
{
    public int DraftReads { get; private set; }

    public override Task<ContentDraft?> GetOpenDraftAsync(CancellationToken cancellationToken = default)
    {
        DraftReads++;
        if (DraftReads > draftBound)
        {
            throw new CatalogScriptException(CatalogScriptRefusal.ObservationBoundExceeded,
                $"Catalog draft observation bound {draftBound} exceeded at read {DraftReads}.")
            {
                MaximumReads = draftBound,
                ActualReads = DraftReads,
            };
        }

        return CatalogPhaseWatch.ObserveAsync(CatalogPhase.ReadOpenDraft, () => base.GetOpenDraftAsync(cancellationToken));
    }

    public override Task<int> GetActiveVersionAsync(CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ReadActiveVersion, () => base.GetActiveVersionAsync(cancellationToken));

    public override Task<IReadOnlyList<ContentUpgradeRecord>> ListUpgradesAsync(CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ReadUpgradeLedger, () => base.ListUpgradesAsync(cancellationToken));

    public override Task<int?> GetPinnedVersionAsync(CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ReadOperatorPin, () => base.GetPinnedVersionAsync(cancellationToken));

    public override Task<ContentBundle> ExportBundleAsync(int versionNumber, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ExportBaseline, () => base.ExportBundleAsync(versionNumber, cancellationToken));

    public override Task<ContentVersionRecord?> GetVersionAsync(int versionNumber, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ReadBaselineVersion, () => base.GetVersionAsync(versionNumber, cancellationToken));

    public override Task<IReadOnlyList<ContentVersionRecord>> ListVersionsAsync(CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.ListSweepVersions, () => base.ListVersionsAsync(cancellationToken));

    public override Task<ContentDraft> OpenUpgradeDraftAsync(ContentUpgradeStamp stamp, ContentAuthoringChanges changes, int expectedVersion,
        string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.WriteRunnerDraft, () => base.OpenUpgradeDraftAsync(
            stamp, changes, expectedVersion, actor, operatorId, note, cancellationToken));

    public override Task<ContentPublishResult> PublishAsync(ContentPublishRequest request, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.PublishRunnerDraft, () => base.PublishAsync(request, cancellationToken));

    public override Task DiscardDraftAsync(string actor, string operatorId, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.DiscardRunnerDraft, () => base.DiscardDraftAsync(actor, operatorId, cancellationToken));
}
