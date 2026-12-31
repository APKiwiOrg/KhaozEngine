using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;
using static KhaozEngine.Tests.Catalog.SqlServer.SqlServerTextFixtures;

namespace KhaozEngine.Tests.Catalog.SqlServer;

/// <summary>Two sessions that write the one draft wait for each other in one order, so neither is a deadlock victim.</summary>
[Collection(SqlServerCatalogCollection.Name)]
public sealed class SqlServerDraftLockOrderTests
{
    const int Base = 2;

    /// <summary>A writer waits for a commit, an edit or a freeze that is held inside its transaction, and then meets what it left.</summary>
    [CatalogSqlServerTheory]
    [InlineData("commit", "row freeze", ContentAuthoringRefusal.BaseVersionMoved)]
    [InlineData("commit", "freeze", ContentAuthoringRefusal.BaseVersionMoved)]
    [InlineData("commit", "row commit", ContentAuthoringRefusal.NextVersionMismatch)]
    [InlineData("commit", "commit", ContentAuthoringRefusal.NextVersionMismatch)]
    [InlineData("commit", "pin", null)]
    [InlineData("edit", "row edits", null)]
    [InlineData("edit", "edits", null)]
    [InlineData("edit", "row discard", null)]
    [InlineData("edit", "discard", null)]
    [InlineData("edit", "row rollback", null)]
    [InlineData("edit", "rollback", null)]
    [InlineData("edit", "import", ContentAuthoringRefusal.DraftOpen)]
    [InlineData("freeze", "row edits", ContentAuthoringRefusal.PublishInProgress)]
    public async Task ADraftWriterWaitsForTheOneBeforeIt(string holder, string writer, ContentAuthoringRefusal? met)
    {
        using var database = new SqlServerCatalogDatabase();
        using var inside = new ManualResetEventSlim();
        using var mayLeave = new ManualResetEventSlim();
        int readingsLeft = 0;
        SqlServerContentAuthoringStore first = Store(database, "first", () =>
        {
            if (Interlocked.Decrement(ref readingsLeft) == 0)
            {
                inside.Set();
                Assert.True(mayLeave.Wait(SqlServerDraftOverlapTests.WaiterBound), "the case never let the first writer go on.");
            }
        });
        first.SetPublishStepHookForTests(
            step => readingsLeft = step == ContentPublishStep.BeforeCommit ? 1 : readingsLeft, null, null);
        SqlServerContentAuthoringStore setup = Store(database, "first", () => { });
        await setup.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
        if (writer != "import")
        {
            for (int version = 0; version < Base; version++)
            {
                await ApplyAsync(setup, [Add($"standing{version}")]);
                await setup.PublishAsync(Request(version));
            }

            await ApplyAsync(setup, [Add("pending")]);
        }

        Func<Task> write = await ArrangeAsync(writer, Store(database, "second", () => { }));
        readingsLeft = holder == "commit" ? 0 : 1;
        Task holding = DedicatedThread.Run(() => holder switch
        {
            "edit" => (Task)first.ApplyEditsAsync([Add("held")], Actor, Operator, "held"),
            "freeze" => first.FreezeChangesAsync(Base),
            _ => first.PublishAsync(Request(Base)),
        });
        Assert.True(await DedicatedThread.Run(() => inside.Wait(SqlServerDraftOverlapTests.WaiterBound)), "the first writer never paused.");
        Task late = DedicatedThread.Run(write);
        bool waited = await SqlServerDraftOverlapTests.WaitsAsync(database, () => late.IsCompleted);
        mayLeave.Set();

        Assert.Equal<(bool, ContentAuthoringRefusal?, ContentAuthoringRefusal?)>(
            (true, null, met), (waited, await RefusalAsync(holding), await RefusalAsync(late)));
    }

    /// <summary>A wait that outlasts the command timeout is contention like a deadlock, and what a dry run reads does not wait at all.</summary>
    [CatalogSqlServerFact]
    public async Task AWaitThatOutlastsTheTimeoutIsContentionAndADryRunDoesNotWait()
    {
        using var database = new SqlServerCatalogDatabase();
        SqlServerContentAuthoringStore setup = Store(database, "first", () => { });
        await setup.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
        await ApplyAsync(setup, [Add("pending")]);
        await setup.FreezeChangesAsync(0);
        SqlServerContentAuthoringStore impatient = Store(database, "second", () => { }, database.ConnectionString + ";Command Timeout=1");
        await using var holder = new SqlConnection(database.ConnectionString);
        await holder.OpenAsync();
        await using var hold = (SqlTransaction)await holder.BeginTransactionAsync();
        await using (SqlCommand draft = holder.CreateCommand())
        {
            draft.Transaction = hold;
            draft.CommandText = "SELECT COUNT(*) FROM dbo.catalog_draft WITH (UPDLOCK, HOLDLOCK) WHERE draft_key = 1;";
            await draft.ExecuteScalarAsync();
        }

        Assert.Equal(0, (await impatient.ReadPublishBaselineAsync()).VersionNumber);
        Assert.NotNull(await impatient.GetOpenDraftAsync());
        ContentAuthoringException refused = await Assert.ThrowsAsync<ContentAuthoringException>(
            () => impatient.DiscardDraftAsync(Actor, Operator));

        Assert.Equal((ContentAuthoringRefusal.TransactionContended, (int?)-2), (refused.Refusal, refused.SqlErrorNumber));
    }

