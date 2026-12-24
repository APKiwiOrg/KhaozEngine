using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.WaterChannelOracle;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays the Materials and Water channel steps from live catalogs and documents.</summary>
internal static class TileWaterChannelRows
{
    private static readonly string[] MaterialNames =
    [
        "key", "id", "kind", "name", "color", "texture", "normal_texture", "roughness_texture", "height_texture", "source_name", "is_file",
        .. Optional("texture_repeats_per_metre"), .. Optional("height_blend_sharpness"), "has_feather", .. Optional("feather_width_metres"),
        .. Optional("feather_breakup"), "tiling", "has_steep", "steep_material_key", .. Optional("steep_from_degrees"), .. Optional("steep_to_degrees"),
    ];

    private static readonly string[] OriginNames = ["origin.x", "origin.z", "metres_per_tile"];
    private static readonly string[] BodyNames = ["surface_y_metres", "rectangle_offset", "rectangle_count"];
    private static readonly string[] RectangleNames = ["x", "z", "width", "height"];

    private static string[] Optional(string name) => [name + ".value", name + ".present"];

    internal static TileRowFrame Replay(TileCommand command)
    {
        if (Environment.GetEnvironmentVariable("KETT_ROWS") is { Length: > 0 } folder) Write(folder, command, Read(command));
        var answers = command.Word(0) == BuildMaterials ? ReadCatalogs(command).Select(Materials) : Water(command);
        return TileOracleTests.AssertRows(command, [.. answers.SelectMany(Frame)]);
    }

