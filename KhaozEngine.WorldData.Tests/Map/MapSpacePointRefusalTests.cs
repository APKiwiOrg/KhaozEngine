using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes which refusal one point gives, with every identifier.</summary>
public sealed class MapSpacePointRefusalTests
{
    [Fact]
    public void PointRefusalsNameTheSameRuleAndFieldsAsNative()
    {
        var rows = new List<string> { "case\trefusal" };
        // The end of the portal lies outside the footprint, so only the two source chains ask for a patch.
        foreach (var (name, fault, patches) in new[]
                 {
                     ("source-bad-top", "top-short", 0), ("source-good-top", "", 0),
                     ("source-second", "top-sourced", 1), ("source-first-of-two", "top-sourced", 0),
                 })
        {
            var limits = new MapRefinementLimits(MaxContextPatches: patches);
            var fixture = MapPreparedSpaceFixture.Make(2, fault, new() { Refinement = limits });
            rows.Add(name + "\t" + Point(fixture.View, fixture.PortalPoints[4], limits));
        }

        const string file = "space-point-refusals.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, file), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), rows);
    }

    private static string Point(MapScopedSurfaces view, MapExactXz point, MapRefinementLimits limits)
    {
        MapDocumentException? thrown = null;
        int thread = Environment.CurrentManagedThreadId;
        EventHandler<FirstChanceExceptionEventArgs> watch = (_, e) =>
        {
            if (Environment.CurrentManagedThreadId == thread && e.Exception is MapDocumentException error) thrown = error;
        };
        AppDomain.CurrentDomain.FirstChanceException += watch;
        MapMembershipResult result;
        try { result = new MapSpaceMembership(view).QueryExact(new(point.X, new(3, 2), point.Z)); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= watch; }
        string status = FormattableString.Invariant($"{(int)result.Status}|");
        if (thrown is not null) return status + MapSpaceRefusalFieldTests.Row(thrown);
        Assert.Equal(MapMembershipStatus.CapacityExceeded, result.Status);
        // The answer keeps only the text of a full context, so its finding comes from the same source reads.
        var bounds = new MapSpacePointBounds(view, limits, null);
        foreach (string id in new[] { "bottom", "top" })
            _ = bounds.SourceCells(MapSpaceGeometry.Records(view).OfType<MapBoundaryChain>().Single(chain => chain.Id == id)).ToArray();
        return status + MapSpaceRefusalFieldTests.Row(Assert.IsType<MapDocumentFinding>(bounds.Preparation.ContextFinding));
    }
}
