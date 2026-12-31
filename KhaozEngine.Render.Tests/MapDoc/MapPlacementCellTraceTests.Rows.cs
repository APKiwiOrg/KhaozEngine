using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementAnchorsMatricesAndExtentsMatchTheManagedReader()
    {
        var rows = new List<string> { "map\tplacement\tasset\tpose\tanswer" };
        foreach (string name in new[] { "rooms", "cave" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.FromDocument(doc);
            var scene = MapScenesWindow.Require(name, MapScenesWindow.Open(documents, assets).Acquire(MapScenesWindow.Full));
            using var release = scene.PreparationOwnership;
            Assert.NotEmpty(scene.Placements);
            foreach (var placement in scene.Placements)
                Add(name, placement.PlacementId, assets.GetAsset(placement.AssetId), NativeMapPlacements.Pose(scene, placement));
            if (name == "rooms")
            {
                var asset = assets.GetAsset("tree");
                Add(name, "-", asset, new(32000 - .0009, 123.5, -64000 + .0009, .375, 1.25));
                Add(name, "-", asset, new(-.0009, -.25, .0009, Math.PI / 2, .75));
                Add(name, "-", asset, new(0, 0, 0, 0, 1e-320));
                Add(name, "-", asset, new(1e30, 0, 0, 0, 1));
            }
        }
        Compare("placement-cell-transforms.tsv", rows);

        void Add(string map, string placement, MapResolvedAsset asset, MapEffectiveTransform pose)
        {
            string input = FormattableString.Invariant($"{map}\t{placement}\t{asset.Id}\t{Numbers(Bits(pose.X), Bits(pose.Y), Bits(pose.Z), Bits(pose.YawRadians), Bits(pose.Scale))}\t");
            try
            {
                long x = checked((long)Math.Floor(pose.X)), y = checked((long)Math.Floor(pose.Y)), z = checked((long)Math.Floor(pose.Z));
                var m = MapRenderTransform.ToLocal(pose, new(x, y, z));
                var bounds = NativeMapPlacements.Bounds(asset, pose);
                string matrix = Numbers(Bits(m.M11), Bits(m.M12), Bits(m.M13), Bits(m.M14),
                    Bits(m.M21), Bits(m.M22), Bits(m.M23), Bits(m.M24), Bits(m.M31), Bits(m.M32), Bits(m.M33), Bits(m.M34),
                    Bits(m.M41), Bits(m.M42), Bits(m.M43), Bits(m.M44));
                string extent = Numbers(Bits(bounds.MinX), Bits(bounds.MinY), Bits(bounds.MinZ), Bits(bounds.MaxX),
                    Bits(bounds.MaxY), Bits(bounds.MaxZ));
                rows.Add(input + FormattableString.Invariant($"{x},{y},{z},{matrix},{extent}"));
            }
            catch (OverflowException) { rows.Add(input + "NotRepresentable"); }
            catch (MapDocumentException refusal)
            {
                rows.Add(input + FormattableString.Invariant($"{refusal.Reason},{refusal.FieldPath ?? "-"}"));
            }
        }
    }

    static string Numbers(params ulong[] values) => string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
}
