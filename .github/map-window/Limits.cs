using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HostedWindows;

/// <summary>The values of the L line, by the names of a limits profile.</summary>
internal sealed class Limits(string text)
{
    private readonly Dictionary<string, long> _values = text.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('='))
        .ToDictionary(pair => pair[0], pair => long.Parse(pair[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);

    internal float Height => _values.TryGetValue("window.height", out long height) ? height : 64;

    internal T Apply<T>(T target, string group) where T : class
    {
        foreach (var (key, value) in _values)
        {
            if (!key.StartsWith(group + ".", StringComparison.Ordinal)) continue;
            string name = key[(group.Length + 1)..];
            var property = typeof(T).GetProperty(char.ToUpperInvariant(name[0]) + name[1..]);
            property?.SetValue(target, Convert.ChangeType(value, property.PropertyType, CultureInfo.InvariantCulture));
        }
        return target;
    }
}
