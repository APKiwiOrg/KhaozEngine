using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>The drafts a run finds: the one it may finish because it holds exactly a pending upgrade's plan, and everyone else's.</summary>
sealed partial class ContentUpgradeRun
{
    /// <summary>
    /// The definition an open draft was PROVEN to belong to at step 5, which the apply loop publishes before
    /// anything else. It is null on the ordinary run that found no draft.
    /// </summary>
    ContentUpgradeDefinition? _recovered;

    /// <summary>
    /// The pending definitions in the order this run will work them: the definition a recovered draft
    /// belongs to FIRST, then the rest ascending by order.
    /// <para>
    /// A recovered draft is only publishable by the definition that opened it, and the apply loop holds one
    /// draft at a time, so a run that started at a lower-ordered definition instead would find the standing
    /// draft, read it as a rival publisher's, and spend its whole stand-off budget against a catalog that
    /// cannot move until it gives up blaming another runner. The order is informational (the id is the
    /// identity), so moving one definition to the front costs a diagnostic and nothing else.
    /// </para>
    /// </summary>
    /// <param name="pending">The pending definitions, ascending by order.</param>
    internal IReadOnlyList<ContentUpgradeDefinition> RecoveredFirst(
        IReadOnlyList<ContentUpgradeDefinition> pending)
    {
        if (_recovered is not ContentUpgradeDefinition recovered
            || ReferenceEquals(pending[0], recovered))
        {
            return pending;
        }

        var ordered = new List<ContentUpgradeDefinition>(pending.Count) { recovered };
        var below = new List<string>();
        for (int i = 0; i < pending.Count; i++)
        {
            if (ReferenceEquals(pending[i], recovered))
            {
                continue;
            }

            ordered.Add(pending[i]);
            if (pending[i].Order < recovered.Order)
            {
                below.Add(pending[i].Id);
            }
        }

        Note(ContentUpgradeOrderNotes.RecoveredFirst(recovered, below));
        return ordered;
    }

    /// <summary>
    /// Step 5. Answers the outcome the run stops with, or null to carry on. It WRITES NOTHING: a draft this
    /// run can prove is its own is left standing for the apply loop to publish, and anything else is an
    /// operator's to resolve.
    /// </summary>
    /// <param name="pending">The pending definitions, which is the set a note has to name one of.</param>
    internal async Task<ContentUpgradeOutcome?> ResolveOpenDraftAsync(
        IReadOnlyList<ContentUpgradeDefinition> pending)
    {
        ContentDraft? draft = await Store.GetOpenDraftAsync(CancellationToken).ConfigureAwait(false);
        if (draft is null)
        {
            return null;
        }

        ContentUpgradeDefinition? named = NamedPending(draft, pending);
        if (named is null)
        {
            Add(
                ContentUpgradeCodes.OperatorDraftOpen,
                FormattableString.Invariant(
                    $"this catalog has {Describe(draft)}, and this run cannot prove that it belongs to an upgrade run. Publish or discard it, then run the {pending.Count} pending upgrade(s). The draft was left untouched.{FreezeRemedy(draft)}"));
            return ContentUpgradeOutcome.OperatorDraftOpen;
        }

        if (!await HoldsPlanOfAsync(draft, named).ConfigureAwait(false))
        {
            Add(
                ContentUpgradeCodes.OperatorDraftOpen,
                FormattableString.Invariant(
                    $"this catalog has {Describe(draft)}, which no longer holds exactly what this build plans for upgrade '{named.Id}'. Review it, then publish or discard it and run the {pending.Count} pending upgrade(s). The draft was left untouched.{FreezeRemedy(draft)}"));
            return ContentUpgradeOutcome.OperatorDraftOpen;
        }

        // Held so the apply loop publishes THIS definition first. Nothing else can publish the draft that
        // stands, and every other pending definition would read it as a rival publisher's.
        _recovered = named;
        string found = FormattableString.Invariant(
            $"another run opened a {(draft.IsFrozen ? "frozen " : string.Empty)}draft for upgrade '{named.Id}' and may still be running. The draft holds exactly this build's plan, {draft.EditCount + draft.TextEditCount} edit(s) on version {draft.BaseVersion}.");
        Add(
            ContentUpgradeCodes.DraftRecovered,
            Options.Mode == ContentUpgradeMode.Preview
                ? found + " An apply publishes it as it stands. Nothing was written."
                : found + " This run publishes it as it stands.");
        return null;
    }

