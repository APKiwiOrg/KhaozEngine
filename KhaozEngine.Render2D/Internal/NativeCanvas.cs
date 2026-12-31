using System;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_backend;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_payload_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_shader_stage;

namespace KhaozEngine.Render2D.Internal;

internal sealed class CanvasException(int status, khaoz_canvas_refusal refusal, string? message = null)
    : InvalidOperationException(message ?? NativeGpuApi.Message("Record native canvas"))
{
    internal int Status { get; } = status;
    internal khaoz_canvas_reason Reason { get; } = (khaoz_canvas_reason)refusal.reason;
    internal uint Row { get; } = refusal.row;
    internal khaoz_gpu_reason GpuReason { get; } = (khaoz_gpu_reason)refusal.gpu.reason;
}

internal sealed unsafe class NativeCanvas : IDisposable
{
    static readonly Lazy<GpuShaderBundle> Bundle = new(() => GpuShaderBundle.FromAssembly(typeof(NativeCanvas).Assembly));

    readonly IGpuDevice _device;
    ulong _token;

    internal NativeCanvas(IGpuDevice device)
    {
        _device = device;
        var backend = device.Backend switch
        {
            GpuBackendKind.MetalNative => KHAOZ_GPU_BACKEND_METAL,
            GpuBackendKind.VulkanNative => KHAOZ_GPU_BACKEND_VULKAN,
            _ => throw new ArgumentException("The canvas needs a native GPU device.", nameof(device)),
        };
        var desc = new khaoz_canvas_desc
        {
            size = (uint)sizeof(khaoz_canvas_desc),
            version = KHAOZ_CANVAS_DESCRIPTOR_VERSION,
            device = Token(device),
            backend = (uint)backend,
        };
        ulong token;
        khaoz_canvas_refusal refusal;
        Check(khaoz_canvas_create(&desc, &token, &refusal), refusal);
        _token = token;
        try
        {
            Register(backend == KHAOZ_GPU_BACKEND_METAL ? KHAOZ_GPU_SHADER_PAYLOAD_MSL : KHAOZ_GPU_SHADER_PAYLOAD_SPIRV);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void Register(khaoz_gpu_shader_payload_kind format)
    {
        Register(format, Bundle.Value.Get("canvas"));
        Register(format, Bundle.Value.Get("canvas", "short"));
        Register(format, Bundle.Value.Get("canvas", "compact"));
    }

    void Register(khaoz_gpu_shader_payload_kind format, GpuShaderProgram program)
    {
        using var pins = new NativeBundleProgramPins(format);
        var vertex = pins.Stage(KHAOZ_GPU_SHADER_VERTEX, program.Vertex, program.VertexPreciseMath);
        var fragment = pins.Stage(KHAOZ_GPU_SHADER_FRAGMENT, program.Fragment, false);
        var record = pins.Record(program.Id, program.Variant, program.Bindings, GpuShaderStages.Vertex | GpuShaderStages.Fragment);
        record.vertex = &vertex;
        record.fragment = &fragment;
        var table = new khaoz_render_program_table
        {
            size = (uint)sizeof(khaoz_render_program_table),
            version = KHAOZ_RENDER_DESCRIPTOR_VERSION,
            programs = &record,
            program_count = 1,
            payload_kind = (uint)format,
        };
        khaoz_render_program_refusal refusal;
        int status = khaoz_canvas_register_programs(_token, &table, &refusal);
        if (status != 0)
            throw new InvalidOperationException(NativeGpuApi.Message("Register native canvas program"));
    }

    internal khaoz_canvas_result Record(IGpuCommandList commands, IGpuFramebuffer framebuffer, CanvasRows rows, bool exact = false)
        => Record(commands, framebuffer, rows.Written, rows.Tables.Fills, rows.Tables.Pictures, rows.Tables.Texts,
            rows.Tables.Units, exact);

    internal khaoz_canvas_result Record(IGpuCommandList commands, IGpuFramebuffer framebuffer,
        ReadOnlySpan<khaoz_canvas_row> rows, ReadOnlySpan<khaoz_canvas_fill> fills = default,
        ReadOnlySpan<khaoz_canvas_picture> pictures = default, ReadOnlySpan<khaoz_canvas_text> texts = default,
        ReadOnlySpan<char> units = default, bool exact = false)
    {
        ObjectDisposedException.ThrowIf(_token == 0, this);
        fixed (khaoz_canvas_row* data = rows)
        fixed (khaoz_canvas_fill* fillsData = fills)
        fixed (khaoz_canvas_picture* picturesData = pictures)
        fixed (khaoz_canvas_text* textsData = texts)
        fixed (char* unitsData = units)
        {
            var desc = new khaoz_canvas_record_desc
            {
                size = (uint)sizeof(khaoz_canvas_record_desc),
                version = KHAOZ_CANVAS_DESCRIPTOR_VERSION,
                commands = Token(commands),
                framebuffer = Token(framebuffer),
                width = framebuffer.Width,
                height = framebuffer.Height,
                rows = data,
                row_count = (uint)rows.Length,
                fills = fillsData,
                fill_count = (uint)fills.Length,
                pictures = picturesData,
                picture_count = (uint)pictures.Length,
                texts = textsData,
                text_count = (uint)texts.Length,
                units = (ushort*)unitsData,
                unit_count = (uint)units.Length,
                exact = exact ? 1u : 0u,
            };
            khaoz_canvas_result result;
            khaoz_canvas_refusal refusal;
            int status = khaoz_canvas_record(_token, &desc, &result, &refusal);
            GC.KeepAlive(commands);
            GC.KeepAlive(framebuffer);
            GC.KeepAlive(_device);
            Check(status, refusal);
            return result;
        }
    }

    public void Dispose()
    {
        if (_token == 0) return;
        khaoz_canvas_refusal refusal;
        Check(khaoz_canvas_destroy(_token, &refusal), refusal);
        _token = 0;
        GC.KeepAlive(_device);
    }

    static void Check(int status, khaoz_canvas_refusal refusal)
    {
        if (status != 0) throw new CanvasException(status, refusal);
    }

    internal static ulong Token(object gpu) => (gpu as INativeGpuToken)?.NativeToken ?? 0;
}
