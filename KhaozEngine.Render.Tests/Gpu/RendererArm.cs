using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The renderer of a theory row, because xUnit needs public parameter types and the engine's own is internal.</summary>
public enum RendererArm
{
    Managed = (int)RendererKind.Managed,
    Native = (int)RendererKind.Native,
}
