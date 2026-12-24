using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Diagnostics;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A pass observer that records nothing, so only the scene's own response to being observed remains.</summary>
internal sealed class IdlePassObserver : IRenderPassObserver
{
    public void BeginPass(IGpuCommandList commands, RenderPassKey key) { }
    public void EndPass(IGpuCommandList commands, RenderPassKey key) { }
    public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
    public void BeginCpuPhase(string id) { }
    public void EndCpuPhase(string id) { }
}
