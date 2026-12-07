using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeFrameFeatures CaptureNativeFrameFeatures(int width, int height)
    {
        NativeFrameFeatures features = default;
        AddPostFeatures(ref features, width, height);
        AddLightingFeatures(ref features);
        AddGeometryFeatures(ref features);
        AddEffectFeatures(ref features);
        return features;
    }

    void AddPostFeatures(ref NativeFrameFeatures features, int width, int height)
    {
        features.AddWhen(Post.Background == BackgroundMode.Sky && !Post.Atmosphere.Enabled, Sky);
        features.AddWhen(Post.Atmosphere.Enabled, Atmosphere);
        features.AddWhen(!Post.Hdr.Enabled, Ldr);
        features.AddWhen(Post.Hdr.Enabled && Post.Bloom.Enabled, Bloom);
        features.AddWhen(NativeFrameSettings.UsesColorGrade(Post), ColorGrade);
        features.AddWhen(Post.Quantize, Quantization);
        features.AddWhen(Post.Quantize && Post.Dither, Dither);
        var aa = ResolvedAa();
        features.AddWhen(aa.UsesFxaa, Fxaa);
        features.AddWhen(TemporalActive, Temporal);
        features.AddWhen(Post.AmbientOcclusion.Enabled && Post.AmbientOcclusion.Strength != 0f, AmbientOcclusion);
        features.AddWhen(aa.Mode == AntiAliasingMode.Msaa && aa.MsaaSamples > 1, Msaa);
        features.AddWhen(Post.EffectiveRenderScale == RenderScale.MatchViewport && Post.EffectiveSupersample > 1f,
            Supersampling);
        features.AddWhen(WantsMipDownsample(Post, width, height), MipDownsample);
        features.AddWhen((_frameViewLatchedThisFrame ? _frameDebugView : _debugView) != SceneDebugView.None,
            NativeRendererFeature.DebugView);
        features.AddWhen(_requestLitVisibility, LitVisibility);
    }

    void AddLightingFeatures(ref NativeFrameFeatures features)
    {
        var shadows = Post.Quality.Shadows;
        var mode = shadows.ResolveFor(_gd.Capabilities).Effective;
        features.AddWhen(mode == ShadowMode.ShadowMap, KeyShadowMap);
        if (mode == ShadowMode.Blob)
        {
            foreach (var blob in _shadowBlobs)
            {
                if (!shadows.TryBuildDecal(blob, out _)) continue;
                features.Add(BlobShadows);
                break;
            }
        }
        features.AddWhen(_lights.Count > 0, PointLights);
        if (shadows.PointShadows.Enabled)
        {
            foreach (var light in _lights)
            {
                if (!light.Shadow.Requested) continue;
                features.Add(PointShadows);
                break;
            }
        }
        features.AddWhen(Post.IndirectDiffuse == IndirectDiffuseMode.Directional, DirectionalIndirect);
    }

    void AddGeometryFeatures(ref NativeFrameFeatures features)
    {
        AddSkinnedFeatures(ref features);
        features.AddWhen(HasQueuedCoverage(), Coverage);
        features.AddWhen(_foliageDraws.Count > 0 || _foliageShadowDraws.Count > 0, Foliage);
        features.AddWhen(InteriorCut is not null, NativeRendererFeature.InteriorCut);

        var items = _instances.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var instance = items[i];
            if (!_slots.IsValid(instance.Mesh.Index, instance.Mesh.Generation) ||
                _meshes[instance.Mesh.Index] is not { } mesh) continue;

            features.AddWhen(instance.Dissolving, Dissolve);
            features.AddWhen(mesh.SplatMaterial >= 0, Splat);
            features.AddWhen(mesh.TileGroundMaterial >= 0, TileGround);
            features.AddWhen(mesh.SplatMaterial >= 0 || mesh.TileGroundMaterial >= 0, Terrain);
            features.AddWhen(_model.UsesExtendedMaterial(mesh.MaterialSet), MaterialMaps);
        }
    }

    void AddSkinnedFeatures(ref NativeFrameFeatures features)
    {
        var items = _skinnedInstances.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var instance = items[i];
            if (!_skinnedSlots.IsValid(instance.Mesh.Index, instance.Mesh.Generation) ||
                _skinnedMeshes[instance.Mesh.Index] is not { } mesh) continue;

            features.Add(Skinning);
            features.AddWhen(instance.Dissolving, Dissolve);
            features.AddWhen(_model.UsesExtendedMaterial(mesh.MaterialSet), MaterialMaps);
        }
    }

    bool HasQueuedCoverage()
    {
        ulong generation = _coverageArena.Generation;
        if (generation == 0) return false;
        foreach (var host in _coverageHosts)
        {
            var request = host.Request;
            bool accepted = request.Generation == generation && !request.TokenFree;
            bool rawFallback = request.PublicationGeneration == generation && request.Raw;
            if (!accepted && !rawFallback) continue;
            for (int i = 0; i < request.Draws.Length; i++)
                if (request.Draws[i] is not null || request.Outlines[i] is not null) return true;
        }
        return false;
    }

    void AddEffectFeatures(ref NativeFrameFeatures features)
    {
        features.AddWhen(_decals.Count > 0, GroundDecals);
        features.AddWhen(_waterPlanes.Count > 0 || _boundedWaterDraws.Count > 0, Water);
        features.AddWhen(_particleSprites.Count > 0, Particles);
        features.AddWhen(_distortionSprites.Count > 0, Distortion);
        features.AddWhen(_billboardAdditive.Count > 0 || _billboardAlphaItems.Count > 0, DisplayBillboards);
        features.AddWhen(_texBillboardItems.Count > 0, TexturedBillboards);
        features.AddWhen(_beamItems.Count > 0, Beams);
        features.AddWhen(_trailItems.Count > 0, Trails);
        features.AddWhen(_overlayMeshDraws.Count > 0, OverlayMeshes);
        features.AddWhen(_silhouetteDraws.Count > 0, Silhouettes);
        features.AddWhen(_meshOutlinePartCount > 0 || _targetOutlines.HasQueuedDraws, TargetOutlines);
        features.AddWhen(_fillVerts.Count > 0, DisplayFills);
        features.AddWhen(_depthLineVerts.Count > 0, DepthLines);
        features.AddWhen(ScreenTransition is { IsActive: true }, NativeRendererFeature.Transition);
    }
}
