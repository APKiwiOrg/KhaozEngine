using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

internal static class TileOracleRunner
{
    internal const uint FamilyWidth = 1000;

    internal static TileRow[] Evaluate(in TileCommand input) => input.Opcode switch
    {
        TileOpcode.Catalog when input.Step >= CatalogOracle.First => CatalogOracle.Evaluate(input),
        TileOpcode.Catalog => CatalogSchemaOracle.Evaluate(input),
        TileOpcode.Identity => IdentityOracle.Evaluate(input),
        TileOpcode.Edit when IsBridge(input) => BridgeSnapshot(input.Step),
        TileOpcode.Edit or TileOpcode.Unload or TileOpcode.Delete or TileOpcode.Reload => ResidencyOracle.Evaluate(input),
        TileOpcode.Scope => PublicationOracle.Evaluate(input),
        TileOpcode.Live => LiveOracle.Evaluate(input),
        TileOpcode.Coordinates when input.Step >= LatticeOracle.First => LatticeOracle.Evaluate(input),
        TileOpcode.Coordinates => CoordinatesOracle.Evaluate(input),
        TileOpcode.Ground when input.Step >= GroundRayOracle.First => GroundRayOracle.Evaluate(input),
        TileOpcode.Ground when input.Step >= DrawnOracle.First => DrawnOracle.Evaluate(input),
        TileOpcode.Ground when input.Step >= MeshOracle.First => MeshOracle.Evaluate(input),
        TileOpcode.Ground => CellsOracle.Evaluate(input),
        TileOpcode.Collision when input.Step >= RebakeOracle.First => RebakeOracle.Evaluate(input),
        TileOpcode.Collision when input.Step >= BakeOracle.First => BakeOracle.Evaluate(input),
        TileOpcode.Collision when input.Step >= MovementOracle.First => MovementOracle.Evaluate(input),
        TileOpcode.Collision => MapOracle.Evaluate(input),
        TileOpcode.Pathfinder when input.Step >= PathWireOracle.First => PathWireOracle.Evaluate(input),
        TileOpcode.Pathfinder => PathOracle.Evaluate(input),
        TileOpcode.Placement => PlacementOracle.Evaluate(input),
        TileOpcode.Walk when input.Step >= WalkOracle.First => WalkOracle.Evaluate(input),
        TileOpcode.Walk => WalkRowsOracle.Evaluate(input),
        TileOpcode.Boxes when input.Step >= PhysicsRowsOracle.First => PhysicsRowsOracle.Evaluate(input),
        TileOpcode.Boxes when input.Step >= BoxesOracle.First => BoxesOracle.Evaluate(input),
        TileOpcode.Boxes => LowestOracle.Evaluate(input),
        TileOpcode.Water when input.Step >= WaterOracle.First => WaterOracle.Evaluate(input),
        TileOpcode.Water => WaterMaskOracle.Evaluate(input),
        TileOpcode.Clearance when input.Step >= ClearanceOracle.First => ClearanceOracle.Evaluate(input),
        TileOpcode.Clearance when input.Step >= ClearanceRulesOracle.First => ClearanceRulesOracle.Evaluate(input),
        TileOpcode.Clearance when input.Step >= PlanOracle.First => PlanOracle.Evaluate(input),
        TileOpcode.Clearance when input.Step >= ProbeOracle.First => ProbeOracle.Evaluate(input),
        TileOpcode.Clearance when input.Step >= SolidOracle.First => SolidOracle.Evaluate(input),
        TileOpcode.Clearance => GeometryOracle.Evaluate(input),
        TileOpcode.Channels when input.Step >= ObjectChannelOracle.First => ObjectChannelOracle.Evaluate(input),
        TileOpcode.Channels when input.Step >= ReachChannelOracle.First => ReachChannelOracle.Evaluate(input),
        TileOpcode.Channels when input.Step >= WaterChannelOracle.First => WaterChannelOracle.Evaluate(input),
        TileOpcode.Channels => GroundChannelOracle.Evaluate(input),
        TileOpcode.Cover when input.Step >= InteriorOracle.First => InteriorOracle.Evaluate(input),
        TileOpcode.Cover when input.Step >= CoverChannelOracle.First => CoverChannelOracle.Evaluate(input),
        TileOpcode.Cover => CoverOracle.Evaluate(input),
        TileOpcode.Region => RegionOracle.Evaluate(input),
        TileOpcode.Protocol => Protocol(input.Payload[0]),
        TileOpcode.W0c => TileOracleWitness.Evaluate(input),
        TileOpcode.Manifest or TileOpcode.Migration or TileOpcode.Metadata => ManifestOracle.Evaluate(input),
        _ => throw new InvalidOperationException(),
    };

