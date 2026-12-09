using System;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class SilkFrameHandlerTests
{
    [Fact]
    public void ResizeRepaintCannotEnterAnActiveFrame()
    {
        Action<double>? render = null;
        double nested = 0;
        double completed = 0;
        render = AppWindow.CreateSilkFrameHandler(delta =>
        {
            if (delta == 1)
            {
                render!(2);
                nested = completed;
            }
            completed = delta;
        });

        render(1);
        Assert.Equal(0, nested);
        Assert.Equal(1, completed);
        render(3);
        Assert.Equal(3, completed);
    }

    [Fact]
    public void AnInterruptedFrameReleasesTheHandler()
    {
        bool recovered = false;
        var render = AppWindow.CreateSilkFrameHandler(delta =>
        {
            if (delta == 1) throw new InvalidOperationException();
            recovered = true;
        });

        Assert.Throws<InvalidOperationException>(() => render(1));
        render(2);
        Assert.True(recovered);
    }
}
