using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.NetWorld;
using KhaozEngine.Server.Admin.Catalog;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>The operator sweep must keep a file that a publish writes after the sweep looked for one.</summary>
public sealed class CatalogSweepRivalTests
{
    [Fact]
    public async Task Sweep_KeepsAFileAPublishWritesWhileItRuns()
    {
        using var harness = new CatalogActionHarness();
        int published = await harness.PublishThingsAsync("stone_sword");
        await harness.OkAsync("catalog-edit", """
        { "edits": [ { "op": "add", "typeKey": "thing", "key": "iron_sword",
                       "fields": { "value": 12000, "stackable": false } } ] }
        """);
        string path = harness.Pack.PathFor(new string('c', 64));
        ServerAdmin admin = CatalogActionHarness.NewSurface();
        CatalogAdminActions.Register(
            admin,
            new PublishBesideTheSweep(harness.Store, async () =>
            {
                await harness.Store.FreezeDraftAsync(published);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, [7, 7, 7, 7]);
            }),
            harness.Registry);

        AdminActionResult result = await CatalogActionHarness.DispatchAsync(
            admin, "catalog-sweep", """{ "operator": "oid:8f2c" }""");

        Assert.Equal(AdminActionStatus.Ok, result.Status);
        Assert.True(File.Exists(path));
    }

    /// <summary>Starts a publish at the moment the sweep has read which versions exist.</summary>
    sealed class PublishBesideTheSweep(IContentAuthoringStore inner, Func<Task> publish)
        : ForwardingContentAuthoringStore(inner)
    {
        public override async Task<IReadOnlyList<ContentVersionRecord>> ListVersionsAsync(
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<ContentVersionRecord> versions = await base.ListVersionsAsync(cancellationToken);
            await publish();
            return versions;
        }
    }
}
