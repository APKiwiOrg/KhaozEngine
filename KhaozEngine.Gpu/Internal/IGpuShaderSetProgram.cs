namespace KhaozEngine.Gpu.Internal;

internal interface IGpuShaderSetProgram : IGpuShaderSet
{
    /// <summary>The bundled program retained by the shader set, or null for raw shader input.</summary>
    GpuShaderProgram? Program { get; }
}
