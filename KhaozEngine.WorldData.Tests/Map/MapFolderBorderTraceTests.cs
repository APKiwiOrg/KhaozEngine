using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes the rows of the border map by square, and what format 9 finds in each square of it.</summary>
public sealed class MapFolderBorderTraceTests
{
    const string TraceFile = "folder-border.tsv";
    const int Square = MapFolderRows.Square;

    [Fact]
    public void Things_that_reach_over_the_border_of_two_regions()
    {
        var (document, assets) = MapFolderBorderMap.Build();
        Assert.Empty(MapDocumentValidator.Validate(document, MapDocRegistry.CreateDefault()));
        Assert.Empty(MapPrefabValidation.Validate(document, assets));
        Assert.Empty(MapTopologyReferenceValidator.Validate(document.Surfaces.Refs, document.Surfaces.Patches.Values));

        var trace = new StringBuilder();
        var effective = MapNativeResolution.Resolve(document, assets, PrefabFixtures.Options()).EffectiveResources!;
        // Only the stage, the dock and what stands on the western half of the stage are in the square (-1, -1).
        foreach (string row in MapFolderRows.Of(document, -1, West)) Row(trace, row);

        using var source = MapDocumentSource.FromDocument(document);
        MapSceneSource scene = MapScenesWindow.Open(source, assets);
        foreach (string asset in scene.Data.RequiredAssets.Order(StringComparer.Ordinal)) Row(trace, "asset", asset);
        for (int z = -2; z <= 0; z++)
            for (int x = -2; x <= 1; x++)
                Window(trace, scene, x, z);
        foreach (var marker in effective.EffectiveMarkers.OrderBy(m => m.Id, StringComparer.Ordinal)) Marker(trace, marker);
        Points(trace, document, effective.Product.CapturedContext);
        Stage(trace, document, assets);
        Assert.All(["sign", "near-sign"], sign =>
        {
            Assert.Contains("Placement:stage", scene.Data.Dependencies["Marker:" + sign]);
            Assert.Equal(MapFolderBorderMap.StageFloor, effective.MarkerSupports.Single(s => s.MarkerId == sign).Support.Face?.Patch?.SurfaceId);
        });
        MapPrefabInventoryTraceTests.Compare(TraceFile, trace.ToString());
    }

    /// <summary>What the model of the stage brings, by its names in the world.</summary>
    static void Stage(StringBuilder trace, MapDocument document, MapAssetClosure assets)
    {
        var owners = MapEffectiveResolutionKernel.Enumerate(MapEffectiveResolutionInput.FromDocument(document), assets).Owners;
        foreach (var (key, owner) in owners.Where(o => o.Value == "stage").OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            int kind = key.IndexOf(':');
            Row(trace, "brought", key[..kind], key[(kind + 1)..], owner);
        }
    }

    /// <summary>The owners and patches that format 9 needs for a square because their own box touches it.</summary>
    static void Window(StringBuilder trace, MapSceneSource scene, int x, int z)
    {
        const float inside = .25f;
        float minX = x * Square + inside, minZ = z * Square + inside, maxX = (x + 1) * Square - inside, maxZ = (z + 1) * Square - inside;
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(minX, minZ), new(maxX, maxZ), null, null, Enum.GetValues<MapSurfaceRole>(), null, new()),
            new(minX, -128, minZ, maxX, 128, maxZ), MapSceneChannels.All);
        var result = scene.Acquire(scope);
        Assert.True(result.Witness.CompleteForScope, string.Join('\n', result.Findings));
        var names = result.Witness.Required.Where(key => scene.Data.MetadataByKey.TryGetValue(key, out var row) &&
                row.Bounds.MinX <= maxX && row.Bounds.MaxX >= minX && row.Bounds.MinZ <= maxZ && row.Bounds.MaxZ >= minZ)
            .Select(key => scene.Data.Producing.TryGetValue(key, out string? owner) ? owner
                : scene.Data.NativePatches.TryGetValue(key, out var patch) ? "Patch:" + Name(patch.Key) : null);
        foreach (string name in names.OfType<string>().Distinct().Order(StringComparer.Ordinal)) Row(trace, "window", x, z, name);
        result.Scene?.PreparationOwnership?.Dispose();
    }

    static string Name(MapPatchKey key) => new JsonArray(key.SurfaceId, key.SlotX.ToString(CultureInfo.InvariantCulture),
        key.SlotZ.ToString(CultureInfo.InvariantCulture)).ToJsonString();

    static bool West(string name) => name is "stage" or "dock" or "near-sign" or "near-mask";

    // The markers of the buildings belong to the square (0, -1), wherever they stand themselves.
    static void Marker(StringBuilder trace, MapEffectiveMarker marker) => Row(trace, "marker", new JsonArray("marker", marker.Id, marker.Name, marker.Role,
        marker.ArchetypeId, marker.Enabled, marker.Position.X.ToDouble(), marker.Position.Y.ToDouble(), marker.Position.Z.ToDouble(), West(marker.Id) ? -1 : 0, -1).ToJsonString());

    /// <summary>Where the points of every record lie in the world, by the building that brings it or by its own name.</summary>
    static void Points(StringBuilder trace, MapDocument document, MapEffectiveContext context)
    {
        var records = context.Surfaces.Patches.OrderBy(p => p.Key).SelectMany(p => p.Value.Records).ToDictionary(r => r.Id, StringComparer.Ordinal);
        var buildings = document.Prefabs!.Instances.SelectMany(i => i.Bindings.Entries.Where(b => b.Child.Kind == MapPrefabChildKind.Record).Select(b => (b.WorldId, i.Id)))
            .ToDictionary(StringComparer.Ordinal);
        foreach (var record in records.Values)
        {
            string owner = buildings.TryGetValue(record.Id, out string? building) ? "instance\t" + building : "record\t" + record.Id;
            var points = Of(record).Distinct().ToArray();
            foreach (var (x, z) in points.Where(p => p.X == points.Min(q => q.X) || p.X == points.Max(q => q.X)))
                Row(trace, "point", owner, Bits(x), Bits(z));
        }

        IEnumerable<(double X, double Z)> Of(MapTopologyRecord record) => record switch
        {
            MapBoundaryChain chain => chain.Vertices.Select(v => World(v.Vertex)),
            MapSurfaceSeam seam => new[] { seam.First.From, seam.First.To, seam.Second.From, seam.Second.To }.Select(World),
            MapWallStrip strip => Of(records[strip.LowerChain.Id]).Concat(Of(records[strip.UpperChain.Id])),
            MapCavePortal portal => portal.Interval.Select(World).Concat(Of(records[portal.BandBottom.Id]))
                .Concat(portal.BandTop is { } top ? Of(records[top.Id]) : []),
            MapHorizontalOpening opening => opening.SlotCells.SelectMany(cell => Corners(opening.Patch, cell)),
            MapSpaceFootprint footprint => footprint.SlotCells.SelectMany(cell => Corners(footprint.Lattice, cell)),
            _ => [],
        };
        (double, double) World(MapLatticeVertex vertex)
        {
            var point = MapEffectiveGeometry.Vertex(context, vertex);
            return (point.X.ToDouble(), point.Z.ToDouble());
        }
        IEnumerable<(double, double)> Corners(MapPatchKey patch, int cell) =>
            MapEffectiveGeometry.CellPolygon(context, patch, cell).Select(c => (c.X.ToDouble(), c.Z.ToDouble()));
    }

    static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    static void Row(StringBuilder trace, params object[] fields) =>
        trace.AppendJoin('\t', fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture))).Append('\n');
}
