using System;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_metal_namespace;
using static KhaozEngine.Native.Interop.khaoz_gpu_resource_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;

namespace KhaozEngine.Native.Interop;

internal static unsafe class NativeGpuShader
{
    internal static khaoz_gpu_shader_binding_v2 Binding(uint set, uint slot, khaoz_gpu_resource_kind kind,
        uint stages, uint metalIndex)
        => new()
        {
            size = (uint)sizeof(khaoz_gpu_shader_binding_v2),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            set = set,
            binding = slot,
            kind = (uint)kind,
            stages = stages,
            metal_index = metalIndex,
            metal_namespace = (uint)(kind switch
            {
                KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY or KHAOZ_GPU_RESOURCE_TEXTURE_READ_WRITE => KHAOZ_GPU_METAL_NAMESPACE_TEXTURE,
                KHAOZ_GPU_RESOURCE_SAMPLER => KHAOZ_GPU_METAL_NAMESPACE_SAMPLER,
                _ => KHAOZ_GPU_METAL_NAMESPACE_BUFFER,
            }),
        };

    internal static khaoz_gpu_shader_payload Payload(khaoz_gpu_shader_stage stage, khaoz_gpu_shader_payload_kind kind,
        byte* bytes, uint length, byte* entry, uint entryLength, bool preciseMath)
        => new()
        {
            size = (uint)sizeof(khaoz_gpu_shader_payload),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            stage = (uint)stage,
            kind = (uint)kind,
            bytes = bytes,
            byte_count = length,
            entry_point = (sbyte*)entry,
            entry_point_bytes = entryLength,
            precise_math = preciseMath ? 1u : 0u,
        };

    internal static (int Status, ulong Handle, khaoz_gpu_refusal Refusal) CreateCompute(ulong device,
        khaoz_gpu_shader_payload_kind kind, ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> entry,
        ReadOnlySpan<khaoz_gpu_shader_binding_v2> bindings, (uint X, uint Y, uint Z) workgroup, bool preciseMath)
    {
        fixed (byte* data = bytes, name = entry)
        fixed (khaoz_gpu_shader_binding_v2* rows = bindings)
        {
            var payload = Payload(KHAOZ_GPU_SHADER_COMPUTE, kind, data, (uint)bytes.Length, name, (uint)entry.Length, preciseMath);
            var description = new khaoz_gpu_compute_program_desc
            {
                size = (uint)sizeof(khaoz_gpu_compute_program_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                shader = &payload,
                bindings = rows,
                binding_count = (uint)bindings.Length,
                workgroup_x = workgroup.X,
                workgroup_y = workgroup.Y,
                workgroup_z = workgroup.Z,
            };
            ulong handle = 0;
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_compute_program_create(device, &description, &handle, &refusal);
            return (status, handle, refusal);
        }
    }

    internal readonly ref struct StageCode(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> entry, bool preciseMath)
    {
        internal ReadOnlySpan<byte> Bytes { get; } = bytes;
        internal ReadOnlySpan<byte> Entry { get; } = entry;
        internal bool PreciseMath { get; } = preciseMath;
    }

    internal static (int Status, ulong Handle, khaoz_gpu_refusal Refusal) CreateGraphics(ulong device,
        khaoz_gpu_shader_payload_kind kind, StageCode vertex, StageCode fragment,
        ReadOnlySpan<khaoz_gpu_shader_binding_v2> bindings)
    {
        fixed (byte* vertexData = vertex.Bytes, vertexName = vertex.Entry,
            fragmentData = fragment.Bytes, fragmentName = fragment.Entry)
        fixed (khaoz_gpu_shader_binding_v2* rows = bindings)
        {
            var vertexPayload = Payload(KHAOZ_GPU_SHADER_VERTEX, kind, vertexData, (uint)vertex.Bytes.Length,
                vertexName, (uint)vertex.Entry.Length, vertex.PreciseMath);
            var fragmentPayload = Payload(KHAOZ_GPU_SHADER_FRAGMENT, kind, fragmentData, (uint)fragment.Bytes.Length,
                fragmentName, (uint)fragment.Entry.Length, fragment.PreciseMath);
            var description = new khaoz_gpu_graphics_program_desc
            {
                size = (uint)sizeof(khaoz_gpu_graphics_program_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                vertex = &vertexPayload,
                fragment = &fragmentPayload,
                bindings = rows,
                binding_count = (uint)bindings.Length,
            };
            ulong handle = 0;
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_graphics_program_create(device, &description, &handle, &refusal);
            return (status, handle, refusal);
        }
    }
}
