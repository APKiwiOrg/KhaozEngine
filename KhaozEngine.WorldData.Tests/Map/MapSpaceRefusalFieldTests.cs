using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes every identifier of the refusals that a prism domain and an opening demand can give.</summary>
public sealed class MapSpaceRefusalFieldTests
{
    [Fact]
    public void DomainsAndOpeningDemandsNameTheSameFieldsAsNative()
    {
        var rows = new List<string> { "case\trefusal" };
        MapWaterRing Ring(params (long X, long Z)[] points) =>
            new(points.Select(p => MapLatticeAddress.Corner(p.X, p.Z)).ToArray());
        MapWaterRing triangle = Ring((0, 0), (4, 0), (0, 4));
        var square = new MapWaterRect(0, 0, 4, 4);
        const long far = long.MaxValue / 2;
        void Domain(string name, MapWaterRect[] rects, params MapWaterRing[] rings)
        {
            var frame = new MapLatticeFrame(new(name.StartsWith("far-", StringComparison.Ordinal) ? 3 : 1, 1), new(1, 1), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);
            rows.Add(name + "\t" + Row(Assert.Throws<MapDocumentException>(() => MapWaterDomain.Compile(new(frame, rects, rings)))));
        }
        Domain("empty", []);
        Domain("short-ring", [square], Ring((0, 0), (4, 0)));
        Domain("short-later-ring", [], triangle, Ring((0, 0)));
        Domain("flat-rect", [square, new(3, 0, 3, 4)]);
        Domain("flat-ring", [square], triangle, Ring((0, 0), (1, 1), (2, 2)));
        Domain("crossing-ring", [], triangle, Ring((0, 0), (4, 4), (4, 0), (0, 4)));
        Domain("many-pieces", Enumerable.Repeat(square, MapWaterDomain.MaxPieces + 1).ToArray());
        Domain("many-vertices", [], Ring(Enumerable.Repeat((0L, 0L), MapWaterDomain.MaxPieceVertices + 1).ToArray()));
        Domain("far-rect", [square, new(far, 0, far + 1, 1)]);
        Domain("far-ring", [square], triangle, Ring((0, 0), (far, 0), (0, 4)));
        rows.Add("many-pairs\t" + Row(Assert.Throws<MapDocumentException>(() => new MapWaterWorkBudget().Charge(MapWaterDomain.MaxPairChecks + 1))));

        var room = MapPreparedSpaceFixture.Make(6).View;
        var prism = MapSpaceGeometry.Records(room).OfType<MapPrismDomain>().Single();
        foreach (var (name, lower, upper) in new[] { ("prism-lower", float.NegativeInfinity, 1f), ("prism-upper", 1f, float.PositiveInfinity), ("prism-flat", 2f, 2f) })
            rows.Add(name + "\t" + Row(Assert.Throws<MapDocumentException>(() =>
                MapPrismGeometry.Compile(room, prism with { LowerY = lower, UpperY = upper }))));

        var invalidCoverage = MapPreparedSpaceFixture.Make(6, "coverage-invalid-payload").View;
        var coverageFinding = Assert.Single(MapPrismCoverage.ValidateFindings(invalidCoverage, new()));
        Assert.Equal(MapDocumentRefusal.SpacePrismSeparationInvalid, coverageFinding.Reason);
        rows.Add("coverage-invalid-payload\t" + string.Join('|', Row(coverageFinding).Split('|').Order(StringComparer.Ordinal)));

        var view = MapPreparedSpaceFixture.Make(1).View;
        MapPatchKey ceiling = Key(view, "ceiling"), floor = Key(view, "floor");
        var opening = new MapRecordRef("opening", ceiling);
        Assert.True(view.TryAcquiredPatch(ceiling, out var patch, out _));
        int slot = Assert.Single(patch!.Records.OfType<MapHorizontalOpening>()).SlotCells[0];
        var good = new MapBoundFaceDemand(new(ceiling, slot), opening);
        rows.Add("later-other-patch\t" + Demand(view, 64, 4096, good, new(new(floor, slot), opening)));
        rows.Add("first-other-patch\t" + Demand(view, 64, 4096, new MapBoundFaceDemand(new(floor, slot), opening)));
        rows.Add("later-other-cell\t" + Demand(view, 64, 4096, good, new(new(ceiling, slot - 1), opening)));
        rows.Add("first-other-cell\t" + Demand(view, 64, 4096, new MapBoundFaceDemand(new(ceiling, slot - 1), opening)));
        rows.Add("no-opening\t" + Demand(view, 64, 4096, new MapBoundFaceDemand(new(ceiling, slot), new("nowhere", ceiling))));
        rows.Add("no-opening-kind\t" + Demand(view, 64, 4096, new MapBoundFaceDemand(new(floor, slot), new("a-cave", floor))));
        rows.Add("context-patches\t" + Demand(view, 1, 4096, good, new(new(floor, slot), null)));
        rows.Add("context-faces\t" + Demand(view, 64, 2, good, new(new(floor, slot), null)));
        // The floor is asked for first and stands last in patch order, so the refused sum tells the order of the charges.
        using (new MapSceneAdmission(new(MaxPreparedFaces: 3)).Enter())
        {
            MapBoundFaceDemand[] demands = [new(new(floor, slot), null), new(new(floor, slot - 1), null), new(new(ceiling, slot - 1), null)];
            var refused = Assert.Throws<MapSceneCapacityException>(() => MapBoundFaceContext.PrepareBounds(view, demands, 64, 4096, null, out _));
            rows.Add(FormattableString.Invariant($"scene-faces\t{refused.LimitName}|{refused.Requested}|{refused.Allowance}"));
        }
        foreach (var (name, cell) in new[] { ("present-cell", slot - 1), ("outside-cell", 0) })
            rows.Add(name + "\t" + Row(Assert.Throws<MapDocumentException>(() => MapBoundFaceContext.OpeningFaceCount(patch, cell))));
        var present = MapPreparedSpaceFixture.Make(1, "present-opening").View;
        rows.Add("present-opening\t" + Demand(present, 64, 4096, good));

        var crowded = MapPreparedSpaceFixture.Make(2, "face-limit-plus-one").View;
        MapPatchKey crowd = Key(crowded, "floor");
        rows.Add("patch-faces\t" + Demand(crowded, 64, 1_000_000, Enumerable.Range(0, 1024).Where(i => i % 64 < 40)
            .Select(i => new MapBoundFaceDemand(new(crowd, i), null)).ToArray()));
        var unread = MapPreparedSpaceFixture.Make(2, "far-unloaded").View;
        unread = MapScopedSurfaces.Acquire(new MapSpacePatchStateSource(unread, MapPatchStatus.Unloaded, far: true), unread.Scope, []);
        MapPatchKey near = Key(unread, "floor");
        rows.Add("unread-patch\t" + Demand(unread, 64, 4096, new MapBoundFaceDemand(new(near with { SlotX = near.SlotX + 5 }, 0), null)));

        const string file = "space-refusal-fields.tsv";
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } update)
            File.WriteAllText(Path.Combine(update, file), string.Join('\n', rows) + "\n");
        else
            Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", file)), rows);
    }

    private static MapPatchKey Key(MapScopedSurfaces view, string surface) =>
        view.Witness.Present.Where(read => read.Key.SurfaceId == surface).MaxBy(read => read.Key.SlotX)!.Key;

    private static string Demand(MapScopedSurfaces view, int patches, long faces, params MapBoundFaceDemand[] demands)
    {
        var preparation = new MapBoundPreparation(view, new(MaxContextPatches: patches), null);
        try
        {
            Assert.Null(MapBoundFaceContext.PrepareBounds(view, demands, patches, faces, null, out _, preparation));
            return Row(preparation.ContextFinding!);
        }
        catch (MapDocumentException error) { return Row(error); }
    }

    internal static string Row(MapDocumentException error) => Row(Assert.IsType<MapDocumentFinding>(MapDocumentFinding.FromException(error)));

    /// <summary>The set identifiers in the order of the native field list. A field without a place here fails.</summary>
    internal static string Row(MapDocumentFinding finding)
    {
        var fields = new (string Property, string Name, object? Value)[]
        {
            ("Patch", "patch", finding.Patch), ("FieldPath", "field_path", finding.FieldPath),
            ("ActualText", "actual_text", finding.ActualText), ("Budget", "budget", finding.Budget),
            ("RecordId", "record_id", finding.RecordId), ("RecordType", "record_type", finding.RecordType?.Name),
            ("EnumType", "enum_type", finding.EnumType?.Name), ("ActualCount", "actual_count", finding.ActualCount),
            ("ActualInteger", "actual_integer", finding.ActualInteger), ("MinimumInteger", "minimum_integer", finding.MinimumInteger),
            ("MaximumInteger", "maximum_integer", finding.MaximumInteger), ("Limit", "limit", finding.Limit), ("Index", "index", finding.Index),
            ("CellX", "cell_x", finding.CellX), ("CellZ", "cell_z", finding.CellZ), ("ActualVersion", "actual_version", finding.ActualVersion),
            ("ResolutionStatus", "resolution_status", finding.ResolutionStatus),
            ("SupportedVersions", "supported_versions", finding.SupportedVersions?.Single()), ("SurfaceId", "surface_id", finding.SurfaceId),
            ("SubjectKind", "subject_kind", finding.SubjectKind), ("ActualNumber", "actual_number", finding.ActualNumber),
            ("EntityId", "entity_id", finding.EntityId), ("MinimumNumber", "minimum_number", finding.MinimumNumber), ("Operation", "operation", finding.Operation),
            ("MaximumNumber", "maximum_number", finding.MaximumNumber), ("SlotCell", "slot_cell", finding.SlotCell),
            ("Address", "address", finding.Address), ("InstanceId", "instance_id", finding.InstanceId), ("ActualAnchor", "actual_anchor", finding.ActualAnchor), ("SpaceId", "space_id", finding.SpaceId),
            ("RelatedRecordId", "related_record_id", finding.RelatedRecordId),
            ("ExpectedRecordType", "expected_record_type", finding.ExpectedRecordType?.Name), ("PatchStatus", "patch_status", finding.PatchStatus),
        };
        var listed = fields.Select(field => field.Property).Append("Reason").Append("Message").ToHashSet();
        Assert.DoesNotContain(typeof(MapDocumentFinding).GetProperties(), p => !listed.Contains(p.Name) && p.GetValue(finding) is not null);
        var row = new StringBuilder("refused|").Append((int)finding.Reason);
        foreach (var (_, name, value) in fields)
            if (value is not null)
                row.Append('|').Append(name).Append('=').Append(value switch
                {
                    string text => Hex(text),
                    MapLatticeAddress at => FormattableString.Invariant($"{at.X},{at.Z},{at.Denominator}"),
                    MapPatchKey key => FormattableString.Invariant($"{Hex(key.SurfaceId)},{key.SlotX},{key.SlotZ}"),
                    double number => BitConverter.DoubleToInt64Bits(number).ToString(CultureInfo.InvariantCulture),
                    Enum kind => Convert.ToInt64(kind, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                });
        return row.ToString();
    }

    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));
}
