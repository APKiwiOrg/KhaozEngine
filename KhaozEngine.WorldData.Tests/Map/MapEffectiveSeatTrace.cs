using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapEffectiveAcquisitionTraceTests
{
    const string Ground = "ground", Ledge = "ledge", Yard = "yard", Outside = "outside", Region = "region", Gone = "gone";
    const float Reach = 60;
    static readonly MapPatchKey Home = new(Ground, 0, 0);

    /// <summary>A second floor above or below the ground, and where its only patch lies.</summary>
    sealed record Floor(string Place, int Height = 10, MapIndoorSpan? Span = null);
    sealed record Seat(string Name, float X, float Z, Floor Second, string Limit = "-", string Parent = Region);

    /// <summary>A view lists a floor through an empty neighbouring slot and says nothing about its patch in the slot of the
    /// point, which lies outside the window. Only a view that a limit cannot have hidden the patch from may call that empty.</summary>
    [Fact]
    public void Seats_beside_a_slot_border_match_the_managed_support()
    {
        var text = new StringBuilder();
        var found = new List<(Seat Seat, MapMembershipStatus Member, MapSupportStatus Highest)>();
        foreach (var seat in Seats())
        {
            var doc = Document(seat);
            string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seat.Name)));
            var context = new MapEffectiveContext(doc.Surfaces, new Dictionary<string, MapEffectiveTransform>(StringComparer.Ordinal), digest);
            var source = new MapComposedSurfaceSource(context, MapDocumentSurfaceSource.Capture(doc));
            var world = new MapExactPoint(MapExactValue.FromSingle(seat.X), default, MapExactValue.FromSingle(seat.Z));
            var scope = Limited(seat);
            var view = MapScopedSurfaces.Acquire(source, scope, [digest]);
            var place = MapEffectiveGeometry.Presentation(view, world);
            var query = new MapSupportQuery(view);
            var member = new MapSpaceMembership(view).QueryExact(world);
            var named = query.SampleSurfaceExact(world, Ground);
            var highest = query.SelectExact(new(place, null, Yard, null, Reach, Reach, null), world);
            string seated = "-";
            if (seat.Limit == "-")
            {
                var result = MapResolverV2.SeatSupport(world, new(MapSupportBindingKind.Space, null, Yard, 0, Reach, Reach), source, [digest], scope.Limits);
                seated = Support(result);
            }
            found.Add((seat, member.Status, highest.Status));
            bool absent = view.HasNoPatchInWindow(MapPatchKey.ForCell(Ledge, (long)seat.X, (long)seat.Z), MapSurfaceRole.SupportFloor);
            var options = MapDocumentFile.CreateCompactOptions(MapDocRegistry.CreateDefault());
            Row(text, seat.Name, digest, JsonSerializer.Serialize(doc, options), $"{Bits(seat.X)},{Bits(seat.Z)}", seat.Limit,
                string.Join('|', (int)view.Status, string.Join(' ', view.FactsForTests.Reads.Select(r => $"{Key(r.Key)}={(int)r.Status}")), absent ? 1 : 0,
                    FormattableString.Invariant($"{(int)member.Status},{member.SpaceId ?? "-"},{string.Join('/', member.DomainKeys)},{member.Witness.ScopedDigest}"),
                    Support(named), Support(highest), seated));
        }
        Compare("effective-seats.tsv", text);
        Assert.All(found, row =>
        {
            bool limited = row.Seat.Limit != "-";
            Assert.Equal(limited, row.Highest != MapSupportStatus.Supported);
            // Only an indoor span belongs to the membership. A plain floor can only hide a support.
            Assert.Equal(limited && row.Seat.Second.Span is not null, row.Member != MapMembershipStatus.Resolved);
        });
    }

    static string Support(MapSupportResult answer) => string.Join(',', (int)answer.Status, answer.Face?.OwnerId ?? "-", Bits(answer.WorldY),
        answer.SpaceId ?? "-", answer.Witness.ScopedDigest);

    static IEnumerable<Seat> Seats()
    {
        var porch = Porch(-50, 300);
        (string Name, float X, float Z)[] borders = [("west", 0.75f, 32.25f), ("east", 63.25f, 32.25f), ("south", 32.25f, 0.75f), ("north", 32.25f, 63.25f), ("corner", 0.75f, 0.75f)];
        foreach (var (name, x, z) in borders)
            foreach (string place in new[] { "same", "neighbour", "under" })
                yield return new($"{name}-{place}", x, z, new(place, Span: porch));
        // The hidden floor would hold the point in its span, or carry it.
        yield return new("indoor-over-the-limit", 0.75f, 32.25f, new("under", 5000, Porch(-6000, 0)), "-,10");
        yield return new("indoor-under-the-limit", 0.75f, 32.25f, new("under", -5000, Porch(0, 6000)), "-10,-");
        yield return new("indoor-of-another-space", 0.75f, 32.25f, new("under", Span: porch), Region);
        yield return new("floor-over-the-limit", 0.75f, 32.25f, new("under", 5000), "-,10");
        yield return new("floor-under-the-limit", 0.75f, 32.25f, new("under", -5000), "-10,-");
        yield return new("floor-of-another-space", 0.75f, 32.25f, new("under"), Region);
        yield return new("no-floors", 0.75f, 32.25f, new("same", Span: porch), "roles");
        yield return new("lost-parent", 0.75f, 32.25f, new("same", Span: porch), "lost", Gone);
    }

    static MapIndoorSpan Porch(int lower, int upper) => new("porch", new(Outside, Home), lower, upper, ["porch-tag"]);

    static MapSurfaceScope Limited(Seat seat)
    {
        var heights = seat.Limit.Contains(',') ? seat.Limit.Split(',').Select(value => value == "-" ? (float?)null : float.Parse(value)).ToArray() : [null, null];
        return new(WorldFrame.Origin, new(seat.X - 2, seat.Z - 2), new(seat.X + 2, seat.Z + 2), heights[0], heights[1],
            seat.Limit == "roles" ? [MapSurfaceRole.Ceiling, MapSurfaceRole.PaintOverride] : Enum.GetValues<MapSurfaceRole>(),
            seat.Limit == Region ? [Region] : null, new());
    }

    static MapDocument Document(Seat seat)
    {
        var frame = new MapLatticeFrame(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
        var doc = new MapDocument { Id = "seat-trace" };
        doc.Surfaces.Refs.Add(new(Ground, frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
        doc.Surfaces.Refs.Add(new(Ledge, frame, MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, seat.Second.Span, ""));
        int x = (int)seat.X, z = (int)seat.Z;
        var ground = Slab(Home, Math.Clamp(x - 1, 0, 60), Math.Clamp(z - 1, 0, 60), 4, 0, default);
        int[] cells = Enumerable.Range(0, 16).Select(cell => (ground.CellMinZ + cell / 4) * 64 + ground.CellMinX + cell % 4).ToArray();
        ground.Records.Add(new MapSpaceDoc(Region, MapSpaceKind.Exterior, null, null, [], [], [], []));
        ground.Records.Add(new MapSpaceDoc(Outside, MapSpaceKind.Exterior, new(seat.Parent, Home), null, [], [], [], []));
        ground.Records.Add(new MapSpaceDoc(Yard, MapSpaceKind.Exterior, new(Outside, Home), null, ["yard-tag"], [], [], []));
        ground.Records.Add(new MapSpaceFootprint("yard-cells", new(Yard, Home), Home, cells, new(MapBoundKind.SupportFloor, Ground, null), new(MapBoundKind.OpenTop, null, null)));
        var home = Home with { SurfaceId = Ledge };
        var second = seat.Second.Place switch
        {
            "under" => Slab(home, Math.Min(x, 62), Math.Min(z, 62), 2, seat.Second.Height, MapCellFlags.Indoor),
            "same" => Slab(home, 20, 20, 2, seat.Second.Height, MapCellFlags.Indoor),
            _ => Slab(home with { SlotX = x == 0 ? -1 : x == 63 ? 1 : 0, SlotZ = z == 0 ? -1 : z == 63 ? 1 : 0 }, 20, 20, 2, seat.Second.Height, MapCellFlags.Indoor),
        };
        foreach (var patch in new[] { ground, second }) doc.Surfaces.Patches.Add(patch.Key, patch);
        return doc;
    }

    static MapSurfacePatch Slab(MapPatchKey key, int column, int row, int size, int height, MapCellFlags flags) => new()
    {
        Key = key, CellMinX = column, CellMinZ = row, Width = size, Depth = size,
        Heights = Enumerable.Repeat(height, (size + 1) * (size + 1)).ToArray(),
        Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, flags, default), size * size).ToArray(),
        Presence = [(1UL << (size * size)) - 1],
    };
}
