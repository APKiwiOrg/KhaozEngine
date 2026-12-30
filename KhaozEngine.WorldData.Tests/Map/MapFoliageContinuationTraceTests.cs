using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapFoliageContinuationTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Unavailable_density_preserves_the_following_reads_and_charges()
    {
        string folder = Path.Combine(Fixture, "maps", "shore");
        string tiled = Path.Combine(folder, "tiled");
        var variant = Customize(tiled);
        string setup = string.Join('\t', variant.BankFile, variant.DeckFile, Convert.ToHexStringLower(variant.Bytes),
            variant.Manifest) + "\n";
        var trace = new StringBuilder();
        Add(trace, folder, variant, "two-missing", false, long.MaxValue);
        Add(trace, folder, variant, "damaged-and-missing", true, long.MaxValue);
        Add(trace, folder, variant, "next-chunk-limit", false, 4500);
        Add(trace, folder, variant, "metadata-limit", false, 5500);
        if (Environment.GetEnvironmentVariable("KE_MAP_FOLIAGE_CONTINUATION_UPDATE") is { } directory)
        {
            File.WriteAllText(Path.Combine(directory, "foliage-continuation-map.tsv"), setup);
            File.WriteAllText(Path.Combine(directory, "foliage-continuation.tsv"), trace.ToString());
        }
        else
        {
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "foliage-continuation-map.tsv")).ReplaceLineEndings("\n"), setup);
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, "foliage-continuation.tsv")).ReplaceLineEndings("\n"), trace.ToString());
        }
    }

    static Variant Customize(string folder)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "map.json")))!;
        var packs = root["foliage"]!["packs"]!.AsArray();
        var deck = root["foliage"]!["layers"]!.AsArray().Single(row => (string?)row!["id"] == "deck")!;
        var chunks = deck["chunks"]!.AsArray();
        var first = chunks.Single(row => (int?)row!["x"] == 0)!;
        var second = chunks.Single(row => (int?)row!["x"] == 1)!;
        string oldHash = (string)first["packSha256"]!;
        string secondHash = (string)second["packSha256"]!;
        var owner = first["ownerRegion"]!;
        string region = FormattableString.Invariant($"tiles/foliage/r_{(int)owner["x"]!}_{(int)owner["z"]!}/");
        string bankFile = region + oldHash + ".pack";
        var chunk = MapFoliageRegionPack.Decode(File.ReadAllBytes(Path.Combine(folder, bankFile))).Single();
        byte[] density = chunk.CopyDensity();
        density[17] ^= 1;
        var revised = new MapFoliageChunk(chunk.Key, density);
        byte[] bytes = MapFoliageRegionPack.Encode([revised]);
        string hash = MapFoliageRegionPack.Digest(bytes);
        first["sha256"] = revised.Sha256;
        first["packSha256"] = hash;
        packs.Single(row => (string?)row!["layerId"] == "deck" && (string?)row["payloadSha256"] == oldHash)!["payloadSha256"] = hash;
        packs.Remove(packs.Single(row => (string?)row!["layerId"] == "deck" && (string?)row["payloadSha256"] == secondHash));
        chunks.Remove(second);
        return new(bankFile, region + hash + ".pack", bytes, root.ToJsonString());
    }

    static void Add(StringBuilder trace, string folder, Variant variant, string name, bool damage, long sourceLimit)
    {
        var target = Directory.CreateTempSubdirectory("khaoz-foliage-trace-");
        try
        {
            string sourcePath = Path.Combine(folder, "tiled");
            foreach (string file in Directory.GetFiles(sourcePath, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(target.FullName, Path.GetRelativePath(sourcePath, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            string bank = Path.Combine(target.FullName, variant.BankFile);
            string deck = Path.Combine(target.FullName, variant.DeckFile);
            File.WriteAllText(Path.Combine(target.FullName, "map.json"), variant.Manifest);
            File.WriteAllBytes(deck, variant.Bytes);
            if (damage)
            {
                byte[] bytes = File.ReadAllBytes(bank);
                bytes[^1] ^= 1;
                File.WriteAllBytes(bank, bytes);
            }
            else
                File.Delete(bank);
            File.Delete(deck);
            using var document = MapDocumentSource.OpenTiled(target.FullName);
            var assets = MapAssetClosure.Load(document.Manifest.NativeAssets, new MapDirectoryAssetSource(folder));
            var scene = MapSceneSource.Capture(document, assets).Source!;
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(40, 40), new(41, 41), null, null,
                Enum.GetValues<MapSurfaceRole>(), null, new()), new(40, -1, 40, 41, 1, 41), 0);
            var layers = scene.Data.Foliage!.Layers;
            var bankLayer = layers.Single(layer => layer.Id == "bank");
            var deckLayer = layers.Single(layer => layer.Id == "deck");
            var admission = new MapSceneAdmission(scene.Data.Limits, foliageLimits: new(MaxSourceUtf8Bytes: sourceLimit));
            var result = MapSceneAcquisition.Run(scene, scope, admission,
                new([(bankLayer, new(0, 0)), (deckLayer, new(0, 0))],
                    new HashSet<MapSceneResourceKey> { new("Placement", "roof") }, []));
            trace.AppendJoin('\t', name, Number(sourceLimit), result.Status.ToString(), Keys(result.Witness.Required),
                Keys(result.Witness.Present), Keys(result.Witness.Unavailable), Number(admission.FoliageSourceUtf8Bytes),
                Number(result.Work.MetadataRows), Number(result.Work.PayloadReads), result.Capacity?.LimitName ?? "-",
                result.Capacity?.Requested.ToString(CultureInfo.InvariantCulture) ?? "-").Append('\n');
        }
        finally
        {
            target.Delete(recursive: true);
        }
    }

    static string Keys(IEnumerable<MapSceneResourceKey> rows) => string.Join(',', rows.Select(row => row.Kind + ":" + row.Id));
    static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    sealed record Variant(string BankFile, string DeckFile, byte[] Bytes, string Manifest);
}
