using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

/// <summary>A committed text file with one "case | field=value | ..." line per case.</summary>
internal sealed class ReferenceFile
{
    const string Separator = " | ";
    readonly string _name;
    readonly Dictionary<string, string> _lines = new(StringComparer.Ordinal);

    internal ReferenceFile(string name)
    {
        _name = name;
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string key = line.Split(Separator)[0];
            _lines.Add(key, line);
            Cases.Add(key);
        }
    }

    internal List<string> Cases { get; } = [];

    /// <summary>Fails with the case, the changed fields and both texts of every line that differs from the file.</summary>
    internal void Check(params (string Case, (string Field, string Value)[] Answer)[] lines)
    {
        string[] differences = lines.Select(l => Difference(l.Case, l.Answer)).OfType<string>().ToArray();
        if (differences.Length != 0) Assert.Fail(string.Join('\n', differences));
    }

    string? Difference(string name, (string Field, string Value)[] answer)
    {
        string actual = string.Join(Separator, answer.Select(a => a.Field + "=" + a.Value).Prepend(name));
        string expected = _lines.GetValueOrDefault(name, "");
        if (actual == expected) return null;
        string[] known = expected.Split(Separator);
        string changed = string.Join(", ", answer.Where(a => !known.Contains(a.Field + "=" + a.Value)).Select(a => a.Field));
        return $"{_name}: '{name}' differs in {changed}\non file: {expected}\nactual:  {actual}";
    }

    internal static string Digest(IEnumerable<string> rows) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))))[..16];
}
