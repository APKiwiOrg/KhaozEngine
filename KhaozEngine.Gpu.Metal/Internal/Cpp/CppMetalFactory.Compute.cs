using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    internal const string ComputePipelineLabel = "A native Metal compute pipeline";

    public IGpuComputeShader CreateComputeShader(GpuComputeProgram program)
    {
        const string command = nameof(CreateComputeShader);
        ulong owner = device.RequireHandle();
        ArgumentNullException.ThrowIfNull(program);
        GpuShaderRequestObservation.Observe(device.Backend, program);
        MetalShaderIndexTable table = MetalShaderIndexTable.FromComputeEntries(program.Bindings, program.Id);
        var bindings = new khaoz_gpu_shader_binding_v2[program.Bindings.Count];
        for (int i = 0; i < bindings.Length; i++)
        {
            GpuShaderBinding row = program.Bindings[i];
            bindings[i] = NativeGpuShader.Binding((uint)row.Set, (uint)row.Binding, (khaoz_gpu_resource_kind)row.Kind,
                (uint)GpuShaderStages.Compute, (uint)row.MetalIndex);
        }

        var code = Stage(program.Compute, program.PreciseMath);
        var workgroup = (program.ThreadGroupSizeX, program.ThreadGroupSizeY, program.ThreadGroupSizeZ);
        var (status, handle, refusal) = NativeGpuShader.CreateCompute(owner, KHAOZ_GPU_SHADER_PAYLOAD_MSL,
            code.Bytes, code.Entry, bindings, workgroup, code.PreciseMath);
        if (status != 0)
        {
            string message = NativeGpuApi.Message(command);
            var error = NativeGpuShaderRefusal.TranslateMetalStage(in refusal, message, program.Id, program.Compute.EntryPoint)
                ?? NativeGpuShaderRefusal.Translate(in refusal, message, nameof(program));
            if (error is not null) throw error;
            CppMetalCall.Check(status, in refusal, command, nameof(program), "compute shader");
        }

        var evidence = MetalBundledProgram.Evidence(program, device.FrozenDiagnosticConfiguration, !code.PreciseMath);
        return new CppMetalComputeShader(device, handle, program, table, evidence);
    }

    public IGpuComputePipeline CreateComputePipeline(in GpuComputePipelineDescription d)
    {
        const string command = nameof(CreateComputePipeline);
        ulong owner = device.RequireHandle();
        var shader = RequireResource<CppMetalComputeShader>(d.Shader, "description", "compute shader", command);
        ulong program = shader.RequireOwner(device, command, "description");
        var declared = d.ResourceLayouts ?? [];
        var handles = new ulong[declared.Length];
        var descriptions = new GpuResourceLayoutDescription[declared.Length];
        for (int i = 0; i < handles.Length; i++)
        {
            var layout = RequireResource<CppMetalLayout>(declared[i], "description", "resource layout", command);
            handles[i] = layout.RequireOwner(device, command, "description");
            descriptions[i] = layout.Description;
        }

        GpuShaderBindingCheck.RequireMatches(shader.Program, descriptions);
        shader.Table.RequireLayoutShape(descriptions, ComputePipelineLabel);
        string identityLayout = MetalPipelineIdentity.LayoutDescriptions(descriptions);
        var (x, y, z) = (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ);
        var construction = new MetalPipelineDiagnostics([shader.Evidence],
            MetalPipelineIdentity.Compute(shader.Evidence, identityLayout, x, y, z), identityLayout, x: x, y: y, z: z);
        var (status, pipeline, refusal) = NativeGpuCompute.CreatePipeline(owner, program, handles);
        if (status != 0)
        {
            string message = NativeGpuApi.Message(command);
            if ((khaoz_gpu_reason)refusal.reason == khaoz_gpu_reason.KHAOZ_GPU_REASON_DRIVER)
                MetalShaderNativeValidation.RequireComputePipelineAvailable(false, refusal.invalid_value != 0 ? message : null);
            var error = NativeGpuShaderRefusal.TranslateMetalBinding(in refusal, message, "description")
                ?? NativeGpuShaderRefusal.Translate(in refusal, message, "description");
            if (error is not null) throw error;
            CppMetalCall.Check(status, in refusal, command, "description", "compute pipeline");
        }

        return new CppMetalComputePipeline(device, pipeline, shader, construction);
    }
}

internal sealed class CppMetalComputeShader(CppMetalDevice owner, ulong handle, GpuComputeProgram program,
    MetalShaderIndexTable table, MetalShaderEvidence evidence) : CppMetalResource(owner, handle, "compute shader"), IGpuComputeShader
{
    internal GpuComputeProgram Program { get; } = program;
    internal MetalShaderIndexTable Table { get; } = table;
    internal MetalShaderEvidence Evidence { get; } = evidence;
    public uint ThreadGroupSizeX => Program.ThreadGroupSizeX;
    public uint ThreadGroupSizeY => Program.ThreadGroupSizeY;
    public uint ThreadGroupSizeZ => Program.ThreadGroupSizeZ;
}

internal sealed class CppMetalComputePipeline(CppMetalDevice owner, ulong handle, CppMetalComputeShader shader,
    MetalPipelineDiagnostics diagnostics)
    : CppMetalDiagnosticPipeline(owner, handle, "compute pipeline", shader, diagnostics, compute: true), IGpuComputePipeline;
