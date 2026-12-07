using System;
using System.Collections.Immutable;
using System.Text;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    public IGpuShaderSet CreateShaders(GpuShaderProgram program)
    {
        const string command = nameof(CreateShaders);
        ulong owner = device.RequireHandle();
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(device.Backend, program);
        MetalShaderIndexTable table = MetalShaderIndexTable.FromEntries(program.Bindings, program.Id);
        // Bundles declare logical slots. Metal pipeline reflection resolves their active stages.
        var bindings = new khaoz_gpu_shader_binding_v2[program.Bindings.Count];
        for (int i = 0; i < bindings.Length; i++)
        {
            GpuShaderBinding row = program.Bindings[i];
            bindings[i] = NativeGpuShader.Binding((uint)row.Set, (uint)row.Binding, (khaoz_gpu_resource_kind)row.Kind,
                (uint)(GpuShaderStages.Vertex | GpuShaderStages.Fragment), (uint)row.MetalIndex);
        }

        var vertex = Stage(program.Vertex, program.VertexPreciseMath);
        var fragment = Stage(program.Fragment, false);
        var (status, handle, refusal) = NativeGpuShader.CreateGraphics(owner, KHAOZ_GPU_SHADER_PAYLOAD_MSL,
            vertex, fragment, bindings);
        if (status != 0)
        {
            string message = NativeGpuApi.Message(command);
            if (NativeGpuShaderRefusal.TranslateMetalGraphics(in refusal, message, program) is { } apple)
                throw apple;
            if (NativeGpuShaderRefusal.Translate(in refusal, message, nameof(program)) is { } translated)
                throw translated;
            CppMetalCall.Check(status, in refusal, command, nameof(program));
        }
        return new CppMetalShaderSet(device, handle, program, table,
            [.. MetalBundledProgram.Evidence(program, device.FrozenDiagnosticConfiguration)]);
    }

    static NativeGpuShader.StageCode Stage(GpuShaderStageCode stage, bool precise)
        => new(Encoding.UTF8.GetBytes(stage.Msl), Encoding.UTF8.GetBytes(stage.EntryPoint), precise);
}

internal sealed class CppMetalShaderSet(CppMetalDevice owner, ulong handle, GpuShaderProgram program,
    MetalShaderIndexTable table, ImmutableArray<MetalShaderEvidence> evidence)
    : CppMetalResource(owner, handle, "shader set"), IGpuShaderSetProgram
{
    internal GpuShaderProgram Program { get; } = program;
    GpuShaderProgram? IGpuShaderSetProgram.Program => Program;
    internal MetalShaderIndexTable Table { get; } = table;
    internal ImmutableArray<MetalShaderEvidence> Evidence { get; } = evidence;

    public void EnsureCompilationReady() => _ = RequireHandle(nameof(EnsureCompilationReady));
}
