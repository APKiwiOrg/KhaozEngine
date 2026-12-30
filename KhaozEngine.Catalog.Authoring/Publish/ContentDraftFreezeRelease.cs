using System;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>One publish's cleanup debt, settled by its commit or released only on its own base version.</summary>
sealed class ContentDraftFreezeRelease(IContentAuthoringStore store, int baseVersion)
{
    const int Attempts = 3;

    // A running import stands on base 0 too, and opening its draft would let an edit join the seed. So there this
    // attempt owes a release only once its freeze has answered that it found no marker.
    bool _owed = baseVersion != 0;

    /// <summary>The transaction consumed this attempt's draft, so no later cleanup is owed.</summary>
    internal void Committed() => _owed = false;

    /// <summary>This attempt's freeze has answered, and says whether a marker already stood.</summary>
    internal void Froze(bool foundMarker) => _owed = baseVersion != 0 || !foundMarker;

    /// <summary>This attempt's freeze was refused before it wrote a marker, so one standing there is another publisher's.</summary>
    internal void NotFrozen() => _owed = false;

    /// <summary>
    /// Releases an unfinished attempt, away from base 0 also when the answer of its freeze was lost. The victim of
    /// a deadlock tries again, because nobody can edit or discard a draft whose marker stays.
    /// </summary>
    internal async Task ReleaseAsync()
    {
        for (int attempt = 1; _owed; attempt++)
        {
            try
            {
                await ClearAsync(store, baseVersion, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception contended) when (attempt < Attempts && ContentUpgradeFault.IsContention(contended))
            {
            }
        }
    }

    /// <summary>
    /// Uses atomic base-scoped release when supplied. Legacy stores retain their original unscoped release,
    /// which cannot guarantee that a concurrent later draft is preserved.
    /// </summary>
    internal static Task ClearAsync(IContentAuthoringStore store, int baseVersion, CancellationToken cancellationToken)
        => store is IContentDraftFreezeStore scoped
            ? scoped.ClearDraftFreezeAsync(baseVersion, cancellationToken)
            : store.ClearDraftFreezeAsync(cancellationToken);
}
