using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeAssets : IDisposable
{
    private readonly record struct Request(ThemeLibrary Library, string Name, float Factor);
    private sealed record Preparation(Task<PreparedTheme?> Task, List<ThemeFileStamp> Stamps, bool IsFileCheck);
    private sealed record Queued(Request Request, TaskCompletionSource<Task> Start);

    private readonly IGpuDevice _device;
    private readonly bool _notices;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private Preparation? _candidate;
    private Queued? _queued;
    private ThemeFileStamp[] _stamps;
    private ThemeFonts _fonts;
    private bool _disposed;

    internal ThemeAssets(IGpuDevice device, PreparedTheme first, Action<ThemeNotice>? notices = null)
    {
        _device = device;
        _notices = notices is not null;
        using (first)
        {
            _stamps = first.Stamps;
            Factor = first.Factor;
            Atlas = ThemeAtlas.Upload(device, first.Atlas);
            try
            {
                Styles = new ThemeStyles(first.Theme, notices);
                _fonts = first.TakeFonts();
            }
            catch
            {
                Atlas.Dispose();
                throw;
            }
        }
    }

    internal ThemeStyles Styles { get; }
    internal ThemeAtlas Atlas { get; private set; }
    internal float Factor { get; private set; }

    internal NativeFont Font(int index) => _fonts[index];
    internal Vector2 IconCentre(int letter) => _fonts.IconCentre(letter);
    internal float IconAscent => _fonts.IconAscent;

    /// <summary>Prepares a theme, or queues it to start when ApplyReady consumes the active preparation.</summary>
    internal Task Queue(ThemeLibrary library, string name, float factor)
    {
        RequireDeviceThread();
        var request = new Request(library, name, factor);
        if (_candidate is null) return Schedule(request, null);
        _queued?.Start.SetCanceled();
        var start = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queued = new(request, start);
        return start.Task.Unwrap();
    }

    internal Task? CheckForChanges(ThemeLibrary library)
    {
        RequireDeviceThread();
        return _candidate is null ? Schedule(new(library, Styles.Theme.Name, Factor), _stamps) : null;
    }

    private Task Schedule(Request request, ThemeFileStamp[]? previous)
    {
        var stamps = new List<ThemeFileStamp>();
        ThemeFonts previousFonts = _fonts.Retain();
        Task<PreparedTheme?> task = Task.Run<PreparedTheme?>(() =>
        {
            using (previousFonts)
                return previous is null || Changed(previous)
                    ? PreparedTheme.Read(request.Library, request.Name, request.Factor, _notices, stamps, previousFonts) : null;
        });
        _candidate = new(task, stamps, previous is not null);
        return task;
    }

    /// <summary>Applies a finished candidate on the device thread between frames.</summary>
    internal bool ApplyReady()
    {
        RequireDeviceThread();
        if (_candidate is not { Task.IsCompleted: true } ready) return false;
        _candidate = null;
        try
        {
            if (ready.IsFileCheck && ready.Stamps.Count > 0)
                _stamps = [.. ready.Stamps];
            using PreparedTheme? candidate = ready.Task.GetAwaiter().GetResult();
            if (candidate is null) return false;
            Apply(candidate);
        }
        finally
        {
            if (_queued is { } queued)
            {
                _queued = null;
                queued.Start.SetResult(Schedule(queued.Request, null));
            }
        }

        Styles.ReportNotices();
        return true;
    }

    private void Apply(PreparedTheme candidate)
    {
        ThemeAtlas next = ThemeAtlas.Upload(_device, candidate.Atlas);
        ThemeAtlas oldAtlas = Atlas;
        ThemeFonts oldFonts = _fonts;
        Atlas = next;
        _fonts = candidate.TakeFonts();
        _stamps = candidate.Stamps;
        Factor = candidate.Factor;
        Styles.Replace(candidate.Theme);
        oldAtlas.Dispose();
        oldFonts.Dispose();
    }

    private static bool Changed(ThemeFileStamp[] stamps)
    {
        foreach (ThemeFileStamp file in stamps)
            if (!file.IsCurrent()) return true;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        RequireDeviceThread();
        _disposed = true;
        if (_candidate is { Task: var pending })
            _ = pending.ContinueWith(static task =>
            {
                if (task.IsCompletedSuccessfully) task.Result?.Dispose();
                else _ = task.Exception;
            }, TaskContinuationOptions.ExecuteSynchronously);
        _candidate = null;
        _queued?.Start.SetCanceled();
        _queued = null;
        Atlas.Dispose();
        _fonts.Dispose();
    }

    private void RequireDeviceThread()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Theme uploads belong to the creating device thread.");
    }
}
