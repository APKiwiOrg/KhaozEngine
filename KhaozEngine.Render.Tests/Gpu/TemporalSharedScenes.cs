using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One device for a test class, and the scene of the follow walk it draws now, restarted for each picture.</summary>
public sealed class TemporalSharedScenes : IDisposable
{
    GpuDeviceContext? _gpu;
    FollowWalk? _walk;
    TemporalFixture? _scene;

    /// <summary>The device of the class, a new one after the last was lost.</summary>
    internal IGpuDevice Device
    {
        get
        {
            if (_gpu?.GpuDevice.Diagnostics.IsDeviceLost == true) Drop();
            return (_gpu ??= GpuDeviceContext.CreateHeadless()).GpuDevice;
        }
    }

    /// <summary>The scene of <paramref name="walk"/> with no history, a new one when another walk was drawn last.</summary>
    internal TemporalFixture Start(FollowWalk walk)
    {
        if (ReferenceEquals(walk, _walk))
        {
            _scene!.Restart();
            return _scene;
        }
        DropScene();
        _scene = walk.CreateScene(Device);
        // Only Metal was shown to draw the same pictures without these waits.
        _scene.WaitsForUnreadFrames = Device.Backend != GpuBackendKind.MetalNative;
        _walk = walk;
        return _scene;
    }

    /// <summary>Closes the scene and the device. The next picture starts on new ones.</summary>
    internal void Drop()
    {
        DropScene();
        _gpu?.Dispose();
        _gpu = null;
    }

    void DropScene()
    {
        _scene?.Dispose();
        (_scene, _walk) = (null, null);
    }

    public void Dispose() => Drop();
}
