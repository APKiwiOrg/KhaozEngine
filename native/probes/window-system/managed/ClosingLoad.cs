using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;

namespace KhaozEngine.Probes.VulkanWindow;

/// <summary>Keeps the GPU busy while an SDL window closes, and watches the closing frame's own submission.</summary>
sealed class ClosingLoad(IGpuDevice device) : IFrameCaptureTap
{
    // The C++ close refuses to wait more than a second for submitted work, so the copies must finish well inside it.
    const uint BufferBytes = 64 << 20;
    const int Copies = 32;
    readonly IGpuFence _frame = device.Factory.CreateFence();
    readonly IGpuFence _copies = device.Factory.CreateFence();
    readonly IGpuBuffer _source = device.Factory.CreateBuffer(new(BufferBytes, GpuBufferUsage.VertexBuffer));
    readonly IGpuBuffer _target = device.Factory.CreateBuffer(new(BufferBytes, GpuBufferUsage.VertexBuffer));
    readonly IGpuCommandList _commands = device.Factory.CreateCommandList();

    internal bool WatchesFrame { get; set; }
    internal bool FrameFinished => _frame.Signaled;

    internal IGpuFence Submit()
    {
        _commands.Begin();
        for (int i = 0; i < Copies; ++i) _commands.CopyBuffer(_source, 0, _target, 0, BufferBytes);
        _commands.End();
        device.Submit(_commands, _copies);
        return _copies;
    }

    public void Record(FrameCaptureContext context)
    {
        if (WatchesFrame) context.SignalOnSubmit(_frame);
    }

    public void AfterSubmit(FrameCaptureContext context) { }

    public void Detach(Action<IDisposable> retire)
    {
        foreach (IDisposable resource in (IDisposable[])[_commands, _source, _target, _frame, _copies]) retire(resource);
    }
}
