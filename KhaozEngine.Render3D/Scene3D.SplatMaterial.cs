using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D
{
    /// <summary>
    /// The splat-terrain material family: the loaded-material list, the load, the debug mip readback, and the
    /// per-frame splat draw partition. Moved out of Scene3D.cs so it sits beside its sibling in
    /// Scene3D.TileGround.cs and each ground pipeline's material handling reads in one place instead of scattered
    /// through the main file. The UNLOAD is not here: it lives in Scene3D.Unload.cs with every other mid-life
    /// unload, because they all answer the same retire-versus-destroy question (#383).
    /// </summary>
    public sealed partial class Scene3D
    {
        // Loaded splat-terrain materials, indexed by SplatMaterialHandle.ListIndex. Each owns its two texture
        // arrays + params UBO + resource set, shared across meshes, disposed in Dispose or UnloadSplatMaterial.
        readonly List<SplatMaterialEntry?> _splatMaterials = new();

        /// <summary>Upload a 5-layer splat-terrain material: two texture arrays (albedo + tangent-space normal, one
        /// layer per <see cref="SplatLayerImage"/>, all the same <paramref name="width"/> x <paramref name="height"/>
        /// RGBA8), with full mip chains generated, plus a params UBO (per-layer tint/tiling/roughness + triplanar
        /// sharpness + projection + base specular). Returns a handle to draw meshes through the splat pipeline. The
        /// material is owned by the scene and freed in <see cref="Dispose"/> (or <see cref="UnloadSplatMaterial"/>);
        /// it is shared across every mesh that references it (e.g. all terrain chunks).
        /// <para>NOT A MID-FRAME CALL either: the two mip chains need a command list of their own, so this
        /// refuses with <see cref="GpuNestedRecordingException"/> while a frame is recording (#424).</para></summary>
        public SplatMaterialHandle LoadSplatMaterial(int width, int height, IReadOnlyList<SplatLayerImage> layers,
            float triplanarSharpness = 8f, SplatProjection projection = SplatProjection.Triplanar, float baseSpecStrength = 0.15f,
            TerrainSamplerConfig? sampler = null)
        {
            if (layers.Count != SplatMaterialConfig.LayerCount)
                throw new ArgumentException($"a splat material needs exactly {SplatMaterialConfig.LayerCount} layers, got {layers.Count}.", nameof(layers));
            if (_nativeRenderer is not null)
            {
                RefuseNestedUpload("Scene3D.LoadSplatMaterial");
                var uniforms = SplatMaterialConfig.BuildParams(layers, triplanarSharpness, projection, baseSpecStrength);
                var source = GroundSource.Splat(width, height, layers, in uniforms, sampler ?? TerrainSamplerConfig.Default);
                return new(LoadNativeGround(in source, splat: true));
            }

            var model = _model;
            uint w = (uint)width, h = (uint)height, mips = SplatMaterialConfig.MipLevelCount(width, height);
            // Both arrays, uploaded and mipped in one transient list, and freed TOGETHER if that list is refused
            // mid-frame: two 5-layer mipped arrays are the most expensive thing a refusal could have stranded
            // (#424).
            (IGpuTexture albedo, IGpuTexture normal) =
                TextureUploads.CreateSplatArrays(_gd, w, h, mips, layers, "Scene3D.LoadSplatMaterial");

            var data = SplatMaterialConfig.BuildParams(layers, triplanarSharpness, projection, baseSpecStrength);
            // The material's OWN uniform buffer, holding these params alone and written once, here. The frame
            // uniforms are not in it: the pipeline reads those from the renderer's shared block at set 0 (#604).
            var ubo = model.CreateSplatParamsUbo(in data);

            // A material that overrides the sampler gets its own (owned, disposed with the material); otherwise the
            // set binds the renderer's shared default sampler and nothing extra is owned here.
            IGpuSampler? ownedSampler = sampler.HasValue ? model.CreateTerrainSampler(sampler.Value) : null;
            var set = model.CreateTrackedSplatMaterialSet(ubo, albedo, normal, ownedSampler);
            var entry = new SplatMaterialEntry(albedo, normal, ubo, set, ownedSampler);
            int slot = _splatMaterials.Count;
            _splatMaterials.EnsureCapacity(slot + 1);
            _splatMaterials.Add(entry);
            return new SplatMaterialHandle(slot);
        }

        /// <summary>Diagnostic: read one mip level (and array layer) of a splat material's ALBEDO texture array back
        /// to the CPU as packed RGBA8; <paramref name="width"/>/<paramref name="height"/> receive that mip's own
        /// dimensions. Lets a game/test verify the generated mip chain on a real device - e.g. whether a high mip is
        /// a real blurred downsample (its average colour matches mip 0, low detail) versus a copy of mip 0 (still
        /// detailed) or empty (near-black), which is how a broken GPU mip generation shows up. Requires a mappable
        /// device, and not on the per-frame path.</summary>
        public byte[] DebugReadSplatAlbedoMip(SplatMaterialHandle h, int mipLevel, int arrayLayer, out int width, out int height)
        {
            if (_nativeRenderer is not null)
                throw new NativeRendererException(NativeRendererRefusal.SplatAlbedoReadbackRequiresManaged,
                    "The public splat albedo readback requires the managed renderer.");
            return ReadSplatAlbedoMip(h, mipLevel, arrayLayer, out width, out height);
        }

        internal byte[] ReadSplatAlbedoMip(SplatMaterialHandle h, int mipLevel, int arrayLayer, out int width, out int height)
        {
            if (!h.IsValid) throw new ArgumentException("splat material handle is Invalid.", nameof(h));
            if (_nativeRenderer is { } native)
                return ReadNativeSplatAlbedo(native.Assets, h, mipLevel, arrayLayer, out width, out height);
            var tex = _splatMaterials[h.ListIndex]?.AlbedoArray
                ?? throw new ArgumentException("splat material is not loaded (already unloaded).", nameof(h));
            if (mipLevel < 0 || (uint)mipLevel >= tex.MipLevels)
                throw new ArgumentOutOfRangeException(nameof(mipLevel), $"mip {mipLevel} out of range (texture has {tex.MipLevels} levels).");
            if (arrayLayer < 0)
                throw new ArgumentOutOfRangeException(nameof(arrayLayer));
            width = Math.Max(1, (int)tex.Width >> mipLevel);
            height = Math.Max(1, (int)tex.Height >> mipLevel);
            return GpuReadback.ToRgbaMip(_gd, tex, (uint)mipLevel, (uint)arrayLayer, width, height);
        }

        /// <summary>Number of splat-material slots still holding a live material (loaded and not yet unloaded). For tests.</summary>
        internal int LiveSplatMaterialCount
        {
            get
            {
                if (_nativeRenderer is { } native) return native.Assets.GroundCount(splat: true);
                int n = 0; foreach (var m in _splatMaterials) if (m != null) n++; return n;
            }
        }

        // Splat-terrain pass: same uploaded instance buffer, the dedicated 5-layer texture-array pipeline. Nothing
        // is re-synced first, unlike the tile-ground sibling below: since #604 the frame block comes from the
        // renderer's shared buffer, already uploaded this frame, and each material's params are load-time constants.
        void DrawSplatRuns(IGpuCommandList cl)
        {
            bool splatBound = false;
            foreach (var run in _runs)
            {
                if (!_slots.IsValid(run.Mesh.Index, run.Mesh.Generation)) continue;
                var m = _meshes[run.Mesh.Index];
                if (m is not { } mesh) continue;
                if (mesh.SplatMaterial < 0) continue;
                var sm = _splatMaterials[mesh.SplatMaterial];
                if (sm is null) continue;
                if (!splatBound) { _model.BindSplatPass(cl); splatBound = true; }
                uint spanStart = run.Start; uint spanLen = 0;
                for (uint s = 0; s < run.Count; s++)
                {
                    if (_instanceVisible[run.Start + s]) { if (spanLen == 0) spanStart = run.Start + s; spanLen++; }
                    else if (spanLen > 0) { _model.DrawSplatMeshInstanced(cl, mesh.Vb, mesh.Ib, mesh.IndexCount, mesh.IndexFormat, spanStart, spanLen, sm.Set); CountMeshDraw(mesh.IndexCount, spanLen); spanLen = 0; }
                }
                if (spanLen > 0) { _model.DrawSplatMeshInstanced(cl, mesh.Vb, mesh.Ib, mesh.IndexCount, mesh.IndexFormat, spanStart, spanLen, sm.Set); CountMeshDraw(mesh.IndexCount, spanLen); }
            }
        }

        // Release independent bundles and report whether every shared shadow receiver set released.
        bool DisposeSplatMaterials(Internal.ResourceDisposal disposal)
        {
            bool retained = false;
            for (int i = 0; i < _splatMaterials.Count; i++)
                if (_splatMaterials[i] is { } entry)
                {
                    if (entry.Dispose(disposal)) _splatMaterials[i] = null;
                    else retained = true;
                }
            if (!retained) _splatMaterials.Clear();
            return !retained;
        }

        /// <summary>A loaded splat-terrain material: the two 5-layer texture arrays (albedo, normal), the params UBO
        /// (written once at load), and the set 1 resource set. Owned by Scene3D and shared by every mesh that
        /// uses it.</summary>
        sealed class SplatMaterialEntry : IDisposable
        {
            public readonly IGpuTexture AlbedoArray, NormalArray;
            public readonly IGpuBuffer Ubo;
            public IGpuResourceSet Set { get; private set; }
            readonly IGpuSampler? _ownedSampler;   // non-null only when the material overrode the shared sampler
            public SplatMaterialEntry(IGpuTexture albedo, IGpuTexture normal, IGpuBuffer ubo, IGpuResourceSet set, IGpuSampler? ownedSampler = null)
            { AlbedoArray = albedo; NormalArray = normal; Ubo = ubo; Set = set; _ownedSampler = ownedSampler; }
            public void ReplaceSet(IGpuResourceSet set) => Set = set;
            public void Dispose()
            {
                var disposal = new Internal.ResourceDisposal();
                Dispose(disposal);
                disposal.ThrowIfFailed();
            }
            // Shared bindings are relinquished once the set releases, even if a later child release fails.
            internal bool Dispose(Internal.ResourceDisposal disposal)
            {
                if (!disposal.Release("splat.set", Set.Dispose)) return false;
                disposal.Release("splat.albedo", AlbedoArray.Dispose);
                disposal.Release("splat.normal", NormalArray.Dispose);
                disposal.Release("splat.uniform", Ubo.Dispose);
                disposal.Release("splat.sampler", () => _ownedSampler?.Dispose());
                return true;
            }
        }
    }
}
