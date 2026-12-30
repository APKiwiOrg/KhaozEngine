using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Spaces;

public sealed class MapPrismPeerWorkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameOwnerPairsReachTheFixedInclusiveCeiling(bool above)
    {
        int[] groupSizes = above ? [724, 29, 5, 2, 2, 2] : [724, 29, 5, 2, 2];
        var pieces = groupSizes.SelectMany((count, index) => Enumerable.Repeat(Piece("exterior", index * 2), count)).ToArray();
        var view = MapScopedSurfaces.CompleteView(new());
        var checks = new MapPrismPeerWork();
        var geometry = new MapWaterWorkBudget(0);
        var findings = new List<MapDocumentFinding>();

        void Validate() => MapPrismCoveragePeers.Validate(view, pieces, Bounds(pieces), geometry, new(), findings.Add, checks);

        if (above)
        {
            var refusal = Assert.Throws<MapDocumentException>(Validate);
            Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, refusal.Reason);
            Assert.Equal("MaxPrismPeerChecks", refusal.Budget);
            Assert.Equal(262_145, refusal.ActualCount);
            Assert.Equal(262_144, refusal.Limit);
        }
        else
            Validate();

        Assert.Equal(262_144, checks.Charged);
        Assert.Empty(findings);
    }

    [Fact]
    public void NativePeerReceiptKeepsTheLimitBeforeTheOwnerSkip()
    {
        var view = MapScopedSurfaces.CompleteView(new());
        MapOccupiedPiece[] pieces = [Piece("same", 0), Piece("same", 0)];
        var rows = new StringBuilder();
        foreach (int seed in new[] { MapPrismPeerWork.Limit - 1, MapPrismPeerWork.Limit })
        {
            var checks = new MapPrismPeerWork();
            for (int i = 0; i < seed; i++)
                checks.Charge();
            var refusal = Record.Exception(() =>
                MapPrismCoveragePeers.Validate(view, pieces, Bounds(pieces), new(0), new(), _ => { }, checks));
            var finding = refusal is null ? null : Assert.IsType<MapDocumentException>(refusal);
            rows.Append(FormattableString.Invariant(
                $"{seed}\t{checks.Charged}\t{finding?.Reason.ToString() ?? "-"}\t{finding?.Budget ?? "-"}\t{finding?.ActualCount ?? 0}\t{finding?.Limit ?? 0}\n"));
        }
        const string file = "prism-peer-work.tsv";
        if (Environment.GetEnvironmentVariable("KE_PRISM_PEER_WORK_UPDATE") is { } output)
            File.WriteAllText(Path.Combine(output, file), rows.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)).ReplaceLineEndings("\n"), rows.ToString());
    }

    [Fact]
    public void FirstUnrelatedPairReportsTheMissingSecondOwnerFirst()
    {
        var view = MapScopedSurfaces.CompleteView(new());
        MapOccupiedPiece[] pieces = [Piece("missing-first", 0), Piece("missing-second", 0)];
        var refusal = Assert.Throws<MapDocumentException>(() =>
            MapPrismCoveragePeers.Validate(view, pieces, Bounds(pieces), new(), new(), _ => { }));

        Assert.Equal(MapDocumentRefusal.ReferenceMissing, refusal.Reason);
        Assert.Equal("missing-second", refusal.SpaceId);
    }

    [Theory]
    [InlineData("exterior", "room-0")]
    [InlineData("room-0", "exterior")]
    public void ParentAndChildAreRelatedInEitherCandidateOrder(string first, string second)
    {
        var view = MapOccupiedPartitionRefusalTests.View(MapOccupiedPartitionRefusalTests.Scene(1));
        using var ancestors = new MapPrismPeerAncestors(view, null);

        Assert.True(ancestors.Related(first, second));
    }

    [Fact]
    public void CachedAncestorMatchDefersAliasesPastItsFirstMatch()
    {
        var set = MapOccupiedPartitionRefusalTests.Scene(0);
        var patch = set.Patches.Values.Single();
        var exterior = patch.Records.OfType<MapSpaceDoc>().Single();
        MapRecordRef Ref(string id) => new(id, patch.Key);
        patch.Records[patch.Records.IndexOf(exterior)] = exterior with { Parent = Ref("older") };
        patch.Records.Add(new MapSpaceDoc("older", MapSpaceKind.Cave, null, Ref("missing-alias"), [], [], [], []));
        patch.Records.Add(new MapSpaceDoc("child", MapSpaceKind.Cave, Ref(exterior.Id), null, [], [], [], []));
        using var ancestors = new MapPrismPeerAncestors(MapScopedSurfaces.CompleteView(set), null);

        Assert.True(ancestors.Related(exterior.Id, "child"));
        long reads = MapSpaceGeometry.ThreadRecordReads;
        Assert.True(ancestors.Related(exterior.Id, "child"));
        Assert.Equal(reads, MapSpaceGeometry.ThreadRecordReads);

        var refusal = Assert.Throws<MapDocumentException>(() => ancestors.Related("unrelated", "child"));
        Assert.Equal(MapDocumentRefusal.PatchUnavailable, refusal.Reason);
        Assert.Equal("missing-alias", refusal.RecordId);
    }

    static MapWaterPolygons.Bounds[] Bounds(MapOccupiedPiece[] pieces) =>
        pieces.Select(piece => MapWaterPolygons.Bounds.Of(piece.Polygon)).ToArray();

    static MapOccupiedPiece Piece(string owner, int offset)
    {
        static MapWideXz P(int x, int z) => new(MapWideRational.From(x), MapWideRational.From(z));
        return new(owner, "", new(owner, "canonical-floor", ""), new(owner, "open-top", ""),
            [P(offset, 0), P(offset + 1, 0), P(offset, 1)], [], null, new(0, 1), null);
    }
}
