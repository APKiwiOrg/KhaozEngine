using System;
using System.Collections.Generic;
using System.IO;
using System.Security;

namespace KhaozEngine.Gui.Styles;

/// <summary>Finds the files of one theme below its folder, without following a link.</summary>
internal sealed class ThemeFolder(string theme, string? root)
{
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly Dictionary<string, Dictionary<string, FileSystemInfo>> _listings = new(StringComparer.Ordinal);

    internal string Theme { get; } = theme;

    /// <summary>Finds a file and checks its path, its kind and its length before anything opens it.</summary>
    internal ThemeFile Find(string path, ThemeLimit limit, ThemePlace place, List<ThemeFileStamp>? stamps = null)
    {
        if (path.Length > ThemeLimits.PathLength) throw ThemeRefusedException.Past(place, ThemeLimit.PathLength, path.Length);
        int parts = path.AsSpan().Count('/') + 1;
        if (parts > ThemeLimits.PathParts) throw ThemeRefusedException.Past(place, ThemeLimit.PathParts, parts);
        if (!ThemePath.IsPlain(path))
            throw ThemeRefusedException.At(place, ThemeRefusal.PathForm, "the path of a file must be plain and lie below the folder of the theme.");
        var file = new ThemeFile(root, path, limit, place);
        if (root is null)
            return path == "default.ttf" && limit == ThemeLimit.FontBytes ? file : throw Missing(path, place);
        try
        {
            Walk(path, limit, place);
            stamps?.Add(file.Stamp());
            return file;
        }
        catch (ThemeRefusedException error)
        {
            stamps?.Add(file.RefusedStamp(error.Reason));
            throw;
        }
        catch (Exception error) when (IsRefusedBySystem(error))
        {
            ThemeRefusedException refusal = Unreadable(error, path, place);
            stamps?.Add(file.RefusedStamp(refusal.Reason));
            throw refusal;
        }
    }

    private void Walk(string path, ThemeLimit limit, ThemePlace place)
    {
        string[] parts = path.Split('/');
        string folder = root!;
        FileSystemInfo entry = Entry(folder, parts[0], path, place);
        for (int i = 1; i < parts.Length; i++)
        {
            if (entry is not DirectoryInfo) throw Missing(path, place);
            folder = Path.Combine(folder, parts[i - 1]);
            entry = Entry(folder, parts[i], path, place);
        }
        if (entry is not FileInfo info || (info.Attributes & FileAttributes.Device) != 0)
            throw ThemeRefusedException.OfFile(place, ThemeRefusal.FileNotPlain, path, "this is no file.");
        ThemeFile.CheckLength(info.Length, limit, path, place);
    }

    internal static bool IsRefusedBySystem(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;

    internal static ThemeRefusedException Unreadable(Exception error, string path, ThemePlace place) =>
        error is FileNotFoundException or DirectoryNotFoundException
            ? Missing(path, place)
            : ThemeRefusedException.OfFile(place, ThemeRefusal.FileUnreadable, path, $"the system does not let this file be read ({error.GetType().Name}).");

    private FileSystemInfo Entry(string folder, string name, string path, ThemePlace place)
    {
        Dictionary<string, FileSystemInfo> listing = Listing(folder);
        if (!listing.TryGetValue(name, out FileSystemInfo? entry))
        {
            foreach (string other in listing.Keys)
                if (string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                    throw ThemeRefusedException.OfFile(place, ThemeRefusal.FileLetterCase, path, "the file has other capital letters than its name in the theme.");
            throw Missing(path, place);
        }
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw Link(path, place);
        return entry;
    }

    private Dictionary<string, FileSystemInfo> Listing(string folder)
    {
        if (_listings.TryGetValue(folder, out Dictionary<string, FileSystemInfo>? known)) return known;
        var listing = new Dictionary<string, FileSystemInfo>(StringComparer.Ordinal);
        foreach (FileSystemInfo entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything)) listing[entry.Name] = entry;
        _listings.Add(folder, listing);
        return listing;
    }

    internal static ThemeRefusedException Link(string path, ThemePlace place) =>
        ThemeRefusedException.OfFile(place, ThemeRefusal.FileIsLink, path, "a theme does not follow links.");

    private static ThemeRefusedException Missing(string path, ThemePlace place) =>
        ThemeRefusedException.OfFile(place, ThemeRefusal.FileMissing, path, "this file is not there.");
}
