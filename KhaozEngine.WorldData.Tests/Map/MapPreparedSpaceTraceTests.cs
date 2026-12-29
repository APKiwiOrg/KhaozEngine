using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPreparedSpaceTraceTests
{
    [Fact]
    public void PreparedCellRanksBoundsSpansAndPortalJointsMatchNative()
    {
        var rows = new List<string> { "case\tanswer" };
        var summary = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var group = new MapGroundGroup();
        var words = new MapGroundWords();
        string? dump = Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP");
        var compared = new List<string>();
        const int count = 64;
        (int Seed, string Fault)[] shapes = [(2, "wide-border"), (6, "twin-rooms"), (6, "alias-twins"), (6, "concave-room"), (1, "ceiling-other-context-limit"),
            (4, "pose-legacy"), (6, "pose-room"), (6, "pose-surfaces"), (7, "pose-mixed"), (6, "pose-record-namespace"), (10, "pose-spans")];
        for (int index = 0; index < count + shapes.Length; index++)
        {
            var (seed, fault) = index < count ? (index, "") : shapes[index - count];
            var fixture = MapPreparedSpaceFixture.Make(seed, fault);
            var records = MapSpaceGeometry.Records(fixture.View).ToArray();
            var demand = new MapMembershipDemandPlan(fixture.View, records);
            var prepared = new MapMembershipPreparedView(fixture.View, demand);
            var exact = new MapMembershipExact();
            Emit(FormattableString.Invariant($"inventory:{prepared.Geometry.PatchCount}:{demand.Cells}:{demand.Associations}:{prepared.PrismVertices}"));
            for (int rank = 0; rank < prepared.Geometry.Cells.Length; rank++)
            {
                var cell = prepared.Geometry.Cells[rank];
                var patch = cell.Demand.Patch;
                var point = cell.Centre;
                var low = MapMembershipPreparedGeometry.Height(cell.SpanLower, point, exact);
                var high = MapMembershipPreparedGeometry.Height(cell.SpanUpper, point, exact);
                Emit(FormattableString.Invariant($"cell:{rank}:{patch.SurfaceId}:{patch.SlotX}:{patch.SlotZ}:{cell.Demand.SlotCell}:{cell.PhysicalFaces}:{Format(point.X)}:{Format(point.Z)}:{Format(low)}:{Format(high)}"));
                foreach (var footprint in prepared.Footprints)
                {
                    Place(footprint.Record.Id, footprint.Lower.Plan(point, exact));
                    Place(footprint.Record.Id, footprint.Upper.Plan(point, exact));
                }

                void Place(string id, MapMembershipBoundPlan bound)
                {
                    var answer = bound.Result;
                    var height = answer.Status == MapMembershipStatus.Resolved ? bound.Height(point, prepared.Geometry, exact) : null;
                    string? opening = answer.Opening is { } source && bound.Cell is { } discovered &&
                        prepared.Geometry.OpeningSets.TryGetValue(source, out var sets) &&
                        sets.TryGetValue(discovered.Demand.SlotCell, out int faces) && faces == bound.Faces ? source.Id : null;
                    Emit(FormattableString.Invariant($"bound:{id}:{(int)answer.Status}:{bound.Cell?.Id ?? -1}:{Bit(bound.ValidatesPatch)}:{opening ?? "-"}:{answer.Compatibility?.Policy ?? "-"}:{Format(height)}"));
                }
            }
            if (fault is "pose-mixed" or "pose-spans")
            {
                foreach (var id in new[] { "ceiling", "floor" })
                {
                    var cell = Enumerable.Range(0, prepared.Geometry.Cells.Length).Select(i => prepared.Geometry.Cells[i])
                        .First(c => c.Surface.Id == id && c.PhysicalFaces == 2);
                    var bound = MapBoundFaceContext.PrepareBounds(fixture.View, [new(cell.Demand, null)], 1, 2, null, out _)!;
                    var local = bound.LocalCompiled(cell.Demand.Patch);
                    var triangles = local.Faces.Select(local.ExactTriangle).ToArray();
                    var shared = new[] { triangles[0].A, triangles[0].B, triangles[0].C }
                        .Intersect(new[] { triangles[1].A, triangles[1].B, triangles[1].C })
                        .Select(p => cell.Transform!.Xz(new(p.X, p.Z))).ToArray();
                    Assert.Equal(2, shared.Length);
                    var middle = new MapExactXz(shared[0].X.Add(shared[1].X).Divide(new(2, 1)),
                        shared[0].Z.Add(shared[1].Z).Divide(new(2, 1)));
                    var outside = middle with { X = middle.X.Add(new(16, 1)) };
                    foreach (var at in new[] { middle, outside })
                        Emit($"span:{id}:{Format(MapEffectiveGeometry.SpanHeight(bound, cell.Demand, at, -7))}");
                }
            }
            foreach (var portal in prepared.Portals)
                foreach (var point in fixture.PortalPoints)
                {
                    string Segment(MapMembershipPreparedPortal.Segment? segment) => segment is null ? "-" :
                        Format(segment.Height(point, exact)) + "," + string.Join(',', segment.Demands.Select(c => c.Id));
                    Emit(FormattableString.Invariant($"portal:{portal.Record.Id}:{Bit(portal.Ignored)}:{Bit(portal.Incident(point, exact))}:{Segment(portal.Bottom(point, exact))}:{Segment(portal.Top(point, exact))}"));
                }
            foreach (var prism in prepared.Pieces)
                foreach (var point in fixture.PortalPoints)
                {
                    bool inside = false;
                    for (int i = 0; i < prism.Rings.Length; i++) inside |= prism.Rings[i].Contains(point, exact);
                    Emit(FormattableString.Invariant($"prism:{prism.Owner}:{prism.Parent}:{Format(prism.Lower)}:{Format(prism.Upper)}:{Bit(inside)}"));
                }

            void Emit(string answer)
            {
                string row = FormattableString.Invariant($"{index}\t{answer}");
                if (index < 3 || index >= count) rows.Add(row);
                if (dump is not null) compared.Add(row);
                words.Clear();
                words.Add(row);
                group.Add(words.Digest());
            }
        }
        summary.Add(group.Row("prepared", count + shapes.Length));
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "prepared.managed.tsv"), compared);
        Fixture("space-prepared-cases.tsv", rows);
        Fixture("space-prepared-groups.tsv", summary);
    }

    private static int Bit(bool value) => value ? 1 : 0;
    private static string Format(MapExactValue? value) => value is { } v
        ? FormattableString.Invariant($"{v.Numerator}/{v.Denominator}") : "-";

    private static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (!string.IsNullOrEmpty(update))
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
