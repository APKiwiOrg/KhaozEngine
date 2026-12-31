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
        => Read(library, name, factor, notices, []);

    internal static PreparedTheme Read(ThemeLibrary library, string name, float factor, bool notices, List<ThemeFileStamp> stamps)
    {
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
    private readonly record struct Request(ThemeLibrary Library, string Name, float Factor);
    private sealed record Preparation(Task<PreparedTheme?> Task, List<ThemeFileStamp> Stamps, bool IsFileCheck);
    private sealed record Queued(Request Request, TaskCompletionSource<Task> Start);

    private readonly IGpuDevice _device;
    private readonly bool _notices;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private Preparation? _candidate;
    private Queued? _queued;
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
        Task<PreparedTheme?> task = Task.Run<PreparedTheme?>(() => previous is null || Changed(previous)
            ? PreparedTheme.Read(request.Library, request.Name, request.Factor, _notices, stamps) : null);
        _candidate = new(task, stamps, previous is not null);
        return task;
    }

    /// <summary>Applies a finished candidate on the device thread between frames.</summary>
    internal bool ApplyReady()
    {
        RequireDeviceThread();
        if (_candidate is not { Task.IsCompleted: true } ready) return false;
        _candidate = null;
        if (_queued is { } queued)
        {
            _queued = null;
            queued.Start.SetResult(Schedule(queued.Request, null));
        }

        if (ready.IsFileCheck && ready.Stamps.Count > 0)
            _stamps = [.. ready.Stamps];
        if (ready.Task.GetAwaiter().GetResult() is not { } candidate) return false;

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
            _ = pending.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _candidate = null;
        _queued?.Start.SetCanceled();
        _queued = null;
        Atlas.Dispose();
    }

    private void RequireDeviceThread()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Theme uploads belong to the creating device thread.");
    }
}
