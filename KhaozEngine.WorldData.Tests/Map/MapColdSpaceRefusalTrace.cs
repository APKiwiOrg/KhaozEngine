using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapColdSpaceRefusalTrace
{
    private const string Patch = @"MapPatchKey \{ SurfaceId = (?<surface>[^,]+), SlotX = (?<x>-?[0-9]+), SlotZ = (?<z>-?[0-9]+) \}";
    private const string Slot = @" cell (?<slot>[0-9]+)";
    private const string Overlap = "ambiguous occupied spaces: ";
    private static readonly Regex OpeningCell = new(@"^footprint '(?<id>[^']+)': missing bound: opening '(?<opening>[^']+)'" + Slot + "$");
    private static readonly Regex BoundCell = new(@"^footprint '(?<id>[^']+)': missing bound: patch " + Patch + Slot + "$");
    private static readonly Regex BoundHole = new(@"^footprint '(?<id>[^']+)': missing bound: patch " + Patch + @": presence 0$");
    private static readonly Regex BoundPatch = new(@"^footprint '(?<id>[^']+)': (?:missing bound: )?patch " + Patch + @": (?<status>\w+)$");
    private static readonly Regex ScopePatch = new(@"^missing geometry: patch " + Patch + @" \((?<status>\w+)\)$");
    private static readonly Regex FootprintHeight = new(@"^missing bound: footprint '(?<id>[^']+)'$");
    private static readonly Regex SpanHeight = new(@"^missing bound: indoor span '(?<id>[^']+)'$");
    private static readonly Regex SpanPatch = new(@"^indoor span '(?<id>[^']+)' patch " + Patch + @": (?<status>\w+)$");

    internal static string Row(string detail)
    {
        if (OpeningCell.Match(detail) is { Success: true } opening)
            return Text("opening-cell", MapDocumentRefusal.SpaceOpeningOwnershipInvalid,
                Id(opening), "related_record_id=" + Hex(opening.Groups["opening"].Value), "slot_cell=" + opening.Groups["slot"].Value);
        if (BoundCell.Match(detail) is { Success: true } cell)
            return Text("bound-cell", MapDocumentRefusal.SpaceCoverageMissingBound, Id(cell), Key(cell), "slot_cell=" + cell.Groups["slot"].Value);
        if (BoundHole.Match(detail) is { Success: true } hole)
            return Text("bound-hole", MapDocumentRefusal.SpaceCoverageMissingBound, Id(hole), Key(hole));
        if (BoundPatch.Match(detail) is { Success: true } bound)
            return Text("bound-patch", MapDocumentRefusal.PatchUnavailable, Id(bound), Key(bound), Status(bound));
        if (ScopePatch.Match(detail) is { Success: true } scope)
            return Text("scope-patch", MapDocumentRefusal.AcquisitionIncomplete, Key(scope), Status(scope));
        if (FootprintHeight.Match(detail) is { Success: true } footprint)
            return Text("footprint-height", MapDocumentRefusal.SpaceCoverageMissingBound, Id(footprint));
        if (SpanHeight.Match(detail) is { Success: true } span)
            return Text("span-height", MapDocumentRefusal.SpaceCoverageMissingBound, Id(span));
        if (SpanPatch.Match(detail) is { Success: true } spanPatch)
            return Text("span-patch", MapDocumentRefusal.PatchUnavailable, Id(spanPatch), Key(spanPatch), Status(spanPatch));
        return detail switch
        {
            "context faces" => Text("context-faces", MapDocumentRefusal.WorkCapacityExceeded),
            "prism records or vertices" => Text("prism-budget", MapDocumentRefusal.WorkCapacityExceeded),
            "capacity exceeded: prism parent depth" => Text("prism-depth", MapDocumentRefusal.WorkCapacityExceeded),
            "invalid prism parent cycle" => Text("prism-cycle", MapDocumentRefusal.SpacePrismParentCycle),
            "incomplete surface acquisition" => Text("incomplete-acquisition", MapDocumentRefusal.AcquisitionIncomplete),
            "outside every space" => Text("outside-every-space", null),
            "outside acquired scope" => Text("outside-scope", null),
            "column outside acquired vertical scope" => Text("column-outside-scope", null),
            "surface has no physical support at XZ" => Text("no-physical-support", null),
            "no eligible support in the selected space" => Text("no-eligible-support", null),
            "equal-height independent support owners" => Text("support-tie", MapDocumentRefusal.SpaceSupportCoincident),
            "overflow" => Text("overflow", null),
            _ when detail.StartsWith(Overlap, StringComparison.Ordinal) => Text("occupied-overlap", MapDocumentRefusal.SpaceOccupiedOverlap,
                "owners=" + Hex(detail[Overlap.Length..])),
            _ => throw new InvalidOperationException($"Unclassified membership detail: {detail}"),
        };
    }

    private static string Id(Match match) => "record_id=" + Hex(match.Groups["id"].Value);
    private static string Key(Match match) => $"patch={Hex(match.Groups["surface"].Value)},{match.Groups["x"].Value},{match.Groups["z"].Value}";
    private static string Status(Match match) => "patch_status=" + ((int)Enum.Parse<MapPatchStatus>(match.Groups["status"].Value)).ToString(CultureInfo.InvariantCulture);
    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));
    private static string Text(string name, MapDocumentRefusal? reason, params string[] fields) =>
        $"text/{name}|{(reason is { } value ? ((int)value).ToString(CultureInfo.InvariantCulture) : "-")}" +
        (fields.Length == 0 ? "" : "|" + string.Join('|', fields));
}
