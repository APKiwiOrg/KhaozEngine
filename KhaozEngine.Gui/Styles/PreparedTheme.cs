using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui.Styles;

internal sealed class PreparedTheme : IDisposable
{
    private ThemeFonts? _fonts;

    private PreparedTheme(Theme theme, float factor, ThemeAtlasData atlas, ThemeFileStamp[] stamps, ThemeFonts fonts,
        ImageRgba[]? sources)
    {
        Theme = theme;
        Factor = factor;
        Atlas = atlas;
        Stamps = stamps;
        _fonts = fonts;
        Sources = sources;
    }

    internal Theme Theme { get; }
    internal float Factor { get; }
    internal ThemeAtlasData Atlas { get; }
    internal ThemeFileStamp[] Stamps { get; }
    internal ImageRgba[]? Sources { get; }

    internal static Task<PreparedTheme> PrepareAsync(ThemeLibrary library, string name, float factor, bool notices = false) =>
        Task.Run(() => Read(library, name, factor, notices));

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices) =>
        Read(library, name, factor, notices, [], null);

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices,
        List<ThemeFileStamp> stamps, ThemeFonts? previous, bool keepImages = false)
    {
        ThemeDocument document = ThemeStack.Read(library, name, stamps);
        Theme theme = ThemeReader.Build(document, name, notices, stamps);
        ImageRgba[]? sources = keepImages ? new ImageRgba[theme.Pictures.Length] : null;
        ThemeAtlasData atlas = ThemeAtlasData.Build(theme, factor, sources: sources);
        ThemeFonts fonts = ThemeFonts.Read(theme, stamps, previous);
        try
        {
            foreach (ThemeFileStamp file in stamps)
                if (!file.IsCurrent())
                    throw file.File.Refused(ThemeRefusal.FileChanged, "the file changed while the theme was prepared.");
            return new PreparedTheme(theme, factor, atlas, [.. stamps], fonts, sources);
        }
        catch
        {
            fonts.Dispose();
            throw;
        }
    }

    internal static PreparedTheme Rescale(Theme theme, float factor, ThemeFileStamp[] stamps, ThemeFonts fonts, ImageRgba[] sources) =>
        new(theme, factor, ThemeAtlasData.Build(theme, factor, sources: sources), stamps, fonts.Retain(), sources);

    internal ThemeFonts TakeFonts() =>
        Interlocked.Exchange(ref _fonts, null) ?? throw new ObjectDisposedException(nameof(PreparedTheme));

    public void Dispose() => Interlocked.Exchange(ref _fonts, null)?.Dispose();
}
