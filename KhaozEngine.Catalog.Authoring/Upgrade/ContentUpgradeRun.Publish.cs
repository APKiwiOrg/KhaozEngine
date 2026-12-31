using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>
/// The publish half of a run: one definition's edits published as one version, and design step 9's failure
/// resolution, which READS the ledger rather than reasoning about where an exception was thrown.
/// <para>
/// <b>Contention with a second runner is waited out rather than reported.</b> Two replicas booting together
/// is an ordinary deployment, and a boot that lost a race is a real outage. The catalog offers no lock that
/// spans a whole publish (publishers of one version share the freeze marker), so the runner stands off
/// while another publish holds the one draft and replans when it is free. The ledger's primary key is what
/// makes standing off safe: an upgrade that DID land cannot be published a second time.
/// </para>
/// </summary>
sealed partial class ContentUpgradeRun
{
    /// <summary>
    /// The publish of one definition's edits, stamped with its id so the ledger row lands inside the commit.
    /// It answers whether the definition is SETTLED, and a false answer asks for another attempt.
    /// </summary>
    async Task<bool> PublishAsync(
        ContentUpgradeDefinition definition,
        ContentUpgradePlan plan,
        ContentUpgradeStandOff standOff)
    {
        string note = ContentUpgradeRunner.NoteFor(definition.Id);
        Operation = "read the baseline version row";
        ContentVersionRecord? baseline = await Store
            .GetVersionAsync(Active, CancellationToken)
            .ConfigureAwait(false);

        // The minimums RISE to this build's ordinals and never fall below the baseline's, so an older build
        // running an upgrade cannot lower the bar a client is admitted over.
        int minimumServerBuild = Math.Max(baseline?.MinimumServerBuild ?? 0, Options.ServerBuild);
        int minimumClientBuild = Math.Max(baseline?.MinimumClientBuild ?? 0, Options.ClientBuild);

        ContentDraft? own = null;
        try
        {
            own = await TryOpenDraftAsync(definition, plan, note).ConfigureAwait(false);
            if (own is null)
            {
                Operation = "read the open draft";
                ContentDraft? standing = await Store.GetOpenDraftAsync(CancellationToken).ConfigureAwait(false);
                if (await SettleStandingDraftAsync(definition, plan, note, standOff, standing).ConfigureAwait(false) is bool settled)
                {
                    return settled;
                }

                own = standing!;
            }

            // The store's freeze compares this draft in the step that reads what it publishes, so nothing is compared here first.
            Operation = "publish its edits as a new version";
            ContentPublishResult published = await Store.PublishAsync(
                new ContentPublishRequest(
                    Options.Actor,
                    Options.Operator,
                    note,
                    Active,
                    minimumServerBuild,
                    minimumClientBuild)
                {
                    Upgrade = definition.Stamp,
                    ExpectedDraftHash = own.Hash,
                },
                CancellationToken).ConfigureAwait(false);
            RecordPublished(published.VersionNumber);
            _steps.Add(
                ContentUpgradeStepResult.Applied(definition, published.VersionNumber, ContentUpgradeTextLines.For(plan)));
            return true;
        }
        catch (Exception failure) when (ContentUpgradeFault.IsHandled(failure))
        {
            return await ResolveFailureAsync(definition, plan, own, failure, standOff).ConfigureAwait(false);
        }
    }

    /// <summary>Discards the run's own draft, then lets the ledger say whether the upgrade landed, because an exception cannot.</summary>
    async Task<bool> ResolveFailureAsync(
        ContentUpgradeDefinition definition,
        ContentUpgradePlan plan,
        ContentDraft? own,
        Exception failure,
        ContentUpgradeStandOff standOff)
    {
        ContentUpgradeOwnDraft fate = own is null
            ? ContentUpgradeOwnDraft.Unconfirmed
            : await DiscardOwnDraftAsync(definition, own, standOff).ConfigureAwait(false);

        Operation = "read the upgrade ledger";
        ContentUpgradeRecord? landed = await FindRecordAsync(definition.Id).ConfigureAwait(false);
        if (landed is not null)
        {
            return await AdoptRecordedAsync(definition, plan, landed).ConfigureAwait(false);
        }

        // Another publisher on this run's draft is contention whatever the exception said.
        bool contended = fate == ContentUpgradeOwnDraft.HeldByAnother || ContentUpgradeFault.IsContention(failure);
        if (!contended)
        {
            return Fail(definition, failure.Message, fate);
        }

        return fate == ContentUpgradeOwnDraft.Changed
            ? StopForNamedDraft(definition)
            : await StandOffAsync(definition, standOff, () => Fail(definition, failure.Message, fate)).ConfigureAwait(false);
    }

