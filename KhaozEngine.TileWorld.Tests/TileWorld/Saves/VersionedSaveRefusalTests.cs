using System;
using System.IO;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

public sealed class VersionedSaveRefusalTests
{
    [Theory]
    [InlineData("tileSize", TileWorldRefusal.ManifestTileSizeInvalid, "tileSize", false)]
    [InlineData("planeHeight", TileWorldRefusal.ManifestJsonMalformed, "planeHeight", false)]
    [InlineData("marker", TileWorldRefusal.ManifestJsonMalformed, "markers.name", true)]
    [InlineData("planes", TileWorldRefusal.RegionPlaneCountMismatch, null, true)]
    public void Refusal_keeps_the_world_and_can_be_retried_after_correction(string invalid,
        TileWorldRefusal reason, string? field, bool hasRegion)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var key = new RegionCoord(1, 0);
        TilePendingSave.WithVersionWriterForTests(() =>
        {
            var doc = new TileWorldDocument { Id = "retry", PlaneCount = 1 };
            TileRegion region = doc.GetOrCreateRegion(key);
            var marker = doc.SetMarker("anchor", key.OriginX, 1, 0);
            var editing = new TileEditingDocument(doc, new TileWorldCatalogs());
            var command = new SetMarkerCommand("second", key.OriginX + 1, 1, 0);
            editing.Execute(command);
            TileWorldFile.Save(doc, path);
            editing.MarkSaved();
            var saved = doc.SaveState;
            string manifest = TileWorldFile.ManifestPath(path), payload = TileWorldFile.RegionPath(path, key);
            byte[] beforeManifest = File.ReadAllBytes(manifest), beforePayload = File.ReadAllBytes(payload);

            doc.DisplayName = "Edited";
            switch (invalid)
            {
                case "tileSize": doc.TileSize = float.NaN; break;
                case "planeHeight": doc.PlaneHeight = float.PositiveInfinity; break;
                case "marker": marker.Name = null!; break;
                case "planes": doc.PlaneCount = 0; break;
            }
            region.Dirty = true;

            var error = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, path));
            Assert.Equal(reason, error.Reason);
            Assert.Equal(TileWorldSaveOutcome.Refused, error.SaveOutcome);
            Assert.Equal(path, error.WorldDirectory);
            Assert.Equal(field, error.Field);
            Assert.Equal(hasRegion ? key : (RegionCoord?)null, error.Region);
            Assert.Same(saved, doc.SaveState);
            Assert.Same(region, doc.GetRegion(key));
            Assert.True(editing.IsDirty);
            Assert.True(region.Dirty);
            Assert.Same(command, editing.History.PeekUndo());
            Assert.Equal(beforeManifest, File.ReadAllBytes(manifest));
            Assert.Equal(beforePayload, File.ReadAllBytes(payload));

            doc.TileSize = 1;
            doc.PlaneHeight = 3;
            doc.PlaneCount = 1;
            marker.Name = "anchor";
            TileWorldFile.Save(doc, path);

            Assert.False(editing.IsDirty);
            Assert.Equal("Edited", TileWorldFile.Load(path).DisplayName);
        });
    }

    [Theory]
    [InlineData("object row", TileWorldRefusal.PrefabJsonMalformed, "$.objects[0]")]
    [InlineData("marker row", TileWorldRefusal.PrefabJsonMalformed, "$.markers[0]")]
    [InlineData("planes", TileWorldRefusal.PrefabPlaneCountMismatch, null)]
    [InlineData("empty dimensions", TileWorldRefusal.PrefabSizeNonPositive, null)]
    [InlineData("layer", TileWorldRefusal.LayerByteCountMismatch, null)]
    [InlineData("plane limit", TileWorldRefusal.WorldFileLimitExceeded, "planeCount")]
    public void Prefab_refusal_uses_the_load_reason_and_keeps_the_previous_file(string invalid,
        TileWorldRefusal reason, string? field)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("keep.json");
        var valid = new TilePrefab { Name = "keep", Width = 1, Height = 1, PlaneCount = 1, Planes = [null] };
        var draft = new TilePrefab { Name = "draft", Width = 1, Height = 1, PlaneCount = 1, Planes = [null] };
        switch (invalid)
        {
            case "object row": draft.Objects = [null!]; break;
            case "marker row": draft.Markers = [null!]; break;
            case "planes": draft.Planes = null!; break;
            case "empty dimensions": draft.Width = 0; draft.Planes = null!; break;
            case "layer": draft.Planes = [new TilePrefabPlane { Underlay = [1, 1] }]; break;
            case "plane limit":
                draft.PlaneCount = TileWriteBudget.Planes + 1;
                draft.Planes = [.. new TilePrefabPlane?[draft.PlaneCount]];
                break;
        }

        TilePrefabFile.Save(valid, path);
        byte[] before = File.ReadAllBytes(path);
        TilePendingSave.WithVersionWriterForTests(() =>
        {
            var error = Assert.Throws<TileWorldException>(() => TilePrefabFile.Save(draft, path));
            Assert.Equal(reason, error.Reason);
            Assert.Equal(TileWorldSaveOutcome.Refused, error.SaveOutcome);
            Assert.Equal(tmp.Path, error.WorldDirectory);
            Assert.Equal(path, error.SourceName);
            Assert.Equal(field, error.Field);
            Assert.Equal(before, File.ReadAllBytes(path));
        });
    }
}
