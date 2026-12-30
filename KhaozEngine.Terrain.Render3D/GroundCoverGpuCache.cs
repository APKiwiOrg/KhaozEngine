using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Render3D;

namespace KhaozEngine.Terrain;

internal sealed class GroundCoverGpuCache
{
    readonly Dictionary<GroundCoverBatch, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    public int Draw(Scene3D scene, GroundCoverBatch cover,
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> meshes,
        Vector3 focus, GroundCoverRenderOptions options)
    {
        Span<FoliageInteractor> interactors = stackalloc FoliageInteractor[4];
        FoliageRenderSettings settings = ReadOptions(options, focus, interactors, out int count);
        if (settings.QualityDensity == 0f) return 0;
        if (!_entries.TryGetValue(cover, out Entry? entry))
        {
            entry = new Entry(new GroundCoverGpuBindings(cover));
            _entries.Add(cover, entry);
        }
        bool changed = entry.Bindings.Refresh(meshes, options);
        FoliageBatch? batch = entry.Batch;
        if (changed || batch is null || batch.IsDisposed)
        {
            entry.Batch = null;
            batch?.Dispose();
            batch = scene.CreateFoliageBatch(entry.Bindings.Expand());
            entry.Batch = batch;
        }
        return scene.DrawFoliage(batch, focus, settings, interactors[..count]);
    }

    /// <summary>Keeps a finished expansion as the cover's batch, or nothing and null when its capture is stale.</summary>
    public FoliageBatch? Adopt(Scene3D scene, GroundCoverFoliage prepared,
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> meshes, GroundCoverRenderOptions options)
    {
        if (prepared.Bindings.Refresh(meshes, options)) return null;
        if (scene.TryCreateFoliageBatch(prepared.Product) is not { } batch) return null;
        Release(prepared.Cover);
        _entries.Add(prepared.Cover, new Entry(prepared.Bindings) { Batch = batch });
        return batch;
    }

    public void Release(GroundCoverBatch cover)
    {
        if (_entries.Remove(cover, out Entry? entry)) entry.Batch?.Dispose();
    }

    internal static bool Retains(GroundCoverRenderOptions options) =>
        options.UseGpuBatches && options.FadeMode == GroundCoverFadeMode.HeightScale;

    internal static bool CanRetain(IReadOnlyList<GroundCoverInstance> cover, GroundCoverRenderOptions options) =>
        cover is GroundCoverBatch && Retains(options);

    internal static FoliageRenderSettings ReadOptions(GroundCoverRenderOptions options, Vector3 focus,
        Span<FoliageInteractor> interactors, out int count)
    {
        if (!float.IsFinite(focus.X) || !float.IsFinite(focus.Y) || !float.IsFinite(focus.Z))
            throw new ArgumentException("Ground cover focus must be finite.", nameof(focus));
        var settings = new FoliageRenderSettings
        {
            DrawRadius = options.DrawRadius,
            DensityRadius = options.DensityRadius,
            FadeBandWidth = options.FadeBandWidth,
            InstanceFadeBandWidth = options.InstanceFadeBandWidth,
            QualityDensity = options.QualityDensity,
            DistantDensity = options.DistantDensity,
            WindDirection = options.WindDirection,
            WindStrength = options.WindStrength,
            WindSpeed = options.WindSpeed,
            WindSpatialFrequency = options.WindSpatialFrequency,
            WindFadeBladePixels = options.WindFadeBladePixels,
        };
        settings.Validate();
        ArgumentNullException.ThrowIfNull(options.Interactors);
        count = options.Interactors.Count;
        if (count > 4)
            throw new ArgumentException("Ground cover accepts at most four interactors.", nameof(options));
        for (int i = 0; i < count; i++)
        {
            FoliageInteractor interactor = options.Interactors[i];
            interactor.Validate();
            interactors[i] = interactor;
        }
        return settings;
    }

    sealed class Entry(GroundCoverGpuBindings bindings)
    {
        public GroundCoverGpuBindings Bindings { get; } = bindings;
        public FoliageBatch? Batch { get; set; }
    }
}
