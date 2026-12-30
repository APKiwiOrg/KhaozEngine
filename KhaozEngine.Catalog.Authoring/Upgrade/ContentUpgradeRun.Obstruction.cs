using System;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>What a run does when another draft or another runner's result stands where it wanted to publish.</summary>
sealed partial class ContentUpgradeRun
{
    /// <summary>Decides about the draft that was read in this run's way, and answers null when the run takes it over.</summary>
    async Task<bool?> SettleStandingDraftAsync(
        ContentUpgradeDefinition definition,
        ContentUpgradePlan plan,
        string note,
        ContentUpgradeStandOff standOff,
        ContentDraft? standing)
    {
        int planned = Active;
        if (await RetryOrStopAsync(definition).ConfigureAwait(false))
        {
            return true;
        }

        // The ledger is read after the draft, so a draft opened once this upgrade had landed never stops the run over it.
        Operation = "read the upgrade ledger";
        ContentUpgradeRecord? landed = await FindRecordAsync(definition.Id).ConfigureAwait(false);
        if (landed is not null)
        {
            return await AdoptRecordedAsync(definition, plan, landed).ConfigureAwait(false);
        }

        if (standing is null || Active != planned)
        {
            return await StandOffAsync(
                definition,
                standOff,
                () => Fail(definition, "other runs kept taking the open draft first.", ContentUpgradeOwnDraft.Gone)).ConfigureAwait(false);
        }

        if (standing.BaseVersion == Active && IsOwn(standing, note, plan))
        {
            return null;
        }

        return IsRunnersDraft(standing)
            ? await StandOffAsync(
                definition,
                standOff,
                () => StopForDraft(definition, standing, "is still there after this run's whole wait, and nothing in the catalog moved")).ConfigureAwait(false)
            : StopForDraft(definition, standing, "appeared in the meantime, and this run cannot prove that it belongs to an upgrade run");
    }

    /// <summary>Settles an upgrade the ledger already holds, before a planner is asked about its own result.</summary>
    async Task<bool> AdoptLandedAsync(ContentUpgradeDefinition definition)
    {
        OperationId = definition.Id;
        Operation = "read the upgrade ledger";
        return await FindRecordAsync(definition.Id).ConfigureAwait(false) is ContentUpgradeRecord landed
            && await AdoptRecordedAsync(definition, null, landed).ConfigureAwait(false);
    }

    /// <summary>
    /// The ledger row wins over whatever this run was about to do. It never says WHO wrote the row, because
    /// nothing here can tell: this run's own commit landing before an interruption looks exactly like a
    /// rival's, and two runners of one deploy write the same actor.
    /// </summary>
    async Task<bool> AdoptRecordedAsync(
        ContentUpgradeDefinition definition,
        ContentUpgradePlan? plan,
        ContentUpgradeRecord landed)
    {
        // The step says what the LEDGER says. A rival that found the catalog already satisfied wrote an
        // adopted row and published no version at all, so reporting it as published as version N would name
        // a version that says nothing about this upgrade.
        string token = ContentUpgradeDispositions.Token(landed.Disposition);
        _steps.Add(landed.Disposition == ContentUpgradeDisposition.Applied
            ? ContentUpgradeStepResult.Applied(definition, landed.VersionNumber, plan is null ? [] : ContentUpgradeTextLines.For(plan))
            : ContentUpgradeStepResult.Adopted(
                definition,
                FormattableString.Invariant(
                    $"the ledger already records it as {token} at version {landed.VersionNumber}.")));
        Add(
            ContentUpgradeCodes.AppliedConcurrently,
            landed.Disposition == ContentUpgradeDisposition.Applied
                ? FormattableString.Invariant(
                    $"upgrade '{definition.Id}' was already published as version {landed.VersionNumber}, by this run before an interruption or by another runner, so this run adopted that result and continued.")
                : FormattableString.Invariant(
                    $"upgrade '{definition.Id}' is already held in the ledger as {token} at version {landed.VersionNumber}, recorded rather than published, by this run before an interruption or by another runner, so this run adopted that result and continued."));
        await RereadActiveAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Another attempt against the re-read baseline, or the stop a version nobody previewed forces. It
    /// answers whether the definition is SETTLED, so false is the ask for another attempt.
    /// </summary>
    /// <param name="definition">The definition being applied.</param>
    async Task<bool> RetryOrStopAsync(ContentUpgradeDefinition definition)
    {
        if (await RereadActiveAsync().ConfigureAwait(false))
        {
            return false;
        }

        // The version moved to one nobody previewed. The definition is left where it stands and the report
        // says so, because publishing onto it is the refusal the expected version exists for.
        _steps.Add(ContentUpgradeStepResult.Pending(definition));
        return true;
    }
}
