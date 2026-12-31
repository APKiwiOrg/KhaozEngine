using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Gpu;

namespace KhaozEngine.Gui.Styles;

internal sealed record PreparedTheme(Theme Theme, float Factor, ThemeAtlasData Atlas, ThemeFileStamp[] Stamps)
{
    internal static Task<PreparedTheme> PrepareAsync(ThemeLibrary library, string name, float factor, bool notices = false) =>
        Task.Run(() => Read(library, name, factor, notices));

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices)
    {
        var stamps = new List<ThemeFileStamp>();
        ThemeDocument document = ThemeStack.Read(library, name, stamps);
        Theme theme = ThemeReader.Build(document, name, notices, stamps);
        ThemeAtlasData data = ThemeAtlasData.Build(theme, factor);
        foreach (ThemeFileStamp file in stamps)
            if (!file.IsCurrent())
                throw file.File.Refused(ThemeRefusal.FileChanged, "the file changed while the theme was prepared.");
        return new(theme, factor, data, [.. stamps]);
    }
}

internal sealed class ThemeAssets : IDisposable
{
    private readonly IGpuDevice _device;
    private readonly bool _notices;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private Task<PreparedTheme?>? _candidate;
    private ThemeFileStamp[] _stamps;
    private bool _disposed;

    internal ThemeAssets(IGpuDevice device, PreparedTheme first, Action<ThemeNotice>? notices = null)
    {
        _device = device;
        _notices = notices is not null;
        _stamps = first.Stamps;
        Factor = first.Factor;
        Atlas = ThemeAtlas.Upload(device, first.Atlas);
        try
        {
            Styles = new ThemeStyles(first.Theme, notices);
        }
        catch
        {
            Atlas.Dispose();
            throw;
        }
    }

    internal ThemeStyles Styles { get; }
    internal ThemeAtlas Atlas { get; private set; }
    internal float Factor { get; private set; }

    internal Task? Queue(ThemeLibrary library, string name, float factor) => Schedule(library, name, factor, null);

    internal Task? CheckForChanges(ThemeLibrary library) => Schedule(library, Styles.Theme.Name, Factor, _stamps);

    private Task? Schedule(ThemeLibrary library, string name, float factor, ThemeFileStamp[]? previous)
    {
        RequireDeviceThread();
        if (_candidate is not null) return null;
        _candidate = Task.Run<PreparedTheme?>(() =>
            previous is null || Changed(previous) ? PreparedTheme.Read(library, name, factor, _notices) : null);
        return _candidate;
    }

    /// <summary>Applies a finished candidate on the device thread between frames.</summary>
    internal bool ApplyReady()
    {
        RequireDeviceThread();
        if (_candidate is not { IsCompleted: true } ready) return false;
        _candidate = null;
        if (ready.GetAwaiter().GetResult() is not { } candidate) return false;

        ThemeAtlas next = ThemeAtlas.Upload(_device, candidate.Atlas);
        ThemeAtlas old = Atlas;
        Atlas = next;
        _stamps = candidate.Stamps;
        Factor = candidate.Factor;
        Styles.Replace(candidate.Theme);
        old.Dispose();
        Styles.ReportNotices();
        return true;
    }

    private static bool Changed(ThemeFileStamp[] stamps)
    {
        try
        {
            foreach (ThemeFileStamp file in stamps)
                if (!file.IsCurrent()) return true;
            return false;
        }
        catch (ThemeRefusedException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        RequireDeviceThread();
        _disposed = true;
        if (_candidate is { } pending)
            _ = pending.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _candidate = null;
        Atlas.Dispose();
    }

    private void RequireDeviceThread()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Theme uploads belong to the creating device thread.");
    }
}