    /// <summary>Waits for another run and asks for a new attempt, or gives up when nothing in the catalog moved for the whole patience.</summary>
    async Task<bool> StandOffAsync(ContentUpgradeDefinition definition, ContentUpgradeStandOff standOff, Func<bool> giveUp)
        => await WaitAsync(standOff).ConfigureAwait(false)
            ? await RetryOrStopAsync(definition).ConfigureAwait(false)
            : giveUp();

    /// <summary>One wait, or false when the patience is spent.</summary>
    async Task<bool> WaitAsync(ContentUpgradeStandOff standOff)
    {
        if (!standOff.Observe(await ProgressAsync().ConfigureAwait(false)))
        {
            return false;
        }

        await Task.Delay(TimeSpan.FromMilliseconds(standOff.Delay), Options.Time, CancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The catalog's three moving parts as ONE comparable value: the ledger, the active version and the open
    /// draft. It is a string rather than a record because the only question asked of it is whether it is the
    /// same as last time, and a string makes that one ordinal comparison over everything at once.
    /// </summary>
    async Task<string> ProgressAsync()
    {
        Operation = "read what the catalog is doing";
        IReadOnlyList<ContentUpgradeRecord> records = await Ledger
            .ListUpgradesAsync(CancellationToken)
            .ConfigureAwait(false);
        int active = await Store.GetActiveVersionAsync(CancellationToken).ConfigureAwait(false);
        ContentDraft? draft = await Store.GetOpenDraftAsync(CancellationToken).ConfigureAwait(false);

        var progress = new StringBuilder();
        progress.Append(CultureInfo.InvariantCulture, $"v{active}");
        for (int i = 0; i < records.Count; i++)
        {
            ContentUpgradeRecord record = records[i];
            progress.Append(CultureInfo.InvariantCulture, $"|{record.Id}@{record.VersionNumber}");
            progress.Append(ContentUpgradeDispositions.Token(record.Disposition));
        }

        progress.Append(draft is null
            ? "|no-draft"
            : FormattableString.Invariant(
                $"|{draft.OpenedBy}@{draft.OpenedAtUtc.UtcTicks}:{draft.EditCount}:{draft.TextEditCount}:{draft.LanguageIntroductionCount}:{draft.FrozenForBaseVersion}:{draft.Note}"));
        return progress.ToString();
    }

    /// <summary>The refusal step and its diagnostic for a publish the ledger says did not land.</summary>
    bool Fail(ContentUpgradeDefinition definition, string what, ContentUpgradeOwnDraft fate)
    {
        string draft = fate switch
        {
            ContentUpgradeOwnDraft.Discarded => "This run's draft was discarded.",
            ContentUpgradeOwnDraft.Gone => "This run has no draft open.",
            ContentUpgradeOwnDraft.HeldByAnother => "A publish holds this run's draft frozen. If none is running any more, the next run takes the draft over.",
            ContentUpgradeOwnDraft.Changed => "Another writer changed this run's draft, so it stays open.",
            ContentUpgradeOwnDraft.Undiscarded => "This run's draft is still open, because the catalog refused every discard. The next run finishes it.",
            _ => "The catalog confirmed no draft for this run. If one is open, the next run finishes it.",
        };
        _steps.Add(ContentUpgradeStepResult.Refused(definition, what));
        Add(
            ContentUpgradeCodes.PublishFailed,
            FormattableString.Invariant(
                $"upgrade '{definition.Id}' failed to publish onto catalog version {Active} and the ledger shows it did not land: {what} The prior version remains in force. {draft}"));
        _stopped = ContentUpgradeOutcome.Failed;
        return true;
    }

    /// <summary>One ledger row by id, or null when the ledger does not hold the upgrade.</summary>
    async Task<ContentUpgradeRecord?> FindRecordAsync(string id)
    {
        IReadOnlyList<ContentUpgradeRecord> records = await Ledger
            .ListUpgradesAsync(CancellationToken)
            .ConfigureAwait(false);
        for (int i = 0; i < records.Count; i++)
        {
            if (string.Equals(records[i].Id, id, StringComparison.Ordinal))
            {
                return records[i];
            }
        }

        return null;
    }
}
