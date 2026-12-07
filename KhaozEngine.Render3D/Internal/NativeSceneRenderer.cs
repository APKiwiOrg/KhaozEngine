using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Render3D.Internal;

internal sealed class NativeSceneRenderer(IGpuDevice device) : IDisposable
{
    readonly NativeFramePacketWriter _writer = new();
    readonly List<NativeRigidDraw> _rigid = new();
    readonly NativeRendererHandle _renderer = NativeRendererHandle.Create(device);
    (int Width, int Height) _viewport;

    internal ulong? LastPacketDigest { get; private set; }

    internal void RequireOwnerThread() => _renderer.RequireOwnerThread();

    internal void Prepare(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, MeshSlotMap meshes)
    {
        _rigid.Clear();
        for (int i = 0; i < instances.Count; i++)
        {
            var instance = instances[i];
            MeshHandle mesh = instance.Mesh;
            if (!meshes.IsValid(mesh.Index, mesh.Generation)) continue;

            var draw = new RigidInstanceDraw(mesh, instance.Anchored?.Local ?? instance.World)
            {
                Tint = instance.Tint,
                Material = instance.Material,
                Dissolve = instance.DissolveThreshold,
                DissolveEdgeWidth = instance.DissolveEdgeWidth,
                DissolveEdgeColor = (Color)instance.DissolveEdge,
                DissolveComplement = instance.DissolveComplement,
                CastsShadows = instance.CastsShadows,
                InvertShadowDissolve = instance.InvertShadowDissolve,
                ShadowOnly = instance.ShadowOnly,
                ShadowMobility = instance.ShadowMobility,
                Motion = instance.Motion,
                CutInsideInteriors = instance.InteriorCutRequested,
            };
            // Before native mesh registration the packet identifies the live scene slot and its generation.
            ulong meshToken = ((ulong)(uint)mesh.Generation << 32) | (uint)mesh.Index;
            _rigid.Add(new(meshToken, draw, instance.Anchored?.Anchor));
        }

        var packet = _writer.Write(in view, in inputs, CollectionsMarshal.AsSpan(_rigid), out _);
        LastPacketDigest = _renderer.Prepare(packet);
        _viewport = (inputs.ViewportWidth, inputs.ViewportHeight);
    }

    internal void RequirePreparedViewport(bool prepared, int width, int height)
    {
        if (!prepared || _viewport != (width, height))
            throw _renderer.CreateRefusal(NativeRendererRefusal.FrameNotPrepared,
                "Prepare the native frame at the recording viewport before opening the host command list.");
    }

    internal NativeRenderFailure Record(IGpuCommandList commands, IGpuFramebuffer target) =>
        _renderer.Record(commands, target);

    public void Dispose() => _renderer.Dispose();
}
