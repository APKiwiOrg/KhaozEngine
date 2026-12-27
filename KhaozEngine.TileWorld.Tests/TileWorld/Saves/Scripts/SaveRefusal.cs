using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>A refusal by its type and its structured members, never by its message.</summary>
internal static class SaveRefusal
{
    public static bool IsSystem(Exception thrown) => thrown is IOException or UnauthorizedAccessException;

    public static string Describe(Exception thrown, string root)
    {
        // Systems disagree on which of the two a blocked write is, and the writer treats both the same.
        if (IsSystem(thrown)) return "refused by the system";
        var text = new StringBuilder("refused ").Append(thrown.GetType().Name);
        foreach (PropertyInfo member in thrown.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(member => member.Name, StringComparer.Ordinal))
        {
            if (typeof(Exception).GetProperty(member.Name) is not null || member.GetValue(thrown) is not { } value) continue;
            text.Append(' ').Append(member.Name).Append('=').Append(Shown(value, root));
        }
        if (thrown.InnerException is { } inner && IsSystem(inner)) text.Append(" caused by the system");
        return text.ToString();
    }

    static string Shown(object value, string root) => value switch
    {
        string { Length: > 400 } text => string.Create(CultureInfo.InvariantCulture, $"{text.Length} letters {Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())))}"),
        string text => text.Contains(root, StringComparison.Ordinal) ? text.Replace(root, "", StringComparison.Ordinal).Replace('\\', '/') : text,
        IEnumerable list => string.Join(",", list.Cast<object?>().Select(entry => entry is null ? "null" : Shown(entry, root))),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
