using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;

namespace KhaozEngine.Render2D.Internal;

internal sealed unsafe class NativeBundleProgramPins(khaoz_gpu_shader_payload_kind format) : IDisposable
{
    static readonly byte[] SpirvEntry = "main"u8.ToArray();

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
