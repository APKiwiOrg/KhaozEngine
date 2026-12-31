using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.Gui.Styles;

/// <summary>The themes that the program offers, each with a name and a folder.</summary>
public sealed class ThemeLibrary
{
    /// <summary>The name of the theme file in the folder of each theme.</summary>
    internal const string FileName = "theme.json";
    /// <summary>The built-in theme that requires no registered folder.</summary>
    public const string Plain = "plain";

    private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);

    /// <summary>Offers a theme. The folder itself belongs to the program and may be reached through a link.</summary>
    public void Register(string name, string folder)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!ThemeNames.IsThemeName(name))
            throw new ArgumentException("The name of a theme has small letters, figures and hyphens.", nameof(name));
        if (name == Plain) throw new ArgumentException("The plain theme belongs to the engine.", nameof(name));
        string path = Path.GetFullPath(folder);
        lock (_folders)
            if (!_folders.TryAdd(name, path))
                throw new ArgumentException("A theme with this name is registered.", nameof(name));
    }

    internal bool TryFolder(string name, out string folder)
    {
        lock (_folders) return _folders.TryGetValue(name, out folder!);
    }
}
