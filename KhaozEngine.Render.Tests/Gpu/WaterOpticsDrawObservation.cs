using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

internal sealed record WaterOpticsDrawObservation(long FrameIndex, RendererKind? Renderer, int PlaneCount,
    byte[]? CpuConstants)
{
    internal static WaterOpticsDrawObservation Observe(Scene3D scene, RecordingGpuCommandList? commands, int planeCount)
    {
        long frame = scene.CurrentFrameView.FrameIndex;
        RendererKind? renderer = scene.LastFrameRenderer;
        if (renderer == RendererKind.Native)
            return new(frame, renderer, planeCount, scene.LastNativeFramePacket.ToArray());

        var upload = commands?.Uploads.LastOrDefault(upload => upload.Data is not null);
        return new(frame, renderer, planeCount, upload?.Data);
    }
}
