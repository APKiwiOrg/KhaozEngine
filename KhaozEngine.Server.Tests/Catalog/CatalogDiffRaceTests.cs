using System;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.NetWorld;
using KhaozEngine.Server.Admin.Catalog;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>A diff names the draft it shows, whatever a rival does between its reads.</summary>
public sealed class CatalogDiffRaceTests : IDisposable
{
    readonly CatalogActionHarness _harness = new();

    /// <summary>A rival translation landing during a diff is not in what the diff shows, and the draft it names is not published with it.</summary>
    [Fact]
    public async Task Diff_RacedByARivalTranslation_NamesTheDraftItShows()
    {
        int first = await _harness.PublishThingsAsync("stone_sword");
        await _harness.OkAsync("catalog-edit", """
        { "textEdits": [ { "op": "set", "typeKey": "thing", "key": "stone_sword", "field": "name", "language": "en", "value": "a" } ] }
        """);
        string standing = (await _harness.Store.GetOpenDraftAsync())!.Hash;
        ServerAdmin admin = CatalogActionHarness.NewSurface();
        CatalogAdminActions.Register(admin, new CatalogRivalStore(_harness.Store, CatalogRivalMoment.Draft, CatalogRivalStore.TranslateAsync), _harness.Registry);

        JsonElement diff = CatalogActionHarness.Wire(await CatalogActionHarness.DispatchAsync(admin, "catalog-diff", """{ "to": 0 }"""));

        Assert.Equal(standing, diff.GetProperty("draftHash").GetString());
        Assert.Equal("a", Assert.Single(diff.GetProperty("textChanges").EnumerateArray()).GetProperty("after").GetString());
        JsonElement refused = await _harness.ConflictAsync(
            "catalog-publish", $$"""{ "expectedBaseVersion": {{first}}, "expectedDraftHash": "{{standing}}" }""");
        Assert.Equal(ContentAuthoringException.FrozenDraftChangedReason, refused.GetProperty("reason").GetString());
    }

    /// <summary>
    /// A rival publishes the draft and opens another one that takes the value back. Compared with the version before
    /// both, that draft changes nothing, so a diff that mixes the reads would name it and show an empty change.
    /// </summary>
    [Theory]
    [InlineData(CatalogRivalMoment.ActiveVersion)]
    [InlineData(CatalogRivalMoment.Draft)]
    [InlineData(CatalogRivalMoment.Baseline)]
    public async Task Diff_RacedByAPublishAndANewDraft_DoesNotNameTheNewDraft(CatalogRivalMoment moment)
    {
        int first = await _harness.PublishThingsAsync("stone_sword");
        int sword = await _harness.IdOfAsync("stone_sword");
        Task PriceAsync(int value) => _harness.Store.ApplyEditsAsync(
            [ContentEdit.Update(CatalogActionHarness.Thing, sword, new ContentKey("stone_sword"), CatalogActionHarness.Fields(value))],
            "rival", "oid:rival", "price");
        await PriceAsync(9900);
        var rival = new CatalogRivalStore(_harness.Store, moment, async _ =>
        {
            await _harness.OkAsync("catalog-publish", await _harness.PublishBodyAsync(first));
            await PriceAsync(4200);
        });
        ServerAdmin admin = CatalogActionHarness.NewSurface();
        CatalogAdminActions.Register(admin, rival, _harness.Registry);

        JsonElement diff = CatalogActionHarness.Wire(await CatalogActionHarness.DispatchAsync(admin, "catalog-diff", "{}"));
        await rival.StrikeAsync();

        JsonElement refused = await _harness.ConflictAsync(
            "catalog-publish", $$"""{ "expectedBaseVersion": {{first + 1}}, "expectedDraftHash": "{{diff.GetProperty("draftHash").GetString()}}" }""");
        Assert.Equal(ContentAuthoringException.FrozenDraftChangedReason, refused.GetProperty("reason").GetString());
    }

    /// <inheritdoc />
    public void Dispose() => _harness.Dispose();
}
