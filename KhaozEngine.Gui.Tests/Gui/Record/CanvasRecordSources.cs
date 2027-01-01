using System;
using System.IO;

namespace KhaozEngine.Tests.Gui;

internal static class CanvasRecordSources
{
    internal static string Gui { get; } = Path.Combine(Root(), "KhaozEngine.Gui");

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