    /// <summary>
    /// The PENDING definition a draft's actor and note name, or null when the draft names none of them. It
    /// is the cheap half of the proof and never the whole of it.
    /// </summary>
    ContentUpgradeDefinition? NamedPending(
        ContentDraft draft,
        IReadOnlyList<ContentUpgradeDefinition> pending)
    {
        if (!string.Equals(draft.OpenedBy, Options.Actor, StringComparison.Ordinal))
        {
            return null;
        }

        for (int i = 0; i < pending.Count; i++)
        {
            if (string.Equals(
                draft.Note, ContentUpgradeRunner.NoteFor(pending[i].Id), StringComparison.Ordinal))
            {
                return pending[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the draft holds EXACTLY what one definition plans right now. A planner that refuses or that
    /// finds the catalog already satisfied answers no, because neither produces a change set the draft could
    /// be reproducing.
    /// </summary>
    async Task<bool> HoldsPlanOfAsync(ContentDraft draft, ContentUpgradeDefinition definition)
    {
        ContentUpgradePlan? planned = await ReplanAsync(definition).ConfigureAwait(false);
        return planned is not null && ContentUpgradeTextMatch.IsPlan(draft, planned);
    }

    /// <summary>
    /// One definition planned again against the CURRENT active version, for comparison only: no step is
    /// recorded and no refusal stops the run, because this is a question about a draft rather than an
    /// attempt at the upgrade.
    /// </summary>
    async Task<ContentUpgradePlan?> ReplanAsync(ContentUpgradeDefinition definition)
    {
        OperationId = definition.Id;
        Operation = "export the baseline bundle";
        ContentBundle baseline = await Route.ExportBaselineAsync(Active, CancellationToken).ConfigureAwait(false);
        var context = new ContentUpgradeContext(Active, baseline, Registry);

        ContentUpgradePlan? plan;
        try
        {
            plan = definition.Plan(context);
        }
        catch (Exception refused) when (refused is InvalidDataException
            or MalformedDataException
            or ContentAuthoringException
            or ArgumentException)
        {
            return null;
        }

        if (plan is null
            || plan.Kind != ContentUpgradePlanKind.Changes
            || (plan.CarriesText && !Route.CanAuthorText))
        {
            return null;
        }

        return plan.Against(context.BaselineText);
    }

    /// <summary>Whether a draft names the runner's actor and one of this run's upgrades, which is worth a wait and proves nothing.</summary>
    bool IsRunnersDraft(ContentDraft draft) => NamedPending(draft, _pending) is not null;

    /// <summary>Stops the run at a draft it neither publishes nor discards, naming it and why it is in the way.</summary>
    bool StopForDraft(ContentUpgradeDefinition definition, ContentDraft draft, string why)
    {
        Add(
            ContentUpgradeCodes.OperatorDraftOpen,
            FormattableString.Invariant(
                $"upgrade '{definition.Id}' did not run, because {Describe(draft)} {why}. It was left untouched. Publish or discard it, then run the remaining upgrade(s).{FreezeRemedy(draft)}"));
        return StopForNamedDraft(definition);
    }

    bool StopForNamedDraft(ContentUpgradeDefinition definition)
    {
        _steps.Add(ContentUpgradeStepResult.Pending(definition));
        _stopped = ContentUpgradeOutcome.OperatorDraftOpen;
        return true;
    }

    /// <summary>The whole proof for one definition: the actor, the note and the complete change set.</summary>
    bool IsOwn(ContentDraft draft, string note, ContentUpgradePlan planned)
        => string.Equals(draft.OpenedBy, Options.Actor, StringComparison.Ordinal)
            && string.Equals(draft.Note, note, StringComparison.Ordinal)
            && ContentUpgradeTextMatch.IsPlan(draft, planned);
}
