using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Everything a refusal names, written as the native traces write it.</summary>
internal static class MapRefusalRow
{
    internal static string Of(MapDocumentException refusal) => Of(refusal, (int)refusal.Reason!.Value, (int?)refusal.ResolutionStatus);

    internal static string Of(MapDocumentFinding finding) => Of(finding, (int)finding.Reason, (int?)finding.ResolutionStatus);

    static string Of(object refusal, int reason, int? resolution)
    {
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (resolution is { } status) fields["resolution_status"] = Shown(status);
        foreach (var property in refusal.GetType().GetProperties().Where(p => p.Name is not ("Reason" or "Message" or "Findings") && p.DeclaringType == refusal.GetType()))
            if (property.GetValue(refusal) is { } value)
                foreach ((string part, string text) in Parts(value)) fields[Snake(property.Name) + part] = text;
        return string.Concat(fields.Select(f => $"|{f.Key}={f.Value}").Prepend(FormattableString.Invariant($"E|{reason}")));
    }

    static IEnumerable<(string Part, string Text)> Parts(object value) => value switch
    {
        MapTileCoord tile => [("_x", Shown(tile.X)), ("_z", Shown(tile.Z))],
        MapFoliageChunkKey chunk => [("_x", Shown(chunk.X)), ("_z", Shown(chunk.Z))],
        MapPrefabChildKey child => [("_key", Shown(child.Key)), ("_key_kind", Shown(child.Kind.ToString()))],
        _ => [("", Shown(value))],
    };

    static string Shown(object value) => value switch
    {
        string text => Hex(text),
        Type type => Hex(type.Name),
        MapPrefabChildKind kind => Hex(kind.ToString()),
        double number => Shown(BitConverter.DoubleToInt64Bits(number)),
        MapPatchKey key => $"{Hex(key.SurfaceId)},{Shown(key.SlotX)},{Shown(key.SlotZ)}",
        MapLatticeAddress address => $"{Shown(address.X)},{Shown(address.Z)},{Shown(address.Denominator)}",
        MapEffectiveTransform pose => string.Join(',', new object[] { pose.X, pose.Y, pose.Z, pose.YawRadians, pose.Scale }.Select(Shown)),
        IEnumerable<string> names => string.Join(',', names.Select(Hex)),
        IEnumerable<int> numbers => string.Join(',', numbers.Select(number => Shown(number))),
        Enum named => Convert.ToInt64(named, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, null),
    };

    static string Snake(string name) => string.Concat(name.Select((letter, i) =>
        char.IsUpper(letter) ? (i == 0 ? "" : "_") + char.ToLowerInvariant(letter) : letter.ToString()));

    static string Hex(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int count = Math.Min(192, bytes.Length);
        while (count > 0 && count < bytes.Length && (bytes[count] & 0xc0) == 0x80) count--;
        return Convert.ToHexStringLower(bytes.AsSpan(0, count)) + (count < bytes.Length ? "+" : "");
    }
}
