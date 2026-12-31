using System;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>The draft freeze of either publish route, and the comparison with the draft the caller expects.</summary>
internal static class ContentPublishDraftFreeze
{
    /// <summary>
    /// Step 1. The draft is marked FROZEN for the whole publish, so a draft edit or a discard arriving while
    /// one is in flight is refused with
    /// <see cref="ContentAuthoringException.PublishInProgressReason"/> rather than half applied.
    /// <para>
    /// <b>The marker is durable and it is not a lock.</b> Steps 1 to 10 span step 9's pack writes, and no
    /// provider here holds a row lock across those: SQLite leases its one connection per call and SQL
    /// Server's Serializable transaction covers step 10 alone. So the store writes
    /// <c>catalog_draft.frozen_for_base_version</c> under its own transaction and every draft write reads it.
    /// A successful commit consumes it, and <see cref="ContentPublishCommit"/> scopes a failed attempt's
    /// release to its base when the store supplies <see cref="IContentDraftFreezeStore"/>. A stale marker
    /// naming a base version the store no longer stands at is cleared by the next baseline read.
    /// </para>
    /// <para>
    /// <see cref="ContentPublishRequest.ExpectedBaseVersion"/> is optimistic concurrency and it is checked
    /// against the BASELINE, which the commit read. Two consoles cannot both publish the same draft: the
    /// second one's expectation is stale and BaseVersionMoved carries ExpectedBaseVersion and ActualBaseVersion.
    /// That check runs BEFORE
    /// the marker is written, so a publish refused for a stale expectation freezes nothing.
    /// </para>
    /// </summary>
    internal static async Task<ContentDraft> FreezeAsync(
        IContentAuthoringStore store,
        ContentPublishRequest request,
        ContentPublishBaseline baseline,
        ContentDraftFreezeRelease? release,
        CancellationToken cancellationToken)
    {
        if (request.ExpectedBaseVersion != baseline.VersionNumber)
        {
            throw new ContentAuthoringException(
                ContentAuthoringRefusal.BaseVersionMoved,
                FormattableString.Invariant(
                    $"The publish expects base version {request.ExpectedBaseVersion} and the store stands at {baseline.VersionNumber}. Another publish landed in between, so this draft is against a version that is no longer the base."),
                default,
                0,
                ContentAuthoringException.BaseVersionMovedReason)
            {
                ExpectedBaseVersion = request.ExpectedBaseVersion,
                ActualBaseVersion = baseline.VersionNumber,
            };
        }

        ContentDraft? open = await store.GetOpenDraftAsync(cancellationToken).ConfigureAwait(false);
        RequirePendingEdits(open);
        if (!ContentDraftFreezeRefusals.IsExpected(request.ExpectedDraftHash, open!))
        {
            release?.NotFrozen();
            throw ContentDraftFreezeRefusals.NotExpected(baseline.VersionNumber);
        }

        await store.FreezeDraftAsync(baseline.VersionNumber, cancellationToken).ConfigureAwait(false);
        // This route reads the marker one call before it freezes, so one set or released in between is misjudged.
        release?.Froze(open is { IsFrozen: true });

        // The store freezes separately from the initial draft read. The candidate uses the changes held
        // by the marker, including edits saved between the initial read and the freeze.
        ContentDraft? frozen = await store.GetOpenDraftAsync(cancellationToken).ConfigureAwait(false);
        if (frozen is null || frozen.FrozenForBaseVersion != baseline.VersionNumber)
        {
            throw new ContentAuthoringException(ContentAuthoringRefusal.FrozenDraftLost,
                "The row-only publish no longer holds its frozen draft.",
                default, 0, ContentAuthoringException.BaseVersionMovedReason)
            {
                ExpectedBaseVersion = baseline.VersionNumber,
            };
        }

        RequirePendingEdits(frozen);
        ContentDraftFreezeRefusals.RequireExpected(request.ExpectedDraftHash, frozen, baseline.VersionNumber);
        return frozen;
    }

    /// <summary>The complete freeze, compared inside the store where it can, and on what it returned otherwise.</summary>
    internal static async Task<ContentTextPublishSnapshot> FreezeCompleteAsync(
        IContentTextAuthoringStore store,
        ContentPublishRequest request,
        ContentDraftFreezeRelease release,
        CancellationToken cancellationToken)
    {
        ContentTextPublishSnapshot snapshot;
        if (request.ExpectedDraftHash is string expected && store is IContentExpectedDraftFreeze comparing)
        {
            try
            {
                snapshot = await comparing
                    .FreezeExpectedChangesAsync(request.ExpectedBaseVersion, expected, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ContentAuthoringException refused) when (refused.Refusal == ContentAuthoringRefusal.FrozenDraftChanged)
            {
                release.NotFrozen();
                throw;
            }

            release.Froze(snapshot.FoundFrozen);
            return snapshot;
        }

        snapshot = await store
            .FreezeChangesAsync(request.ExpectedBaseVersion, cancellationToken).ConfigureAwait(false);
        release.Froze(snapshot.FoundFrozen);
        ContentDraftFreezeRefusals.RequireExpected(request.ExpectedDraftHash, snapshot.Draft, request.ExpectedBaseVersion);
        return snapshot;
    }

    static void RequirePendingEdits(ContentDraft? draft)
    {
        if (draft is null || draft.EditCount == 0)
        {
            throw new ContentAuthoringException(
                ContentAuthoringRefusal.NoPendingDraft,
                "There is no open draft with pending edits, so there is nothing to publish. A version is a set of changes and an empty one would be a number with no content behind it.",
                default,
                0,
                ContentAuthoringException.NoOpenDraftReason);
        }
    }
}
