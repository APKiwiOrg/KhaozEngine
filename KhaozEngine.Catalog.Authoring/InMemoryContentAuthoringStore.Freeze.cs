using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>
/// The DRAFT FREEZE of spec 6.2 on the in-memory store: the marker a publish sets at step 1, its release, and
/// the refusal every draft write reads.
/// <para>
/// <b>It is a field on the draft rather than a held lock, which is the providers' shape and not a
/// simplification of it.</b> A publish spans steps 1 to 10, step 9 writes the whole pack, and no provider
/// here holds a row lock across that. The reference store could hold its one gate for the duration, and does
/// not, deliberately: a reference that made the publish exclusive would answer a question no provider can
/// answer the same way, and the conformance suite would then be pinning behaviour only this store has.
/// </para>
/// <para>
/// <b>A marker naming a version this store no longer stands at is STALE.</b> No publish of this
/// version leaves one, because its commit deletes the draft with the marker. The baseline read every publish
/// starts with still clears it, as the providers do for a database an older server wrote.
/// </para>
/// </summary>
public sealed partial class InMemoryContentAuthoringStore
{
    /// <inheritdoc />
    public Task FreezeDraftAsync(int baseVersion, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseVersion);

        lock (_gate)
        {
            ContentDraftFreezeRefusals.RequireActiveBase(baseVersion, _activeVersion);
            ContentDraft open = _draft
                ?? throw new ContentAuthoringException(
                    ContentAuthoringRefusal.NoPendingDraft,
                    "There is no open draft to freeze, so there is nothing to publish.",
                    default,
                    0,
                    ContentAuthoringException.NoOpenDraftReason);

            // The row-only freeze is the first step of a row-only publish, so a draft holding text, or rows
            // whose text the row-only route cannot carry, is refused before any marker is written.
            RequireRowOnlyRepresentable(open, nameof(FreezeDraftAsync));

            // A marker a dead publish of this version left behind is taken over, because the retry is how an
            // operator recovers.
            _draft = Reframe(open, open.BaseVersion, open.Changes, baseVersion);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task ClearDraftFreezeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ClearFreeze();
            return Task.CompletedTask;
        }
    }

    /// <summary>The freeze released, leaving the draft and its edits alone. The caller already holds the gate.</summary>
    void ClearFreeze()
    {
        if (_draft is { IsFrozen: true } frozen)
        {
            _draft = Reframe(frozen, frozen.BaseVersion, frozen.Changes, null);
        }
    }

    /// <summary>
    /// A marker naming a base version this store no longer stands at, cleared. The caller already holds the
    /// gate, and this runs on the baseline read rather than on the draft read: a console polling the draft
    /// should not be the thing that repairs it, and the publish is what needs it repaired.
    /// </summary>
    void ClearStaleFreeze()
    {
        if (_draft is { FrozenForBaseVersion: int frozen } && frozen != _activeVersion)
        {
            ClearFreeze();
        }
    }

    /// <summary>Plants the marker an older server can leave, which this build's own freeze refuses to write.</summary>
    internal void PlantFreezeForTests(int baseVersion)
    {
        lock (_gate)
        {
            _draft = Reframe(_draft!, _draft!.BaseVersion, _draft.Changes, baseVersion);
        }
    }

    /// <summary>
    /// The refusal every draft write runs first. The caller already holds the gate.
    /// </summary>
    /// <param name="member">The member being refused, which is what the message names.</param>
    void RequireNotFrozen(string member)
    {
        if (_draft is { FrozenForBaseVersion: int frozen })
        {
            throw ContentDraftFreezeRefusals.Held(member, frozen);
        }
    }

    /// <summary>
    /// The same draft with a different change set, base version and freeze marker. Its text state is KEPT
    /// unless a replacement is named, so no reframe can drop held text or introductions.
    /// </summary>
    /// <param name="draft">The draft whose opener, stamp, note and text are kept.</param>
    /// <param name="baseVersion">The base version the rebuilt draft names.</param>
    /// <param name="changes">The change set the rebuilt draft carries.</param>
    /// <param name="frozenForBaseVersion">The freeze marker, or null for a released draft.</param>
    /// <param name="textState">The text state the rebuilt draft carries, or null to keep the draft's own.</param>
    static ContentDraft Reframe(
        ContentDraft draft,
        int baseVersion,
        ContentChangeSet changes,
        int? frozenForBaseVersion,
        ContentDraftTextState? textState = null)
        => new(
            textState ?? draft.TextState ?? ContentDraftTextState.Empty,
            baseVersion,
            draft.OpenedBy,
            draft.OpenedAtUtc,
            draft.Note,
            changes,
            frozenForBaseVersion);
}
