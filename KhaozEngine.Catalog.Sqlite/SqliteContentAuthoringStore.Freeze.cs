using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Sqlite;
using Microsoft.Data.Sqlite;

namespace KhaozEngine.Catalog.Sqlite;

/// <summary>
/// The DRAFT FREEZE of spec 6.2: <c>catalog_draft.frozen_for_base_version</c>, the marker a publish sets at
/// step 1, its release, and the refusal every draft write reads.
/// <para>
/// <b>It is a column rather than the row lock the spec describes, and that is forced rather than chosen.</b>
/// This provider leases its one connection per call, and step 9 writes the whole pack outside any lease, so
/// no lock it can take spans steps 1 to 10. A durable marker does, and it survives the process too, which a
/// lock never could: a publish killed after its commit leaves one behind, and that case has to be
/// recoverable rather than merely rare.
/// </para>
/// <para>
/// <b>A marker naming a base version the database no longer stands at is STALE.</b> A commit now
/// deletes the draft with its marker, so only an older server can have left one. The draft it names would
/// refuse every edit forever, so the baseline read every publish starts with clears it.
/// </para>
/// <para>
/// Each statement here moves <c>catalog_draft.updated_at_utc</c> when it changes the row and leaves it alone
/// when it does not: a freeze at the base the marker already names, and a release of a draft nothing holds,
/// are both no change.
/// </para>
/// </summary>
public sealed partial class SqliteContentAuthoringStore
{
    /// <inheritdoc />
    public async Task FreezeDraftAsync(int baseVersion, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseVersion);

        using SqliteStoreLease lease = await _connection.EnterAsync(cancellationToken).ConfigureAwait(false);
        using SqliteTransaction transaction = _connection.BeginTransaction();
        ContentDraftFreezeRefusals.RequireActiveBase(
            baseVersion, await ReadActiveAsync(transaction, cancellationToken).ConfigureAwait(false));

        // The row-only freeze is the first step of a row-only publish, so a draft holding text, or a fork of a
        // row whose text the row-only route cannot copy, is refused before any marker is written.
        if (await ReadDraftAsync(transaction, cancellationToken).ConfigureAwait(false) is ContentDraft open)
        {
            await RequireRowOnlyRepresentableAsync(open, nameof(FreezeDraftAsync), transaction, cancellationToken)
                .ConfigureAwait(false);
        }

        // A marker a dead publish of this version left behind is taken over, because the retry is how an
        // operator recovers. The row count is the open-draft check, so the update time is decided inside the
        // SET rather than in the WHERE.
        if (await MarkDraftFrozenAsync(baseVersion, transaction, cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new ContentAuthoringException(
                ContentAuthoringRefusal.NoPendingDraft,
                "There is no open draft to freeze, so there is nothing to publish.",
                default,
                0,
                ContentAuthoringException.NoOpenDraftReason);
        }

        transaction.Commit();
    }

    /// <summary>Writes the shared freeze marker inside the caller's transaction.</summary>
    async Task<int> MarkDraftFrozenAsync(int baseVersion, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        using SqliteCommand command = Command(
            """
            UPDATE catalog_draft
            SET frozen_for_base_version = $base,
                updated_at_utc = CASE WHEN frozen_for_base_version IS $base THEN updated_at_utc ELSE $now END
            WHERE draft_key = 1;
            """,
            transaction);
        Bind(command, "$base", (long)baseVersion);
        Bind(command, "$now", Millis(_clock()));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearDraftFreezeAsync(CancellationToken cancellationToken = default)
    {
        using SqliteStoreLease lease = await _connection.EnterAsync(cancellationToken).ConfigureAwait(false);
        using SqliteTransaction transaction = _connection.BeginTransaction();
        await ClearFreezeAsync(transaction, cancellationToken).ConfigureAwait(false);
        transaction.Commit();
    }

    /// <summary>The freeze released, leaving the draft and its edits alone. The caller owns the transaction.</summary>
    /// <param name="transaction">The caller's transaction.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    async Task ClearFreezeAsync(SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        using SqliteCommand command = Command(
            """
            UPDATE catalog_draft SET frozen_for_base_version = NULL, updated_at_utc = $now
            WHERE draft_key = 1 AND frozen_for_base_version IS NOT NULL;
            """,
            transaction);
        Bind(command, "$now", Millis(_clock()));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A marker naming a base version this database no longer stands at, cleared. The caller holds the lease
    /// and this runs on the baseline read rather than on the draft read: a console polling the draft should
    /// not be the thing that repairs it, and the publish is what needs it repaired.
    /// </summary>
    /// <param name="cancellationToken">Cancels the statements.</param>
    async Task ClearStaleFreezeAsync(CancellationToken cancellationToken)
    {
        using SqliteTransaction transaction = _connection.BeginTransaction();
        using (SqliteCommand command = Command(
            """
            UPDATE catalog_draft SET frozen_for_base_version = NULL, updated_at_utc = $now
            WHERE draft_key = 1
              AND frozen_for_base_version IS NOT NULL
              AND frozen_for_base_version <>
                  (SELECT active_version FROM catalog_metadata WHERE metadata_key = 1);
            """,
            transaction))
        {
            Bind(command, "$now", Millis(_clock()));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        transaction.Commit();
    }

    /// <summary>
    /// The refusal every draft write runs first. The caller holds the lease, and the read is inside the
    /// caller's own transaction where it has one, so the marker cannot be written between the check and the
    /// write it guards.
    /// </summary>
    /// <param name="member">The member being refused, which is what the message names.</param>
    /// <param name="transaction">The caller's transaction, or null to read outside one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    async Task RequireNotFrozenAsync(
        string member,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        using SqliteCommand command = Command(
            "SELECT frozen_for_base_version FROM catalog_draft WHERE draft_key = 1;", transaction);
        object? held = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (held is null or DBNull)
        {
            return;
        }

        long frozenForBaseVersion = Convert.ToInt64(held, System.Globalization.CultureInfo.InvariantCulture);
        throw ContentDraftFreezeRefusals.Held(member, frozenForBaseVersion);
    }
}
