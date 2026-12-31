using System;
using System.Collections.Generic;
using System.IO;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reads a theme with all that it extends and lays them over each other.</summary>
internal static class ThemeStack
{
    internal static ThemeDocument Read(ThemeLibrary library, string name, List<ThemeFileStamp>? stamps = null)
    {
        var place = new ThemePlace(ThemeNames.Shown(name));
        var documents = new List<ThemeDocument>();
        var names = new HashSet<string>(System.StringComparer.Ordinal);
        ThemePlace namedAt = place;
        for (string? next = name; next is not null;)
        {
            if (!names.Add(next)) throw ThemeRefusedException.Named(namedAt, ThemeRefusal.ThemeCircle, next, "extends itself.");
            if (documents.Count > ThemeLimits.ExtendsInARow) throw ThemeRefusedException.Past(namedAt, ThemeLimit.ExtendsInARow, documents.Count);
            ThemeDocument document = ReadOne(library, next, namedAt, stamps);
            documents.Add(document);
            next = document.Extends?.Value;
            namedAt = document.Extends?.Place ?? document.Place;
        }
        ThemeDocument all = documents[^1];
        for (int i = documents.Count - 2; i >= 0; i--) all.LayOver(documents[i]);
        all.CheckCounts(place);
        return all;
    }

    private static ThemeDocument ReadOne(ThemeLibrary library, string name, ThemePlace namedAt, List<ThemeFileStamp>? stamps)
    {
        if (name == ThemeLibrary.Plain)
        {
            using Stream resource = typeof(ThemeLibrary).Assembly.GetManifestResourceStream("KhaozEngine.Gui.PlainTheme.json")
                ?? throw new InvalidOperationException("The embedded plain theme is missing.");
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            return ThemeDocumentReader.Read(buffer.ToArray(), new ThemeFolder(name, null));
        }
        if (!library.TryFolder(name, out string path))
            throw ThemeRefusedException.Named(namedAt, ThemeRefusal.ThemeUnknown, name, "is no theme that the program offers.");
        var folder = new ThemeFolder(name, path);
        ThemeFile file = folder.Find(ThemeLibrary.FileName, ThemeLimit.ThemeBytes, new ThemePlace(name), stamps);
        return ThemeDocumentReader.Read(file.ReadAll(), folder);
    }
}
