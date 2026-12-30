using System;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>The refusals around a frozen draft, in one place so every store answers the same way.</summary>
internal static class ContentDraftFreezeRefusals
{
    /// <summary>Refuses a write to a draft a publish holds, naming the two ways out.</summary>
    internal static ContentAuthoringException Held(string member, long frozenForBaseVersion)
        => new(
            ContentAuthoringRefusal.PublishInProgress,
            FormattableString.Invariant(
                $"{member} is refused: a publish standing on version {frozenForBaseVersion} holds this draft frozen. The change set that publish read at step 1 is the one it will delete, so an edit arriving now would either be published without review or be deleted unpublished. If that publisher has died, publishing the draft again takes it over, and IContentAuthoringStore.ClearDraftFreezeAsync opens it for edits once no publisher is live."),
            default,
            0,
            ContentAuthoringException.PublishInProgressReason)
        { MemberName = member, FrozenForBaseVersion = frozenForBaseVersion };

    /// <summary>Refuses a freeze for a version the store has left, before it can replace a later publisher's marker.</summary>
    internal static void RequireActiveBase(int baseVersion, int activeVersion)
    {
        if (baseVersion != activeVersion)
        {
            throw new ContentAuthoringException(
                ContentAuthoringRefusal.BaseVersionMoved,
                FormattableString.Invariant(
                    $"The draft cannot be frozen for version {baseVersion} because the store stands at {activeVersion}. Another publish landed in between, and a marker standing there now belongs to a later one."),
                default,
                0,
                ContentAuthoringException.BaseVersionMovedReason)
            { ExpectedBaseVersion = baseVersion, ActualBaseVersion = activeVersion };
        }
    }

    /// <summary>Refuses a row-only commit unless the draft still stands exactly as its publish froze it.</summary>
    internal static void RequireFrozenPlan(ContentPublishPlan plan, ContentDraft? draft)
    {
        if (draft is not null
            && draft.FrozenForBaseVersion == plan.BaseVersion
            && ContentTextCompatibility.SameEdits(plan.FrozenEdits, draft.Changes.Edits))
        {
            return;
        }

        throw new ContentAuthoringException(
            draft is null ? ContentAuthoringRefusal.FrozenDraftLost : ContentAuthoringRefusal.FrozenDraftChanged,
            "The commit is refused because the open draft is not the one this publish froze. Nothing was written. Read the draft again, then publish it if it is the one you mean.",
            default,
            0,
            ContentAuthoringException.FrozenDraftChangedReason)
        { ExpectedBaseVersion = plan.BaseVersion };
    }

    /// <summary>Whether the open draft is the one a caller compared, whoever holds its marker. A caller that compared none expects any.</summary>
    internal static bool IsExpected(ContentDraft? expected, ContentDraft open)
        => expected is null
            || (ContentTextCompatibility.SameOpening(expected, open) && ContentTextCompatibility.SameWork(expected, open));

    /// <summary>Refuses a publish of any draft but the one its caller compared.</summary>
    internal static void RequireExpected(ContentDraft? expected, ContentDraft open, int baseVersion)
    {
        if (!IsExpected(expected, open))
        {
            throw NotExpected(baseVersion);
        }
    }

    /// <summary>The refusal of a draft that is not the one the publish's caller compared.</summary>
    internal static ContentAuthoringException NotExpected(int baseVersion)
        => new(
            ContentAuthoringRefusal.FrozenDraftChanged,
            "The publish is refused because the open draft is not the one its caller compared. Another writer changed or replaced it in between. No version was written.",
            default,
            0,
            ContentAuthoringException.FrozenDraftChangedReason)
        { ExpectedBaseVersion = baseVersion };
}
