using System;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapScenes;

internal sealed class MapScenesWriter
{
    readonly StringBuilder _text = new();
    bool _first = true;

    internal void EndRow()
    {
        _text.Append('\n');
        _first = true;
    }

    internal void Add(string? value)
    {
        Delimiter();
        if (value is null)
        {
            _text.Append('-');
            return;
        }
        _text.Append('+');
        foreach (byte octet in Encoding.UTF8.GetBytes(value))
        {
            if (octet is >= 32 and <= 126 && octet != '%') _text.Append((char)octet);
            else _text.Append('%').Append(octet.ToString("x2", CultureInfo.InvariantCulture));
        }
    }

    internal void Add(bool value) => Add(value ? 1L : 0L);
    internal void Add(long value) => Token(value.ToString(CultureInfo.InvariantCulture));
    internal void Add(float value) => Token(BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture));
    internal void Add(double value) => Token(BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture));

    internal void Add(Vector3 value)
    {
        Add(value.X);
        Add(value.Y);
        Add(value.Z);
    }

    internal void Add(MapExactValue value)
    {
        Add(value.Numerator);
        Add(value.Denominator);
    }

    internal void Add(MapExactPoint value)
    {
        Add(value.X);
        Add(value.Y);
        Add(value.Z);
    }

    internal void Add(MapPatchKey value)
    {
        Add(value.SurfaceId);
        Add(value.SlotX);
        Add(value.SlotZ);
    }

    internal void Add(MapFaceKey value)
    {
        Add(value.OwnerId);
        Add(value.Patch.HasValue);
        if (value.Patch is { } patch) Add(patch);
        Add(value.Primitive);
        Add(value.ParentTriangle);
        Add(value.Child);
        Add((int)value.Side);
    }

    internal void Add(MapOccupiedFragment? value)
    {
        Add(value is not null);
        if (value is null) return;
        Add(value.Id);
        Add(value.SpaceId);
        Add(value.Lower.OwnerId);
        Add(value.Lower.Role);
        Add(value.Lower.SemanticDigest);
        Add(value.Upper.OwnerId);
        Add(value.Upper.Role);
        Add(value.Upper.SemanticDigest);
    }

    internal void Add(MapResolvedPlacement placement)
    {
        Add(placement.PlacementId);
        Add(placement.AssetId);
        Add(placement.Kind);
        Add(placement.NumericId.HasValue);
        if (placement.NumericId is { } numeric) Add(numeric);
        Add(placement.Transform.Position);
        Add(placement.Transform.YawRadians);
        Add(placement.Transform.Scale);
        Add(placement.Tags.Count);
        foreach (string tag in placement.Tags) Add(tag);
    }

    internal string Rows => _text.ToString();
    internal string Digest() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Rows)));

    void Token(string value)
    {
        Delimiter();
        _text.Append(value);
    }

    void Delimiter()
    {
        if (!_first) _text.Append('\t');
        _first = false;
    }
}
