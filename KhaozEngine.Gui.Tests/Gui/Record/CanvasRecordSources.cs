using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KhaozEngine.Gui.Styles;

namespace KhaozEngine.Tests.Gui;

internal static class CanvasRecordSources
{
    internal static string Gui { get; } = Path.Combine(Root(), "KhaozEngine.Gui");

    /// <summary>The names of all widgets whose source asks for the looks of a theme.</summary>
    internal static SortedSet<string> ThemedWidgets()
    {
        var names = new SortedSet<string>(StringComparer.Ordinal) { nameof(ThemeDraw) };
        foreach (string path in Directory.EnumerateFiles(Gui, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Gui, path).Split(Path.DirectorySeparatorChar);
            if (relative.Any(segment => segment is "Styles" or "bin" or "obj")) continue;
            string source = File.ReadAllText(path);
            bool themed = path.EndsWith(".Theme.cs", StringComparison.Ordinal);
            if (!themed && !source.Contains("WidgetPaint", StringComparison.Ordinal)) continue;
            var types = Regex.Matches(source, @"\bpublic\s+(?:(?:sealed|static|partial|abstract)\s+)*class\s+(\w+)");
            for (int i = 0; i < types.Count; i++)
            {
                int start = types[i].Index, end = i + 1 < types.Count ? types[i + 1].Index : source.Length;
                if (themed || source.AsSpan(start, end - start).Contains("WidgetPaint", StringComparison.Ordinal)) names.Add(types[i].Groups[1].Value);
            }
        }
        return names;
    }

    private static string Root()
    {
        string? explicitRoot = Environment.GetEnvironmentVariable("KE_UI_RECORD_SOURCE_ROOT");
        string? hostedRoot = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        foreach (string? start in new[] { explicitRoot, hostedRoot, Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (DirectoryInfo? path = new DirectoryInfo(start); path is not null; path = path.Parent)
                if (File.Exists(Path.Combine(path.FullName, "KhaozEngine.Gui", "KhaozEngine.Gui.csproj")))
                    return path.FullName;
        }
        throw new DirectoryNotFoundException("Set KE_UI_RECORD_SOURCE_ROOT to the checkout for the canvas record source guards.");
    }
}
