using System;
using System.Globalization;
using System.Linq;
using KhaozEngine.Catalog.Authoring;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Which ledger rows account for a version since the one an upgrade run was given.</summary>
public sealed class ContentUpgradeVersionTrailTests
{
    /// <param name="ledger">Rows as id, disposition and version, separated by spaces.</param>
    /// <param name="active">The active version, with version 1 expected.</param>
    /// <param name="unexplained">The first version no shipped upgrade published, or null.</param>
    [Theory]
    [InlineData("a:applied:2 b:applied:3", 3, null)]
    [InlineData("a:applied:2 b:applied:4", 4, 3)]
    [InlineData("a:applied:2 newer:applied:3", 3, 3)]
    [InlineData("a:applied:2 b:applied:2", 2, 2)]
    [InlineData("a:applied:2 b:adopted:3", 3, 3)]
    [InlineData("a:baseline:2", 2, 2)]
    [InlineData("a:applied:2 b:adopted:2", 2, null)]
    [InlineData("", 0, 0)]
    public void OnlyOneAppliedRowOfThisBuildExplainsAVersion(string ledger, int active, int? unexplained)
    {
        var shipped = new ContentUpgradeSet(Definition("a", 1), Definition("b", 2));

        Assert.Equal(unexplained, ContentUpgradeVersionTrail.FirstUnexplained(1, active, shipped, Rows(ledger)));
    }

    static ContentUpgradeDefinition Definition(string id, int order)
        => new(id, order, id, _ => ContentUpgradePlan.AlreadySatisfied("present"));

    static ContentUpgradeRecord[] Rows(string ledger)
        => [.. ledger.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(row => row.Split(':')).Select(
            parts => new ContentUpgradeRecord(
                parts[0], 1, ContentUpgradeDispositions.Parse(parts[1]), int.Parse(parts[2], CultureInfo.InvariantCulture),
                UpgradeFixtures.Actor, UpgradeFixtures.Operator, DateTimeOffset.UnixEpoch))];
}