    private static TileRow[] Protocol(byte selector)
    {
        if (selector == 1)
            return [new(1, TileFieldType.Bool, 1), TileRow.String(2, TileFieldType.Utf8, "é𐀀")];
        if (selector != 0)
            throw new InvalidOperationException();

        float zero = selector;
        double wideZero = zero;
        return
        [
            new(1, TileFieldType.Bool, 0),
            new(2, TileFieldType.U32, 1),
            new(3, TileFieldType.I32, 0),
            new(4, TileFieldType.I32, Present: false),
            TileRow.String(5, TileFieldType.Utf8, null),
            TileRow.String(6, TileFieldType.Utf8, ""),
            TileRow.String(7, TileFieldType.RawUtf16LE, "\ud800"),
            TileRow.String(8, TileFieldType.RawUtf16LE, "\ufffd"),
            TileRow.Float(9, zero), TileRow.Float(10, -zero),
            TileRow.Float(11, zero / zero), TileRow.Double(12, wideZero / wideZero),
            new(13, TileFieldType.F32, 0x7fc00123),
            new(14, TileFieldType.Sha256, Bytes: new byte[32]),
        ];
    }

    internal static TileCommand[] Common(string? root = null) =>
    [
        .. TileOracleInput.Common(),
        .. FormatCases(root ?? FixtureRoot).Concat(LiveOracle.Cases())
            .Where(c => c.Opcode != TileOpcode.Migration || HasNativeHeaderInput(c)).OrderBy(c => c.Step),
        .. ResidencyOracle.Cases(),
        .. CoordinatesOracle.Cases(),
        .. LatticeOracle.Cases(),
        .. CellsOracle.Cases(),
        .. MeshOracle.Cases(),
        .. DrawnOracle.Cases(),
        .. GroundRayOracle.Cases(),
        .. MapOracle.Cases(),
        .. MovementOracle.Cases(),
        .. BakeOracle.Cases(),
        .. RebakeOracle.Cases(),
        .. PathOracle.Cases(),
        .. PathWireOracle.Cases(),
        .. PlacementOracle.Cases(),
        .. WalkRowsOracle.Cases(),
        .. WalkOracle.Cases(),
        .. LowestOracle.Cases(),
        .. BoxesOracle.Cases(),
        .. PhysicsRowsOracle.Cases(),
        .. WaterMaskOracle.Cases(),
        .. WaterOracle.Cases(),
        .. GeometryOracle.Cases(),
        .. SolidOracle.Cases(),
        .. ProbeOracle.Cases(),
        .. PlanOracle.Cases(),
        .. ClearanceRulesOracle.Cases(),
        .. ClearanceOracle.Cases(),
        .. GroundChannelOracle.Cases(),
        .. WaterChannelOracle.Cases(),
        .. ReachChannelOracle.Cases(),
        .. ObjectChannelOracle.Cases(),
        .. CoverOracle.Cases(),
        .. CoverChannelOracle.Cases(),
        .. InteriorOracle.Cases(),
    ];

    internal static TileRow[] Portable(TileCommand command)
    {
        var rows = Evaluate(command);
        // Known-source ownership, Dirty and unload refusal belong to the managed writer.
        return command.Opcode is TileOpcode.Edit or TileOpcode.Unload or TileOpcode.Delete or TileOpcode.Reload
            ? [rows[1], rows[3], rows[4], rows[5]] : rows;
    }

    internal static TileOpcode[] CommonFamilies() =>
    [
        TileOpcode.Protocol, TileOpcode.Manifest, TileOpcode.Migration, TileOpcode.Metadata, TileOpcode.Region,
        TileOpcode.Catalog, TileOpcode.Live, TileOpcode.Identity, TileOpcode.Edit, TileOpcode.Unload,
        TileOpcode.Delete, TileOpcode.Reload, TileOpcode.Coordinates, TileOpcode.Ground,
        TileOpcode.Collision, TileOpcode.Pathfinder, TileOpcode.Placement, TileOpcode.Walk,
        TileOpcode.Boxes, TileOpcode.Water, TileOpcode.Clearance, TileOpcode.Channels,
        TileOpcode.Cover,
    ];

    internal static int SourceVersion(TileCommand command)
    {
        var root = ManifestOracle.Parse(ManifestOracle.Decode(command));
        if (root?["formatVersion"] is not JsonValue value || !value.TryGetValue(out int version))
            throw new InvalidDataException("Expected an integer TileWorld format version.");
        return version;
    }

    internal static (uint Step, int From, byte Action) MigrationCase(TileCommand command) =>
        (command.Step, SourceVersion(command), command.Payload[0]);

