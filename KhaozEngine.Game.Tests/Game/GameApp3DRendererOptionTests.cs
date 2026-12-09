using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.App;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Game;

public sealed class GameApp3DRendererOptionTests
{
    [Fact]
    public async Task InvalidRendererOptionLeavesTheSingleInstanceKeyAvailable()
    {
        string key = $"renderer-option-{Guid.NewGuid():N}";
        var options = new GameAppOptions
        {
            Renderer = (RendererKind)(-1),
            SingleInstance = true,
            SingleInstanceId = key,
            SuppressCrashReportFile = true,
            SuppressParentConsoleAttach = true,
            WindowFactory = _ => throw new InvalidOperationException("The app host reached window creation."),
        };

        Exception? failure = Record.Exception(() => new App(options));
        bool available = await Task.Factory.StartNew(() =>
        {
            using var instanceLock = new SystemSingleInstanceLock();
            return instanceLock.TryAcquire(key, TimeSpan.Zero);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(available);
        Assert.IsType<ArgumentOutOfRangeException>(failure);
    }

    sealed class App(GameAppOptions options) : GameApp3D(options);
}
