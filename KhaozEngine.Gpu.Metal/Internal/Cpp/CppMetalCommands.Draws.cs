using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalCommands
{
    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set) => SetGraphicsResourceSet(slot, set, 0);

    public void SetGraphicsResourceSet(uint slot, IGpuResourceSet set, uint dynamicOffset)
    {
        const string command = nameof(SetGraphicsResourceSet);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ulong resource = BoundResource<CppMetalSet>(set, nameof(set), "resource set", command);
        if (_bindings.HasSet(slot, resource, dynamicOffset)) return;
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_commands_set_graphics_resource_set(device, list, resource, slot, dynamicOffset, &refusal),
            in refusal, command, nameof(set), "resource set");
        _bindings.NoteSet(slot, resource, dynamicOffset);
    }

    public void SetVertexBuffer(uint slot, IGpuBuffer b) => SetVertexBuffer(slot, b, 0);

    public void SetVertexBuffer(uint slot, IGpuBuffer b, uint offsetBytes)
    {
        const string command = nameof(SetVertexBuffer);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ulong buffer = BoundResource<CppMetalBuffer>(b, nameof(b), "buffer", command);
        if (_bindings.HasVertices(slot, buffer, offsetBytes)) return;
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_vertex_buffer(device, list, buffer, slot, offsetBytes, &refusal);
        CheckGeometry(status, in refusal, command);
        _bindings.NoteVertices(slot, buffer, offsetBytes);
    }

    public void SetIndexBuffer(IGpuBuffer b, GpuIndexFormat fmt)
    {
        const string command = nameof(SetIndexBuffer);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ulong buffer = BoundResource<CppMetalBuffer>(b, nameof(b), "buffer", command);
        if (_bindings.HasIndices(buffer, fmt)) return;
        if (fmt is not (GpuIndexFormat.UInt16 or GpuIndexFormat.UInt32))
        {
            RequireRecording(command, device);
            throw new ArgumentOutOfRangeException(nameof(fmt), fmt, "The Metal index format is invalid.");
        }
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_set_index_buffer(device, list, buffer, (uint)fmt, 0, &refusal);
        CheckGeometry(status, in refusal, command);
        _bindings.NoteIndices(buffer, fmt);
    }

    public void Draw(uint vertexCount) => Draw(vertexCount, 1, 0, 0);

    public void Draw(uint vertexCount, uint instanceCount, uint vertexStart, uint instanceStart)
    {
        const string command = nameof(Draw);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ApplyScissor(device, list, command);
        var desc = new khaoz_gpu_draw_desc
        {
            size = (uint)sizeof(khaoz_gpu_draw_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            vertex_count = vertexCount,
            instance_count = instanceCount,
            first_vertex = vertexStart,
            first_instance = instanceStart,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_draw(device, list, &desc, &refusal);
        CheckDraw(status, in refusal, command);
    }

    public void DrawIndexed(uint indexCount, uint instanceCount, uint indexStart, int vertexOffset, uint instanceStart)
    {
        const string command = nameof(DrawIndexed);
        ulong device = Owner.RequireHandle();
        ulong list = RequireHandle(command);
        ApplyScissor(device, list, command);
        var desc = new khaoz_gpu_draw_indexed_desc
        {
            size = (uint)sizeof(khaoz_gpu_draw_indexed_desc),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            index_count = indexCount,
            instance_count = instanceCount,
            first_index = indexStart,
            vertex_offset = vertexOffset,
            first_instance = instanceStart,
        };
        khaoz_gpu_refusal refusal;
        int status = khaoz_gpu_commands_draw_indexed(device, list, &desc, &refusal);
        CheckDraw(status, in refusal, command);
    }

    void CheckDraw(int status, in khaoz_gpu_refusal refusal, string command)
    {
        if (status == 0) return;
        var reason = (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_GRAPHICS_PIPELINE_NOT_BOUND => GpuRecordingStateRefusal.GraphicsPipelineNotBound,
            KHAOZ_GPU_REASON_DRAW_VERTEX_NOT_BOUND => GpuRecordingStateRefusal.VertexBufferNotBound,
            KHAOZ_GPU_REASON_DRAW_INDEX_NOT_BOUND => GpuRecordingStateRefusal.IndexBufferNotBound,
            KHAOZ_GPU_REASON_VERTEX_FETCH_RANGE => GpuRecordingStateRefusal.VertexFetchOutOfRange,
            _ => (GpuRecordingStateRefusal?)null,
        };
        if (reason is { } typed)
            throw new GpuRecordingStateException(typed, NativeGpuApi.Message(command))
            {
                Backend = GpuBackendKind.MetalNative, Command = command,
                Slot = typed is GpuRecordingStateRefusal.VertexBufferNotBound or GpuRecordingStateRefusal.VertexFetchOutOfRange
                    ? refusal.binding : null,
            };
        if ((khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_DRAW_INDEX_RANGE)
            throw new ArgumentOutOfRangeException("indexCount", refusal.invalid_value, NativeGpuApi.Message(command));
        CheckRender(status, in refusal, command);
    }

    void CheckGeometry(int status, in khaoz_gpu_refusal refusal, string command)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_VERTEX_SLOT:
                throw new ArgumentOutOfRangeException("slot", refusal.invalid_value, NativeGpuApi.Message(command));
            case KHAOZ_GPU_REASON_GEOMETRY_OFFSET:
                throw new ArgumentOutOfRangeException("offsetBytes", refusal.invalid_value, NativeGpuApi.Message(command));
        }
        Check(status, in refusal, command, "buffer", "buffer");
    }
}
