using System;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal readonly ref struct NativeDebugEffects(ReadOnlySpan<FillRenderer.FillVertex> fills,
    ReadOnlySpan<LineRenderer.LineVertex> depthLines, NativeBillboards billboards = default)
{
    internal ReadOnlySpan<FillRenderer.FillVertex> Fills { get; } = fills;
    internal ReadOnlySpan<LineRenderer.LineVertex> DepthLines { get; } = depthLines;
    internal NativeBillboards Billboards { get; } = billboards;
}
