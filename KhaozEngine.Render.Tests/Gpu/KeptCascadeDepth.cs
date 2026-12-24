using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Diagnostics;

namespace KhaozEngine.Tests.Gpu;

/// <summary>An idle observer, for which the managed renderer keeps the working depth of its cascades.</summary>
internal sealed class KeptCascadeDepth : IRenderPassObserver
{
    // Without an observer managed discards that depth when it uploads the slots of GPU skins inside the pass, so the skins
    // are tested against undefined values. MoltenVK then loses their shadows and Metal draws them over nearer casters.
    internal static void Enable(Scene3D scene) => scene.PassObserver = new KeptCascadeDepth();

    public void BeginPass(IGpuCommandList commands, RenderPassKey key) { }
    public void EndPass(IGpuCommandList commands, RenderPassKey key) { }
    public void SkipPass(IGpuCommandList commands, RenderPassKey key) { }
    public void BeginCpuPhase(string id) { }
    public void EndCpuPhase(string id) { }
}
