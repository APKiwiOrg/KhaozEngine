using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

internal static class TemporalVisibilitySlangSource
{
    internal static string Module => Read("temporalVisibility.slang");
    internal static string Generated => Read("temporalVisibility.generated.slang");

    internal static string Compact(string source) =>
        Regex.Replace(Regex.Replace(source, @"//[^\r\n]*|/\*[\s\S]*?\*/", ""), @"\s+", "");

    internal static string Function(string source, string declaration)
    {
        int signature = source.IndexOf(declaration + "(", StringComparison.Ordinal);
        Assert.True(signature >= 0, declaration);
        int open = source.IndexOf('{', signature);
        Assert.True(open >= 0, declaration);
        int depth = 1;
        int end = open + 1;
        for (; end < source.Length && depth > 0; end++)
        {
            if (source[end] == '{') depth++;
            if (source[end] == '}') depth--;
        }
        Assert.Equal(0, depth);
        return source[(open + 1)..(end - 1)];
    }

    internal static string Expression(string source, string prefix) =>
        Assert.Single(Captures(source, Regex.Escape(prefix) + "([^;]+);"))[0];

    internal static string[][] Captures(string source, string pattern) =>
        Regex.Matches(source, pattern).Select(match =>
            match.Groups.Cast<Group>().Skip(1).Select(group => group.Value).ToArray()).ToArray();

    static string Read(string name, [CallerFilePath] string file = "") => Compact(File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "KhaozEngine.Render3D", "Shaders", "khaoz", name)));
}
