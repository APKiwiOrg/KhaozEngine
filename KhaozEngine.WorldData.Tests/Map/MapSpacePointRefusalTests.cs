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

[CollectionDefinition(nameof(MapSpacePointRefusalTests), DisableParallelization = true)]
public sealed class MapSpacePointRefusalCollection;

/// <summary>Writes which refusal one point gives, with every identifier.</summary>
[Collection(nameof(MapSpacePointRefusalTests))]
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
        foreach (string fault in new[] { "missing-storey", "storey-version", "storey-owner", "null-instance", "wrong-parent", "pose-prism-frozen" })
        {
            var fixture = MapPreparedSpaceFixture.Make(6, fault);
            rows.Add(fault + "\t" + Point(fixture.View, fixture.Centres[0], new()));
        }

        var halls = MapPreparedSpaceFixture.Make(2, "child-halls");
        rows.Add("column-first-span\t" + Point(halls.View, halls.Centres[0], new(), column: true));

        var plain = MapPreparedSpaceFixture.Make(2);
        var wide = MapPreparedSpaceFixture.Make(2, "wide-border");
        var opened = MapPreparedSpaceFixture.Make(1);
        MapBoundFaceDemand floor = Cell(plain.View, "floor", 0), ceiling = Cell(plain.View, "ceiling", 0);
        rows.Add("unbound-patch\t" + Shared(wide, Context(wide), wide.Centres[1]));
        rows.Add("unbound-cell\t" + Shared(plain, Context(plain), plain.Centres[1]));
        rows.Add("unbound-opening\t" + Shared(opened, Prepared(opened.View, null, Cell(opened.View, "floor", 1), Cell(opened.View, "ceiling", 1)), opened.Centres[1]));
        rows.Add("unbound-source\t" + Shared(plain, Prepared(plain.View, null, ceiling), plain.PortalPoints[4]));
        rows.Add("unbound-source-cell\t" + Shared(plain, Prepared(plain.View, null, floor), plain.PortalPoints[4]));
        rows.Add("span-patch\t" + Span(plain, Prepared(plain.View, null, ceiling)));
        rows.Add("span-cell\t" + Span(plain, Prepared(plain.View, null, floor)));
        var posed = MapPreparedSpaceFixture.Make(2, posed: true);
        var validated = new MapBoundPreparation(posed.View, new(), null);
        Assert.True(posed.View.TryAcquiredPatch(floor.Cell.Patch, out var patch, out _));
        Assert.NotNull(validated.ValidatedPatch(posed.View.Surfaces.Single(surface => surface.Id == "floor"), patch!));
        rows.Add("span-posed-patch\t" + Span(posed, Prepared(posed.View, validated, ceiling)));
        rows.Add("span-posed-cell\t" + Span(posed, Prepared(posed.View, null, floor)));

        const string file = "space-point-refusals.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, file), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), rows);
    }

    private static MapBoundFaceDemand Cell(MapScopedSurfaces view, string surface, int column)
    {
        var key = view.Witness.Present.First(read => read.Key.SurfaceId == surface).Key;
        Assert.True(view.TryAcquiredPatch(key, out var patch, out _));
        return new(new(key, patch!.CellMinZ * 64 + patch.CellMinX + column), null);
    }

    private static MapBoundFaceContext Context(MapPreparedSpaceFixture fixture)
    {
        var centre = fixture.Centres[0];
        new MapSpaceMembership(fixture.View).QueryExact(new(centre.X, new(3, 2), centre.Z), [], null, out var context);
        return Assert.IsType<MapBoundFaceContext>(context);
    }

    private static MapBoundFaceContext Prepared(MapScopedSurfaces view, MapBoundPreparation? validated, params MapBoundFaceDemand[] demands) =>
        Assert.IsType<MapBoundFaceContext>(MapBoundFaceContext.PrepareBounds(view, demands, 64, 4096, null, out _, validated));

    private static string Shared(MapPreparedSpaceFixture fixture, MapBoundFaceContext context, MapExactXz at) =>
        Unprepared(Assert.Throws<MapBoundContextException>(() =>
            new MapSpaceMembership(fixture.View).QueryExact(new(at.X, new(3, 2), at.Z), context)));

    private static string Span(MapPreparedSpaceFixture fixture, MapBoundFaceContext context)
    {
        try
        {
            Assert.Null(MapEffectiveGeometry.SpanHeight(context, Cell(fixture.View, "floor", 1).Cell, fixture.Centres[1], 3));
            return "-";
        }
        catch (MapBoundContextException error) { return Unprepared(error); }
    }

    private static string Unprepared(MapBoundContextException error)
    {
        Assert.Null(error.Face);
        return "unprepared|" + MapSpaceRefusalFieldTests.Row(new MapDocumentFinding(error.Reason, "")
        { Patch = error.Patch, RecordId = error.RecordId, SlotCell = error.SlotCell, Operation = error.Operation });
    }

    private static string Point(MapScopedSurfaces view, MapExactXz point, MapRefinementLimits limits, bool column = false)
    {
        MapDocumentException? thrown = null;
        int thread = Environment.CurrentManagedThreadId;
        EventHandler<FirstChanceExceptionEventArgs> watch = (_, e) =>
        {
            if (Environment.CurrentManagedThreadId == thread && e.Exception is MapDocumentException error) thrown = error;
        };
        MapMembershipResult result;
        var world = new MapExactPoint(point.X, new(3, 2), point.Z);
        var membership = new MapSpaceMembership(view);
        AppDomain.CurrentDomain.FirstChanceException += watch;
        try { result = column ? membership.Column(MapEffectiveGeometry.Presentation(view, world), out _) : membership.QueryExact(world); }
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
