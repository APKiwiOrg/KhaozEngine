using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render2D.Internal;

internal sealed class NativeCanvasLease : IDisposable
{
    private readonly record struct Output(GpuPixelFormat Colour, GpuPixelFormat? Depth, int RecordingThread);

    private sealed class Entry(NativeCanvas canvas)
    {
        internal NativeCanvas Canvas { get; } = canvas;
        internal int Owners { get; set; }
    }

    private static readonly ConditionalWeakTable<IGpuDevice, Dictionary<Output, Entry>> Devices = new();

    private readonly Dictionary<Output, Entry> _entries;
    private readonly Output _output;
    private Entry? _entry;

    private NativeCanvasLease(Dictionary<Output, Entry> entries, Output output, Entry entry)
    {
        _entries = entries;
        _output = output;
        _entry = entry;
    }

    internal NativeCanvas Canvas => _entry!.Canvas;

    internal static NativeCanvasLease Borrow(IGpuDevice device, GpuOutputDescription outputs)
    {
        var entries = Devices.GetOrCreateValue(device);
        var output = new Output(outputs.Colour[0], outputs.Depth, Environment.CurrentManagedThreadId);
        lock (entries)
        {
            if (!entries.TryGetValue(output, out Entry? entry))
                entries.Add(output, entry = new Entry(new NativeCanvas(device)));
            entry.Owners++;
            return new NativeCanvasLease(entries, output, entry);
        }
    }

    public void Dispose()
    {
        lock (_entries)
        {
            if (_entry is not { } entry) return;
            _entry = null;
            if (--entry.Owners != 0) return;
            _entries.Remove(_output);
            entry.Canvas.Dispose();
        }
    }
}
