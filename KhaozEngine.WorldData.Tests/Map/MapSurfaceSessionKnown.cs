using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>What the questions and the damages of a tiled map can name.</summary>
internal sealed class MapSurfaceSessionKnown
{
    internal readonly Dictionary<char, int> Files;
    internal readonly string[] Pages, Spaces;
    internal readonly (MapSurfaceIndexEntry Entry, MapExactRect World)[] Entries;

    internal MapSurfaceSessionKnown(string folder)
    {
        Files = "dip".ToDictionary(kind => kind, kind => MapSurfaceSessionFolder.Files(folder, kind).Length);
        Pages = MapSurfaceSessionFolder.Files(folder, 'i').Select(File.ReadAllText).ToArray();
        MapStoredSurfaceSource source = MapStoredSurfaceSource.Open(folder);
        using IMapSurfaceAcquisitionSession all = source.OpenAcquisition(new(default, new(-5000, -5000), new(5000, 5000), null, null,
            [MapSurfaceRole.SupportFloor, MapSurfaceRole.Ceiling, MapSurfaceRole.PaintOverride], null, new(1000, MaxPageReads: 1000)));
        Assert.Equal(MapFindStatus.Complete, all.FindPatches().Status);
        Entries = source.Index.Entries.Select(e => (e, MapSurfaceRanges.World(e.Cells, source.Surfaces.Single(s => s.Id == e.Key.SurfaceId).Frame))).ToArray();
        Spaces = Entries.SelectMany(e => e.Entry.SpaceIds).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Changes one field of an index page.</summary>
    internal string Edit(ref MapGroundRandom dice, int page, int wrong)
    {
        MapSurfaceIndexEntry entry = Entries.First(e => Pages[page].Contains(e.Entry.PayloadSha256, StringComparison.Ordinal)).Entry;
        string hash = wrong == 0 ? entry.SemanticSha256 : entry.PayloadSha256;
        (string before, string after) = wrong switch
        {
            0 => (hash, (hash[0] == '0' ? '1' : '0') + hash[1..]),
            1 => (hash, Entries[dice.Below(Entries.Length)].Entry.PayloadSha256),
            2 => (FormattableString.Invariant($"\"minHeightUnits\":{entry.MinHeightUnits}"), FormattableString.Invariant($"\"minHeightUnits\":{entry.MinHeightUnits - 1}")),
            3 => (FormattableString.Invariant($"\"maxHeightUnits\":{entry.MaxHeightUnits}"), FormattableString.Invariant($"\"maxHeightUnits\":{entry.MaxHeightUnits + 1}")),
            4 => ("\"recordIds\":[", entry.RecordIds.Count == 0 ? "\"recordIds\":[\"!\"" : "\"recordIds\":[\"!\","),
            5 => ("\"dependencies\":[]", "\"dependencies\":[{\"surfaceId\":\"" + entry.Key.SurfaceId + "\",\"slotX\":\"77\",\"slotZ\":\"77\"}]"),
            _ => (FormattableString.Invariant($"\"cells\":{{\"minX\":{entry.Cells.MinX},"), FormattableString.Invariant($"\"cells\":{{\"minX\":{entry.Cells.MinX - (MapSurfaceRanges.Floor(entry.Cells.MinX, 64) * 64 == entry.Cells.MinX ? 0 : 1)},")),
        };
        return FormattableString.Invariant($"ei{page}~{before}~{after}");
    }
}
