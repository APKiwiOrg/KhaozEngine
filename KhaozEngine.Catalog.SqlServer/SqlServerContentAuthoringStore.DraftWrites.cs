using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog.Authoring;
using Microsoft.Data.SqlClient;

namespace KhaozEngine.Catalog.SqlServer;

public sealed partial class SqlServerContentAuthoringStore
{
    async Task WriteDraftRowsAsync(
        SqlServerCatalogScope scope,
        IReadOnlyList<ContentEdit> edits,
        string actor,
        string operatorId,
        string note,
        CancellationToken cancellationToken)
    {
        var ordinal = DraftBatchVariable("@draftOrdinal", SqlDbType.BigInt);
        var refused = DraftBatchVariable("@refusedEdit", SqlDbType.Int);
        var standing = DraftBatchVariable("@standingOperation", SqlDbType.Int);
        await using var batch = new SqlServerCatalogWriteBatch(
            scope, [ordinal, refused, standing], () => RequireDraftWrite(edits, refused, standing));
        SqlServerCatalogScope writes = scope with { WriteBatch = batch };
        for (int i = 0; i < edits.Count; i++)
        {
            ContentEdit edit = edits[i];
            DateTimeOffset at = _clock();
            await using SqlCommand write = DraftRowCommand(scope, edit, i, actor, at);
            await batch.AddAsync(write, cancellationToken).ConfigureAwait(false);
            await WriteDraftFieldsAsync(writes, edit.Fields, at, cancellationToken).ConfigureAwait(false);
            await AppendEditAuditAsync(writes, edit, actor, operatorId, note, cancellationToken)
                .ConfigureAwait(false);
        }

        await batch.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    static SqlParameter DraftBatchVariable(string name, SqlDbType type)
        => new(name, type) { Direction = ParameterDirection.InputOutput, Value = DBNull.Value };

    static void RequireDraftWrite(IReadOnlyList<ContentEdit> edits, SqlParameter refused, SqlParameter standing)
    {
        if (refused.Value is not int index)
        {
            return;
        }

        ContentEdit edit = edits[index];
        if (standing.Value is not int operation)
        {
            throw new ContentAuthoringException(
                ContentAuthoringRefusal.DraftEditIdentityMissing,
                "The draft edit insert returned no identity, so its field rows have nothing to hang off.",
                edit.Type,
                edit.DefinitionId,
                ContentAuthoringException.SchemaMismatchReason);
        }

        var existing = (ContentEditOperation)operation;
        throw new ContentAuthoringException(
            ContentAuthoringRefusal.EditTargetOperationCollision,
            FormattableString.Invariant(
                $"The open draft already holds a {existing} edit for type {edit.Type.Value} row {edit.DefinitionId} ('{edit.Key}'), so a {edit.Operation} of the same row is refused. A draft holds one pending intent per row."),
            edit.Type,
            edit.DefinitionId,
            ContentAuthoringException.EditTargetCollisionReason)
        { RowKey = edit.Key.ToString(), StandingOperation = existing, RequestedOperation = edit.Operation };
    }

    static SqlCommand DraftRowCommand(
        SqlServerCatalogScope scope, ContentEdit edit, int index, string actor, DateTimeOffset at)
    {
        // The nested batch gives each insert its own SCOPE_IDENTITY, even if a host trigger skips it.
        SqlCommand command = Command(scope, """
            SET @draftOrdinal = NULL;
            SET @standingOperation = NULL;
            SELECT @draftOrdinal = edit_ordinal, @standingOperation = operation
            FROM dbo.catalog_draft_edit
            WHERE type_id = @type AND definition_id = @id AND content_key = @key;

            IF @draftOrdinal IS NULL
            BEGIN
                EXEC sys.sp_executesql
                    N'INSERT INTO dbo.catalog_draft_edit(
                          type_id, definition_id, content_key, operation, retire_policy, replacement_id, fork_key,
                          fork_flag_field, family_id, imported_retired, edited_by, edited_at_utc, created_at_utc)
                      VALUES (@type, @id, @key, @operation, @policy, @replacement, @forkKey, @forkFlag, @family,
                              @importedRetired, @actor, @at, @at);
                      SET @identity = CAST(SCOPE_IDENTITY() AS bigint);',
                    N'@type int, @id int, @key nvarchar(max), @operation int, @policy int, @replacement int,
                      @forkKey nvarchar(max), @forkFlag nvarchar(max), @family bigint, @importedRetired int,
                      @actor nvarchar(max), @at datetimeoffset(7), @identity bigint OUTPUT',
                    @type, @id, @key, @operation, @policy, @replacement, @forkKey, @forkFlag, @family,
                    @importedRetired, @actor, @at, @draftOrdinal OUTPUT;
                IF @draftOrdinal IS NULL
                BEGIN
                    SET @refusedEdit = @editIndex;
                    RETURN;
                END;
            END
            ELSE
            BEGIN
                IF @standingOperation <> @operation
                BEGIN
                    SET @refusedEdit = @editIndex;
                    RETURN;
                END;

                UPDATE dbo.catalog_draft_edit
                SET retire_policy = @policy, replacement_id = @replacement, fork_key = @forkKey,
                    fork_flag_field = @forkFlag, family_id = @family, imported_retired = @importedRetired,
                    edited_by = @actor, edited_at_utc = @at
                WHERE edit_ordinal = @draftOrdinal;
                DELETE FROM dbo.catalog_draft_edit_field WHERE edit_ordinal = @draftOrdinal;
            END;
            """);
        command.Parameters.Add("@editIndex", SqlDbType.Int).Value = index;
        BindInt(command, "@type", (int)edit.Type.Value);
        BindInt(command, "@id", edit.DefinitionId);
        BindText(command, "@key", edit.Key.ToString());
        BindInt(command, "@operation", (int)edit.Operation);
        BindInt(command, "@policy", (int)edit.RetirePolicy);
        BindInt(command, "@replacement", edit.ReplacementId);
        BindText(command, "@forkKey", edit.ForkKey.IsEmpty ? null : edit.ForkKey.ToString());
        BindText(command, "@forkFlag", edit.ForkFlagField);
        BindBigInt(command, "@family", edit.FamilyId);
        BindInt(command, "@importedRetired", edit.ImportedAsRetired ? 1 : 0);
        BindText(command, "@actor", actor);
        BindTime(command, "@at", at);
        return command;
    }

    static async Task WriteDraftFieldsAsync(
        SqlServerCatalogScope scope,
        IReadOnlyList<ContentFieldEdit> fields,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        foreach (ContentFieldEdit field in fields)
        {
            await using SqlCommand command = Command(
                scope,
                """
                INSERT INTO dbo.catalog_draft_edit_field(
                    edit_ordinal, field_name, field_kind, int_value, text_value, blob_value, created_at_utc)
                VALUES (@draftOrdinal, @name, @kind, @int, NULL, @blob, @at);
                """);
            BindTime(command, "@at", at);
            BindText(command, "@name", field.Name);
            BindInt(command, "@kind", (int)field.Value.Kind);
            BindBigInt(
                command,
                "@int",
                ContentFieldValue.StoresNumber(field.Value.Kind) && !field.Value.IsAbsent
                    ? field.Value.Number
                    : null);
            BindBlob(
                command,
                "@blob",
                ContentFieldValue.StoresBytes(field.Value.Kind) && !field.Value.IsAbsent
                    ? field.Value.Bytes.ToArray()
                    : null);
            await ExecuteWriteAsync(scope, command, cancellationToken).ConfigureAwait(false);
        }
    }
}
