using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Terrain;

/// <summary>The parts and the motion and casting policy of one cover model, as the scene thread saw them.</summary>
internal readonly record struct GroundCoverModelBinding(MeshHandle[]? Parts, FoliageMotionProfile Motion,
    bool CastsShadows);

/// <summary>One cover batch expanded, sorted and packed away from the scene, with the bindings it was built from.</summary>
internal sealed record GroundCoverFoliage(GroundCoverBatch Cover, GroundCoverGpuBindings Bindings,
    FoliageProduct Product)
{
    internal long UploadBytes => Product.Packed.Length * (long)Unsafe.SizeOf<ModelRenderer.FoliageInstanceData>();
}

/// <summary>What the foliage of a cover batch needs from the scene, taken on the scene thread and built on any.</summary>
internal sealed class GroundCoverFoliageCapture
{
    readonly Dictionary<string, GroundCoverModelBinding> _models;
    readonly FoliageMeshSnapshot _meshes;

    GroundCoverFoliageCapture(Dictionary<string, GroundCoverModelBinding> models, FoliageMeshSnapshot meshes)
    {
        _models = models;
        _meshes = meshes;
    }

    internal static GroundCoverFoliageCapture Take(Scene3D scene,
        IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>> meshes, GroundCoverRenderOptions options,
        IEnumerable<string> modelIds)
    {
        var models = new Dictionary<string, GroundCoverModelBinding>(StringComparer.Ordinal);
        var parts = new List<MeshHandle>();
        foreach (string id in modelIds)
        {
            if (models.ContainsKey(id)) continue;
            GroundCoverModelBinding binding = GroundCoverGpuBindings.Read(id, meshes, options);
            models.Add(id, binding);
            if (binding.Parts is not null) parts.AddRange(binding.Parts);
        }
        return new GroundCoverFoliageCapture(models, scene.CaptureFoliageMeshes(parts));
    }

    internal GroundCoverFoliage Build(GroundCoverBatch cover)
    {
        ArgumentNullException.ThrowIfNull(cover);
        var bindings = new GroundCoverGpuBindings(cover);
        bindings.Load(_models);
        return new GroundCoverFoliage(cover, bindings, _meshes.Build(bindings.Expand()));
    }
}
