using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_backend;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;
using static KhaozEngine.Native.Interop.khaoz_render_program_options;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct NativeBundleProgramResult(string Id, string Variant, ulong Program,
    khaoz_render_reason Reason, int GpuStatus, khaoz_gpu_reason GpuReason);

internal sealed class NativeProgramRegistrationException(int status, khaoz_render_program_refusal refusal,
    string? id, string? variant) : InvalidOperationException(NativeGpuApi.Message("Register renderer programs"))
{
    internal int Status { get; } = status;
    internal khaoz_render_reason Reason { get; } = (khaoz_render_reason)refusal.render.reason;
    internal ulong Device { get; } = refusal.render.device;
    internal ulong Renderer { get; } = refusal.render.renderer;
    internal uint ProgramIndex { get; } = refusal.program_index;
    internal string? Id { get; } = id;
    internal string? Variant { get; } = variant;
}

internal static unsafe class NativeBundlePrograms
{
    static readonly byte[] SpirvEntry = "main"u8.ToArray();

    internal static khaoz_gpu_backend DeclaredBackend(GpuBackendKind backend) => backend switch
    {
        GpuBackendKind.VulkanNative => KHAOZ_GPU_BACKEND_VULKAN,
        GpuBackendKind.MetalNative => KHAOZ_GPU_BACKEND_METAL,
        _ => throw new NativeRendererException(NativeRendererRefusal.ProviderNotNative,
            "The backend has no native renderer shader format.") { Backend = backend },
    };

    internal static NativeBundleProgramResult[] Register(ulong renderer, GpuBackendKind backend, bool eager = false)
    {
        var payload = DeclaredBackend(backend) == KHAOZ_GPU_BACKEND_VULKAN
            ? KHAOZ_GPU_SHADER_PAYLOAD_SPIRV : KHAOZ_GPU_SHADER_PAYLOAD_MSL;
        var bundle = (GpuShaderBundle)Render3DShaderBundle.Source;
        var records = new khaoz_render_program_record[bundle.Programs.Count + bundle.ComputePrograms.Count];
        var stages = new khaoz_gpu_shader_payload[2 * bundle.Programs.Count + bundle.ComputePrograms.Count];
        var results = new khaoz_render_program_result[eager ? records.Length : 0];
        using var pins = new ProgramPins(payload);
        fixed (khaoz_gpu_shader_payload* stageData = stages)
        fixed (khaoz_render_program_record* recordData = records)
        fixed (khaoz_render_program_result* resultData = results)
        {
            int row = 0;
            int stage = 0;
            foreach (var program in bundle.Programs)
            {
                stageData[stage] = pins.Stage(KHAOZ_GPU_SHADER_VERTEX, program.Vertex, program.VertexPreciseMath);
                stageData[stage + 1] = pins.Stage(KHAOZ_GPU_SHADER_FRAGMENT, program.Fragment, false);
                var record = pins.Record(program.Id, program.Variant, program.Bindings,
                    GpuShaderStages.Vertex | GpuShaderStages.Fragment);
                record.vertex = stageData + stage;
                record.fragment = stageData + stage + 1;
                recordData[row++] = record;
                stage += 2;
            }
            foreach (var program in bundle.ComputePrograms)
            {
                stageData[stage] = pins.Stage(KHAOZ_GPU_SHADER_COMPUTE, program.Compute, program.PreciseMath);
                var record = pins.Record(program.Id, program.Variant, program.Bindings, GpuShaderStages.Compute);
                record.compute = stageData + stage++;
                record.workgroup_x = program.ThreadGroupSizeX;
                record.workgroup_y = program.ThreadGroupSizeY;
                record.workgroup_z = program.ThreadGroupSizeZ;
                recordData[row++] = record;
            }

            var table = new khaoz_render_program_table
            {
                size = (uint)sizeof(khaoz_render_program_table),
                version = KHAOZ_RENDER_DESCRIPTOR_VERSION,
                programs = recordData,
                program_count = (uint)records.Length,
                payload_kind = (uint)payload,
                options = eager ? (uint)KHAOZ_RENDER_PROGRAM_EAGER : 0,
            };
            khaoz_render_program_refusal refusal;
            int status = khaoz_render_programs_register(renderer, &table, resultData, (uint)results.Length, &refusal);
            if (status != 0)
            {
                var (id, variant) = refusal.program_index < records.Length
                    ? ProgramKey(bundle, (int)refusal.program_index)
                    : ((string?)null, (string?)null);
                throw new NativeProgramRegistrationException(status, refusal, id, variant);
            }
        }

        var registrations = new NativeBundleProgramResult[results.Length];
        for (int index = 0; index < results.Length; index++)
        {
            var (id, variant) = ProgramKey(bundle, index);
            ref var result = ref results[index];
            registrations[index] = new(id, variant, result.program, (khaoz_render_reason)result.refusal.render.reason,
                result.refusal.gpu_status, (khaoz_gpu_reason)result.refusal.gpu_refusal.reason);
        }
        return registrations;
    }

