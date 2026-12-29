using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Catalog.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace KhaozEngine.Tests.Catalog.SqlServer;

[Collection(SqlServerCatalogCollection.Name)]
public sealed class SqlServerCatalogPublishRoundTripsTests
{
    const int UpdatedRows = 32;
    const int UnchangedRows = 41;

    [CatalogSqlServerFact]
    public async Task UpgradingWithMoreCarriedChunksDoesNotAddRoundTrips()
    {
        long packed = await UpgradeAsync(1);
        long spread = await UpgradeAsync(CatalogFixtures.ChunkSlots);
        Assert.True(packed > 0, "No SQL round trips were recorded.");
        Assert.Equal(packed, spread);
    }

    async Task<long> UpgradeAsync(int stride)
    {
        using var database = new SqlServerCatalogDatabase();
        ContentTypeId type = CatalogFixtures.Thing;
        ContentTypeRegistry registry = CatalogFixtures.Registry(CatalogFixtures.ThingSpec);
        var store = new SqlServerContentAuthoringStore(database.ConnectionString, registry, database.Pack());
        await store.InitializeAsync(ContentAuthoringSchemaMode.AutoCreate);

        var initial = Enumerable.Range(1, UpdatedRows).Select(id => ContentEdit.Import(
                type, id, Key(id), CatalogFixtures.Fields(1)))
            .Concat(Enumerable.Range(1, UnchangedRows).Select(index => ContentEdit.Import(
                type, stride == 1 ? UpdatedRows + index : stride * index,
                Key(UpdatedRows + index), CatalogFixtures.Fields(1))))
            .ToArray();
        await store.ApplyEditsAsync(initial, CatalogFixtures.Actor, CatalogFixtures.Operator, "seed");
        await store.PublishAsync(new ContentPublishRequest(CatalogFixtures.Actor, CatalogFixtures.Operator, "seed", 0));

        var changes = Enumerable.Range(1, UpdatedRows).Select(id => ContentEdit.Update(
                type, id, Key(id), CatalogFixtures.Fields(2)))
            .Append(ContentEdit.Import(type, 100, new ContentKey("extra"), CatalogFixtures.Fields(2)))
            .ToArray();
        var definitions = new ContentUpgradeSet(new ContentUpgradeDefinition(
            "update-fixture-rows", 1, "Update fixture rows",
            _ => ContentUpgradePlan.Changes(changes, ["Update fixture rows"])));

        long roundTrips;
        using (var trace = new RoundTripCounter())
        {
            ContentUpgradeReport report = await ContentUpgradeRunner.RunAsync(
                store, registry, definitions,
                new ContentUpgradeOptions(ContentUpgradeMode.Apply, CatalogFixtures.Actor, CatalogFixtures.Operator, 0, 0));
            Assert.Equal(ContentUpgradeOutcome.Applied, report.Outcome);
            Assert.Equal(2, report.ActiveVersionAfter);
            roundTrips = trace.RoundTrips;
        }

        Assert.Equal(stride == 1 ? 0 : UnchangedRows, database.Scalar("""
            SELECT COUNT(*) FROM dbo.catalog_chunk AS previous
            JOIN dbo.catalog_chunk AS published
                ON published.type_id = previous.type_id AND published.chunk_index = previous.chunk_index
                AND published.visibility = previous.visibility AND published.chunk_hash = previous.chunk_hash
            WHERE previous.version_number = 1 AND published.version_number = 2;
            """));
        return roundTrips;
    }

    static ContentKey Key(int index)
        => new("row_" + index.ToString(CultureInfo.InvariantCulture));

    sealed class RoundTripCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        const string Open = "Microsoft.Data.SqlClient.WriteConnectionOpenBefore";
        const string Close = "Microsoft.Data.SqlClient.WriteConnectionCloseBefore";
        readonly HashSet<SqlConnection> _measured = [];
        readonly IDisposable _listeners;
        IDisposable? _events;

        public RoundTripCounter() => _listeners = DiagnosticListener.AllListeners.Subscribe(this);

        public long RoundTrips { get; private set; }

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "SqlClientDiagnosticListener")
            {
                _events = listener.Subscribe(this, name => name is Open or Close);
            }
        }

        public void OnNext(KeyValuePair<string, object?> notification)
        {
            // SqlClient 6.x exposes the connection through the diagnostic payload's public property.
            if (notification.Value?.GetType().GetProperty("Connection")?.GetValue(notification.Value)
                is not SqlConnection connection)
            {
                return;
            }

            if (notification.Key == Open)
            {
                connection.StatisticsEnabled = true;
                _measured.Add(connection);
            }
            else if (_measured.Remove(connection))
            {
                RoundTrips += (long)connection.RetrieveStatistics()["ServerRoundtrips"]!;
            }
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            _listeners.Dispose();
            _events?.Dispose();
        }
    }
}
