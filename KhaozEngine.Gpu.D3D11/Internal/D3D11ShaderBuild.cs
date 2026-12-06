using System;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>The DXBC of one compiled graphics program, both stages.</summary>
    /// <param name="VertexDxbc">The vertex module.</param>
    /// <param name="FragmentDxbc">The fragment (pixel) module.</param>
    internal readonly record struct D3D11CompiledPair(byte[] VertexDxbc, byte[] FragmentDxbc);

    /// <summary>A compiled compute kernel's DXBC and its declared workgroup size.</summary>
    internal readonly record struct D3D11CompiledCompute(
        byte[] Dxbc, uint ThreadGroupSizeX, uint ThreadGroupSizeY, uint ThreadGroupSizeZ);

    /// <summary>Compiles bundled HLSL to DXBC without creating a device or a native shader.</summary>
    [SupportedOSPlatform("windows")]
    internal static class D3D11ShaderBuild
    {
        /// <summary>Compiles bundled graphics stages to DXBC and validates the vertex signature.</summary>
        internal static D3D11CompiledPair Program(GpuShaderProgram program, uint flags, D3D11DxbcCache? cache)
        {
            ArgumentNullException.ThrowIfNull(program);
            var options = new GpuShaderCompileOptions(program.VertexPreciseMath);
            string tag = program.Variant.Length == 0 ? program.Id : program.Id + "/" + program.Variant;
            byte[] vertexDxbc = BundledStage(program.Vertex, D3D11ShaderStage.Vertex, flags, options, cache, tag);
            byte[] fragmentDxbc = BundledStage(program.Fragment, D3D11ShaderStage.Fragment, flags, options, cache, tag);
            D3D11ShaderSignature.RequireContiguousUserSemantics(D3D11Fxc.ReflectVertexInputs(vertexDxbc, tag), tag);
            return new D3D11CompiledPair(vertexDxbc, fragmentDxbc);
        }

        /// <summary>Compiles a bundled compute stage's HLSL with its named entry and declared workgroup size.</summary>
        internal static D3D11CompiledCompute Compute(GpuComputeProgram program, uint flags, D3D11DxbcCache? cache)
        {
            ArgumentNullException.ThrowIfNull(program);
            string tag = program.Variant.Length == 0 ? program.Id : program.Id + "/" + program.Variant;
            byte[] dxbc = BundledStage(program.Compute, D3D11ShaderStage.Compute, flags, new(program.PreciseMath), cache, tag);
            return new D3D11CompiledCompute(dxbc, program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
        }

        static byte[] BundledStage(GpuShaderStageCode code, D3D11ShaderStage stage, uint flags,
            GpuShaderCompileOptions options, D3D11DxbcCache? cache, string tag)
        {
            string key = D3D11ShaderKey.ForBundle(stage, flags, options, code.EntryPoint, code.Hlsl);
            byte[]? cached = cache?.TryRead(key);
            if (cached is not null)
            {
                D3D11ShaderCompileDiagnostics.RecordCacheHit(key, tag, stage);
                return cached;
            }
            string label = tag + (stage switch
            {
                D3D11ShaderStage.Vertex => " [vertex]",
                D3D11ShaderStage.Fragment => " [fragment]",
                D3D11ShaderStage.Compute => " [compute]",
                _ => throw new ArgumentOutOfRangeException(nameof(stage)),
            });
            return CompileAndCache(code.Hlsl, stage, D3D11ShaderCompileFlags.For(stage, flags, options), cache, key, label, code.EntryPoint);
        }

        static byte[] CompileAndCache(string hlsl, D3D11ShaderStage stage, uint flags, D3D11DxbcCache? cache,
            string key, string label, string entryPoint)
        {
            byte[] dxbc;
            string profile = D3D11ShaderProfile.For(stage);
            using (D3D11ShaderCompileDiagnostics.MeasureCompile(key, label, stage, hlsl, profile, flags, entryPoint))
                dxbc = D3D11Fxc.Compile(hlsl, profile, flags, label, entryPoint);
            cache?.TryWrite(key, dxbc);   // best effort by contract: a cache that cannot be written is a slower start
            return dxbc;
        }
    }
}