    /// <summary>Loads each entry from a source of its own, so that they keep their order, then edits all of them live.</summary>
    private static Channel Materials(Material[] entries)
    {
        var folder = Directory.CreateTempSubdirectory("tile-materials-");
        try
        {
            var catalogs = TileWorldCatalogs.Merge([.. entries.Select(entry =>
                entry.IsFile ? FromFile(entry.Key, Path.Combine(folder.FullName, entry.SourceName)) : Labelled(entry.Key, entry.SourceName))]);
            foreach (var entry in entries) Edit(catalogs.Materials[(ushort)entry.Key], entry);
            return new([], [[.. catalogs.Materials.OrderBy(entry => entry.Key).Select(entry => MaterialRow(Current(catalogs, entry.Key, entry.Value)))]]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string Json(int key) => JsonSerializer.Serialize(new
    {
        materials = new[] { new { id = key, name = "source", color = "#000000" } },
        archetypes = Array.Empty<object>(),
    });

    private static TileWorldCatalogs Labelled(int key, string source) => TileWorldCatalogs.LoadJson(Json(key), source);

    private static TileWorldCatalogs FromFile(int key, string path)
    {
        File.WriteAllText(path, Json(key));
        return TileWorldCatalogs.Load([path]);
    }

    private static void Edit(GroundMaterial live, Material entry)
    {
        live.Id = (ushort)entry.Id;
        live.Kind = (GroundMaterialKind)entry.Kind;
        live.Name = entry.Name!;
        live.Color = entry.Color!;
        live.Texture = entry.Texture;
        live.NormalTexture = entry.NormalTexture;
        live.RoughnessTexture = entry.RoughnessTexture;
        live.HeightTexture = entry.HeightTexture;
        live.TilesPerMetre = entry.TilesPerMetre;
        live.HeightBlendSharpness = entry.HeightBlendSharpness;
        live.Feather = entry.HasFeather ? new() { WidthMetres = entry.WidthMetres, Breakup = entry.Breakup } : null;
        live.AntiTiling = (GroundMaterialAntiTiling)entry.Tiling;
        live.Steep = entry.HasSteep
            ? new() { Material = (ushort)entry.SteepKey, FromDegrees = entry.FromDegrees, ToDegrees = entry.ToDegrees } : null;
    }

    /// <summary>A file goes by its name without the folder that this run made for it.</summary>
    private static Material Current(TileWorldCatalogs catalogs, ushort key, GroundMaterial live)
    {
        var (source, isFile) = catalogs.MaterialOrigin(key);
        return new(key, live.Id, (int)live.Kind, live.Name, live.Color, live.Texture, live.NormalTexture, live.RoughnessTexture, live.HeightTexture,
            isFile ? Path.GetFileName(source) : source, isFile, live.TilesPerMetre, live.HeightBlendSharpness,
            live.Feather is not null, live.Feather?.WidthMetres, live.Feather?.Breakup, (int)live.AntiTiling,
            live.Steep is not null, live.Steep?.Material ?? 0, live.Steep?.FromDegrees, live.Steep?.ToDegrees);
    }

    private static List<Channel> Water(TileCommand command)
    {
        var answers = new List<Channel>();
        foreach (var scene in ReadScenes(command, out int queries))
        {
            var document = new TileWorldDocument();
            TileCellsParityTests.Apply(document, scene.World);
            foreach (var key in scene.Unloaded) document.UnloadedRegionHashes.Add(new(key.Rx, key.Rz), "AbC");
            var catalogs = TileWorldCatalogs.Merge([.. scene.Materials.Select(row => Labelled(row.Key, "water"))]);
            foreach (var (key, id, kind) in scene.Materials)
                (catalogs.Materials[(ushort)key].Id, catalogs.Materials[(ushort)key].Kind) = ((ushort)id, (GroundMaterialKind)kind);
            for (int at = queries; at < command.Payload.Length / sizeof(uint); at += GroundChannelOracle.QueryWords)
            {
                GroundChannelOracle.ReadQuery(command, at, out var key, out int plane);
                answers.Add(Collect(document, catalogs, new(key.Rx, key.Rz), plane));
            }
        }
        return answers;
    }

    private static Channel Collect(TileWorldDocument live, TileWorldCatalogs catalogs, RegionCoord region, int plane)
    {
        var found = TileWaterBodies.Collect(live, catalogs, region, plane);
        var bodies = new List<TileRow[]>();
        var rectangles = new List<TileRow[]>();
        foreach (var body in found)
        {
            bodies.Add(BodyRow(body.SurfaceY, (uint)rectangles.Count, (uint)body.Rects.Count));
            rectangles.AddRange(body.Rects.Select(rect => RectangleRow(rect.X, rect.Z, rect.Width, rect.Height)));
        }
        return new(OriginRow(region.OriginX, region.OriginZ, live.TileSize), [[.. bodies], [.. rectangles]]);
    }

    /// <summary>Every row of a step as text, one table for each kind of row, for compare-tile-rows.py.</summary>
    private static void Write(string folder, TileCommand command, Channel[] answers)
    {
        if (command.Word(0) == BuildMaterials)
        {
            Table("materials", MaterialNames, answer => answer.Tables[0]);
            return;
        }
        Table("origins", OriginNames, answer => [answer.Origin]);
        Table("bodies", BodyNames, answer => answer.Tables[0]);
        Table("rectangles", RectangleNames, answer => answer.Tables[1]);

        void Table(string name, string[] columns, Func<Channel, TileRow[][]> rows)
        {
            using var file = new StreamWriter(Path.Combine(folder, $"{command.Step}-{name}.managed.tsv")) { NewLine = "\n" };
            file.WriteLine(string.Join('\t', (string[])["answer", .. columns]));
            foreach (var (answer, index) in answers.Select((answer, index) => (answer, index)))
                foreach (var row in rows(answer))
                    file.WriteLine(string.Join('\t', (string[])[Text(index), .. row.Select(Spelled)]));
        }

        static string Spelled(TileRow field) => field.Type switch
        {
            TileFieldType.F32 => $"0x{field.Bits:x8}",
            TileFieldType.I32 => Text((int)field.Bits),
            TileFieldType.RawUtf16LE => field.Text is { } text ? $"\"{string.Concat(text.Select(Unit))}\"" : "absent",
            _ => Text((long)field.Bits),
        };

        static string Unit(char unit) => unit is >= ' ' and <= '~' and not '"' and not '\\' ? unit.ToString() : $"\\u{(int)unit:x4}";

        static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
