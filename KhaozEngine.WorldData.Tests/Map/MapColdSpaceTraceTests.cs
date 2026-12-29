using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapColdSpaceTraceTests
{
    [Fact]
    public void ColdMembershipColumnsAndSupportMatchNative()
    {
        const int seeds = 32;
        (int Seed, string Fault)[] extra =
        [
            (2, "alias-chain"), (6, "equal-floor"), (1, "floor-hole"), (2, "competing"), (1, "short-band"),
            (7, "portal-over-face-miss"), (2, "seam-tie"), (2, "independent-tie"), (2, ""), (2, ""), (2, ""), (4, ""),
            (4, ""), (4, ""), (6, "concave-room"), (6, "room-hole"), (6, "nested-room"), (6, "nested-room"),
            (6, "self-cross-room"), (2, "parent-cycle"), (2, "broken-parent"),
            (2, "child-cave"), (2, "chain-mid"), (2, "chain-height"), (2, "chain-top-height"),
            (2, "chain-edge-unsourced"), (2, "chain-authored-sourced"), (6, "null-instance"), (2, "outside-scope"),
            (1, "ceiling-named-opening"), (1, "ceiling-unnamed-opening"),
            (2, "far-known-empty"), (2, "far-unloaded"), (2, "far-missing"), (2, "far-corrupt"),
            (2, "ceiling-corrupt"), (2, "wide-border"), (6, "twin-rooms"), (6, "alias-twins"),
            (6, "prism-cycle"), (6, "deep-rooms"),
            (2, "tight-2"), (2, "tight-4"), (2, "tight-6"), (2, "borders"),
            (2, "slope"), (2, "extra-demands"), (2, "scope-heights"), (1, "indoor-inside"),
            (1, "vertical-portal"), (1, "vertical-opening"),
            (6, "tight-reads"), (2, "known-empty-lower"), (4, "pose-legacy"), (6, "pose-room"),
            (6, "pose-surfaces"), (7, "pose-mixed"), (6, "pose-record-namespace"),
            (6, "pose-prism-world-order"), (6, "pose-prism-local-order"),
        ];
        int cases = seeds + extra.Length;
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var scopes = new List<string> { "scene\tframe-x\tframe-z\tx0\tz0\tx1\tz1\tsnapshot\tdigest\tpolicy\tcomplete" };
        var readable = new List<string> { "scene\tplace\tanswer" };
        var dump = Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP");
        var compared = new List<string>();
        var group = new MapGroundGroup();
        var words = new MapGroundWords();
        // Every status each entry can give appears somewhere in these scenes.
        MapGroundGroup singles = new(), columns = new(), supports = new();
        var singleKinds = new HashSet<MapMembershipStatus>();
        var columnKinds = new HashSet<MapMembershipStatus>();
        var supportKinds = new HashSet<MapSupportStatus>();
        var reasons = new List<string> { "scene\tplace\twhy" };
        // A result carries only text. The refusal behind it is the exception with that message.
        var thrown = new List<MapDocumentException>();
        int thread = Environment.CurrentManagedThreadId;
        EventHandler<FirstChanceExceptionEventArgs> watch = (_, e) =>
        {
            if (Environment.CurrentManagedThreadId == thread && e.Exception is MapDocumentException error) thrown.Add(error);
        };
        AppDomain.CurrentDomain.FirstChanceException += watch;
        string Why(string? detail)
        {
            if (detail is null) return "-";
            var match = thrown.LastOrDefault(error => detail.EndsWith(error.Message, StringComparison.Ordinal));
            thrown.Clear();
            return match is null ? MapColdSpaceRefusalTrace.Row(detail) : MapSpacePreparationRefusalTests.Refusal(match);
        }
        for (int scenario = 0; scenario < cases; scenario++)
        {
            var (seed, fault) = scenario < seeds ? (scenario, "") : extra[scenario - seeds];
            var fixture = MapPreparedSpaceFixture.Make(seed, fault,
                scenario == 49 || fault == "deep-rooms" ? new(MaxRecordDepth: 0) :
                fault == "tight-reads" ? new(MaxRecordReads: 0) :
                fault.StartsWith("tight-", StringComparison.Ordinal) ? new(MaxInspectedFaces: fault[^1] - '0') : null,
                overRoomLimit: fault == "tight-reads");
            var view = fixture.View;
            MapPatchStatus? changed = fault switch
            {
                "far-known-empty" => MapPatchStatus.KnownEmpty, "far-unloaded" => MapPatchStatus.Unloaded,
                "far-missing" => MapPatchStatus.Missing, "far-corrupt" or "ceiling-corrupt" => MapPatchStatus.Corrupt,
                _ => null,
            };
            if (changed is { } state)
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, state,
                    fault.StartsWith("far-", StringComparison.Ordinal)), view.Scope, []);
            if (scenario is >= 40 and <= 45)
            {
                MapPatchStatus[] states = [MapPatchStatus.KnownEmpty, MapPatchStatus.Unloaded, MapPatchStatus.Missing];
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, states[(scenario - 40) % 3]), view.Scope, []);
            }
            if (fault == "known-empty-lower")
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.KnownEmpty, surface: "other-floor"), view.Scope, []);
            if (fault == "outside-scope")
            {
                var moved = view.Scope with
                {
                    LocalMin = view.Scope.LocalMin with { X = view.Scope.LocalMin.X + 4096 },
                    LocalMax = view.Scope.LocalMax with { X = view.Scope.LocalMax.X + 4096 },
                    MinY = 1e-25f,
                };
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Present), moved, []);
            }
            if (fault == "scope-heights")
                view = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(view, MapPatchStatus.Present),
                    view.Scope with { MinY = 0, MaxY = 1.2f }, []);
            var scope = view.Scope;
            var witness = view.ReadWitness;
            scopes.Add(FormattableString.Invariant($"{scenario}\t{scope.Frame.X}\t{scope.Frame.Z}\t{Bits(scope.LocalMin.X)}\t{Bits(scope.LocalMin.Y)}\t{Bits(scope.LocalMax.X)}\t{Bits(scope.LocalMax.Y)}\t{witness.SnapshotId}\t{witness.ScopedDigest}\t{witness.QueryPolicyVersion}\t{(witness.Complete ? 1 : 0)}"));
            var membership = new MapSpaceMembership(view);
            var support = new MapPreparedSupport(view);
            var buffers = new MapSupportQuery(view);
            int place = 0;
            foreach (var point in Points(fixture))
            {
                var world = new MapExactPoint(point.X, new(3, 2), point.Z);
                var frame = MapEffectiveGeometry.Presentation(view, world);
                var occupancy = membership.QueryExact(world, out var selected);
                Single(occupancy, selected, "");
                var column = membership.Column(frame, out var parts);
                columns.Tally((int)column.Status);
                columnKinds.Add(column.Status);
                Emit("column:" + (int)column.Status + ":" + string.Join('|', parts.Select(Part)), Why(column.Detail));
                var checkedPoint = membership.QueryExact(world, [], null, out var context);
                if (context is not null)
                {
                    var replay = membership.QueryExact(world, context);
                    Emit("shared:" + Membership(replay, null), Why(replay.Detail));
                }
                else
                    Emit("shared-refused:" + ((int)checkedPoint.Status).ToString(), Why(checkedPoint.Detail));
                var request = new MapSupportRequest(frame, null, null, null, 2, 2, null);
                if (fault is "seam-tie" or "independent-tie")
                {
                    var current = MapSupportSelection.Compute(support, request with { SurfaceId = "peer-floor" }, null, true, world);
                    request = request with { CurrentSupport = current.Result.Face, SpaceId = "a-cave" };
                }
                var outcome = MapSupportSelection.Compute(support, request, null, false);
                Supported("support:", outcome);
                var shortBuffer = buffers.EnumerateCandidates(request, []);
                Emit(FormattableString.Invariant($"buffer:{(int)shortBuffer.Status}:{shortBuffer.Count}:{shortBuffer.RequiredCapacity}"));
                var named = MapSupportSelection.Compute(support, request with { SurfaceId = "floor" }, null, true, world);
                Supported("named:", named);
            }

            // Below the twins the part around them ends where the first of the two begins.
            if (fault is "twin-rooms" or "alias-twins")
                foreach (var point in Points(fixture).Skip(3))
                {
                    var low = membership.QueryExact(new MapExactPoint(point.X, new(1, 2), point.Z), out var below);
                    Single(low, below, "low:");
                }

            var centres = Points(fixture).Skip(3).Select(p => new MapExactPoint(p.X, new(3, 2), p.Z)).ToArray();
            MapExactPoint Raised(MapExactPoint p, MapExactValue y) => new(p.X, y, p.Z);
            MapSupportRequest Ask(MapExactPoint world, string space) =>
                new(MapEffectiveGeometry.Presentation(view, world), null, space, null, 2, 2, null);
            MapSupportSelection.Outcome Choose(MapSupportRequest asked, MapExactPoint world,
                MapBoundFaceContext? context = null) =>
                MapSupportSelection.Compute(support, asked, null, false, world, context);
            if (fault == "borders")
            {
                membership.Column(MapEffectiveGeometry.Presentation(view, centres[0]), out var stack);
                var top = stack.First(p => p.Upper is not null).Upper!.Value;
                var step = new MapExactValue(1, 1048576);
                foreach (var y in new[] { new MapExactValue(1, 1).Subtract(step), new MapExactValue(1, 1), top.Subtract(step), top })
                {
                    var half = membership.QueryExact(Raised(centres[0], y), out var chosen);
                    Single(half, chosen, "edge-single:");
                }
                float exact = 0.5f, short_ = MathF.BitDecrement(0.5f);
                foreach (var reach in new[] { exact, short_ })
                {
                    var under = Raised(centres[0], new(1, 2));
                    var over = Raised(centres[0], new(3, 2));
                    Supported("edge-up:", Choose(Ask(under, "a-cave") with { MaxStepUp = reach }, under));
                    Supported("edge-down:", Choose(Ask(over, "a-cave") with { MaxDropDown = reach }, over));
                }
                foreach (var surface in new[] { "floor", "ceiling" })
                    Supported("edge-filter:", Choose(Ask(centres[0], "a-cave") with { SurfaceId = surface }, centres[0]));
                // A cell beside the footprint holds no part, and a coordinate too fine for the exact numbers none either.
                var beside = new MapExactPoint(centres[1].X.Add(centres[1].X.Subtract(centres[0].X)), new(3, 2), centres[1].Z);
                var fine = new MapFramePoint(view.Scope.Frame, new(MathF.ScaleB(1, -63), 0.5f, 0));
                foreach (var at in new[] { MapEffectiveGeometry.Presentation(view, beside), fine })
                {
                    var column = membership.Column(at, out var listed);
                    columns.Tally((int)column.Status);
                    columnKinds.Add(column.Status);
                    Emit("edge-column:" + (int)column.Status + ":" + string.Join('|', listed.Select(Part)), Why(column.Detail));
                }
                Single(membership.Query(fine), null, "edge-fine:");
                Supported("edge-fine:", MapSupportSelection.Compute(support, new(fine, null, null, null, 2, 2, null), null, false));
                membership.QueryExact(centres[0], [], null, out var held);
                foreach (var world in centres)
                    try { Supported("edge-shared:", Choose(Ask(world, "a-cave"), world, held)); }
                    catch (MapBoundContextException) { Emit("edge-shared:unprepared"); }
            }
            if (fault == "slope")
            {
                var asked = Ask(centres[0], "a-cave");
                var hit = Choose(asked, centres[0]);
                Supported("edge-slope:", hit);
                if (hit.Result.Normal is { } normal)
                {
                    float angle = MathF.Acos(Math.Clamp(normal.Y, -1, 1));
                    foreach (var limit in new[] { angle, MathF.BitDecrement(angle) })
                        Supported("edge-slope:", Choose(asked with { MaxSlopeRadians = limit }, centres[0]));
                }
            }
            if (fault == "extra-demands")
            {
                var floor = view.Surfaces.Single(s => s.Id == "floor");
                var (x, z) = MapSpaceGeometry.Cell(floor.Frame, new(centres[1].X, centres[1].Z));
                var more = new[] { "floor", "ceiling" }.Select(id => new MapBoundFaceDemand(
                    new(MapPatchKey.ForCell(id, x, z), MapLowerCellClassifier.SlotCell(x, z)), null)).ToArray();
                var with = membership.QueryExact(centres[0], more, null, out var held);
                Single(with, null, "edge-extra:");
                if (held is not null)
                    try { Single(membership.QueryExact(centres[1], held), null, "edge-extra-at:"); }
                    catch (MapBoundContextException) { Emit("edge-extra-at:unprepared"); }
            }
            var fineStep = new MapExactValue(1, 1048576);
            if (fault == "scope-heights")
            {
                var start = MapEffectiveGeometry.Presentation(view, centres[1]);
                foreach (float y in new[] { -0.015625f, 0f, 1.2f, MathF.BitIncrement(1.2f) })
                {
                    var at = new MapFramePoint(start.Frame, new(start.Local.X, y, start.Local.Z));
                    Single(membership.Query(at), null, "edge-heights:");
                    Supported("edge-heights:", MapSupportSelection.Compute(support, new(at, null, "a-cave", null, 2, 2, null), null, false));
                }
                var highest = new MapExactValue(10066330, 8388608);
                foreach (var y in new[] { new MapExactValue(0, 1).Subtract(fineStep), new MapExactValue(0, 1), highest, highest.Add(fineStep) })
                {
                    var world = Raised(centres[1], y);
                    var at = membership.QueryExact(world, out var chosen);
                    Single(at, chosen, "edge-heights-exact:");
                    Supported("edge-heights-exact:", Choose(Ask(world, "a-cave"), world));
                }
            }
            // The span holds from three to nine height units over its floor, the lower end included.
            if (fault == "indoor-inside")
            {
                membership.Column(MapEffectiveGeometry.Presentation(view, centres[1]), out var listed);
                var floor = listed.First(p => p.SpaceId == "a-cave").Lower;
                MapExactValue low = floor.Add(new(3, 100)), high = floor.Add(new(9, 100));
                foreach (var y in new[] { low.Subtract(fineStep), low, high.Subtract(fineStep), high })
                {
                    var at = membership.QueryExact(Raised(centres[1], y), out var chosen);
                    Single(at, chosen, "edge-indoor:");
                }
            }
            if (fault is "vertical-portal" or "vertical-opening")
                foreach (var point in Points(fixture))
                {
                    var world = new MapExactPoint(point.X, new(3, 2), point.Z);
                    Supported("edge-link:", Choose(Ask(world, "f-upper"), world));
                }
            membership.QueryExact(centres[0], [], null, out var first);
            if (first is null)
                Emit("crossed-none");
            else
                try { Single(membership.QueryExact(centres[1], first), null, "crossed:"); }
                catch (MapBoundContextException) { Emit("crossed:unprepared"); }

            void Single(MapMembershipResult result, MapSpaceBoundsPart? part, string label)
            {
                singles.Tally((int)result.Status);
                singleKinds.Add(result.Status);
                Emit(label + Membership(result, part), Why(result.Detail));
            }

            void Supported(string label, MapSupportSelection.Outcome chosen)
            {
                supports.Tally((int)chosen.Result.Status);
                supportKinds.Add(chosen.Result.Status);
                Emit(label + Support(chosen.Result) + ":" + string.Join('|', chosen.Candidates.Select(Candidate)),
                    Why(chosen.Result.Detail));
            }

            void Emit(string answer, string why = "-")
            {
                reasons.Add(FormattableString.Invariant($"{scenario}\t{place}\t{why}"));
                thrown.Clear();
                var row = FormattableString.Invariant($"{scenario}\t{place++}\t{answer}");
                if (scenario < 3 || scenario >= seeds) readable.Add(row);
                if (dump is not null) compared.Add(row);
                words.Clear();
                words.Add(row);
                group.Add(words.Digest());
            }
        }
        AppDomain.CurrentDomain.FirstChanceException -= watch;
        groups.Add(group.Row("cold-support", cases));
        groups.Add(singles.Row("kinds-single", cases));
        groups.Add(columns.Row("kinds-column", cases));
        groups.Add(supports.Row("kinds-support", cases));
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "cold.managed.tsv"), compared);
        Fixture("space-cold-cases.tsv", readable);
        Fixture("space-cold-groups.tsv", groups);
        Fixture("space-cold-scopes.tsv", scopes);
        Fixture("space-cold-refusals.tsv", reasons);
        Assert.Equal(Enum.GetValues<MapMembershipStatus>().Length, singleKinds.Count);
        // A column lists every part, so no point of it can be ambiguous.
        Assert.Equal(Enum.GetValues<MapMembershipStatus>().Length - 1, columnKinds.Count);
        Assert.Equal(Enum.GetValues<MapSupportStatus>().Length, supportKinds.Count);
    }

    private static IEnumerable<MapExactXz> Points(MapPreparedSpaceFixture fixture)
    {
        yield return fixture.PortalPoints[1];
        yield return fixture.PortalPoints[2];
        yield return fixture.PortalPoints[3];
        if (fixture.View.EffectiveContext?.Transform(MapPrefabChildKind.Surface, "floor") is not null)
        {
            foreach (var centre in fixture.Centres) yield return centre;
            yield break;
        }
        var origin = fixture.PortalPoints[0];
        var unit = fixture.PortalPoints[2].X.Subtract(origin.X);
        var half = unit.Divide(new(2, 1));
        var frame = fixture.View.Surfaces.Single(s => s.Id == "floor").Frame;
        var z = origin.Z.Add(frame.RowDirection == MapRowDirection.NegativeZ ? half.Negate() : half);
        yield return new(origin.X.Add(half), z);
        yield return new(origin.X.Add(half).Add(unit), z);
    }

    private static string Membership(MapMembershipResult observed, MapSpaceBoundsPart? selected) =>
        FormattableString.Invariant($"member:{(int)observed.Status}:{observed.SpaceId ?? "-"}:{string.Join(',', observed.ParentSpaceIds)}:{string.Join(',', observed.DomainKeys)}:{observed.LowerCompatibility?.Policy ?? "-"}:{Ratio(observed.ExactPoint.X)},{Ratio(observed.ExactPoint.Y)},{Ratio(observed.ExactPoint.Z)}:{observed.Fragment?.Id ?? "-"}:{(selected is null ? "-" : Part(selected))}:{observed.Witness.ScopedDigest}");

    private static string Part(MapSpaceBoundsPart part) =>
        FormattableString.Invariant($"{part.SpaceId},{part.Owner},{Ratio(part.Lower)},{(part.Upper is { } y ? Ratio(y) : "-")},{part.LowerBoundaryId},{part.UpperBoundaryId},{part.LowerBoundary?.Role ?? "-"},{part.UpperBoundary?.Role ?? "-"},{part.LowerBoundary?.SemanticDigest ?? "-"},{part.UpperBoundary?.SemanticDigest ?? "-"},{part.Fragment?.Id ?? "-"},{(part.Portal ? 1 : 0)},{string.Join('/', part.Path)}");

    private static string Support(MapSupportResult result) =>
        FormattableString.Invariant($"{(int)result.Status},{Face(result.Face)},{Bits(result.WorldY)},{Normal(result.Normal)},{result.Compatibility?.Policy ?? "-"},{result.SpaceId ?? "-"},{Reference(result.Via)},{result.Witness.ScopedDigest}");

    private static string Candidate(MapSupportSelection.Candidate candidate) =>
        FormattableString.Invariant($"{Face(candidate.Face.Key)},{Ratio(candidate.Height)},{Normal(candidate.Face.Normal)},{candidate.SpaceId ?? "-"},{Reference(candidate.Via)}");

    private static string Face(MapFaceKey? key) => key is { } k
        ? FormattableString.Invariant($"{k.OwnerId}/{k.Patch?.SurfaceId ?? "-"}/{k.Patch?.SlotX}/{k.Patch?.SlotZ}/{k.Primitive}/{k.ParentTriangle}/{k.Child}/{(int)k.Side}") : "-";
    private static string Reference(MapRecordRef? value) => value is { } r
        ? FormattableString.Invariant($"{r.Id}/{r.Anchor.SurfaceId}/{r.Anchor.SlotX}/{r.Anchor.SlotZ}") : "-";
    private static string Normal(Vector3? value) => value is { } n
        ? FormattableString.Invariant($"{Bits(n.X)}/{Bits(n.Y)}/{Bits(n.Z)}") : "-";
    private static string Ratio(MapExactValue value) => FormattableString.Invariant($"{value.Numerator}/{value.Denominator}");
    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static void Fixture(string name, List<string> rows)
    {
        string? update = Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE");
        if (update is not null)
            File.WriteAllText(Path.Combine(update, name), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name)), rows);
    }
}
