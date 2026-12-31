using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes the batch digest of map format 10 from the parts of today's digest.</summary>
internal static class MapFoliageBatchScope
{
    internal static string Digest(IMapFoliageInputs context, MapFoliageLayer layer, MapFoliageChunkKey chunk, string today)
    {
        bool off = MapFoliageDistribution.KnownOffRaster(layer, MapFoliageDistribution.Rectangle(layer, chunk));
        var clearance = off ? null : MapFoliageClearance.Prepare(context, layer, chunk, new MapFoliageLimits());
        string[] parts = off ? ["off-raster", MapFoliageDependencies.PolicyPart(layer), MapFoliageDependencies.RasterPart(layer)]
            : [.. clearance!.DependencyParts];
        // The same writer reaches today's answer first, so only the name and the raster part differ below.
        Assert.Equal(today, Write("kemap/foliage-batch/2", layer, chunk, parts, clearance));
        string raster = Assert.Single(parts, part => part == MapFoliageDependencies.RasterPart(layer));
        string scoped = Raster(layer, chunk, raster);
        return Write("kemap/foliage-batch/3", layer, chunk, [.. parts.Select(part => part == raster ? scoped : part)], clearance);
    }

    static string Raster(MapFoliageLayer layer, MapFoliageChunkKey chunk, string today)
    {
        string place = string.Join('|', today.Split('|').Take(4));
        return Samples(layer, chunk.X, true) is { } x && Samples(layer, chunk.Z, false) is { } z
            ? string.Create(CultureInfo.InvariantCulture, $"{place}|{x.First}|{z.First}|{x.Last}|{z.Last}") : place + "|off";
    }

    static (int First, int Last)? Samples(MapFoliageLayer layer, int chunk, bool x)
    {
        float origin = x ? layer.OriginX : layer.OriginZ;
        int end = (x ? layer.Width : layer.Depth) - 1;
        float low = MapFoliageSupport.RasterCoordinate(MapFoliageRasterReads.Edge(layer, chunk, x), origin, layer.CellSize);
        float high = MapFoliageSupport.RasterCoordinate(MathF.BitDecrement(MapFoliageRasterReads.Edge(layer, chunk + 1L, x)),
            origin, layer.CellSize);
        if (high < 0 || low > end) return null;
        return ((int)MathF.Floor(MathF.Max(0, low)), Math.Min((int)MathF.Floor(MathF.Min(end, high)) + 1, end));
    }

    static string Write(string scheme, MapFoliageLayer layer, MapFoliageChunkKey chunk, IReadOnlyList<string> parts,
        MapPreparedFoliageClearance? clearance) => MapCanonical.HashHex(w =>
    {
        w.WriteStartArray();
        w.WriteStringValue(scheme);
        w.WriteStringValue(layer.Id);
        foreach (int number in new[] { chunk.X, chunk.Z, 1 }) w.WriteNumberValue(number);
        foreach (string part in parts) w.WriteStringValue(part);
        if (clearance is not null) Inputs();
        w.WriteEndArray();

        void Inputs()
        {
            w.WriteNumberValue(layer.Seed);
            foreach (float value in new[] { layer.Spacing, layer.ScaleMin, layer.ScaleMax, layer.RootOffset })
                w.WriteNumberValue(BitConverter.SingleToInt32Bits(value));
            var assets = clearance.Support.Assets!;
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var model in layer.Models)
            {
                var asset = assets.GetAsset(model.AssetId);
                w.WriteStringValue(model.AssetId);
                w.WriteNumberValue(BitConverter.SingleToInt32Bits(model.Weight));
                w.WriteNumberValue(BitConverter.SingleToInt32Bits(asset.SourceUnitsToMetres));
                foreach (string id in asset.MaterialResourceIds.Prepend(asset.MeshResourceId)) Resource(id);
            }
            foreach (var material in layer.Materials) Resource(material.ResourceId);

            void Resource(string id)
            {
                w.WriteStringValue(id);
                Closure(id);
            }

            void Closure(string id)
            {
                if (!written.Add(id)) return;
                var resource = assets.GetResource(id);
                w.WriteStartArray();
                w.WriteStringValue(id);
                w.WriteStringValue(resource.Reference.Sha256);
                w.WriteNumberValue((int)resource.Kind);
                w.WriteStartArray();
                foreach (string dependency in resource.Dependencies) w.WriteStringValue(dependency);
                w.WriteEndArray();
                w.WriteEndArray();
                foreach (string dependency in resource.Dependencies) Closure(dependency);
            }
        }
    });
}
