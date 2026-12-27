using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc;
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
        ];
        int cases = seeds + extra.Length;
        var groups = new List<string> { "group\tcount\titems\tkinds\tsha256" };
        var scopes = new List<string> { "scene\tframe-x\tframe-z\tx0\tz0\tx1\tz1\tsnapshot\tdigest\tpolicy\tcomplete" };
        var readable = new List<string> { "scene\tplace\tanswer" };
        var dump = Environment.GetEnvironmentVariable("KE_MAP_SPACES_DUMP");
        var compared = new List<string>();
        var group = new MapGroundGroup();
        var words = new MapGroundWords();
        for (int scenario = 0; scenario < cases; scenario++)
        {
            var (seed, fault) = scenario < seeds ? (scenario, "") : extra[scenario - seeds];
            var fixture = MapPreparedSpaceFixture.Make(seed, fault,
                scenario == 49 || fault == "deep-rooms" ? new(MaxRecordDepth: 0) : null);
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
                Emit(Membership(occupancy, selected));
                var column = membership.Column(frame, out var parts);
                Emit("column:" + (int)column.Status + ":" + string.Join('|', parts.Select(Part)));
                var checkedPoint = membership.QueryExact(world, [], null, out var context);
                if (context is not null)
                    Emit("shared:" + Membership(membership.QueryExact(world, context), null));
                else
                    Emit("shared-refused:" + ((int)checkedPoint.Status).ToString());
                var request = new MapSupportRequest(frame, null, null, null, 2, 2, null);
                if (fault is "seam-tie" or "independent-tie")
                {
                    var current = MapSupportSelection.Compute(support, request with { SurfaceId = "peer-floor" }, null, true, world);
                    request = request with { CurrentSupport = current.Result.Face, SpaceId = "a-cave" };
                }
                var outcome = MapSupportSelection.Compute(support, request, null, false);
                Emit("support:" + Support(outcome.Result) + ":" + string.Join('|', outcome.Candidates.Select(Candidate)));
                var shortBuffer = buffers.EnumerateCandidates(request, []);
                Emit(FormattableString.Invariant($"buffer:{(int)shortBuffer.Status}:{shortBuffer.Count}:{shortBuffer.RequiredCapacity}"));
                var named = MapSupportSelection.Compute(support, request with { SurfaceId = "floor" }, null, true, world);
                Emit("named:" + Support(named.Result) + ":" + string.Join('|', named.Candidates.Select(Candidate)));
            }

            // Below the twins the part around them ends where the first of the two begins.
            if (fault is "twin-rooms" or "alias-twins")
                foreach (var point in Points(fixture).Skip(3))
                {
                    var low = membership.QueryExact(new MapExactPoint(point.X, new(1, 2), point.Z), out var below);
                    Emit("low:" + Membership(low, below));
                }

            var centres = Points(fixture).Skip(3).Select(p => new MapExactPoint(p.X, new(3, 2), p.Z)).ToArray();
            membership.QueryExact(centres[0], [], null, out var first);
            if (first is null)
                Emit("crossed-none");
            else
                try { Emit("crossed:" + Membership(membership.QueryExact(centres[1], first), null)); }
                catch (MapBoundContextException) { Emit("crossed:unprepared"); }

            void Emit(string answer)
            {
                var row = FormattableString.Invariant($"{scenario}\t{place++}\t{answer}");
                if (scenario < 3 || scenario >= seeds) readable.Add(row);
                if (dump is not null) compared.Add(row);
                words.Clear();
                words.Add(row);
                group.Add(words.Digest());
            }
        }
        groups.Add(group.Row("cold-support", cases));
        if (dump is not null) File.WriteAllLines(Path.Combine(dump, "cold.managed.tsv"), compared);
        Fixture("space-cold-cases.tsv", readable);
        Fixture("space-cold-groups.tsv", groups);
        Fixture("space-cold-scopes.tsv", scopes);
    }

    private static IEnumerable<MapExactXz> Points(MapPreparedSpaceFixture fixture)
    {
        yield return fixture.PortalPoints[1];
        yield return fixture.PortalPoints[2];
        yield return fixture.PortalPoints[3];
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