    internal static TileCommand[] FormatCases(string root)
    {
        string directory = Path.Combine(root, "format1");
        using var cases = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "cases.json")));
        IEnumerable<JsonElement> Expand(JsonElement item)
        {
            if (!item.TryGetProperty("schemaCases", out var name))
            {
                yield return item;
                yield break;
            }
            using var schema = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, name.GetString()!)));
            foreach (var entry in schema.RootElement.EnumerateArray()) yield return entry;
        }

        return cases.RootElement.EnumerateArray().SelectMany(Expand).Select(item =>
        {
            uint step = item.GetProperty("step").GetUInt32();
            byte[] bytes = item.TryGetProperty("file", out var file)
                ? File.ReadAllBytes(Path.Combine(directory, file.GetString()!))
                : item.TryGetProperty("fileHex", out var hex)
                    ? Convert.FromHexString(hex.GetString()!)
                    : Encoding.UTF8.GetBytes(item.GetProperty("json").GetString()!);
            if (item.TryGetProperty("identity", out _)) return TileOracleInput.Identity(step, bytes);
            if (item.TryGetProperty("catalog", out _))
            {
                if (item.TryGetProperty("fileHex", out _))
                {
                    using var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    bytes = Encoding.UTF8.GetBytes(text.ReadToEnd());
                }
                byte[] first = item.TryGetProperty("first", out var a) ? File.ReadAllBytes(Path.Combine(directory, a.GetString()!)) : [];
                byte[] payload = new byte[5 + first.Length + bytes.Length];
                BinaryPrimitives.WriteInt32LittleEndian(payload, first.Length);
                payload[4] = (byte)(item.GetProperty("isFile").GetBoolean() ? 1 : 0);
                first.CopyTo(payload, 5);
                bytes.CopyTo(payload, 5 + first.Length);
                return new TileCommand(step, TileOpcode.Catalog, payload);
            }
            if (item.TryGetProperty("schema", out _))
                return TileOracleInput.Catalog(step, bytes);
            if (item.TryGetProperty("region", out var header))
            {
                byte[] manifest = Encoding.UTF8.GetBytes(header.GetRawText());
                var payload = new byte[4 + manifest.Length + bytes.Length];
                BinaryPrimitives.WriteInt32LittleEndian(payload, manifest.Length);
                manifest.CopyTo(payload, 4);
                bytes.CopyTo(payload, 4 + manifest.Length);
                return TileOracleInput.Region(step, payload);
            }
            if (item.TryGetProperty("metadata", out _))
                return TileOracleInput.Metadata(step, bytes);
            return item.TryGetProperty("migration", out var action)
                ? TileOracleInput.Migration(step, [action.GetByte(), .. bytes])
                : TileOracleInput.Manifest(step, bytes);
        }).ToArray();
    }

    internal static IEnumerable<TileCommand> Pending(string root)
    {
        foreach (TileCommand command in TileOracleInput.W0cCases())
            yield return command;
        foreach (TileCommand command in FormatCases(root))
            if (command.Opcode == TileOpcode.Migration && !HasNativeHeaderInput(command))
                yield return command;
        foreach (TileCommand command in PublicationOracle.Cases())
            yield return command;
        foreach (TileCommand command in BridgeCases())
            yield return command;
    }

    internal static TileCommand[] BridgeCases() =>
    [
        Bridge(10101, "full A"), Bridge(10102, "equal B"), Bridge(10103, "clear"), Bridge(10104, "reselect A"),
        Bridge(10105, "failed capture B"), Bridge(10106, "edited before repair"), Bridge(10107, "before swap"),
        Bridge(10108, "retired before borrow"), Bridge(10109, "clean direct edit"),
        Bridge(10110, "height with null marker"), Bridge(10111, "marker repaired"),
        Bridge(10112, "known B"), Bridge(10113, "deleted B scoped A"), Bridge(10114, "failed capture deletion"),
        Bridge(10115, "full repair after edit"), Bridge(10116, "exact recapture"), Bridge(10117, "reverted selection"),
    ];

    private static TileCommand Bridge(uint step, string scenario) => TileOracleInput.Edit(step, Encoding.UTF8.GetBytes(scenario));

    private static bool IsBridge(in TileCommand input) => input.Opcode == TileOpcode.Edit && input.Step is >= 10101 and <= 10117;

    private static TileRow[] BridgeSnapshot(uint step)
    {
        uint generation = step switch
        {
            10101 or 10107 or 10110 or 10112 => 1,
            10102 or 10105 or 10108 or 10109 or 10111 or 10113 or 10116 => 2,
            10103 or 10106 or 10114 or 10117 => 3,
            10104 or 10115 => 4,
            _ => throw new InvalidOperationException(),
        };
        bool selected = step is 10101 or 10102 or >= 10104 and <= 10108 or 10116 or 10117;
        uint height = step switch
        {
            10105 or 10110 or 10114 => 0,
            10106 or 10109 or 10111 or 10115 => 37,
            10113 => 17,
            _ => 7,
        };
        uint denial = step == 10110 ? 5u : step == 10113 ? 4u : 0u;
        return
        [
            new(1, TileFieldType.U64, generation),
            new(2, TileFieldType.Bool, selected ? 1u : 0u),
            new(3, TileFieldType.Bool, step is 10105 or 10114 ? 0u : 1u),
            new(4, TileFieldType.I16, height, Present: height != 0),
            new(5, TileFieldType.U32, denial, Present: denial != 0),
        ];
    }

    internal static bool CatalogReadback(TileCommand command) =>
        command.Opcode == TileOpcode.Catalog && command.Step >= CatalogOracle.First;

    internal static bool OriginalReadback(TileCommand command) =>
        command.Opcode is TileOpcode.Metadata or TileOpcode.Region || command.Step == 2002 ||
        command.Opcode == TileOpcode.Migration && HasNativeHeaderInput(command);

    internal static bool IsProduct(TileCommand command) => command.Opcode >= TileOpcode.Coordinates;

    internal static string[] ExecutingSides(TileCommand command) =>
        command.Opcode == TileOpcode.Protocol ? ["managed", "native"] :
        IsProduct(command) ? ["managed", "native-" + command.Opcode.ToString().ToLowerInvariant()] :
        IsBridge(command) ? ["managed-contract", "managed-bridge"] :
        command.Opcode is TileOpcode.Edit or TileOpcode.Unload or TileOpcode.Delete or TileOpcode.Reload
            ? ["managed", "native-patch"] :
        command.Opcode == TileOpcode.Identity ? ["managed", "native-identity"] :
        command.Opcode == TileOpcode.Scope ? ["managed-contract", "native-patch"] :
        command.Opcode == TileOpcode.Live ? ["managed", "native-live"] :
        command.Opcode == TileOpcode.Catalog && command.Step >= CatalogOracle.First ? ["managed", "native-catalog"] :
        command.Opcode == TileOpcode.Catalog ? ["managed", "native-schema"] :
        command.Opcode == TileOpcode.Region ? ["managed", "native-region"] :
        command.Opcode == TileOpcode.Metadata ? ["managed", "native-metadata"] :
        HasNativeHeaderInput(command)
            ? ["managed", "native-header"]
            : ["managed"];

    internal static bool HasNativeHeaderInput(TileCommand command) =>
        command.Opcode == TileOpcode.Manifest || command.Step is 3001 or 3005 or 3006;

    internal static string? NativeHeaderInput(TileCommand command)
    {
        if (!HasNativeHeaderInput(command))
            return null;
        return command.Opcode == TileOpcode.Manifest
            ? ManifestOracle.Decode(command)
            : Evaluate(command).Single(field => field.Id == 202).Text;
    }

    internal static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Fixtures", "tiles");

    internal static bool InFamily(uint step, TileOpcode opcode) =>
        Enum.IsDefined(opcode) && step != 0 && step / FamilyWidth == (uint)opcode - 1;

    internal static void CheckSteps(TileCommand[] roster, TileCommand[] actual, TileRowFrame[] expected)
    {
        if (roster.Length == 0 || roster.Length != actual.Length || roster.Length != expected.Length)
            throw new InvalidDataException($"TileWorld step count differs ({roster.Length}/{actual.Length}/{expected.Length}).");
        if (!roster.Select(command => command.Opcode).Distinct().SequenceEqual(CommonFamilies()))
            throw new InvalidDataException("TileWorld common family order or coverage differs from its registration.");
        for (int i = 0; i < roster.Length; i++)
        {
            TileCommand command = roster[i];
            if (!InFamily(command.Step, command.Opcode) || command.Step != actual[i].Step ||
                command.Step != expected[i].Step || command.Opcode != actual[i].Opcode ||
                !command.Payload.AsSpan().SequenceEqual(actual[i].Payload))
                throw new InvalidDataException($"TileWorld command at ordinal {i} differs for expected step {command.Step}.");
        }
    }

    internal static string Digests(TileCommand[] commands, TileRowFrame[] frames)
    {
        var result = new StringBuilder();
        for (int i = 0; i < frames.Length; i++)
            result.Append(FormattableString.Invariant($"step {frames[i].Step} {Hash(frames[i].Bytes)}\n"));
        foreach (var family in commands.Select((command, i) => (command.Opcode, frames[i].Bytes)).GroupBy(row => row.Opcode))
            result.Append(FormattableString.Invariant($"family {(uint)family.Key} {HashFrames(family.Select(row => row.Bytes))}\n"));
        return result.Append($"all {HashFrames(frames.Select(frame => frame.Bytes))}\n").ToString();
    }

    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static string HashFrames(IEnumerable<byte[]> frames)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (byte[] frame in frames)
            hash.AppendData(frame);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
