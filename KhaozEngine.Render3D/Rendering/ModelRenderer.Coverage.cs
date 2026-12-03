using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    CoveragePulledResources _coveragePull = null!;
    CompiledModelOutputShaders? _coverageVisibility;
    bool _coverageReady, _coverageRefused, _coverageRebuildPending;
    internal bool CoverageRefused => _coverageRefused;
    IGpuShaderSet _coverageShaders = null!, _coverageDissolveShaders = null!;
    IGpuPipeline? _coveragePipeline, _coverageDissolvePipeline;
    bool[] _coverageDissolving = [];
    uint _coverageMainSlotOffset;
    internal void SetCoverageMainSlotOffset(uint offset) => _coverageMainSlotOffset = offset;
    GpuOutputDescription _coverageOutputs;
    internal Action<string, CoverageDrawEvidence>? CoveragePullObserverForTests { get; set; }

    internal void RefuseCoverage()
    {
        _coverageRefused = true;
        ReleaseCoveragePulling();
    }

    internal void ReserveCoverage(int count)
    {
        if (_coverageRefused)
            throw new GpuShaderPolicyUnsupportedException(GpuShaderPolicyRefusal.PreciseMathUnavailable, GpuShaderStages.Vertex);
        if (_coveragePull is null)
        {
            try
            {
                var ordinary = Render3DShaderBundle.Get("coverage.model");
                var dissolve = Render3DShaderBundle.Get("coverage.model-dissolve");
                var factory = _gd.Factory;
                _coveragePull = new(_gd, resource => _retired.Retire(resource));
                _coverageVisibility = new(factory, Render3DShaderBundle.Source);
                _coverageShaders = factory.CreateShaders(ordinary);
                _coverageDissolveShaders = factory.CreateShaders(dissolve);
                if (AmbientOutputActive)
                {
                    try
                    {
                        CreateCoveragePipelines(_gd.Factory, _coverageOutputs);
                        EnsureCoverageDeviceReady();
                    }
                    catch (Exception error)
                    {
                        throw new AmbientCoverageOutputException(error);
                    }
                }
                else CreateCoveragePipelines(_gd.Factory, _coverageOutputs);
                _coveragePull.Reserve(count);
                ReserveCoverageShadows(count);
            }
            catch (AmbientCoverageOutputException)
            {
                ReleaseCoveragePulling(unpublished: true);
                throw;
            }
            catch
            {
                ReleaseCoveragePulling(unpublished: true);
                _coverageRefused = true;
                throw;
            }
        }
        _coveragePull.Reserve(count);
        ReserveCoverageShadows(count);
        if (_coverageDissolving.Length < count) Array.Resize(ref _coverageDissolving, count);
    }

    internal void CompleteCoverageCompilation()
    {
        if (_coverageReady) return;
        _coverageShaders.EnsureCompilationReady();
        _coverageDissolveShaders.EnsureCompilationReady();
        _coverageMotionShaders?.EnsureCompilationReady();
        _coverageDissolveMotionShaders?.EnsureCompilationReady();
        _coverageVisibility!.EnsureCompilationReady();
        foreach (var shaders in _coverageCascadeShaders) shaders.EnsureCompilationReady();
        _coverageReady = true;
        _coverageRebuildPending = false;
    }

    /// <summary>Joins output-rebuilt variants once every renderer has queued its programs for that rebuild.</summary>
    internal void CompleteCoverageOutputRebuild()
    {
        if (!_coverageRebuildPending || _coverageRefused) return;
        try { CompleteCoverageCompilation(); }
        catch (Exception error) when (error is NotSupportedException or ShaderValidationException) { RefuseCoverage(); }
    }

    internal void ReserveCoverageSurface(int slot, in CoverageSurfaceRange surface) => _coveragePull.ReserveSurface(slot, surface);

    internal void PackCoverage(in CoveragePulledDraw draw, in InstanceData instance)
    {
        PackSkinnedMainSlot(_coverageMainSlotOffset + draw.InstanceSlot, instance.Model, instance.Tint, instance.Emissive, instance.SpecParams,
            instance.Dissolve, instance.IsDynamic, instance.DissolveComplement);
        _coverageDissolving[draw.InstanceSlot] = instance.Dissolve.X > 0 || instance.DissolveComplement > 0;
        _coveragePull.Pack(draw.BindingSlot, draw);
    }

    internal void PackCoverageSurface(in CoveragePulledDraw draw) => _coveragePull.Pack(draw.BindingSlot, draw);
    internal void UploadCoverageSurfaces(IGpuCommandList commands) => _coveragePull.Upload(commands);
    internal void UploadCoverage(IGpuCommandList commands) => UploadSkinnedMainSlots(commands);

    internal void DrawCoverage(IGpuCommandList commands, in CoveragePulledDraw draw, IGpuResourceSet? material)
    {
        commands.SetPipeline(_coverageDissolving[draw.InstanceSlot] ? _coverageDissolvePipeline! : _coveragePipeline!);
        commands.SetGraphicsResourceSet(0, _skinnedMainSet!, (_coverageMainSlotOffset + draw.InstanceSlot) * SkinnedMainSlotBytes);
        commands.SetGraphicsResourceSet(1, material ?? _skinnedDefaultFragSet);
        _coveragePull.Bind(commands, 2, draw.BindingSlot);
        commands.Draw((uint)draw.CornerCount, 1, 0, 0);
        CoveragePullObserverForTests?.Invoke("main", new(draw));
    }

    void BuildCoveragePipelines(IGpuResourceFactory factory, GpuOutputDescription outputs, bool failOnRefusal)
    {
        _coverageOutputs = outputs;
        // Ordinary output rebuilds must never resurrect a refused or incomplete coverage owner.
        if ((!_coverageReady && !_coverageRebuildPending) || _coverageRefused) return;
        _coverageReady = false;
        _coverageRebuildPending = true;
        // Compilation joins after the scene finishes this batch, so these variants cannot delay later renderers.
        try { CreateCoveragePipelines(factory, outputs); }
        catch (Exception error) when (!failOnRefusal && error is (NotSupportedException or ShaderValidationException))
        {
            // Earlier frames may still reference shared coverage owners. Retire the whole refused family
            // behind completion rather than destroying an in-flight program or retaining a failed variant.
            RefuseCoverage();
        }
    }

    void CreateCoveragePipelines(IGpuResourceFactory factory, GpuOutputDescription outputs)
    {
        _retired.Retire(_coveragePipeline); _retired.Retire(_coverageDissolvePipeline);
        _coveragePipeline = _coverageDissolvePipeline = null;
        _retired.Retire(_coverageMotionPipeline); _retired.Retire(_coverageDissolveMotionPipeline);
        _coverageMotionPipeline = _coverageDissolveMotionPipeline = null;
        if (_motion is not null)
            BuildCoverageMotionPipelines(factory, outputs);
        else
        {
            _coveragePipeline = CreateCoverageModelPipeline(factory, outputs, dissolve: false);
            _coverageDissolvePipeline = CreateCoverageModelPipeline(factory, outputs, dissolve: true);
        }
    }

    IGpuPipeline CreateCoverageModelPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs, bool dissolve)
    {
        IGpuResourceLayout[] layouts = _motion is { } motion
            ? [_skinnedMainLayout, _skinnedFragLayout, _coveragePull.Layout, motion.FrameLayout]
            : [_skinnedMainLayout, _skinnedFragLayout, _coveragePull.Layout];
        var rollback = new ModelOutputRollback(_retired);
        return _coverageVisibility!.Select(outputs,
            dissolve ? "coverage.model-dissolve" : "coverage.model",
            dissolve ? "coverage.model-dissolve-motion" : "coverage.model-motion",
            () => dissolve ? _coverageDissolveShaders : _coverageShaders,
            () => dissolve ? _coverageDissolveMotionShaders! : _coverageMotionShaders!,
            shaders => OpaqueMotionPipeline(factory, outputs, shaders, layouts, []), rollback.ReleaseDependency);
    }

    void ReleaseCoveragePulling(bool unpublished = false)
    {
        IGpuPipeline?[] pipelines =
            [_coveragePipeline, _coverageDissolvePipeline, _coverageMotionPipeline, _coverageDissolveMotionPipeline,
                .. _coverageCascadePipelines];
        IDisposable?[] dependencies =
            [_coverageVisibility, _coverageShaders, _coverageDissolveShaders, _coverageMotionShaders,
                _coverageDissolveMotionShaders, .. _coverageCascadeShaders, _coverageCascadeSet,
                _coverageCascadeUniform, _coverageCascadeLayout, _coveragePull];
        _coveragePipeline = _coverageDissolvePipeline = null;
        _coverageShaders = _coverageDissolveShaders = null!;
        _coverageMotionPipeline = _coverageDissolveMotionPipeline = null;
        _coverageMotionShaders = _coverageDissolveMotionShaders = null;
        _coverageCascadePipelines = []; _coverageCascadeShaders = [];
        _coverageCascadeSet = null; _coverageCascadeUniform = null; _coverageCascadeLayout = null;
        _coverageCascadeImage = [];
        _coverageVisibility = null;
        _coveragePull = null!;
        _coverageReady = _coverageRebuildPending = false;

        if (unpublished)
        {
            var rollback = new ModelOutputRollback(_retired);
            foreach (var pipeline in pipelines)
                if (pipeline is not null) rollback.ReleasePipeline(pipeline);
            foreach (var dependency in dependencies) rollback.ReleaseDependency(dependency);
        }
        else
        {
            foreach (var pipeline in pipelines) _retired.Retire(pipeline);
            foreach (var dependency in dependencies) _retired.Retire(dependency);
        }
    }

}
