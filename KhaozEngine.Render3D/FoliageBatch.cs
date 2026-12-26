using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

/// <summary>Immutable foliage retained by one scene. Dispose when its authored placement changes or unloads.</summary>
public sealed class FoliageBatch : IDisposable
{
    internal readonly Scene3D Owner;
    internal readonly FoliagePatchLayout Layout;
    internal ModelRenderer.FoliageInstanceData[]? Pending;
    internal IGpuBuffer? Buffer;
    internal RenderAnchor? PreparedAnchor;
    internal IGpuBuffer? AnchorBuffer;
    internal IGpuResourceSet? AnchorSet;
    internal FoliagePointShadowStream? PreparedPointStream;
    internal long AnchorFrame = long.MinValue;
    // The temporal variant's last frame (TEMPORAL-FOUNDATIONS-DESIGN section 3). The uniforms this batch was last
    // submitted with and the frame they belong to, and the frame before's, which a submission reads as previous.
    // Written only while temporal rendering is active. The frame starts at a value no frame index takes, so a batch
    // submitted before the scene's first Begin cannot read the empty previous as last frame's.
    internal ModelRenderer.FoliageUniforms MotionCurrent;
    internal ModelRenderer.FoliageUniforms MotionPrevious;
    internal long MotionFrame = long.MinValue;
    internal bool MotionPreviousValid;
    // Names a placed batch alike in every scene that made the same ones. Zero for a published one.
    internal ulong PacketKey;
    internal ulong NativeToken;

    internal FoliageBatch(Scene3D owner, FoliagePatchLayout layout, ModelRenderer.FoliageInstanceData[] data)
    {
        Owner = owner;
        Layout = layout;
        Pending = data;
    }

    internal long UploadPending(IGpuDevice device, IGpuCommandList cl)
    {
        if (IsDisposed || Pending is not { } data) return 0;
        uint bytes = checked((uint)data.Length * ModelRenderer.FoliageInstanceData.SizeInBytes);
        Buffer = device.Factory.CreateBuffer(new GpuBufferDescription(bytes, GpuBufferUsage.VertexBuffer));
        cl.UpdateBuffer<ModelRenderer.FoliageInstanceData>(Buffer, 0, data);
        Pending = null;
        return bytes;
    }

    /// <summary>Number of retained mesh instances. Multipart models contribute one per part.</summary>
    public int Count => Layout.Instances.Length;

    /// <summary>Whether this batch has been released, including by its owning scene.</summary>
    public bool IsDisposed { get; internal set; }

    /// <summary>Retire the GPU storage behind the scene's fence. Safe to call twice.</summary>
    public void Dispose() => Owner.ReleaseFoliage(this);
}

/// <summary>Last rendered foliage workload. Candidates include blades rejected by the vertex shader.</summary>
public readonly record struct FoliageFrameStats(
    int TestedPatches, int SubmittedPatches, int CandidateInstances,
    long InstanceUploadBytes, long UniformUploadBytes);
