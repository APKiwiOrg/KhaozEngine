using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPageTrace
{
    internal sealed class Generator
    {
        uint _state = 0x924fd613U;

        internal uint Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return _state;
        }
    }

    internal sealed class Row(string name, bool diagnostic = false)
    {
        readonly StringBuilder _data = new(name);

        internal void Number(long? value) => _data.Append('|').Append(value?.ToString(CultureInfo.InvariantCulture) ?? "-");
        internal void Text(string? value) => _data.Append('|').Append(value is null ? "-" : Hex(value, diagnostic));

        internal void Rect(long x, long z, long endX, long endZ)
        {
            Number(x);
            Number(z);
            Number(endX);
            Number(endZ);
        }

        internal void Key(MapPatchKey? value)
        {
            if (value is not { } key)
            {
                Text(null);
                return;
            }
            Text(key.SurfaceId);
            Number(key.SlotX);
            Number(key.SlotZ);
        }

        internal void Items<T>(IReadOnlyList<T> values, Action<T> write)
        {
            Number(values.Count);
            foreach (T value in values) write(value);
        }

        public override string ToString() => _data.ToString();
    }

    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", name);

    internal static string Name(uint number) => number.ToString("x64", CultureInfo.InvariantCulture);

    static string Hex(string text, bool diagnostic)
    {
        if (!diagnostic) return Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int count = Math.Min(192, bytes.Length);
        while (count < bytes.Length && count > 0 && (bytes[count] & 0xc0) == 0x80) count--;
        return Convert.ToHexStringLower(bytes.AsSpan(0, count));
    }

    internal static string Group(string name, int count, StringBuilder content, string sample)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())));
        return FormattableString.Invariant($"{name}\t{count}\t{hash}\t{sample[..Math.Min(1024, sample.Length)]}\n");
    }

    internal static string Failure(MapDocumentRefusal code, string? path = null, string? surface = null,
        string? actualHash = null, string? expectedHash = null, string? subject = null, string? budget = null,
        string? actualText = null, long? actualCount = null, long? expectedCount = null, long? actualBytes = null,
        long? expectedBytes = null, long? integer = null, long? minimum = null, long? maximum = null, long? limit = null,
        int? index = null, int? other = null, MapPatchKey? key = null)
    {
        var row = new Row("E", diagnostic: true);
        row.Number((int)code);
        row.Text(path);
        row.Text(surface);
        row.Text(actualHash);
        row.Text(expectedHash);
        row.Text(subject);
        row.Text(budget);
        row.Text(actualText);
        row.Number(actualCount);
        row.Number(expectedCount);
        row.Number(actualBytes);
        row.Number(expectedBytes);
        row.Number(integer);
        row.Number(minimum);
        row.Number(maximum);
        row.Number(limit);
        row.Number(index);
        row.Number(other);
        row.Key(key);
        return row.ToString();
    }

    internal static string Failure(MapDocumentException ex) => Failure(ex.Reason!.Value, ex.FieldPath, ex.SurfaceId,
        ex.ActualHash, ex.ExpectedHash, ex.SubjectKind, ex.Budget, ex.ActualText, ex.ActualCount, ex.ExpectedCount,
        ex.ActualByteCount, ex.ExpectedByteCount, ex.ActualInteger, ex.MinimumInteger, ex.MaximumInteger, ex.Limit,
        ex.Index, ex.OtherIndex, ex.Patch);

    internal static string Directory(byte[] bytes, MapDirectoryPageRef expected)
    {
        try
        {
            var row = new Row("D");
            row.Items(MapSurfacePages.DecodeDirectory(bytes, expected), page =>
            {
                row.Rect(page.Covers.MinX, page.Covers.MinZ, page.Covers.MaxXExclusive, page.Covers.MaxZExclusive);
                row.Text(page.Sha256);
                row.Number(page.EntryCount);
            });
            return row.ToString();
        }
        catch (MapDocumentException ex) { return Failure(ex); }
        catch (JsonException ex) { return Failure(MapDocumentRefusal.SchemaMalformed, path: ex.Path); }
        catch (InvalidOperationException) { return Failure(MapDocumentRefusal.SchemaMalformed); }
    }

    internal static string Index(byte[] bytes, string surface, MapIndexPageRef expected)
    {
        try
        {
            var row = new Row("I");
            row.Items(MapSurfacePages.DecodeIndex(bytes, surface, expected), entry =>
            {
                row.Key(entry.Key);
                row.Rect(entry.Cells.MinX, entry.Cells.MinZ, entry.Cells.MaxXExclusive, entry.Cells.MaxZExclusive);
                row.Number(entry.MinHeightUnits);
                row.Number(entry.MaxHeightUnits);
                row.Text(entry.PayloadSha256);
                row.Text(entry.SemanticSha256);
                row.Items(entry.Dependencies, key => row.Key(key));
                row.Items(entry.RecordIds, row.Text);
                row.Items(entry.IncidentRecords, record =>
                {
                    row.Text(record.Id);
                    row.Key(record.Anchor);
                });
                row.Items(entry.SpaceIds, row.Text);
                row.Number(entry.Loaded ? 1 : 0);
            });
            return row.ToString();
        }
        catch (MapDocumentException ex) { return Failure(ex); }
        catch (MapSurfaceJsonException ex) { return Failure(ex.Reason, ex.FieldPath, ex.SurfaceId, actualText: ex.ActualText); }
        catch (JsonException ex) { return Failure(MapDocumentRefusal.SchemaMalformed, path: ex.Path); }
        catch (InvalidOperationException) { return Failure(MapDocumentRefusal.SchemaMalformed); }
    }
}
