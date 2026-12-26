using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>The same plants as a placed batch or as a published resource that stands at an anchor.</summary>
internal sealed class PlantedField : IDisposable
{
    static readonly RenderAnchor Anchor = new(-3, 1, -2);

    readonly Scene3D _scene;
    readonly FoliageBatch? _batch;
    readonly SceneResourceHandle _resource;

    internal PlantedField(Scene3D scene, IGpuDevice? anchoredOn, FoliageInstance[] plants, float patchSize = 100f)
    {
        _scene = scene;
        if (anchoredOn is null)
        {
            _batch = scene.CreateFoliageBatch(plants, patchSize);
            return;
        }
        var models = plants.Select(Model).Distinct().ToArray();
        _resource = NativeResourceUploadGpuTests.Publish(scene, anchoredOn, new(null, null, new SceneFoliageSource(Anchor,
            plants.Select(plant => plant.Transform).ToArray(), plants.Select(plant => plant.ThinningRank).ToArray(),
            plants.Select(plant => Array.IndexOf(models, Model(plant))).ToArray(),
            [.. models.Select((model, index) => new SceneFoliageModelBinding($"plant {index}", [model.Mesh], model.Motion, model.CastsShadows))]), default));

        static (MeshHandle Mesh, FoliageMotionProfile Motion, bool CastsShadows) Model(FoliageInstance plant) => (plant.Mesh, plant.Motion, plant.CastsShadows);
    }

    internal void Draw(in FoliageRenderSettings settings, bool colour = true, bool shadows = true)
    {
        int candidates = _batch is not null ? _scene.DrawFoliage(_batch, Vector3.Zero, settings)
            : _scene.DrawPreparedFoliage(_resource, new Vector3(-Anchor.X, -Anchor.Y, -Anchor.Z), settings, Anchor, colour: colour, shadows: shadows);
        Assert.NotEqual(0, candidates);
    }

    public void Dispose()
    {
        if (_batch is not null) _batch.Dispose();
        else _scene.ReleaseResource(_resource);
    }
}
