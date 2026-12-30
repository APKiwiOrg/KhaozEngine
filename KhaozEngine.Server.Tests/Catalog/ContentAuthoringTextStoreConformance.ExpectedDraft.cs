using System;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog;

/// <summary>A publish that names the draft its caller compared.</summary>
public abstract partial class ContentAuthoringTextStoreConformance
{
    /// <summary>Any other draft is refused, and that draft, its marker and the catalog stay as they were.</summary>
    [Fact]
    public virtual async Task APublishRefusesEveryDraftButTheOneItsCallerCompared()
    {
        DateTimeOffset now = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        IContentTextAuthoringStore store = await OpenAsync(() => now = now.AddSeconds(1));
        await ApplyAsync(store, [Add("shield")], Set("shield", NameField, "en", "Shield"));
        await store.PublishAsync(Request(0));

        (string Change, Func<Task> Apply)[] changes =
        [
            ("row", () => ApplyAsync(store, [Add("bow")])),
            ("text", () => ApplyAsync(store, null, Set("shield", NameField, "en", "Buckler"))),
            ("language", () => ApplyAsync(store, null, Set("shield", NameField, "fr", "Bouclier"))),
            ("note", () => store.ApplyEditsAsync([], Actor, Operator, "another note")),
            ("opening", async () =>
            {
                await DiscardOpenDraftAsync(store);
                await ApplySwordAsync(store);
            }),
        ];
        foreach ((string change, Func<Task> apply) in changes)
        {
            ContentDraft compared = await ApplySwordAsync(store);
            await apply();
            await AssertRefusedUntouchedAsync(store, compared, change);

            await store.FreezeChangesAsync(1);
            await AssertRefusedUntouchedAsync(store, compared, change + " under another publisher's marker");

            await store.ClearDraftFreezeAsync();
            await DiscardOpenDraftAsync(store);
        }

        ContentDraft unchanged = await ApplySwordAsync(store);
        await store.FreezeChangesAsync(1);
        Assert.Equal(2, (await store.PublishAsync(Request(1) with { ExpectedDraft = unchanged })).VersionNumber);
    }

    static Task<ContentDraft> ApplySwordAsync(IContentTextAuthoringStore store)
        => ApplyAsync(store, [Add("sword")], Set("sword", NameField, "en", "Sword"));

    static async Task DiscardOpenDraftAsync(IContentTextAuthoringStore store)
        => Assert.True(await store.TryDiscardChangesAsync((await store.GetOpenDraftAsync())!, Actor, Operator));

    static async Task AssertRefusedUntouchedAsync(IContentTextAuthoringStore store, ContentDraft compared, string change)
    {
        ContentDraft standing = (await store.GetOpenDraftAsync())!;
        int audits = (await AuditAsync(store)).Count;

        var refused = await Record.ExceptionAsync(
            () => store.PublishAsync(Request(1) with { ExpectedDraft = compared })) as ContentAuthoringException;

        Assert.True(refused?.Refusal == ContentAuthoringRefusal.FrozenDraftChanged, change);
        Assert.Equal(ContentAuthoringException.FrozenDraftChangedReason, refused!.Reason);
        Assert.Equal(1, refused.ExpectedBaseVersion);
        Assert.True(ContentTextCompatibility.SameDraft(standing, (await store.GetOpenDraftAsync())!), change);
        Assert.Equal(audits, (await AuditAsync(store)).Count);
        Assert.Equal(1, await store.GetActiveVersionAsync());
    }
}
