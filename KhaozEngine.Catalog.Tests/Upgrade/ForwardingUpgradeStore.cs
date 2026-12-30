using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>
/// A forwarding double over ANY store that also keeps the upgrade ledger, which is what these cases need:
/// the same interleaving has to run against the reference store and against a real SQLite file, so the inner
/// store cannot be typed as either one.
/// </summary>
/// <param name="inner">The store behind the double.</param>
internal abstract class ForwardingUpgradeStore(IContentAuthoringStore inner)
    : ForwardingContentAuthoringStore(inner), IContentUpgradeLedger
{
    /// <inheritdoc />
    public virtual Task<IReadOnlyList<ContentUpgradeRecord>> ListUpgradesAsync(
        CancellationToken cancellationToken = default)
        => Ledger.ListUpgradesAsync(cancellationToken);

    /// <inheritdoc />
    public Task RecordUpgradeAsync(
        ContentUpgradeStamp stamp,
        ContentUpgradeDisposition disposition,
        string actor,
        string operatorId,
        CancellationToken cancellationToken = default)
        => Ledger.RecordUpgradeAsync(stamp, disposition, actor, operatorId, cancellationToken);

    /// <summary>The ledger half of the inner store, which every catalog at schema version 2 keeps.</summary>
    IContentUpgradeLedger Ledger => (IContentUpgradeLedger)Inner;
}
