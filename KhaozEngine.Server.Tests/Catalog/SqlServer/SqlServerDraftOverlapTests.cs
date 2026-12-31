using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace KhaozEngine.Tests.Catalog.SqlServer;

/// <summary>Two sessions at one draft, with the first held inside its transaction until the server reports the second as blocked.</summary>
[Collection(SqlServerCatalogCollection.Name)]
public sealed class SqlServerDraftOverlapTests
{
    internal static readonly TimeSpan WaiterBound = TimeSpan.FromSeconds(30);

    /// <summary>The second opener waits for the first one's commit and reads its draft, where shared locks would make one of them a deadlock victim.</summary>
    [CatalogSqlServerFact]
    public async Task ASecondOpenerWaitsForTheFirstAndIsRefusedByItsDraft()
    {
        using var database = new SqlServerCatalogDatabase();
        using var firstInside = new ManualResetEventSlim();
        using var firstMayLeave = new ManualResetEventSlim();
        using var secondInside = new ManualResetEventSlim();
        SqlServerContentAuthoringStore first = Store(database, "first", () =>
        {
            firstInside.Set();
            Assert.True(firstMayLeave.Wait(WaiterBound), "the case never let the first opener go on.");
        });
        SqlServerContentAuthoringStore second = Store(database, "second", secondInside.Set);
        await Store(database, "setup", () => { }).InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);

        Task<ContentDraft> opened = OpenAsync(first, "two");
        Assert.True(await DedicatedThread.Run(() => firstInside.Wait(WaiterBound)), "the first opener never reached its insert.");
        Task<ContentDraft> late = OpenAsync(second, "three");
        bool waited = await WaitsAsync(database, () => late.IsCompleted || secondInside.IsSet);
        firstMayLeave.Set();

        Assert.Equal("two", Assert.Single((await opened).Changes.Edits).Key.ToString());
        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(() => late);
        Assert.Equal(ContentAuthoringRefusal.DraftOpen, refused.Refusal);
        Assert.True(waited, "the second opener was inside its own insert while the first one held the draft's place.");
        Assert.Equal(1, database.Scalar("SELECT COUNT(*) FROM dbo.catalog_draft_edit;"));
    }

    /// <summary>A draft that another session removes between the read of its row and of its edits is no draft without edits.</summary>
    [CatalogSqlServerFact]
    public async Task ADraftRemovedInTheMiddleOfAReadIsReadAsGone()
    {
        using var database = new SqlServerCatalogDatabase();
        SqlServerContentAuthoringStore store = Store(database, "pack", () => { });
        await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
        await OpenAsync(store, "two");
        await using var remover = new SqlConnection(database.ConnectionString);
        await remover.OpenAsync();
        await using var removal = (SqlTransaction)await remover.BeginTransactionAsync();
        await ExecuteAsync(removal, "DELETE FROM dbo.catalog_draft_edit;");

        Task<ContentDraft?> read = DedicatedThread.Run(() => store.GetOpenDraftAsync());
        bool waited = await WaitsAsync(database, () => read.IsCompleted);
        await ExecuteAsync(removal, "DELETE FROM dbo.catalog_draft;");
        await removal.CommitAsync();

        Assert.Null(await read);
        Assert.True(waited, "the read ended before the draft was removed.");
    }

    static async Task ExecuteAsync(SqlTransaction transaction, string sql)
    {
        await using SqlCommand command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    static SqlServerContentAuthoringStore Store(SqlServerCatalogDatabase database, string pack, Action atTheClock)
        => new(
            database.ConnectionString,
            SqlServerTextFixtures.TextRegistry(),
            new FileSystemPackStore(Path.Combine(database.Root, pack)),
            () =>
            {
                atTheClock();
                return DateTimeOffset.UtcNow;
            });

    static Task<ContentDraft> OpenAsync(SqlServerContentAuthoringStore store, string key)
        => DedicatedThread.Run(() => store.OpenUpgradeDraftAsync(
            new ContentUpgradeStamp(key, 1),
            new ContentAuthoringChanges([SqlServerTextFixtures.Add(key)], []),
            0,
            SqlServerTextFixtures.Actor,
            SqlServerTextFixtures.Operator,
            key));

    /// <summary>Whether the server reports <paramref name="sessions"/> blocked sessions before the late one goes on.</summary>
    internal static async Task<bool> WaitsAsync(SqlServerCatalogDatabase database, Func<bool> wentOn, int sessions = 1)
    {
        var bound = Stopwatch.StartNew();
        while (bound.Elapsed < WaiterBound && !wentOn())
        {
            if (database.Scalar("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND blocking_session_id > 0;") >= sessions)
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }
}
