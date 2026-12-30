using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPrefabInventoryTraceTests
{
    static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    [Fact]
    public void Inventory_preserves_counts_and_first_refusals()
    {
        string[] cases = MapPrefabInventoryCases.Build(Fixture).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        static bool Seeded(string row) => row.StartsWith("seed-", StringComparison.Ordinal) || row.StartsWith("shared-", StringComparison.Ordinal);
        Compare("prefab-inventory.tsv", string.Join('\n', cases.Where(row => !Seeded(row))) + "\n");
        Compare("prefab-inventory-seeds.tsv", string.Join('\n', cases.Where(Seeded)) + "\n");
    }

    [Fact]
    public void Child_byte_count_matches_the_canonical_writer()
    {
        var rows = new StringBuilder();
        var scenes = MapPrefabWalkCases.Directed(Fixture).ToArray();
        foreach (var (name, mode, input) in scenes.Where(row => row.Mode == "child" && row.Name != "unknown-record-type"))
        {
            MapPrefabChild child = MapPrefabJson.ReadChild(input);
            rows.AppendJoin('\t', name, input, Number(MapPrefabJson.Bytes(child).LongLength)).Append('\n');
        }
        Compare("prefab-inventory-child.tsv", rows.ToString());
    }

    internal static string InventoryRow(MapDocument document, MapAssetClosure assets, MapPrefabExpansionLimits limits)
    {
        try
        {
            var count = MapPrefabPreflight.Count(document, assets, limits);
            return Counters(count);
        }
        catch (MapDocumentException error) { return Refusal(error); }
    }

    internal static string Counters(MapPrefabExpansionWork count) => string.Join(',',
        new[] { count.Instances, count.Children, count.ReferenceEdges, count.Patches, count.Records, count.GeometryElements,
            count.Bindings, count.Overrides, count.Transfers, count.PayloadBytes }.Select(n => Number(n)));

    internal static string Refusal(MapDocumentException error) => string.Join('|', "E", Number((int?)error.Reason),
        error.Operation ?? "-", error.Budget ?? "-", Number(error.ActualCount), Number(error.ActualByteCount),
        Number(error.Limit), error.AssetId ?? "-", error.ResourceId ?? "-", error.SubjectKind ?? "-",
        Number((int?)error.ExpectedResourceKind), error.ExpectedSchema ?? "-", error.FieldPath ?? "-", error.DocumentId ?? "-");

    internal static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    internal static void Compare(string file, string text)
    {
        if (Environment.GetEnvironmentVariable("KE_MAP_INVENTORY_UPDATE") is { } folder)
            File.WriteAllText(Path.Combine(folder, file), text);
        else
            Assert.Equal(File.ReadAllText(Path.Combine(Fixture, file)).ReplaceLineEndings("\n"), text);
    }
}
