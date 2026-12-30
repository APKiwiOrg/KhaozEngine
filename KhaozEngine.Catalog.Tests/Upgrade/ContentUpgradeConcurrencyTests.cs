using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.Sqlite;
using KhaozEngine.Tests.Catalog.Publish;
using KhaozEngine.Tests.Catalog.Sqlite;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>
/// Two live runners on ONE SQLite catalog, free to interleave as they like. This is what found the stale freeze. The named
/// interleavings are forced one by one, on every store, in <c>ContentAuthoringStoreConformance.TwoRunners</c>.
/// </summary>
public sealed class ContentUpgradeConcurrencyTests
{
    /// <summary>A few passes. The outcome may not depend on timing, so more of them would prove nothing further.</summary>
    const int Iterations = 3;

    /// <summary>Two applies on a real SQLite FILE, where a publish also writes a pack to disk.</summary>
    [Fact]
    public async Task TwoRunnersOnOneSqliteCatalogPublishEachUpgradeExactlyOnce()
    {
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            using var database = new TemporaryCatalogDatabase();
            ContentTypeRegistry registry = PublishFixtures.Registry(
                PublishFixtures.Thing, PublishFixtures.Other);
            using var store = new SqliteContentAuthoringStore(
                database.ConnectionString, registry, database.Pack());
            await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
            await store.ApplyEditsAsync(
                [ContentEdit.Add(UpgradeFixtures.Thing, new ContentKey("old_row"), PublishFixtures.Fields(11))],
                UpgradeFixtures.Actor,
                UpgradeFixtures.Operator,
                "seed the older catalog");
            await store.PublishAsync(PublishFixtures.Request(0));

            await RaceAsync(store, registry, SetFor(registry), iteration);
        }
    }

    /// <summary>
    /// Two runners ADOPTING at once, on a real SQLite file, over a catalog that already holds every committed
    /// row. Neither publishes anything, so the only write either makes is its ledger row, and the two land on
    /// the same ids. Recording an id the ledger already holds is documented as a NO-OP on every store rather
    /// than a refusal, and this is what says the runner may rely on that.
    /// </summary>
    [Fact]
    public async Task TwoRunnersAdoptingAnAlreadySatisfiedSqliteCatalogBothSucceed()
    {
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            using var database = new TemporaryCatalogDatabase();
            ContentTypeRegistry registry = PublishFixtures.Registry(
                PublishFixtures.Thing, PublishFixtures.Other);
            using var store = new SqliteContentAuthoringStore(
                database.ConnectionString, registry, database.Pack());
            await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);
            await store.ImportBundleAsync(
                TargetFor(registry), UpgradeFixtures.Actor, UpgradeFixtures.Operator, "fresh install");

            ContentUpgradeSet set = SetFor(registry);
            ContentUpgradeReport[] reports = await Task.WhenAll(
                Task.Run(() => ContentUpgradeRunner.RunAsync(store, registry, set, UpgradeFixtures.Apply())),
                Task.Run(() => ContentUpgradeRunner.RunAsync(store, registry, set, UpgradeFixtures.Apply())));

            string context = Describe(iteration, reports);
            Assert.True(reports[0].Success, context);
            Assert.True(reports[1].Success, context);

            // One row per definition, adopted rather than applied, and no version published by either run.
            IReadOnlyList<ContentUpgradeRecord> ledger = await store.ListUpgradesAsync();
            Assert.Equal([UpgradeHarness.FirstId, UpgradeHarness.SecondId], Ids(ledger));
            Assert.All(ledger, record => Assert.Equal(ContentUpgradeDisposition.Adopted, record.Disposition));
            Assert.Single(await store.ListVersionsAsync());
            Assert.Null(await store.GetOpenDraftAsync());
        }
    }

    /// <summary>The committed bundle this build ships, over a registry.</summary>
    /// <param name="registry">The registry the bundle declares its types from.</param>
    static ContentBundle TargetFor(ContentTypeRegistry registry) => UpgradeFixtures.Target(
        registry,
        UpgradeFixtures.Row(UpgradeFixtures.Thing, 1, "old_row", 11),
        UpgradeFixtures.Row(UpgradeFixtures.Other, 1, "new_row", 22),
        UpgradeFixtures.Row(UpgradeFixtures.Other, 2, "second_new_row", 33));

    /// <summary>The two definitions this build ships, over a registry, with their committed target bundle.</summary>
    static ContentUpgradeSet SetFor(ContentTypeRegistry registry)
    {
        ContentBundle target = TargetFor(registry);
        return new ContentUpgradeSet(
            UpgradeFixtures.Adds(
                UpgradeHarness.FirstId, 1, target, UpgradeFixtures.Identity(UpgradeFixtures.Other, "new_row")),
            UpgradeFixtures.Adds(
                UpgradeHarness.SecondId,
                2,
                target,
                UpgradeFixtures.Identity(UpgradeFixtures.Other, "second_new_row")));
    }

    /// <summary>
    /// Both runners at once, then the four things that have to hold however they interleaved. They go
    /// through <c>Task.Run</c> because the in-memory store answers synchronously, so a bare call would run
    /// the whole first report before the second one started and the test would prove nothing.
    /// </summary>
    static async Task RaceAsync(
        IContentAuthoringStore store,
        ContentTypeRegistry registry,
        ContentUpgradeSet set,
        int iteration)
    {
        ContentUpgradeReport[] reports = await Task.WhenAll(
            Task.Run(() => ContentUpgradeRunner.RunAsync(store, registry, set, UpgradeFixtures.Apply())),
            Task.Run(() => ContentUpgradeRunner.RunAsync(store, registry, set, UpgradeFixtures.Apply())));

        string context = Describe(iteration, reports);
        Assert.True(reports[0].Success, context);
        Assert.True(reports[1].Success, context);
        Assert.Equal(3, (await store.ListVersionsAsync()).Count);

        IReadOnlyList<ContentUpgradeRecord> ledger = await ((IContentUpgradeLedger)store).ListUpgradesAsync();
        Assert.Equal(2, ledger.Count);
        Assert.Equal([UpgradeHarness.FirstId, UpgradeHarness.SecondId], Ids(ledger));

        // A failure path that left a draft behind would refuse every later edit and wedge the catalog.
        Assert.Null(await store.GetOpenDraftAsync());

        // EXACTLY the committed ids, under contention. A losing runner's prepare still advanced the id mark
        // durably before it was refused, so ids that came from the allocator could not hold this. They come
        // from the committed bundle instead, so they do.
        ContentRowPage rows = await store.ListRowsAsync(UpgradeFixtures.Other, 0, null, false, 0, 50);
        Assert.Equal(2, rows.Total);
        Assert.Equal(1, rows.Rows[0].Id);
        Assert.Equal("new_row", rows.Rows[0].Key.ToString());
        Assert.Equal(2, rows.Rows[1].Id);
        Assert.Equal("second_new_row", rows.Rows[1].Key.ToString());
    }

    static string Describe(int iteration, IReadOnlyList<ContentUpgradeReport> reports)
    {
        var lines = new List<string> { "iteration " + iteration.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        for (int i = 0; i < reports.Count; i++)
        {
            lines.AddRange(reports[i].Lines);
        }

        return string.Join(" | ", lines);
    }

    static string[] Ids(IReadOnlyList<ContentUpgradeRecord> records)
    {
        var ids = new string[records.Count];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = records[i].Id;
        }

        return ids;
    }
}
