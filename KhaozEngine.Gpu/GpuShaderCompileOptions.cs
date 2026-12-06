namespace KhaozEngine.Gpu
{
    /// <summary>Per-stage native arithmetic policy carried by compiled shader programs.</summary>
    public readonly record struct GpuShaderCompileOptions(bool PreciseMath = false);
}
