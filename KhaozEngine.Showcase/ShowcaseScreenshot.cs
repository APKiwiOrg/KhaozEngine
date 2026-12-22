using System;
using System.IO;
using System.Threading.Tasks;
using KhaozEngine.BugReports;
using KhaozEngine.BugReports.Client;
using KhaozEngine.Windowing;

namespace KhaozEngine.Showcase;

internal sealed record ScreenshotResult(string? Path, Exception? Error);

internal sealed class ShowcaseScreenshot(Func<(IDisposable Recorder, Task<string> Saved)> begin) : IDisposable
{
    readonly InputManager _input = new();
    IDisposable? _recorder;
    Task<string>? _save;

    internal bool Pending => _save is not null;

    internal ShowcaseScreenshot(AppWindow window, string directory) : this(() =>
    {
        var recorder = new FrameHistoryRecorder(window, new FrameHistoryOptions());
        try { return (recorder, SaveAsync(recorder.CaptureScreenshotAsync(), directory)); }
        catch
        {
            recorder.Dispose();
            throw;
        }
    }) { }

    internal ScreenshotResult? Update(InputState input, bool automatic = false)
    {
        _input.Update(input);
        if (_save is { } save)
        {
            if (!save.IsCompleted) return null;
            try { return new(save.GetAwaiter().GetResult(), null); }
            catch (Exception error) { return new(null, error); }
            finally { Release(); }
        }
        if (automatic || _input.IsKeyJustPressed(Key.F12))
        {
            try { (_recorder, _save) = begin(); }
            catch (Exception error) { return new(null, error); }
        }
        return null;
    }

    internal static async Task<string> SaveAsync(Task<ReportImage> capture, string directory)
    {
        ReportImage image = await capture.ConfigureAwait(false);
        string extension = image.MediaType == "image/png" ? "png" : "jpg";
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}");
        await File.WriteAllBytesAsync(path, image.Bytes).ConfigureAwait(false);
        return path;
    }

    void Release()
    {
        _save = null;
        _recorder?.Dispose();
        _recorder = null;
    }

    public void Dispose()
    {
        if (_save is { } save)
            _ = save.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        Release();
    }
}
