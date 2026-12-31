using System.Collections.Generic;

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
            if (!library.TryFolder(next, out string folder))
                throw ThemeRefusedException.Named(namedAt, ThemeRefusal.ThemeUnknown, next, "is no theme that the program offers.");
            ThemeDocument document = ReadOne(new ThemeFolder(next, folder), stamps);
            documents.Add(document);
            next = document.Extends?.Value;
            namedAt = document.Extends?.Place ?? document.Place;
        }
        ThemeDocument all = documents[^1];
        for (int i = documents.Count - 2; i >= 0; i--) all.LayOver(documents[i]);
        all.CheckCounts(place);
        return all;
    }

    private static ThemeDocument ReadOne(ThemeFolder folder, List<ThemeFileStamp>? stamps)
    {
        ThemeFile file = folder.Find(ThemeLibrary.FileName, ThemeLimit.ThemeBytes, new ThemePlace(folder.Theme));
        stamps?.Add(file.Stamp());
        return ThemeDocumentReader.Read(file.ReadAll(), folder);
    }
}
