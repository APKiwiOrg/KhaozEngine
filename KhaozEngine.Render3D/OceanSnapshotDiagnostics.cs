using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

internal abstract class OceanSnapshotDiagnostics
{
    [ThreadStatic]
    internal static OceanSnapshotDiagnostics? Current;

    internal abstract void Upload(string name, ReadOnlySpan<byte> bytes);
    internal abstract void SpectrumFacts(ReadOnlySpan<float> tiles, ReadOnlySpan<float> slopes,
        ReadOnlySpan<float> meanWaveNumbers, float significantHeight);
    internal abstract void Submitted(Scene3D scene, int frame);
    internal abstract void Delivered(Scene3D scene, IGpuDevice device, IGpuTexture target, byte[] pixels);
}

public sealed partial class Scene3D
{
    internal IGpuTexture ManagedSnapshotDepth => ManagedOnly()._res.DepthStencil;
    internal IGpuBuffer? ManagedSnapshotSpectrum => ManagedOnly()._water.SnapshotSpectrum;
}
