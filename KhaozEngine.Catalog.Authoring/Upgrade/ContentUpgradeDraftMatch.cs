using System;
using System.Collections.Generic;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>
/// The proof that an open draft is EXACTLY one definition's change set, which is what an upgrade run needs before
/// it publishes a draft another run opened. It is public because a console or a guard asks the same question.
/// <para>
/// <b>An actor and a note are not proof.</b> Both stores KEEP the standing note when a writer passes an
/// empty one, and no store rewrites the identity that opened a draft, so an operator who adds edits to an
/// interrupted run's draft without a note leaves it carrying the runner's actor and the runner's note. A
/// run that trusted those two would publish work nobody reviewed.
/// </para>
/// <para>
/// <b>The row-list overload is ROW-ONLY, so a draft holding text or a language introduction never passes it.</b>
/// A row comparison cannot establish who owns a translation, and passing it would let a run publish another
/// writer's text. A draft whose text state is null came from a row-only route, and the store's own legacy gates
/// refuse to publish text it actually holds.
/// </para>
/// <para>
/// <b>The complete overload</b> takes a plan's text intents too. It passes only a complete draft, and it
/// compares its text intents and language introductions as well as its rows, so a plan that authors text
/// is proved over everything it would publish.
/// </para>
/// <para>
/// <b>The comparison is order independent.</b> A draft is rebuilt from a stored edit table, and while both
/// providers do hand the rows back in the order they were written, the proof does not depend on that: two
/// edits of different targets in either order are the same change set.
/// </para>
/// </summary>
public static class ContentUpgradeDraftMatch
{
    /// <summary>
    /// Whether the draft's expanded edits ARE the planned edits: the same count, one edit per planned target
    /// under the same type, operation, definition id and key, and the same payload on each.
    /// </summary>
    /// <param name="draft">The open draft as the store handed it back.</param>
    /// <param name="planned">The edits a fresh plan of the same definition produced against the current baseline.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static bool IsPlan(ContentDraft draft, IReadOnlyList<ContentEdit> planned)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(planned);

        return planned.Count > 0 && !ContentTextCompatibility.HoldsText(draft) && RowsArePlan(draft.Changes.Edits, planned);
    }

    /// <summary>
    /// The COMPLETE exact match: the draft is a complete, backend-read draft whose rows are exactly the planned
    /// rows, whose text intents are exactly the planned text intents, and whose language introductions are
    /// exactly the languages the planned Sets introduce against the baseline's declarations. A text-only plan
    /// is real work, so an empty row list is allowed here when text is planned.
    /// <para>
    /// A draft built by a row-only route never matches, because it says nothing about the text it may hold.
    /// An introduction the plan did not cause, such as a rival's Set later replaced by a Remove, is a change
    /// set nobody planned, so the draft is not the plan.
    /// </para>
    /// </summary>
    /// <param name="draft">The open draft as the store handed it back.</param>
    /// <param name="planned">The row edits and text intents a fresh plan produced against the current baseline.</param>
    /// <param name="baselineText">The text the baseline bundle carried, whose declared languages a Set does not introduce.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static bool IsPlan(ContentDraft draft, ContentAuthoringChanges planned, ContentBundleTextState baselineText)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(baselineText);
        return ContentUpgradeTextMatch.IsPlan(draft, planned.RowEdits, planned.TextEdits, baselineText);
    }

    /// <summary>
    /// Whether one row edit list is EXACTLY another, order independent, one held edit per planned target with
    /// the same payload. Text is not looked at, which is the caller's half of the proof.
    /// </summary>
    internal static bool RowsArePlan(IReadOnlyList<ContentEdit> held, IReadOnlyList<ContentEdit> planned)
    {
        if (held.Count != planned.Count)
        {
            return false;
        }

        var byTarget = new Dictionary<ContentUpgradeEditIdentity, ContentEdit>(held.Count);
        for (int i = 0; i < held.Count; i++)
        {
            if (!byTarget.TryAdd(IdentityOf(held[i]), held[i]))
            {
                // One target twice is a change set no draft can hold, so a store that produced one is not
                // reproducing a plan whatever the payloads say.
                return false;
            }
        }

        for (int i = 0; i < planned.Count; i++)
        {
            ContentEdit wanted = planned[i];
            if (!byTarget.TryGetValue(IdentityOf(wanted), out ContentEdit? standing)
                || !SamePayload(standing, wanted))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The four halves that name the ROW an edit acts on, which is what the two lists are matched up by.
    /// The operation is part of the identity rather than of the payload, because an update and a retire of
    /// one row are two different edits rather than one changed edit.
    /// </summary>
    readonly record struct ContentUpgradeEditIdentity(
        ushort Type,
        ContentEditOperation Operation,
        int DefinitionId,
        ContentKey Key);

    static ContentUpgradeEditIdentity IdentityOf(ContentEdit edit)
        => new(edit.Type.Value, edit.Operation, edit.DefinitionId, edit.Key);

    /// <summary>
    /// Everything an edit carries beyond its target: the changed fields, the retire policy and its
    /// replacement, the fork's key and flag field, the family, and whether an imported row is already
    /// retired. All of it, because an edit that differs in any of them publishes different content.
    /// </summary>
    static bool SamePayload(ContentEdit left, ContentEdit right)
        => left.RetirePolicy == right.RetirePolicy
            && left.ReplacementId == right.ReplacementId
            && left.ForkKey.Equals(right.ForkKey)
            && string.Equals(left.ForkFlagField, right.ForkFlagField, StringComparison.Ordinal)
            && left.FamilyId == right.FamilyId
            && left.ImportedAsRetired == right.ImportedAsRetired
            && SameFields(left.Fields, right.Fields);

    /// <summary>
    /// The changed fields, matched BY NAME rather than by position. A field set is a map in every sense that
    /// matters here: two edits that set the same fields to the same values are the same edit whichever order
    /// a provider stored them in.
    /// <para>
    /// One name TWICE is a set no row can hold, on either side. The check is symmetric because the counts
    /// alone would otherwise let two distinct fields match one field named twice, which is two edits away
    /// from the same row.
    /// </para>
    /// </summary>
    static bool SameFields(IReadOnlyList<ContentFieldEdit> left, IReadOnlyList<ContentFieldEdit> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var byName = new Dictionary<string, ContentFieldValue>(left.Count, StringComparer.Ordinal);
        for (int i = 0; i < left.Count; i++)
        {
            if (!byName.TryAdd(left[i].Name, left[i].Value))
            {
                return false;
            }
        }

        var seen = new HashSet<string>(right.Count, StringComparer.Ordinal);
        for (int i = 0; i < right.Count; i++)
        {
            if (!seen.Add(right[i].Name)
                || !byName.TryGetValue(right[i].Name, out ContentFieldValue held)
                || !held.Equals(right[i].Value))
            {
                return false;
            }
        }

        return true;
    }
}
