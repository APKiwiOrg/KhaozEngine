using System;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>What became of a run's own draft after its publish failed.</summary>
enum ContentUpgradeOwnDraft
{
    /// <summary>The catalog never confirmed one.</summary>
    Unconfirmed,

    /// <summary>The run discarded it.</summary>
    Discarded,

    /// <summary>It is no longer open.</summary>
    Gone,

    /// <summary>Another publisher holds it, so it is left to that one.</summary>
    HeldByAnother,

    /// <summary>Another writer changed it, so it stays open.</summary>
    Changed,

    /// <summary>The catalog refused every discard, so it stays open.</summary>
    Undiscarded,
}

/// <summary>The draft a run opened or took over, which it knows by who opened it, when, on which version and with which note and edits.</summary>
sealed partial class ContentUpgradeRun
{
    /// <summary>Opens the draft of one definition, or answers null when another draft is open.</summary>
    async Task<ContentDraft?> TryOpenDraftAsync(ContentUpgradeDefinition definition, ContentUpgradePlan plan, string note)
    {
        Operation = "open its draft";
        try
        {
            return await Ledger.OpenUpgradeDraftAsync(
                definition.Stamp,
                plan.ToChanges(),
                Active,
                Options.Actor,
                Options.Operator,
                note,
                CancellationToken).ConfigureAwait(false);
        }
        catch (ContentAuthoringException refused) when (refused.Reason == ContentAuthoringException.DraftOpenReason)
        {
            return null;
        }
    }

    /// <summary>Discards exactly the run's own draft, and again after a deadlock for as long as the patience lasts.</summary>
    async Task<ContentUpgradeOwnDraft> DiscardOwnDraftAsync(
        ContentUpgradeDefinition definition, ContentDraft own, ContentUpgradeStandOff standOff)
    {
        while (true)
        {
            try
            {
                return await DiscardOnceAsync(definition, own).ConfigureAwait(false);
            }
            catch (Exception contended) when (ContentUpgradeFault.IsContention(contended))
            {
                if (!await WaitAsync(standOff).ConfigureAwait(false))
                {
                    return ContentUpgradeOwnDraft.Undiscarded;
                }
            }
        }
    }

    async Task<ContentUpgradeOwnDraft> DiscardOnceAsync(ContentUpgradeDefinition definition, ContentDraft own)
    {
        Operation = "discard its own draft";
        bool? discarded = await Route.TryDiscardAsync(own, Options.Actor, Options.Operator, CancellationToken)
            .ConfigureAwait(false);
        if (discarded is true)
        {
            return ContentUpgradeOwnDraft.Discarded;
        }

        ContentDraft? standing = await Store.GetOpenDraftAsync(CancellationToken).ConfigureAwait(false);
        if (standing is null || !ContentTextCompatibility.SameOpening(own, standing))
        {
            return ContentUpgradeOwnDraft.Gone;
        }

        if (!ContentTextCompatibility.SameWork(own, standing))
        {
            NameChangedDraft(definition, standing);
            return ContentUpgradeOwnDraft.Changed;
        }

        if (discarded is false)
        {
            return ContentUpgradeOwnDraft.HeldByAnother;
        }

        // A store without the text companion cannot compare and delete in one step, so an edit that lands here is lost.
        try
        {
            await Store.DiscardDraftAsync(Options.Actor, Options.Operator, CancellationToken).ConfigureAwait(false);
            return ContentUpgradeOwnDraft.Discarded;
        }
        catch (ContentAuthoringException refused) when (refused.Reason == ContentAuthoringException.PublishInProgressReason)
        {
            return ContentUpgradeOwnDraft.HeldByAnother;
        }
    }

    void NameChangedDraft(ContentUpgradeDefinition definition, ContentDraft draft)
        => Add(
            ContentUpgradeCodes.OperatorDraftOpen,
            FormattableString.Invariant(
                $"another writer changed the draft of upgrade '{definition.Id}' while this run worked on it. It is now {Describe(draft)}. It was left untouched and unpublished. Review it, then publish or discard it and run the remaining upgrade(s).{FreezeRemedy(draft)}"));

    static string Describe(ContentDraft draft)
        => FormattableString.Invariant(
            $"an open draft of {draft.EditCount + draft.TextEditCount} edit(s) on version {draft.BaseVersion}, opened by '{draft.OpenedBy}' with the note '{draft.Note}'");

    /// <summary>What to do first about a frozen draft, which nobody can edit or discard, and nothing for any other.</summary>
    static string FreezeRemedy(ContentDraft draft)
        => draft.IsFrozen
            ? " The draft is frozen for a publish, so nobody can edit or discard it. If no publish is running, publish it again or open it with IContentAuthoringStore.ClearDraftFreezeAsync."
            : string.Empty;
}
