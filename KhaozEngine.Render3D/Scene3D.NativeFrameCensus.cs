using System.Collections.Generic;
using KhaozEngine.Render3D.Internal;
using static KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    ColorGradeLut? PacketGradeLook => NativeFrameSettings.UsesColorGrade(Post) ? Post.ColorGrade.Look : null;

    (NativeFrameSettings Settings, NativeFrameFeatures Features) CaptureNativeFrameSettings(int width, int height)
    {
        var aa = ResolvedAa();
        bool mipDownsample = WantsMipDownsample(Post, width, height);
        NativeFrameFeatures features = default;
        AddPostFeatures(ref features, aa, mipDownsample);
        AddLightingFeatures(ref features);
        AddGeometryFeatures(ref features);
        AddEffectFeatures(ref features);
        ulong lookKey = PacketGradeLook?.PacketKey ?? 0;
        var environment = NativeEnvironmentPacket.Capture(Post, ToRender(ActiveCamera.Eye).Y + _frameOrigin.Y);
        return (CaptureNativeFrameSettings(aa, mipDownsample, lookKey, in environment), features);
    }

    void AddPostFeatures(ref NativeFrameFeatures features, AntiAliasing aa, bool mipDownsample)
    {
        features.AddWhen(Post.Background == BackgroundMode.Sky && !Post.Atmosphere.Enabled, Sky);
        features.AddWhen(Post.Atmosphere.Enabled, Atmosphere);
        features.AddWhen(!Post.Hdr.Enabled, Ldr);
        features.AddWhen(Post.Bloom.Enabled, Bloom);
        features.AddWhen(NativeFrameSettings.UsesColorGrade(Post), ColorGrade);
        features.AddWhen(Post.Quantize, Quantization);
        features.AddWhen(Post.Quantize && Post.Dither, Dither);
        features.AddWhen(aa.UsesFxaa, Fxaa);
        features.AddWhen(TemporalActive, Temporal);
        features.AddWhen(PacketAmbientOcclusion() == AmbientOcclusionStatus.Active, AmbientOcclusion);
        features.AddWhen(aa.Mode == AntiAliasingMode.Msaa && aa.MsaaSamples > 1, Msaa);
        features.AddWhen(Post.EffectiveRenderScale == RenderScale.MatchViewport && Post.EffectiveSupersample > 1f,
            Supersampling);
        features.AddWhen(mipDownsample, MipDownsample);
        features.AddWhen(PacketDebugView() != SceneDebugView.None, NativeRendererFeature.DebugView);
        features.AddWhen(_requestLitVisibility || DeclareLitVisibilityForTests, LitVisibility);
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
        features.AddWhen(HasLiveCoverage(), Coverage);
        features.AddWhen(HasLiveFoliage(_foliageDraws) || HasLiveFoliage(_foliageShadowDraws), Foliage);
        features.AddWhen(_viewInteriorCut is not null, NativeRendererFeature.InteriorCut);

        var items = _instances.Items;
        for (int i = 0; i < items.Count; i++)
        {
            var instance = items[i];
            if (!_slots.IsValid(instance.Mesh.Index, instance.Mesh.Generation) ||
                _meshes[instance.Mesh.Index] is not { } mesh) continue;

            features.AddWhen(instance.Dissolving, Dissolve);
            var gap = NativeResource(instance.Mesh).Gap;
            features.AddResourceGap(gap);
            if (gap == NativeResourceGap.ManagedRenderer)
            {
                features.AddWhen(mesh.SplatMaterial >= 0, Splat);
                features.AddWhen(mesh.TileGroundMaterial >= 0, TileGround);
                features.AddWhen(mesh.SplatMaterial >= 0 || mesh.TileGroundMaterial >= 0, Terrain);
            }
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

            // Every live skin declares this, and native refuses only what it cannot draw from its own packet rows.
            features.Add(Skinning);
            features.AddResourceGap(NativeResource(instance.Mesh).Gap);
            features.AddWhen(instance.Dissolving, Dissolve);
            features.AddWhen(_model.UsesExtendedMaterial(mesh.MaterialSet), MaterialMaps);
        }
    }

    bool HasLiveCoverage()
    {
        ulong generation = _coverageArena.Generation;
        if (generation == 0) return false;
        foreach (var host in _coverageHosts)
        {
            var request = host.Request;
            bool accepted = request.Generation == generation && !request.TokenFree;
            bool rawFallback = request.PublicationGeneration == generation && request.Raw;
            if ((!accepted && !rawFallback) || !CoverageHostsLive(host) ||
                (!request.Raw && !CompleteCoverageEquipment(request))) continue;
            for (int i = 0; i < request.Draws.Length; i++)
                if (request.Draws[i] is not null || request.Outlines[i] is not null) return true;
        }
        return false;
    }

    void AddEffectFeatures(ref NativeFrameFeatures features)
    {
        features.AddWhen(_decals.Count > 0, GroundDecals);
        features.AddWhen(_waterPlanes.Count > 0 || _boundedWater.Count > 0, Water);
        foreach (var surface in _boundedWater) features.AddResourceGap(NativeResource(surface.Mesh).Gap);
        features.AddWhen(_particleSprites.Count > 0, Particles);
        features.AddWhen(_distortionSprites.Count > 0, Distortion);
        features.AddWhen(_billboardAdditive.Count > 0 || _billboardAlphaItems.Count > 0, DisplayBillboards);
        features.AddWhen(_texBillboardItems.Count > 0, TexturedBillboards);
        features.AddWhen(_beamItems.Count > 0, Beams);
        features.AddWhen(_trailItems.Count > 0, Trails);
        features.AddWhen(HasLiveOverlayMeshes(), OverlayMeshes);
        AddHighlightFeatures(ref features);
        features.AddWhen(_fillVerts.Count > 0, DisplayFills);
        features.AddWhen(_depthLineVerts.Count > 0, DepthLines);
        features.AddWhen(ScreenTransition is { IsActive: true }, NativeRendererFeature.Transition);
    }

    bool HasLiveFoliage(List<FoliageDraw> draws)
    {
        foreach (var draw in draws)
            if (FoliageDrawValid(draw)) return true;
        return false;
    }

    bool HasLiveOverlayMeshes()
    {
        foreach (var draw in _overlayMeshDraws)
            if (HasLiveMesh(draw.Mesh)) return true;
        return false;
    }

    void AddHighlightFeatures(ref NativeFrameFeatures features)
    {
        foreach (var draw in _silhouetteDraws)
        {
            if (!HasLiveMesh(draw.Mesh)) continue;
            features.Add(Silhouettes);
            features.AddResourceGap(NativeResource(draw.Mesh).Gap);
        }
        foreach (var group in _meshOutlineGroups)
            foreach (var part in group.Parts)
            {
                bool rigid = part.Kind == MeshOutlinePartKind.Rigid;
                if (!(rigid ? HasLiveMesh(part.Mesh) : HasLiveSkin(part.SkinnedMesh))) continue;
                features.Add(TargetOutlines);
                bool dissolved = part.DissolveComplement ? part.Dissolve <= 0f : part.Dissolve >= 1f;
                if (!dissolved) features.AddResourceGap((rigid ? NativeResource(part.Mesh) : NativeResource(part.SkinnedMesh)).Gap);
            }
    }

    bool HasLiveMesh(MeshHandle mesh) =>
        _slots.IsValid(mesh.Index, mesh.Generation) && _meshes[mesh.Index] is not null;

    bool HasLiveSkin(SkinnedMeshHandle mesh) =>
        _skinnedSlots.IsValid(mesh.Index, mesh.Generation) && _skinnedMeshes[mesh.Index] is not null;
}
