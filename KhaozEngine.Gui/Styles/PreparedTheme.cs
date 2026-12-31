using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Gui.Styles;

internal sealed class PreparedTheme : IDisposable
{
    private ThemeFonts? _fonts;

    private PreparedTheme(Theme theme, float factor, ThemeAtlasData atlas, ThemeFileStamp[] stamps, ThemeFonts fonts)
    {
        Theme = theme;
        Factor = factor;
        Atlas = atlas;
        Stamps = stamps;
        _fonts = fonts;
    }

    internal Theme Theme { get; }
    internal float Factor { get; }
    internal ThemeAtlasData Atlas { get; }
    internal ThemeFileStamp[] Stamps { get; }

    internal static Task<PreparedTheme> PrepareAsync(ThemeLibrary library, string name, float factor, bool notices = false) =>
        Task.Run(() => Read(library, name, factor, notices));

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices) =>
        Read(library, name, factor, notices, [], null);

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices,
        List<ThemeFileStamp> stamps, ThemeFonts? previous)
    {
        ThemeDocument document = ThemeStack.Read(library, name, stamps);
        Theme theme = ThemeReader.Build(document, name, notices, stamps);
        ThemeAtlasData atlas = ThemeAtlasData.Build(theme, factor);
        ThemeFonts fonts = ThemeFonts.Read(theme, stamps, previous);
        try
        {
            foreach (ThemeFileStamp file in stamps)
                if (!file.IsCurrent())
                    throw file.File.Refused(ThemeRefusal.FileChanged, "the file changed while the theme was prepared.");
            return new PreparedTheme(theme, factor, atlas, [.. stamps], fonts);
        }
        catch
        {
            fonts.Dispose();
            throw;
        }
    }

    internal ThemeFonts TakeFonts() =>
        Interlocked.Exchange(ref _fonts, null) ?? throw new ObjectDisposedException(nameof(PreparedTheme));

    public void Dispose() => Interlocked.Exchange(ref _fonts, null)?.Dispose();
}
