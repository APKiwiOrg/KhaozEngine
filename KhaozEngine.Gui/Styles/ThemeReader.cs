using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reads a registered theme into its flat tables.</summary>
internal static class ThemeReader
{
    /// <summary>Reads a theme or refuses it with a reason. A development build also asks for the hidden states.</summary>
    /// <exception cref="ThemeRefusedException">The theme or a file that it names breaks a rule of the form.</exception>
    internal static Theme Read(ThemeLibrary library, string name, bool findHiddenStates = false)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(name);
        return Build(ThemeStack.Read(library, name), name, findHiddenStates);
    }

    /// <summary>Resolves a theme whose files were read and laid over each other.</summary>
    internal static Theme Build(ThemeDocument document, string name, bool findHiddenStates, List<ThemeFileStamp>? stamps = null)
    {
        var part = new ThemePlace(name);
        List<(string Name, RawStyle Entry, int Parent)> styles =
            ParentOrder.Of(document.Styles, Theme.RootStyle, part.Under(ThemeParts.Styles), static style => style.Parent);
        List<(string Name, RawText Entry, int Parent)> texts =
            ParentOrder.Of(document.Texts, Theme.RootText, part.Under(ThemeParts.Texts), static text => text.Parent);

        ThemeValues ordinary = ThemeValues.Ordinary(document), compact = ordinary.Compact(document);
        Dictionary<string, int> fontRows = Rows(document.Fonts.Keys);
        ImmutableArray<ThemeFont> fonts = [.. document.Fonts.Select(font =>
            new ThemeFont(font.Key, font.Value.Folder.Find(font.Value.File.Value, ThemeLimit.FontBytes, font.Value.File.Place, stamps)))];
        int iconFont = IconFont(document, fontRows, part);
        ThemePicture[] pictures = PictureLoader.Load(document.Pictures, stamps);
        var builder = new TableBuilder(styles, texts, pictures, Rows(document.Pictures.Keys), fontRows);
        ThemeTable first = builder.Build(ordinary);
        return new Theme(name, fonts, [.. pictures], iconFont, document.Icons, Rows(styles.Select(static style => style.Name)),
            Rows(texts.Select(static text => text.Name)), first, ReferenceEquals(ordinary, compact) ? first : builder.Build(compact),
            findHiddenStates ? [.. HiddenStates.Find(styles)] : []);
    }

    private static int IconFont(ThemeDocument document, Dictionary<string, int> fontRows, ThemePlace part)
    {
        if (document.IconFont is not { } font)
        {
            return document.Icons.Count == 0
                ? -1
                : throw ThemeRefusedException.At(part.Under(ThemeParts.Icons).Under("font"), ThemeRefusal.ValueMissing, "icons need a font.");
        }
        return fontRows.TryGetValue(font.Value, out int row)
            ? row
            : throw ThemeRefusedException.Named(font.Place, ThemeRefusal.FontUnknown, font.Value, "is no font of this theme.");
    }

    private static Dictionary<string, int> Rows(IEnumerable<string> names)
    {
        var rows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in names) rows.Add(name, rows.Count);
        return rows;
    }
}
