using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneFoliageTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Foliage_windows_admit_the_managed_chunks_in_both_storage_forms()
    {
        var trace = new StringBuilder();
        string folder = Path.Combine(Fixture, "maps", "shore");
        foreach (string form in new[] { "whole", "tiled" })
        {
            using var document = form == "whole"
                ? MapDocumentSource.FromDocument(MapDocumentFile.ReadTextContents(
                    File.ReadAllText(Path.Combine(folder, "whole.json")), new(), "foliage demand"))
                : MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
            var assets = MapAssetClosure.Load(document.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
            var source = MapSceneSource.Capture(document, assets).Source!;
            var layers = source.Data.Foliage!.Layers;
            var all = layers.Reverse().SelectMany(layer => layer.ChunkDigests.Reverse().Select(row => (Layer: layer, Chunk: row.Key))).ToArray();
            var bank = layers.Single(layer => layer.Id == "bank");
            var first = bank.ChunkDigests[0].Key;
            Add(trace, source, form, "reverse", all);
            Add(trace, source, form, "repeated", [(bank, first), (bank, first), (bank, new(0, 0))]);
            Add(trace, source, form, "empty", [(bank, new(32767, 32767))]);
            Add(trace, source, form, "pack-charge", [(bank, first)]);
        }
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_PACK_UPDATE") is { } directory)
            File.WriteAllText(Path.Combine(directory, "scene-foliage.tsv"), trace.ToString());
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "scene-foliage.tsv")).ReplaceLineEndings("\n"), trace.ToString());
    }

    static void Add(StringBuilder output, MapSceneSource source, string form, string name,
        IReadOnlyList<(MapFoliageLayer Layer, MapFoliageChunkKey Chunk)> requests)
    {
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(40, 40), new(41, 41), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(40, -1, 40, 41, 1, 41), 0);
        var limits = name == "pack-charge" ? new MapFoliageContextLimits(MaxSourceUtf8Bytes: 2099) : null;
        var admission = new MapSceneAdmission(source.Data.Limits, foliageLimits: limits);
        var result = MapSceneAcquisition.Run(source, scope, admission, new(requests, new HashSet<MapSceneResourceKey>(), []));
        string Layer(MapFoliageLayer layer) => layer.Id + ":" +
            string.Join(',', layer.Chunks.Select(row => Key(row.Key) + "=" + row.Sha256));
        output.AppendJoin('\t', form, name,
            string.Join(',', requests.Select(row => row.Layer.Id + "/" + Key(row.Chunk))), result.Status.ToString(),
            Keys(result.Witness.Required), Keys(result.Witness.Present), Keys(result.Witness.KnownEmpty), Keys(result.Witness.Unavailable),
            result.Scene is { CapturedFoliage: { } foliage } ? string.Join(';', foliage.Layers.Select(Layer)) : "-",
            admission.FoliageSourceUtf8Bytes.ToString(CultureInfo.InvariantCulture),
            result.Capacity?.LimitName ?? "-", result.Capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-").Append('\n');
    }

    static string Keys(IEnumerable<MapSceneResourceKey> keys) => string.Join(',',
        keys.Where(key => key.Kind == "Foliage").Select(key => key.Id));

    static string Key(MapFoliageChunkKey key) => FormattableString.Invariant($"{key.X}/{key.Z}");
}
