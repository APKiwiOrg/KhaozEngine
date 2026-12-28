using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    void EnsurePointLightCapacity()
    {
        int required = _lights.Count;
        EnsurePointSlotUniformCapacity(required);
        _model.EnsurePointShadowSlotCapacity(required);
        if (!_model.RequiresPointLightGrowth(required)) return;
        var liveSets = new List<IGpuResourceSet>();
        CollectLiveMaterialSets(liveSets);
        _model.EnsurePointLightCapacity(required, liveSets, CommitMaterialSets);
    }

    internal bool ReplaceShadowLayout(int resolution, int cascadeCount) =>
        ReplaceShadowLayoutWithResult(resolution, cascadeCount) == ShadowLayoutReplacementResult.Replaced;

    internal ShadowLayoutReplacementResult ReplaceShadowLayoutWithResult(int resolution, int cascadeCount)
    {
        if (_nativeRenderer is { } native)
            return ReplaceNativeShadowLayout(native, resolution, cascadeCount);

        if (_model.ShadowMap.MatchesLayout(resolution, cascadeCount))
            return ShadowLayoutReplacementResult.Unchanged;

        var liveSets = new List<IGpuResourceSet>();
        CollectLiveMaterialSets(liveSets);

        bool replaced = _model.ReplaceShadowLayout(
            resolution,
            cascadeCount,
            Post.Quality.Shadows,
            liveSets,
            CommitMaterialSets,
            InvalidateShadowDepthAndWaterBindings);
        return replaced ? ShadowLayoutReplacementResult.Replaced : ShadowLayoutReplacementResult.Failed;
    }

    /// <summary>RendererPerfColdLifecycleTests identifies receivers in scene order without exposing live sets.</summary>
    internal IReadOnlyList<object> LiveMaterialSetIdentitiesForTests
    {
        get
        {
            ManagedOnly();
            var sets = new List<IGpuResourceSet>();
            CollectLiveMaterialSets(sets);
            return sets.ConvertAll(TestObservationIdentity.For).AsReadOnly();
        }
    }

    /// <summary>RendererPerfColdLifecycleTests locates each opaque receiver identity among its own factory fakes.</summary>
    internal static bool MaterialSetMatchesIdentityForTests(IGpuResourceSet candidate, object identity) =>
        ReferenceEquals(TestObservationIdentity.For(candidate), identity);

    /// <summary>Every live resource set that carries a shadow binding, which is what a texture swap has to rebuild
    /// and hand back. One definition, because the cascade atlas replacement and the point-shadow atlas bind change
    /// the same sets for the same reason, and a set missing from one of the two lists would keep binding a freed
    /// texture.</summary>
    void CollectLiveMaterialSets(List<IGpuResourceSet> into)
    {
        foreach (Mesh? mesh in _meshes)
            if (mesh is { MaterialSet: { } set }) into.Add(set);
        foreach (SkinnedMeshEntry? mesh in _skinnedMeshes)
        {
            if (mesh is { IsView: true }) continue;   // a view's sets are its source's, collected once there
            if (mesh?.MaterialSet is { } materialSet) into.Add(materialSet);
            if (mesh?.SkinnedMaterialSet is { } skinnedMaterialSet) into.Add(skinnedMaterialSet);
        }
        foreach (SplatMaterialEntry? material in _splatMaterials)
            if (material is not null) into.Add(material.Set);
        foreach (TileGroundMaterialEntry? material in _tileGroundMaterials)
        {
            if (material is null) continue;
            into.Add(material.Set);
            if (material.ReliefSet is { } relief) into.Add(relief);
        }
    }

    void CommitMaterialSets(Func<IGpuResourceSet, IGpuResourceSet> replacementFor)
    {
        // Published entries borrow their sets. Transfer their upload's disposal ownership before the old
        // bindings are destroyed by the renderer's shared replacement transaction.
        foreach (var resource in _sceneResources.Values) resource.RebindMaterialSets(replacementFor);
        for (int i = 0; i < _meshes.Count; i++)
        {
            if (_meshes[i] is not { MaterialSet: { } oldSet } mesh) continue;
            _meshes[i] = new Mesh(mesh.Vb, mesh.OutlineNormalVb, mesh.Ib, mesh.IndexCount, mesh.IndexFormat,
                in mesh.Bounds, replacementFor(oldSet), mesh.OutlineMaterialSet, mesh.SplatMaterial, mesh.AlphaCutoff,
                mesh.TileGroundMaterial, mesh.ShadowCutoutSet, mesh.OpaqueFoliage, mesh.TileGroundProgram, mesh.ExtendedMaterial);
        }

        for (int i = 0; i < _skinnedMeshes.Count; i++)
        {
            if (_skinnedMeshes[i] is not { IsView: false } mesh) continue;
            IGpuResourceSet? materialSet = mesh.MaterialSet is null ? null : replacementFor(mesh.MaterialSet);
            IGpuResourceSet? skinnedMaterialSet = mesh.SkinnedMaterialSet is null
                ? null
                : replacementFor(mesh.SkinnedMaterialSet);
            _skinnedMeshes[i] = new SkinnedMeshEntry(mesh.Vb, mesh.Ib, mesh.IndexCount, mesh.IndexFormat,
                materialSet, skinnedMaterialSet, mesh.OutlineMaterialSet, mesh.AlphaCutoff,
                mesh.Source, in mesh.Bounds, extendedMaterial: mesh.ExtendedMaterial);
        }
        RebindSkinnedViewSets();

        foreach (SplatMaterialEntry? material in _splatMaterials)
            if (material is not null) material.ReplaceSet(replacementFor(material.Set));
        foreach (TileGroundMaterialEntry? material in _tileGroundMaterials)
            material?.ReplaceSets(replacementFor);
    }
}

internal enum ShadowLayoutReplacementResult
{
    Unchanged,
    Replaced,
    Failed,
}

public sealed partial class ShadowSettings
{
    internal void CommitAtlasReplacement(int resolution, int cascadeCount)
    {
        if (!_atlasCommitted)
            throw new InvalidOperationException("a shadow atlas must be committed before its layout can be replaced.");
        _shadowMapResolution = resolution;
        _shadowCascadeCount = cascadeCount;
    }
}