    /// <summary>An opener that finds a draft reads its edits to name it, while a discard takes the edits before the draft.</summary>
    [CatalogSqlServerFact]
    public async Task AnOpenerWaitsForADiscardThatIsHalfDone()
    {
        using var database = new SqlServerCatalogDatabase();
        SqlServerContentAuthoringStore store = Store(database, "first", () => { });
        await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
        await ApplyAsync(store, [Add("pending")]);
        await using var holder = new SqlConnection(database.ConnectionString);
        await holder.OpenAsync();
        await using var hold = (SqlTransaction)await holder.BeginTransactionAsync();
        await using (SqlCommand text = holder.CreateCommand())
        {
            text.Transaction = hold;
            text.CommandText = "SELECT COUNT(*) FROM dbo.catalog_draft_text_edit WITH (TABLOCK, HOLDLOCK);";
            await text.ExecuteScalarAsync();
        }

        Task discarding = DedicatedThread.Run(() => store.DiscardDraftAsync(Actor, Operator));
        bool halfDone = await SqlServerDraftOverlapTests.WaitsAsync(database, () => discarding.IsCompleted);
        Task opening = DedicatedThread.Run(() => OpenUpgradeAsync(Store(database, "second", () => { })));
        bool waited = await SqlServerDraftOverlapTests.WaitsAsync(database, () => opening.IsCompleted, sessions: 2);
        await hold.CommitAsync();

        Assert.Equal<(bool, bool, ContentAuthoringRefusal?, ContentAuthoringRefusal?)>(
            (true, true, null, null), (halfDone, waited, await RefusalAsync(discarding), await RefusalAsync(opening)));
    }

    static async Task<Func<Task>> ArrangeAsync(string writer, SqlServerContentAuthoringStore store)
    {
        var late = new ContentAuthoringChanges([Add("late")], []);
        var publisher = new ContentPublisher(store, store, TextRegistry());
        switch (writer)
        {
            case "row freeze": return () => store.FreezeDraftAsync(Base);
            case "freeze": return () => store.FreezeChangesAsync(Base);
            case "pin": return () => store.SetPinnedVersionAsync(1, Actor, Operator);
            case "row edits": return () => store.ApplyEditsAsync(late.RowEdits, Actor, Operator, "late");
            case "edits": return () => store.ApplyChangesAsync(late, Actor, Operator, "late");
            case "row discard": return () => store.DiscardDraftAsync(Actor, Operator);
            case "discard":
                ContentDraft open = (await store.GetOpenDraftAsync())!;
                return () => store.TryDiscardChangesAsync(open, Actor, Operator);
            case "row rollback": return () => store.RollbackToAsync(1, Actor, Operator, "back");
            case "rollback": return () => store.RollbackTextToAsync(1, Actor, Operator, "back");
            case "row commit":
                ContentPublishPlan rows = await publisher.PrepareAsync(
                    Request(Base), await store.ReadPublishBaselineAsync(), CancellationToken.None);
                return () => store.CommitPublishAsync(rows, Request(Base), null);
            case "commit":
                ContentTextPublishPlan whole = await new ContentTextPublisher(publisher)
                    .PrepareAsync(Request(Base), await store.FreezeChangesAsync(Base), CancellationToken.None);
                return () => store.CommitTextPublishAsync(whole, Request(Base), null);
            case "import":
                return () => store.ImportTextBundleAsync(SqlServerTextBundleTests.FamilySeed(), Actor, Operator, "seed");
            default: throw new ArgumentOutOfRangeException(nameof(writer), writer, null);
        }
    }

    static Task<ContentDraft> OpenUpgradeAsync(SqlServerContentAuthoringStore store)
        => store.OpenUpgradeDraftAsync(
            new ContentUpgradeStamp("late", 1), new ContentAuthoringChanges([Add("late")], []), 0, Actor, Operator, "late");

    static async Task<ContentAuthoringRefusal?> RefusalAsync(Task call)
    {
        try
        {
            await call;
            return null;
        }
        catch (ContentAuthoringException refused)
        {
            return refused.Refusal;
        }
    }

    static SqlServerContentAuthoringStore Store(
        SqlServerCatalogDatabase database, string pack, Action atTheClock, string? connectionString = null)
        => new(
            connectionString ?? database.ConnectionString,
            TextRegistry(),
            new FileSystemPackStore(Path.Combine(database.Root, pack)),
            () =>
            {
                atTheClock();
                return DateTimeOffset.UtcNow;
            });
}
