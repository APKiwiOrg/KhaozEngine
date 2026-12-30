using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog.Authoring;
using Microsoft.Data.SqlClient;

namespace KhaozEngine.Catalog.SqlServer;

/// <summary>
/// The DRAFT FREEZE of spec 6.2: <c>catalog_draft.frozen_for_base_version</c>, the marker a publish sets at
/// step 1, its release, and the refusal every draft write reads.
/// <para>
/// <b>It is a column rather than the row lock the spec describes, and that is forced rather than chosen.</b>
/// This provider's Serializable transaction covers step 10 alone, and step 9 writes the whole pack before it
/// opens, so no lock this backend can take spans steps 1 to 10. A durable marker does, and it survives the
/// process too, which a lock never could: a publish killed after its commit leaves one behind, and that case
/// has to be recoverable rather than merely rare.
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
/// <para>
/// <b>Exercised against a real instance.</b> Every statement here mirrors the SQLite provider's. The SQL
/// Server conformance class overrides the shared freeze facts under its gated attribute, and they run whenever
/// <c>KE_CATALOG_SQLSERVER</c> names an instance, which the catalog SQL Server CI job sets.
/// </para>
/// </summary>
public sealed partial class SqlServerContentAuthoringStore
{
    /// <inheritdoc />
    public Task FreezeDraftAsync(int baseVersion, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(baseVersion);

        return WriteInTurnAsync(
            async (scope, token) =>
            {
                ContentDraftFreezeRefusals.RequireActiveBase(
                    baseVersion, await ReadActiveVersionAsync(scope, token).ConfigureAwait(false));

                // The row-only freeze is the first step of a row-only publish, so a draft holding text, or a
                // fork of a row whose text the row-only route cannot copy, is refused before any marker is
                // written.
                if (await ReadDraftAsync(scope, token).ConfigureAwait(false) is ContentDraft open)
                {
                    await RequireRowOnlyRepresentableAsync(scope, open, nameof(FreezeDraftAsync), token)
                        .ConfigureAwait(false);
                }

                // A marker a dead publish of this version left behind is taken over, because the retry is how an
                // operator recovers. The row count is the open-draft check, so the update time is decided
                // inside the SET rather than in the WHERE. Every SET expression reads the row as it stood, and
                // a NULL marker is never equal to the base, so a first freeze always stamps.
                if (await MarkDraftFrozenAsync(scope, baseVersion, token).ConfigureAwait(false) == 0)
                {
                    throw new ContentAuthoringException(
                        ContentAuthoringRefusal.NoPendingDraft,
                        "There is no open draft to freeze, so there is nothing to publish.",
                        default,
                        0,
                        ContentAuthoringException.NoOpenDraftReason);
                }
            },
            cancellationToken);
    }

    /// <summary>Writes the shared freeze marker inside the caller's Serializable transaction.</summary>
    async Task<int> MarkDraftFrozenAsync(SqlServerCatalogScope scope, int baseVersion, CancellationToken cancellationToken)
    {
        await using SqlCommand command = Command(
            scope,
            """
            UPDATE dbo.catalog_draft
            SET frozen_for_base_version = @base,
                updated_at_utc = CASE WHEN frozen_for_base_version = @base THEN updated_at_utc ELSE @now END
            WHERE draft_key = 1;
            """);
        BindInt(command, "@base", baseVersion);
        BindTime(command, "@now", _clock());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ClearDraftFreezeAsync(CancellationToken cancellationToken = default)
        => WriteAsync((scope, token) => ClearFreezeAsync(scope, token), cancellationToken);

    /// <summary>
    /// The freeze released, leaving the draft and its edits alone. A draft nothing holds is left untouched, so
    /// the release a publish runs after its commit, or any second release, is the no-op it looks like. The
    /// caller owns the scope.
    /// </summary>
    /// <param name="scope">The caller's connection and transaction.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    async Task ClearFreezeAsync(SqlServerCatalogScope scope, CancellationToken cancellationToken)
    {
        await using SqlCommand command = Command(
            scope,
            """
            UPDATE dbo.catalog_draft SET frozen_for_base_version = NULL, updated_at_utc = @now
            WHERE draft_key = 1 AND frozen_for_base_version IS NOT NULL;
            """);
        BindTime(command, "@now", _clock());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A marker naming a base version this database no longer stands at, cleared. It runs on the baseline
    /// read rather than on the draft read: a console polling the draft should not be the thing that repairs
    /// it, and the publish is what needs it repaired.
    /// </summary>
    /// <param name="cancellationToken">Cancels the statement.</param>
    async Task ClearStaleFreezeAsync(CancellationToken cancellationToken)
    {
        // An update waits for a running commit even when it has nothing to change, and a dry run should not wait.
        if (!await ReadAsync(HoldsStaleFreezeAsync, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await WriteAsync(
            async (scope, token) =>
            {
                await using SqlCommand command = Command(
                    scope,
                    """
                    UPDATE dbo.catalog_draft SET frozen_for_base_version = NULL, updated_at_utc = @now
                    WHERE draft_key = 1
                      AND frozen_for_base_version IS NOT NULL
                      AND frozen_for_base_version <>
                          (SELECT active_version FROM dbo.catalog_metadata WHERE metadata_key = 1);
                    """);
                BindTime(command, "@now", _clock());
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    static async Task<bool> HoldsStaleFreezeAsync(SqlServerCatalogScope scope, CancellationToken cancellationToken)
    {
        await using SqlCommand command = Command(
            scope,
            """
            SELECT 1 FROM dbo.catalog_draft
            WHERE draft_key = 1
              AND frozen_for_base_version <> (SELECT active_version FROM dbo.catalog_metadata WHERE metadata_key = 1);
            """);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// The refusal every draft write runs first, inside the caller's own Serializable transaction, so the
    /// marker cannot be written between the check and the write it guards.
    /// </summary>
    /// <param name="scope">The caller's connection and transaction.</param>
    /// <param name="member">The member being refused, which is what the message names.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    static async Task RequireNotFrozenAsync(
        SqlServerCatalogScope scope,
        string member,
        CancellationToken cancellationToken)
    {
        await using SqlCommand command = Command(
            scope, "SELECT frozen_for_base_version FROM dbo.catalog_draft WHERE draft_key = 1;");
        object? held = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (held is null or DBNull)
        {
            return;
        }

        throw ContentDraftFreezeRefusals.Held(member, Convert.ToInt32(held, CultureInfo.InvariantCulture));
    }
}
