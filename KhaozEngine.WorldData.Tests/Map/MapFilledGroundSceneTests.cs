using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Ground with a patch in every square costs the most page visits, because a window holds the ground just beside its border whole.</summary>
public sealed class MapFilledGroundSceneTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryWindow_LeavesAQuarterOfTheDefaultPageReads(bool twoFloors)
    {
        var (document, assets) = MapScenesFilledGround.Build(twoFloors);
        using var stored = MapDocumentSource.FromDocument(document);
        MapSceneSource source = MapScenesWindow.Open(stored, assets);
        Assert.All(MapScenesFilledGround.Windows(), row =>
        {
            var limits = row.Window.Surfaces.Limits;
            MapScopedSceneResult answer = source.Acquire(row.Window with { Surfaces = row.Window.Surfaces with { Limits = limits with { MaxPageReads = limits.MaxPageReads * 3 / 4 } } });
            Assert.True(answer.Status == MapSceneStatus.CompleteForScope, row.Name + ": " + string.Join('|', answer.Findings));
        });
    }
}