    static (string Id, string Variant) ProgramKey(GpuShaderBundle bundle, int index)
    {
        if (index < bundle.Programs.Count)
        {
            var program = bundle.Programs[index];
            return (program.Id, program.Variant);
        }
        var compute = bundle.ComputePrograms[index - bundle.Programs.Count];
        return (compute.Id, compute.Variant);
    }

    sealed class ProgramPins(khaoz_gpu_shader_payload_kind format) : IDisposable
    {
        readonly List<GCHandle> _pins = [];

        internal khaoz_gpu_shader_payload Stage(khaoz_gpu_shader_stage stage, GpuShaderStageCode code, bool precise)
        {
            byte[] bytes;
            byte[] entry;
            if (format == KHAOZ_GPU_SHADER_PAYLOAD_SPIRV)
            {
                SpirvValidation.RequireLength(code.Spirv.Length);
                bytes = code.Spirv.ToArray();
                if (precise) bytes = SpirvPreciseMath.Declare(bytes);
                entry = SpirvEntry;
            }
            else
            {
                bytes = Encoding.UTF8.GetBytes(code.Msl);
                entry = Encoding.UTF8.GetBytes(code.EntryPoint);
            }

            return NativeGpuShader.Payload(stage, format, Pin(bytes), (uint)bytes.Length,
                Pin(entry), (uint)entry.Length, precise);
        }

        internal khaoz_render_program_record Record(string id, string variant, IReadOnlyList<GpuShaderBinding> bindings,
            GpuShaderStages stages)
        {
            byte[] name = Encoding.UTF8.GetBytes(id);
            byte[] variation = Encoding.UTF8.GetBytes(variant);
            var reflected = new khaoz_gpu_shader_binding_v2[bindings.Count];
            for (int index = 0; index < reflected.Length; index++)
            {
                var row = bindings[index];
                reflected[index] = NativeGpuShader.Binding((uint)row.Set, (uint)row.Binding, (khaoz_gpu_resource_kind)row.Kind,
                    (uint)stages, (uint)row.MetalIndex);
            }
            return new()
            {
                key = new khaoz_render_program_key
                {
                    id = (sbyte*)Pin(name),
                    variant = (sbyte*)Pin(variation),
                    id_bytes = (uint)name.Length,
                    variant_bytes = (uint)variation.Length,
                },
                bindings = Pin(reflected),
                binding_count = (uint)reflected.Length,
            };
        }

        T* Pin<T>(T[] values) where T : unmanaged
        {
            if (values.Length == 0) return null;
            _pins.EnsureCapacity(_pins.Count + 1);
            var pin = GCHandle.Alloc(values, GCHandleType.Pinned);
            _pins.Add(pin);
            return (T*)pin.AddrOfPinnedObject();
        }

        public void Dispose()
        {
            foreach (var pin in _pins)
                pin.Free();
        }
    }
}
