using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KhaozEngine.BugReports;
using KhaozEngine.Showcase;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Showcase;

public sealed class ShowcaseScreenshotTests
{
    static InputState F12(bool pressed) => new(new HashSet<Key> { Key.F12 },
        pressed ? new HashSet<Key> { Key.F12 } : new HashSet<Key>(), new HashSet<Key>(),
        new HashSet<MouseButton>(), new HashSet<MouseButton>(), default, default, 0, 640, 480);

    [Fact]
    public void OnlyAPressArmsAndThePendingFrameSurvivesAnotherPress()
    {
        var save = new TaskCompletionSource<string>();
        using var recorder = new MemoryStream();
        using var next = new MemoryStream();
        var requests = new Queue<(IDisposable, Task<string>)>();
        requests.Enqueue((recorder, save.Task));
        requests.Enqueue((next, Task.FromResult("second.png")));
        using var action = new ShowcaseScreenshot(requests.Dequeue);

        Assert.Null(action.Update(F12(false)));
        Assert.False(action.Pending);
        Assert.Null(action.Update(F12(true)));
        Assert.True(action.Pending);
        Assert.Null(action.Update(InputState.Empty));
        Assert.Null(action.Update(F12(true)));
        Assert.True(recorder.CanWrite);

        save.SetResult("frame.png");
        Assert.Equal("frame.png", action.Update(F12(false))?.Path);
        Assert.False(action.Pending);
        Assert.False(recorder.CanWrite);
        Assert.Null(action.Update(F12(false)));
    }

    [Fact]
    public void CaptureFailureReleasesTheRecorderAndAllowsANewRequest()
    {
        using var first = new MemoryStream();
        using var second = new MemoryStream();
        var failure = new NotSupportedException();
        using var action = new ShowcaseScreenshot(() => first.CanWrite
            ? (first, Task.FromException<string>(failure))
            : (second, new TaskCompletionSource<string>().Task));

        action.Update(F12(true));
        Assert.Same(failure, action.Update(InputState.Empty)?.Error);
        Assert.False(first.CanWrite);
        action.Update(F12(true));
        Assert.True(action.Pending);
        action.Dispose();
        Assert.False(second.CanWrite);
    }

    [Theory]
    [InlineData("image/png", ".png")]
    [InlineData("image/jpeg", ".jpg")]
    public async Task SavesTheReturnedBytesLocallyWithoutOverwritingPreviousCaptures(string type, string extension)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            byte[] bytes = [1, 2, 3];
            var capture = Task.FromResult(new ReportImage(type, 1, 1, bytes));
            string path = await ShowcaseScreenshot.SaveAsync(capture, directory);
            Assert.Equal(directory, Path.GetDirectoryName(path));
            Assert.Equal(extension, Path.GetExtension(path));
            Assert.NotEqual(path, await ShowcaseScreenshot.SaveAsync(capture, directory));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
