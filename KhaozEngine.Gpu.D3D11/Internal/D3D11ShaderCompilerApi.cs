using System.Runtime.Versioning;
using Vortice.Direct3D11;

namespace KhaozEngine.Gpu.D3D11.Internal;

[SupportedOSPlatform("windows")]
internal sealed class D3D11ShaderCompilerApi(ID3D11Device device) : ID3D11ShaderCompilerApi
{
    public ID3D11ShaderBuildApi Compilation { get; } = new BuildApi();
    public D3D11CompiledCompute Compute(GpuComputeProgram program, uint flags, D3D11DxbcCache? cache)
        => Compilation.Compute(program, flags, cache);

    public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache)
        => Compilation.Program(program, flags, cache);

    sealed class BuildApi : ID3D11ShaderBuildApi
    {
        public D3D11CompiledCompute Compute(GpuComputeProgram program, uint flags, D3D11DxbcCache? dxbc)
            => D3D11ShaderBuild.Compute(program, flags, dxbc);
        public D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? dxbc)
            => D3D11ShaderBuild.Program(program, flags, dxbc);
    }
    public object CreateShader(byte[] dxbc, D3D11ShaderStage stage) => stage switch
    {
        D3D11ShaderStage.Vertex => device.CreateVertexShader(dxbc),
        D3D11ShaderStage.Fragment => device.CreatePixelShader(dxbc),
        D3D11ShaderStage.Compute => device.CreateComputeShader(dxbc),
        _ => throw new System.ArgumentOutOfRangeException(nameof(stage))
    };
}
