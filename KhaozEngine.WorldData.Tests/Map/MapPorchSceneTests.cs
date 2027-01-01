using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>What stands beyond all floors of a building comes with the window that lies over it, wherever the building stores it.</summary>
public sealed class MapPorchSceneTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindowBeyondTheFloors_HoldsWhatStandsThere(bool withTheFloor)
    {
        using var porch = new Porch(withTheFloor);
        foreach (var (name, x, z, holds) in MapScenesPorch.Places)
            Assert.Equal((name, string.Join(',', holds)), (name, string.Join(',', porch.Over(MapScenesPorch.At(x, z)))));
    }

    /// <summary>The ground that brings the building does not take away what stands beyond it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindowOverAWallAndTheFloor_HoldsBoth(bool withTheFloor)
    {
        using var porch = new Porch(withTheFloor);
        foreach (var (name, x, z, holds) in MapScenesPorch.Places)
            Assert.Equal((name, string.Join(',', holds)), (name, string.Join(',', porch.Over(MapScenesPorch.AndTheFloor(x, z)).Intersect(holds))));
    }

    [Fact]
    public void AWindowBesideEverything_ReadsNothingOfIt()
    {
        using var porch = new Porch(withTheFloor: false);
        Assert.DoesNotContain(porch.Open(MapScenesPorch.BesideEverything).EffectiveContext!.Surfaces.Patches.Keys, key => key.SurfaceId.Contains("tower/", StringComparison.Ordinal));
        Assert.Empty(porch.Over(MapScenesPorch.BesideEverything));
    }

    sealed class Porch : IDisposable
    {
        readonly MapDocumentSource _stored;
        readonly MapSceneSource _source;

        internal Porch(bool withTheFloor)
        {
            var (document, assets) = MapScenesPorch.Build(unpacked: false, withTheFloor);
            _stored = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)));
            _source = MapScenesWindow.Open(_stored, assets);
        }

        internal MapScopedSurfaces Open(MapSceneScope window) => MapScenesWindow.Require("porch", _source.Acquire(window)).SurfaceView;

        internal string[] Over(MapSceneScope window)
        {
            string[] held = [.. Open(window).Witness.Records.Select(r => r.Id)];
            return [.. MapScenesPorch.All.Where(name => held.Contains("prefab/tower/Record/" + name) || held.Contains("tower/" + name)).Order()];
        }

        public void Dispose() => _stored.Dispose();
    }
}
