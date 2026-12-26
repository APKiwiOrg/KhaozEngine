using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct FoliageInstanceData
    {
        public Matrix4x4 Model;
        public Vector4 Parameters; // rank, local root Y, inverse local height, alpha cutoff
        public Vector4 Motion; // interactor bend scale, maximum lean, wind scale, shiver
        public const uint SizeInBytes = 96;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FoliageUniforms
    {
        public Vector4 FocusRadius, Density, FadeWind, WindTime;
        public Vector4 Interactor0, Interactor1, Interactor2, Interactor3, Strengths;
        // x = blade pixels where wind stops, y = metres per internal pixel at clip w of 1, z = the same last frame
        public Vector4 WindFade;
        public Vector4 Agitation;
        // Last frame's state for FoliageMotionVert, zero while temporal rendering is off. Both programs declare
        // the complete 288-byte block. Dynamic offsets require 256-byte alignment (D3D11UniformRing), so slots are 512.
        public Vector4 PrevFocus;   // xyz = last frame's focus, w = last frame's wind time
        public Vector4 PrevInteractor0, PrevInteractor1, PrevInteractor2, PrevInteractor3, PrevStrengths;
        public Vector4 PrevAgitation;
        public const uint SizeInBytes = 288;
        public const uint SlotBytes = 512;

        /// <summary>Metres one internal pixel covers vertically at clip w of 1. Perspective clip w is view depth.
        /// Orthographic clip w is 1, which gives view height over render height. Zero when degenerate.</summary>
        public static float MetresPerPixel(in Matrix4x4 projection, int renderHeight)
        {
            float pixelsPerUnit = MathF.Abs(projection.M22) * renderHeight;
            float scale = pixelsPerUnit > 0f ? 2f / pixelsPerUnit : 0f;
            return float.IsFinite(scale) ? scale : 0f;
        }

        /// <summary>Writes the frame's pixel scale into every slot. Submission can precede the final camera
        /// and render size, so the scale is applied when the slots upload.</summary>
        public static void ApplyPixelScale(Span<FoliageUniforms> uniforms, float metresPerPixel)
        {
            foreach (ref FoliageUniforms slot in uniforms) slot.WindFade.Y = metresPerPixel;
        }

        /// <summary>As the one-argument overload, plus last frame's scale in <c>WindFade.z</c> for the temporal
        /// variant's previous wind fade.</summary>
        public static void ApplyPixelScale(Span<FoliageUniforms> uniforms, float metresPerPixel, float previousMetresPerPixel)
        {
            foreach (ref FoliageUniforms slot in uniforms)
            {
                slot.WindFade.Y = metresPerPixel;
                slot.WindFade.Z = previousMetresPerPixel;
            }
        }

        /// <summary>This submission with <paramref name="previous"/>'s focus, clock, interactors, strengths and agitation as
        /// last frame's.</summary>
        public readonly FoliageUniforms WithPrevious(in FoliageUniforms previous)
        {
            FoliageUniforms data = this;
            data.PrevFocus = new Vector4(previous.FocusRadius.X, previous.FocusRadius.Y, previous.FocusRadius.Z,
                previous.WindTime.Z);
            data.PrevInteractor0 = previous.Interactor0;
            data.PrevInteractor1 = previous.Interactor1;
            data.PrevInteractor2 = previous.Interactor2;
            data.PrevInteractor3 = previous.Interactor3;
            data.PrevStrengths = previous.Strengths;
            data.PrevAgitation = previous.Agitation;
            return data;
        }

        public static FoliageUniforms Build(Vector3 focus, in FoliageRenderSettings settings,
            ReadOnlySpan<FoliageInteractor> interactors, float time)
        {
            float radius = MathF.Min(settings.DensityRadius ?? settings.DrawRadius, settings.DrawRadius);
            Vector2 direction = settings.WindDirection;
            if (direction.LengthSquared() > .000001f) direction = Vector2.Normalize(direction);
            var data = new FoliageUniforms
            {
                FocusRadius = new Vector4(focus, settings.DrawRadius),
                Density = new Vector4(settings.QualityDensity, MathF.Min(settings.DistantDensity, settings.QualityDensity),
                    radius, MathF.Min(settings.FadeBandWidth, radius)),
                FadeWind = new Vector4(settings.InstanceFadeBandWidth, settings.WindStrength,
                    settings.WindSpeed, settings.WindSpatialFrequency),
                WindTime = new Vector4(direction, float.IsFinite(time) ? time : 0f, settings.FadeBandWidth),
                WindFade = new Vector4(settings.WindFadeBladePixels, 0f, 0f, 0f),
            };
            Span<Vector4> locations = MemoryMarshal.CreateSpan(ref data.Interactor0, 4);
            Span<float> strengths = MemoryMarshal.CreateSpan(ref data.Strengths.X, 4);
            Span<float> agitation = MemoryMarshal.CreateSpan(ref data.Agitation.X, 4);
            for (int i = 0; i < interactors.Length; i++)
            {
                locations[i] = new Vector4(interactors[i].Position, interactors[i].Radius);
                strengths[i] = interactors[i].Strength;
                agitation[i] = interactors[i].Agitation;
            }
            return data;
        }
    }

    internal IGpuResourceLayout FoliageLayout => _foliageLayout!;
    internal IGpuResourceSet FoliageSet => _foliageSet!;
    internal IGpuBuffer? FoliageUniformBuffer => _foliageUbo;

    IGpuPipeline? _foliagePipeline;
    IGpuShaderSet? _foliageShaders;
    IGpuResourceLayout? _foliageLayout;
    IGpuResourceSet? _foliageSet;
    IGpuBuffer? _foliageUbo;
    GpuOutputDescription _foliageOutputs;
    byte[] _foliageImage = Array.Empty<byte>();
    uint _foliageSlots;

    void SetFoliageOutputs(GpuOutputDescription outputs) => _foliageOutputs = outputs;

    IGpuResourceLayout EnsureFoliageLayout() => _foliageLayout ??= _gd.Factory.CreateResourceLayout(new(
        new GpuResourceLayoutElement("Foliage", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex, dynamic: true)));

    void EnsureFoliagePipeline(ModelOutputRollback? rollback = null)
    {
        _foliagePipeline ??= PromoteFoliagePipeline(rollback, candidate =>
            BuildFoliageColourPipeline(_layout, "foliage.lit", "foliage.lit-motion",
                () => _foliageShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get("foliage.lit")),
                () => RequireMotion().FoliageShaders, candidate));
    }

    IGpuPipeline BuildFoliageColourPipeline(IGpuResourceLayout materialLayout, string ordinaryId, string motionId,
        Func<IGpuShaderSet> ordinary, Func<IGpuShaderSet> motion, ModelOutputRollback rollback, bool prepared = false)
    {
        IGpuResourceLayout foliage = EnsureFoliageLayout();
        IGpuResourceLayout[] layouts = _motion is { } temporal
            ? [materialLayout, foliage, temporal.FrameLayout] : [materialLayout, foliage];
        if (prepared) layouts = [.. layouts, PreparedAnchorLayout];
        return ModelOutputShaders(_foliageOutputs).Select(_foliageOutputs, ordinaryId, motionId, ordinary, motion,
            shaders => ReadyModelPipeline(_gd.Factory, _foliageOutputs, shaders, layouts,
                new(FoliageVertexLayouts.Create()), rollback), rollback.ReleaseDependency);
    }

    IGpuPipeline PromoteFoliagePipeline(ModelOutputRollback? parent, Func<ModelOutputRollback, IGpuPipeline> build)
    {
        if (parent is not null) return build(parent);
        var rollback = new ModelOutputRollback(_retired);
        var restore = CaptureFoliageRollback();
        var restoreMotion = _motion?.CaptureShaderRollback();
        try
        {
            return build(rollback);
        }
        catch
        {
            var detached = new List<IDisposable>();
            restore(detached);
            restoreMotion?.Invoke(detached);
            foreach (var resource in detached) rollback.ReleaseDependency(resource);
            throw;
        }
    }

    Action<List<IDisposable>> CaptureFoliageRollback()
    {
        var (lit, opaque, opaqueMotion) = (_foliageShaders, _foliageOpaqueShaders, _foliageOpaqueMotionShaders);
        var (prepared, preparedMotion) = (_preparedFoliageShaders, _preparedFoliageMotionShaders);
        var (preparedOpaque, preparedOpaqueMotion) = (_preparedFoliageOpaqueShaders, _preparedFoliageOpaqueMotionShaders);
        var (layout, opaqueLayout, anchorLayout) = (_foliageLayout, _foliageOpaqueLayout, _preparedAnchorLayout);
        return detached =>
        {
            ResourceConstruction.RestoreShaderSelection(ref _foliageShaders, lit, detached);
            ResourceConstruction.RestoreShaderSelection(ref _foliageOpaqueShaders, opaque, detached);
            ResourceConstruction.RestoreShaderSelection(ref _foliageOpaqueMotionShaders, opaqueMotion, detached);
            ResourceConstruction.RestoreShaderSelection(ref _preparedFoliageShaders, prepared, detached);
            ResourceConstruction.RestoreShaderSelection(ref _preparedFoliageMotionShaders, preparedMotion, detached);
            ResourceConstruction.RestoreShaderSelection(ref _preparedFoliageOpaqueShaders, preparedOpaque, detached);
            ResourceConstruction.RestoreShaderSelection(ref _preparedFoliageOpaqueMotionShaders, preparedOpaqueMotion, detached);
            if (layout is null && _foliageLayout is not null) detached.Add(_foliageLayout);
            if (opaqueLayout is null && _foliageOpaqueLayout is not null) detached.Add(_foliageOpaqueLayout);
            if (anchorLayout is null && _preparedAnchorLayout is not null) detached.Add(_preparedAnchorLayout);
            (_foliageLayout, _foliageOpaqueLayout, _preparedAnchorLayout) = (layout, opaqueLayout, anchorLayout);
        };
    }

    public long UploadFoliageUniforms(IGpuCommandList cl, ReadOnlySpan<FoliageUniforms> uniforms)
    {
        if (uniforms.Length == 0) return 0;
        EnsureFoliagePipeline();
        if (_foliageUbo is null || _foliageSlots < uniforms.Length)
        {
            uint slots = Math.Max((uint)uniforms.Length, _foliageSlots == 0 ? 4u : _foliageSlots * 2);
            byte[] image = new byte[checked((int)(slots * FoliageUniforms.SlotBytes))];
            var rollback = new ModelOutputRollback(_retired);
            using var construction = new ResourceConstruction(_gd.WaitForIdle, rollback.ReleaseDependency);
            var buffer = construction.Own(_gd.Factory.CreateBuffer(new((uint)image.Length, GpuBufferUsage.UniformBuffer)));
            var set = construction.Own(_gd.Factory.CreateResourceSet(new(_foliageLayout!,
                new GpuBufferRange(buffer, 0, FoliageUniforms.SlotBytes))));
            construction.Commit();
            var (oldSet, oldBuffer) = (_foliageSet, _foliageUbo);
            (_foliageSet, _foliageUbo, _foliageImage, _foliageSlots) = (set, buffer, image, slots);
            _retired.Retire(oldSet);
            _retired.Retire(oldBuffer);
        }
        for (int i = 0; i < uniforms.Length; i++)
            MemoryMarshal.Write(_foliageImage.AsSpan(i * (int)FoliageUniforms.SlotBytes), in uniforms[i]);
        // A whole-buffer update avoids the partial uniform upload path on native D3D11.
        cl.UpdateBuffer<byte>(_foliageUbo, 0, _foliageImage);
        return _foliageImage.Length;
    }

    public void DrawFoliageMesh(IGpuCommandList cl, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
        GpuIndexFormat indexFormat, IGpuBuffer instances, uint start, uint count, uint uniformSlot,
        IGpuResourceSet? materialSet, bool opaqueMaterial)
    {
        var pipeline = opaqueMaterial ? OpaqueFoliagePipeline() : _foliagePipeline!;
        var receiver = opaqueMaterial ? OpaqueFoliageSet() : materialSet ?? _defaultSet;
        cl.SetPipeline(pipeline);
        cl.SetGraphicsResourceSet(0, receiver);
        cl.SetGraphicsResourceSet(1, _foliageSet!, uniformSlot * FoliageUniforms.SlotBytes);
        if (_motion is { } motion) cl.SetGraphicsResourceSet(2, motion.FrameSet);
        cl.SetVertexBuffer(0, vb);
        cl.SetVertexBuffer(1, instances);
        cl.SetIndexBuffer(ib, indexFormat);
        cl.DrawIndexed((uint)indexCount, count, 0, 0, start);
    }

    void ReleaseFoliageResources(ref ResourceRelease release)
    {
        release.FreeEach(_foliageOpaqueSet, _foliageSet, _foliageUbo, _foliageOpaqueLayout, _foliageLayout,
            _preparedAnchorLayout, _foliageShaders, _foliageOpaqueShaders, _foliageOpaqueMotionShaders,
            _preparedFoliageShaders, _preparedFoliageMotionShaders, _preparedFoliageOpaqueShaders, _preparedFoliageOpaqueMotionShaders);
    }

}
