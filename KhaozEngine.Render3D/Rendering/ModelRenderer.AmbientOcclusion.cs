using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    internal bool AmbientOutputActive { get; private set; }

    readonly Dictionary<ModelShaderOutputs, CompiledModelOutputShaders> _modelOutputShaders = new();

    internal void ReplaceAmbientOutput(in GpuOutputDescription outputs, bool enabled) =>
        ReplaceModelOutputs(outputs, enabled, strictCoverage: true);

    void ReplaceModelOutputs(in GpuOutputDescription outputs, bool ambient, bool strictCoverage)
    {
        var old = new OpaqueOutputState(this);
        var key = ModelShaderOutputs.From(outputs);
        bool keepModelShaders = _modelOutputShaders.ContainsKey(key);
        var rollbackVisibility = _visibilityShaders.CaptureRollback();
        var rollbackCoverageVisibility = _coverageVisibility.CaptureRollback();
        var rollbackLegacyDefaults = CaptureLegacyDefaultRollback();
        var rollbackTileDefaults = CaptureTileGroundDefaultRollback();
        ModelMotionResources? oldMotion = _motion;
        var rollbackMotionShaders = oldMotion?.CaptureShaderRollback();
        var rollback = new ModelOutputRollback(_retired);
        if (!key.Motion) _motion = null;
        default(OpaqueOutputState).Restore(this);

        try
        {
            BuildPipelines(_gd.Factory, outputs, rollback);
            if (ambient || old.Foliage is not null) EnsureFoliagePipeline();
            if (ambient || old.OpaqueFoliage is not null) OpaqueFoliagePipeline();
            if (ambient || old.PreparedFoliage is not null) EnsurePreparedFoliagePipeline();
            if (ambient || old.PreparedOpaqueFoliage is not null) EnsurePreparedFoliagePipeline(opaqueMaterial: true);
            if (ambient)
            {
                var shaders = ModelOutputShaders(outputs);
                if (_tileGroundReliefPipeline is null) BuildTileGroundReliefPipeline(_gd.Factory, shaders, rollback, hex: false);
                if (_tileGroundReliefHexPipeline is null) BuildTileGroundReliefPipeline(_gd.Factory, shaders, rollback, hex: true);
            }
            new OpaqueOutputState(this).EnsureDeviceReady();

            // A normal rebuild can retire the optional coverage owner on refusal once every required route is ready.
            _coverageReady = old.CoverageReady;
            _coverageRebuildPending = old.CoveragePending;
            BuildCoveragePipelines(_gd.Factory, outputs, strictCoverage);
            if (strictCoverage) EnsureCoverageDeviceReady();
        }
        catch
        {
            var failed = new OpaqueOutputState(this);
            ModelMotionResources? failedMotion = _motion;
            _motion = oldMotion;
            old.Restore(this);

            // A failed native shader can retain its compilation refusal even when disposal also fails.
            var detached = new List<IDisposable>();
            rollbackVisibility(detached);
            rollbackCoverageVisibility(detached);
            rollbackLegacyDefaults(detached);
            rollbackTileDefaults(detached);
            rollbackMotionShaders?.Invoke(detached);
            if (!ReferenceEquals(failedMotion, oldMotion) && failedMotion is not null)
                detached.Add(failedMotion);
            if (!keepModelShaders && _modelOutputShaders.Remove(key, out var failedShaders))
                detached.Add(failedShaders);

            failed.ReleaseAfterRefusal(rollback);
            foreach (var resource in detached) rollback.ReleaseDependency(resource);
            throw;
        }
        AmbientOutputActive = ambient;
        old.Release(_retired);
        if (!ReferenceEquals(_motion, oldMotion)) _retired.Retire(oldMotion);
        if (!ambient)
        {
            if (key.VisibilitySlot >= 0) ReleaseAmbientShaders();
            else ReleaseOutputShaders();
        }
    }

    Action<List<IDisposable>> CaptureLegacyDefaultRollback()
    {
        var (coverageMotion, coverageDissolve) = (_coverageMotionShaders, _coverageDissolveMotionShaders);
        var (foliage, opaqueFoliage, opaqueFoliageMotion) = (_foliageShaders, _foliageOpaqueShaders, _foliageOpaqueMotionShaders);
        return detached =>
        {
            ResourceConstruction.RestoreShaderSelection(ref _coverageMotionShaders, coverageMotion, detached);
            ResourceConstruction.RestoreShaderSelection(ref _coverageDissolveMotionShaders, coverageDissolve, detached);
            ResourceConstruction.RestoreShaderSelection(ref _foliageShaders, foliage, detached);
            ResourceConstruction.RestoreShaderSelection(ref _foliageOpaqueShaders, opaqueFoliage, detached);
            ResourceConstruction.RestoreShaderSelection(ref _foliageOpaqueMotionShaders, opaqueFoliageMotion, detached);
        };
    }

    CompiledModelOutputShaders ModelOutputShaders(in GpuOutputDescription outputs)
    {
        var key = ModelShaderOutputs.From(outputs);
        if (!_modelOutputShaders.TryGetValue(key, out var shaders))
        {
            shaders = new CompiledModelOutputShaders(_gd.Factory, _modelPrograms);
            _modelOutputShaders.Add(key, shaders);
        }
        return shaders;
    }

    void ReleaseAmbientShaders()
    {
        foreach (var (key, shaders) in _modelOutputShaders)
        {
            if (key.AmbientSlot < 0) continue;
            shaders.ReleaseAmbientVariants(_retired);
            _modelOutputShaders.Remove(key);
        }
        _visibilityShaders.ReleaseAmbientVariants(_retired);
        _coverageVisibility.ReleaseAmbientVariants(_retired);
    }

    void ReleaseOutputShaders()
    {
        _visibilityShaders.Release(_retired);
        _coverageVisibility.Release(_retired);
        foreach (var shaders in _modelOutputShaders.Values) shaders.Release(_retired);
        _modelOutputShaders.Clear();
    }

    void ReleaseOpaquePipelines(ref ResourceRelease release)
    {
        var outputs = new OpaqueOutputState(this);
        outputs.Release(null, ref release);
        ReleaseFoliageResources(ref release);
        ReleaseSplatResources(ref release);
        ReleaseTileGroundResources(ref release);
        foreach (var pipeline in _coverageCascadePipelines) release.TryFree(pipeline);
        foreach (var shaders in _coverageCascadeShaders) release.TryFree(shaders);
        release.FreeEach(_motion, _coverageMotionShaders, _coverageDissolveMotionShaders, _coverageShaders,
            _coverageDissolveShaders, _coveragePull, _coverageCascadeSet, _coverageCascadeUniform, _coverageCascadeLayout);
        _visibilityShaders.Release(null, ref release);
        _coverageVisibility.Release(null, ref release);
        foreach (var shaders in _modelOutputShaders.Values) shaders.Release(null, ref release);
    }

    internal void EnsureCoverageDeviceReady()
    {
        _coveragePipeline?.EnsureDeviceReady();
        _coverageDissolvePipeline?.EnsureDeviceReady();
        _coverageMotionPipeline?.EnsureDeviceReady();
        _coverageDissolveMotionPipeline?.EnsureDeviceReady();
    }

    readonly struct OpaqueOutputState
    {
        readonly IGpuPipeline? _rigid, _dissolve, _cpuSkinnedMotion, _skinned, _skinnedDissolve, _splat;
        readonly IGpuPipeline? _tile, _tileRelief, _tileHex;
        readonly IGpuPipeline? _coverage, _coverageDissolve, _coverageMotion, _coverageDissolveMotion;
        internal readonly IGpuPipeline? Foliage, OpaqueFoliage, PreparedFoliage, PreparedOpaqueFoliage;
        readonly IGpuShaderSet? _preparedFoliageShaders, _preparedOpaqueFoliageShaders;
        readonly GpuOutputDescription _tileOutputs, _foliageOutputs, _preparedOutputs, _coverageOutputs;
        readonly GpuVertexLayoutDescription _tileVertex, _tileInstance;
        internal readonly bool CoverageReady, CoveragePending;

        internal OpaqueOutputState(ModelRenderer model)
        {
            (_rigid, _dissolve, _cpuSkinnedMotion) = (model._pipeline, model._dissolvePipeline, model._cpuSkinnedMotionPipeline);
            (_skinned, _skinnedDissolve, _splat) = (model._skinnedPipeline, model._skinnedDissolvePipeline, model._splatPipeline);
            (_tile, _tileRelief, _tileHex) = (model._tileGroundPipeline, model._tileGroundReliefPipeline, model._tileGroundReliefHexPipeline);
            (_tileOutputs, _tileVertex, _tileInstance) = (model._tileGroundOutputs, model._tileGroundVertexLayout, model._tileGroundInstanceLayout);
            (_coverage, _coverageDissolve) = (model._coveragePipeline, model._coverageDissolvePipeline);
            (_coverageMotion, _coverageDissolveMotion) = (model._coverageMotionPipeline, model._coverageDissolveMotionPipeline);
            (_coverageOutputs, CoverageReady, CoveragePending) = (model._coverageOutputs, model._coverageReady, model._coverageRebuildPending);
            (Foliage, OpaqueFoliage, _foliageOutputs) = (model._foliagePipeline, model._foliageOpaquePipeline, model._foliageOutputs);
            (PreparedFoliage, PreparedOpaqueFoliage, _preparedOutputs) =
                (model._preparedFoliagePipeline, model._preparedFoliageOpaquePipeline, model._preparedFoliageOutputs);
            (_preparedFoliageShaders, _preparedOpaqueFoliageShaders) =
                (model._preparedFoliageShaders, model._preparedFoliageOpaqueShaders);
        }

        internal void Restore(ModelRenderer model)
        {
            (model._pipeline, model._dissolvePipeline, model._cpuSkinnedMotionPipeline) = (_rigid!, _dissolve!, _cpuSkinnedMotion);
            (model._skinnedPipeline, model._skinnedDissolvePipeline, model._splatPipeline) = (_skinned!, _skinnedDissolve!, _splat!);
            (model._tileGroundPipeline, model._tileGroundReliefPipeline, model._tileGroundReliefHexPipeline) = (_tile!, _tileRelief, _tileHex);
            (model._tileGroundOutputs, model._tileGroundVertexLayout, model._tileGroundInstanceLayout) = (_tileOutputs, _tileVertex, _tileInstance);
            (model._coveragePipeline, model._coverageDissolvePipeline) = (_coverage, _coverageDissolve);
            (model._coverageMotionPipeline, model._coverageDissolveMotionPipeline) = (_coverageMotion, _coverageDissolveMotion);
            (model._coverageOutputs, model._coverageReady, model._coverageRebuildPending) = (_coverageOutputs, CoverageReady, CoveragePending);
            (model._foliagePipeline, model._foliageOpaquePipeline, model._foliageOutputs) = (Foliage, OpaqueFoliage, _foliageOutputs);
            (model._preparedFoliagePipeline, model._preparedFoliageOpaquePipeline, model._preparedFoliageOutputs) =
                (PreparedFoliage, PreparedOpaqueFoliage, _preparedOutputs);
            (model._preparedFoliageShaders, model._preparedFoliageOpaqueShaders) =
                (_preparedFoliageShaders, _preparedOpaqueFoliageShaders);
        }

        internal void EnsureDeviceReady()
        {
            _splat?.EnsureDeviceReady();
            _tile?.EnsureDeviceReady(); _tileRelief?.EnsureDeviceReady(); _tileHex?.EnsureDeviceReady();
            Foliage?.EnsureDeviceReady(); OpaqueFoliage?.EnsureDeviceReady();
            PreparedFoliage?.EnsureDeviceReady(); PreparedOpaqueFoliage?.EnsureDeviceReady();
        }

        internal void Release(GpuRetireQueue retired)
        {
            var release = new ResourceRelease();
            Release(retired, ref release);
            release.ThrowIfFailed();
        }

        internal void Release(GpuRetireQueue? retired, ref ResourceRelease release)
        {
            foreach (var pipeline in Pipelines())
                release.TryFree(pipeline, retired);
            release.TryFree(_preparedFoliageShaders, retired);
            release.TryFree(_preparedOpaqueFoliageShaders, retired);
        }

        internal void ReleaseAfterRefusal(ModelOutputRollback rollback)
        {
            foreach (var pipeline in Pipelines())
                if (pipeline is not null) rollback.ReleasePipeline(pipeline);
            rollback.ReleaseDependency(_preparedFoliageShaders);
            rollback.ReleaseDependency(_preparedOpaqueFoliageShaders);
        }

        ReadOnlySpan<IGpuPipeline?> Pipelines() =>
            new IGpuPipeline?[] { _rigid, _dissolve, _cpuSkinnedMotion, _skinned, _skinnedDissolve, _splat,
                _tile, _tileRelief, _tileHex, _coverage, _coverageDissolve, _coverageMotion, _coverageDissolveMotion,
                Foliage, OpaqueFoliage, PreparedFoliage, PreparedOpaqueFoliage };
    }

    sealed class ModelOutputRollback(GpuRetireQueue retired)
    {
        internal bool HasDeferredPipeline { get; private set; }

        internal void ReleasePipeline(IDisposable pipeline, bool canReleaseInline = true)
        {
            if (canReleaseInline && ResourceConstruction.TryRelease(pipeline.Dispose)) return;
            retired.Retire(pipeline);
            HasDeferredPipeline = true;
        }

        internal void ReleaseDependency(IDisposable? resource, bool canReleaseInline = true)
        {
            if (resource is not null && (!canReleaseInline || HasDeferredPipeline || !ResourceConstruction.TryRelease(resource.Dispose)))
                retired.Retire(resource);
        }
    }
}
