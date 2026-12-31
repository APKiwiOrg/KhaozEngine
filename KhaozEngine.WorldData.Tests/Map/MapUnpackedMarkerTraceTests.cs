using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.Tests.MapDoc.Prefabs;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Writes the rows of one building before and after it is unpacked, at a place that binary32 rounds.</summary>
public sealed class MapUnpackedMarkerTraceTests
{
    const string Building = "bath", TraceFile = "unpacked-marker.tsv";

    [Fact]
    public void A_marker_keeps_its_place_in_the_rows_of_an_unpacked_building()
    {
        var village = PrefabFixtures.Village();
        var place = new MapTransform(new(2.1f, .3f, -16.7f), .371f, .7f);
        var packed = MapPrefabEdits.Prepare(village.Document, village.Assets, new MapMovePrefab(Building, place)).After;
        var unpacked = MapPrefabEdits.Prepare(packed, village.Assets, new MapUnpackPrefab(Building)).After;

        var trace = new StringBuilder();
        Row(trace, "packed", "instance", Rows(packed, "prefabs", "instances").Single(row => Id(row, "id") == Building));
        Row(trace, "unpacked", "marker",
            Rows(unpacked, "buildingIntent", "markers").Single(row => Id(row, "id") == Building + "/entry"));
        Row(trace, "unpacked", "transform", Rows(unpacked, "nativeResourceTransforms")
            .Single(row => Id(row, "kind") == "Marker" && Id(row, "ownerId") == Building + "/entry"));
        MapPrefabInventoryTraceTests.Compare(TraceFile, trace.ToString());
    }

    static JsonNode[] Rows(MapDocument document, params string[] path) =>
        [.. path.Aggregate(JsonNode.Parse(MapDocumentFile.SaveText(document))!, (node, name) => node[name]!).AsArray()
            .Select(row => row!)];

    static string Id(JsonNode row, string member) => row[member]!.GetValue<string>();

    static void Row(StringBuilder trace, string state, string list, JsonNode row) =>
        trace.Append(state).Append('\t').Append(list).Append('\t').Append(row.ToJsonString()).Append('\n');
}
