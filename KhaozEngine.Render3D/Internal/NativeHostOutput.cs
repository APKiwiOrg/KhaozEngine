using System;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed class NativeHostOutput(GpuOutputDescription output)
{
    private readonly GpuPixelFormat[] _colors = output.Colour is { } colors ? (GpuPixelFormat[])colors.Clone() : [];
    private readonly GpuPixelFormat? _depth = output.Depth;
    private readonly int _samples = output.SampleCount;

    internal void Declare(ref khaoz_render_renderer_desc descriptor)
    {
        descriptor.host_color_count = (uint)_colors.Length;
        descriptor.host_depth_format = Format(_depth);
        descriptor.host_sample_count = (uint)_samples;
        for (int i = 0; i < Math.Min(_colors.Length, (int)KhaozNative.KHAOZ_RENDER_MAX_HOST_COLORS); i++)
            descriptor.host_color_formats[i] = (uint)_colors[i];
    }

    internal Mismatch? Compare(GpuOutputDescription actual)
    {
        if (_samples != actual.SampleCount)
            return new(NativeRendererHostTargetField.SampleCount, (uint)_samples, (uint)actual.SampleCount);
        if (_depth != actual.Depth)
            return new(NativeRendererHostTargetField.DepthFormat, Format(_depth), Format(actual.Depth));

        ReadOnlySpan<GpuPixelFormat> colors = actual.Colour;
        if (_colors.Length != colors.Length)
            return new(NativeRendererHostTargetField.ColorCount, (uint)_colors.Length, (uint)colors.Length);
        for (int i = 0; i < colors.Length; i++)
            if (_colors[i] != colors[i])
                return new(NativeRendererHostTargetField.ColorFormat, (uint)_colors[i], (uint)colors[i], i);
        return null;
    }

    private static uint Format(GpuPixelFormat? format) =>
        format is { } value ? (uint)value : KhaozNative.KHAOZ_RENDER_NO_DEPTH;

    internal readonly record struct Mismatch(NativeRendererHostTargetField Field, uint Expected, uint Actual,
        int? ColorAttachment = null);
}
