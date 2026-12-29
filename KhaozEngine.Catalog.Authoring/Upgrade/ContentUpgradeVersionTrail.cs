using System;
using System.Collections.Generic;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>Whether shipped upgrades alone account for every version since the one a run was given.</summary>
static class ContentUpgradeVersionTrail
{
    /// <summary>
    /// The first version after the expected one that no shipped upgrade published, or null when there is none.
    /// The ledger knows an upgrade only by its id, so this relies on a shipped definition never changing its content.
    /// </summary>
    internal static int? FirstUnexplained(
        int expected, int active, ContentUpgradeSet shipped, IReadOnlyList<ContentUpgradeRecord> ledger)
    {
        for (int version = expected + 1; version <= active; version++)
        {
            if (Publisher(version, shipped, ledger) is null)
            {
                return version;
            }
        }

        return active < expected ? active : null;
    }

    /// <summary>One line for each upgrade that published a version since the expected one.</summary>
    internal static IEnumerable<ContentUpgradeDiagnostic> Notes(
        int expected, int active, ContentUpgradeSet shipped, IReadOnlyList<ContentUpgradeRecord> ledger)
    {
        for (int version = expected + 1; version <= active; version++)
        {
            yield return new ContentUpgradeDiagnostic(
                ContentUpgradeCodes.AppliedConcurrently,
                FormattableString.Invariant(
                    $"upgrade '{Publisher(version, shipped, ledger)!.Id}' was already published as version {version} since the expected version {expected}, by another runner or an earlier run, so this run adopted that result and continued."));
        }
    }

    /// <summary>What a refused expected version says about the version nobody shipped.</summary>
    internal static string Refusal(int expected, int active, int unexplained)
        => active < expected
            ? FormattableString.Invariant(
                $"expected catalog version {expected}, but the older version {active} is active")
            : FormattableString.Invariant(
                $"expected catalog version {expected}, but version {active} is active and the ledger names no upgrade of this build that published version {unexplained}");

    static ContentUpgradeRecord? Publisher(
        int version, ContentUpgradeSet shipped, IReadOnlyList<ContentUpgradeRecord> ledger)
    {
        ContentUpgradeRecord? publisher = null;
        for (int i = 0; i < ledger.Count; i++)
        {
            if (ledger[i].VersionNumber != version || ledger[i].Disposition != ContentUpgradeDisposition.Applied)
            {
                continue;
            }

            if (publisher is not null || !shipped.Contains(ledger[i].Id))
            {
                return null;
            }

            publisher = ledger[i];
        }

        return publisher;
    }
}
