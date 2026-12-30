using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog;

/// <summary>The read right after which a rival acts.</summary>
public enum CatalogRivalMoment
{
    ActiveVersion,
    Draft,
    Baseline,
}

/// <summary>A complete text store that lets a rival act once, right after one of the reads.</summary>
internal sealed class CatalogRivalStore(InMemoryContentAuthoringStore inner, CatalogRivalMoment moment, Func<InMemoryContentAuthoringStore, Task> act)
    : ForwardingContentAuthoringStore(inner), IContentTextAuthoringStore
{
    readonly InMemoryContentAuthoringStore _text = inner;
    bool _struck;

    /// <summary>A rival that translates the sword.</summary>
    public static Task TranslateAsync(InMemoryContentAuthoringStore store)
        => store.ApplyChangesAsync(
            new ContentAuthoringChanges(
                [],
                [ContentTextEdit.Set(new ContentTextTarget(CatalogActionHarness.Thing, new ContentKey("stone_sword"), "name", "fr"), "rival")]),
            "rival", "oid:rival", string.Empty);

    /// <summary>Lets the rival act now when no read did.</summary>
    public async Task StrikeAsync()
    {
        if (!_struck)
        {
            _struck = true;
            await act(_text);
        }
    }

    public override Task<int> GetActiveVersionAsync(CancellationToken cancellationToken = default)
        => AfterAsync(CatalogRivalMoment.ActiveVersion, _text.GetActiveVersionAsync(cancellationToken));

    public override Task<ContentDraft?> GetOpenDraftAsync(CancellationToken cancellationToken = default)
        => AfterAsync(CatalogRivalMoment.Draft, _text.GetOpenDraftAsync(cancellationToken));

    public override Task<ContentPublishBaseline> ReadPublishBaselineAsync(CancellationToken cancellationToken = default)
        => AfterAsync(CatalogRivalMoment.Baseline, _text.ReadPublishBaselineAsync(cancellationToken));

    async Task<T> AfterAsync<T>(CatalogRivalMoment read, Task<T> reading)
    {
        T answer = await reading;
        if (read == moment)
        {
            await StrikeAsync();
        }

        return answer;
    }

    public Task<ContentDraft> ApplyChangesAsync(
        ContentAuthoringChanges changes, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => _text.ApplyChangesAsync(changes, actor, operatorId, note, cancellationToken);

    public Task<ContentTextPublishSnapshot> FreezeChangesAsync(int expectedBaseVersion, CancellationToken cancellationToken = default)
        => _text.FreezeChangesAsync(expectedBaseVersion, cancellationToken);

    public Task<ContentVersionTextSnapshot> ReadTextSnapshotAsync(int versionNumber, CancellationToken cancellationToken = default)
        => _text.ReadTextSnapshotAsync(versionNumber, cancellationToken);

    public Task<ContentVersionRecord> CommitTextPublishAsync(
        ContentTextPublishPlan plan, ContentPublishRequest request, IPackVersionPointerStore? pointers, CancellationToken cancellationToken = default)
        => _text.CommitTextPublishAsync(plan, request, pointers, cancellationToken);

    public Task<bool> TryDiscardChangesAsync(
        ContentDraft expected, string actor, string operatorId, CancellationToken cancellationToken = default)
        => _text.TryDiscardChangesAsync(expected, actor, operatorId, cancellationToken);

    public Task<ContentPublishResult> ImportTextBundleAsync(
        ContentBundle bundle, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => _text.ImportTextBundleAsync(bundle, actor, operatorId, note, cancellationToken);

    public Task<ContentDraft> RollbackTextToAsync(
        int targetVersion, string actor, string operatorId, string note, CancellationToken cancellationToken = default)
        => _text.RollbackTextToAsync(targetVersion, actor, operatorId, note, cancellationToken);
}
