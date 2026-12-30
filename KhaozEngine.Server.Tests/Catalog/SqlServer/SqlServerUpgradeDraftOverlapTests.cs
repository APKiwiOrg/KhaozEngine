using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.SqlServer;
using Xunit;

namespace KhaozEngine.Tests.Catalog.SqlServer;

/// <summary>Two sessions open an upgrade's draft at once, with the first held between its checks and its insert.</summary>
[Collection(SqlServerCatalogCollection.Name)]
public sealed class SqlServerUpgradeDraftOverlapTests
{
    static readonly TimeSpan WaiterBound = TimeSpan.FromSeconds(30);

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
        Assert.True(await Task.Run(() => firstInside.Wait(WaiterBound)), "the first opener never reached its insert.");
        Task<ContentDraft> late = OpenAsync(second, "three");
        bool waited = await WaitsAsync(database, late, secondInside);
        firstMayLeave.Set();

        Assert.Equal("two", Assert.Single((await opened).Changes.Edits).Key.ToString());
        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(() => late);
        Assert.Equal(ContentAuthoringRefusal.DraftOpen, refused.Refusal);
        Assert.True(waited, "the second opener was inside its own insert while the first one held the draft's place.");
        Assert.Equal(1, database.Scalar("SELECT COUNT(*) FROM dbo.catalog_draft_edit;"));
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
        => Task.Run(() => store.OpenUpgradeDraftAsync(
            new ContentUpgradeStamp(key, 1),
            new ContentAuthoringChanges([SqlServerTextFixtures.Add(key)], []),
            0,
            SqlServerTextFixtures.Actor,
            SqlServerTextFixtures.Operator,
            key));

    static async Task<bool> WaitsAsync(SqlServerCatalogDatabase database, Task opener, ManualResetEventSlim inside)
    {
        var bound = Stopwatch.StartNew();
        while (bound.Elapsed < WaiterBound && !opener.IsCompleted && !inside.IsSet)
        {
            if (database.Scalar("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND blocking_session_id > 0;") > 0)
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }
}
