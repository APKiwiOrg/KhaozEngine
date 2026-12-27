using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPatchTraceRow
{
    internal static readonly MapPatchKey Key = new("ground", 0, 0);

    internal static string Evaluate(byte[] bytes, bool requireRoundTrip, bool expectPrismOverflow = false)
    {
        MapSurfacePatch patch;
        try { patch = MapSurfacePatchCodec.Decode(bytes, Key); }
        catch (MapDocumentException error) { return Refused(error); }

        if (expectPrismOverflow)
        {
            var prism = Assert.IsType<MapPrismDomain>(patch.Records[0]);
            Assert.Equal(float.PositiveInfinity, prism.LowerY);
            Assert.Throws<ArgumentException>(() => MapSurfacePatchCodec.Encode(patch));
            return "encode|refused|" + (int)MapDocumentRefusal.ValueNonfinite;
        }

        try
        {
            byte[] canonical = MapSurfacePatchCodec.Encode(patch);
            if (requireRoundTrip && !canonical.AsSpan().SequenceEqual(MapSurfacePatchCodec.Encode(MapSurfacePatchCodec.Decode(canonical, Key))))
                throw new InvalidOperationException("The canonical patch changed on round-trip.");

            var row = new StringBuilder("ok|");
            row.Append(Convert.ToHexStringLower(SHA256.HashData(canonical))).Append('|').Append(MapSurfaceSemantics.PatchDigest(patch));
            foreach (MapTopologyRecord record in patch.Records)
                row.Append('|').Append(MapSurfaceSemantics.RecordDigest(patch.Key, record));
            return row.ToString();
        }
        // C#'s byte count of a refused write depends on when its writer empties a buffer, so it is left out.
        catch (MapDocumentException error)
        {
            return "encode|" + System.Text.RegularExpressions.Regex.Replace(Refused(error), @"\|actual_byte_count=\d+", "");
        }
    }

    private static string Refused(MapDocumentException error)
    {
        var row = new StringBuilder("refused");
        Append(row, error, false);
        if (error.Findings is { } findings)
            foreach (MapDocumentFinding finding in findings)
                Append(row, MapDocumentRefusalFactory.FromFinding(finding, ""), true);
        return row.ToString();
    }

    private static void Append(StringBuilder row, MapDocumentException error, bool finding)
    {
        row.Append(finding ? "|finding|" : "|").Append((int)error.Reason!.Value);
        void Text(string field, string? value)
        {
            if (value is not null)
                row.Append('|').Append(field).Append('=').Append(BoundedText(value));
        }
        void Integer(string field, long? value)
        {
            if (value is long n)
                row.Append('|').Append(field).Append('=').Append(n.ToString(CultureInfo.InvariantCulture));
        }
        void KeyField(string field, MapPatchKey? value)
        {
            if (value is MapPatchKey key)
                row.Append('|').Append(field).Append('=').Append(BoundedText(key.SurfaceId))
                    .Append(',').Append(key.SlotX.ToString(CultureInfo.InvariantCulture))
                    .Append(',').Append(key.SlotZ.ToString(CultureInfo.InvariantCulture));
        }
        KeyField("patch", error.Patch);
        KeyField("expected_patch", error.ExpectedPatch);
        Text("field_path", error.Reason == MapDocumentRefusal.SchemaMalformed ? null : error.FieldPath);
        Text("actual_text", error.ActualText);
        Text("budget", error.Budget);
        Text("record_id", error.RecordId);
        Text("record_type", error.RecordType?.Name);
        Text("enum_type", error.EnumType?.Name);
        Integer("actual_byte_count", error.ActualByteCount);
        Integer("expected_byte_count", error.ExpectedByteCount);
        Integer("actual_count", error.ActualCount);
        Integer("expected_count", error.ExpectedCount);
        Integer("actual_integer", error.ActualInteger);
        Integer("previous_integer", error.PreviousInteger);
        Integer("minimum_integer", error.MinimumInteger);
        Integer("maximum_integer", error.MaximumInteger);
        Integer("limit", error.Limit);
        Integer("index", error.Index);
        Integer("width", error.Width);
        Integer("depth", error.Depth);
        Integer("numerator", error.Numerator);
        Integer("denominator", error.Denominator);
        Integer("cell_x", error.CellX);
        Integer("cell_z", error.CellZ);
        Integer("actual_version", error.ActualVersion);
        Integer("edge", (int?)error.Edge);
        Integer("resolution_status", (int?)error.ResolutionStatus);
        if (error.SupportedVersions is { Count: > 0 } versions)
            row.Append("|supported_versions=").Append(string.Join(",", versions));
    }

    private static string BoundedText(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= 192)
            return Convert.ToHexStringLower(bytes);

        int end = 192;
        while ((bytes[end] & 0xc0) == 0x80)
            --end;
        return Convert.ToHexStringLower(bytes.AsSpan(0, end)) + "+";
    }
}
