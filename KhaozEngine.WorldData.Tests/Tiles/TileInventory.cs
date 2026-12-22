using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;

namespace KhaozEngine.Tests.WorldData;

internal sealed record TileProductStep(uint Step, string Operation, string Case, string Pair, string Phase);

/// <summary>Checks inventory.json against a fixed registry, the reviewed product steps and both streams before replay.</summary>
internal static class TileInventory
{
    private const uint OpcodeVersion = 1;
    private const string CommonDigest = "2569ee9f2e8912328f2f315e69d72c1166f3a789a05f0a24bc22ebf413387e1d";
    private const string PendingDigest = "006fd8867e3464a6c058d9c627ece7a247754245655400b9547ce8f03b6cc63d";
    private const string StepHeader = "opcode\tsegment\tstep\toperation\tcase\tpair\tphase";

    private static readonly string[] Families =
    [
        "Protocol", "W0c", "Manifest", "Migration", "Metadata", "Region", "Catalog", "Live",
        "Identity", "Scope", "Edit", "Unload", "Delete", "Reload", "Coordinates", "Ground",
        "Collision", "Pathfinder", "Placement", "Walk", "Boxes", "Water", "Clearance", "Channels",
    ];

    private static readonly uint[] Segments =
    [
        14001, 14100, 15001, 15100, 15200, 15300, 16001, 16100, 16200, 16300, 17001, 17100, 18001,
        19001, 19100, 20001, 20100, 20200, 21001, 21100, 22001, 22100, 22200, 22300, 22400, 22500,
    ];

    private static readonly Registered[] RetainedCommon =
    [
        .. Steps(1, 1, 2, "managed", "native"),
        .. Steps(3, 2001, 2042, "managed", "native-header"),
        .. Steps(4, 3001, 3001, "managed", "native-header"),
        .. Steps(4, 3005, 3006, "managed", "native-header"),
        .. Steps(5, 4001, 4069, "managed", "native-metadata"),
        .. Steps(6, 5001, 5105, "managed", "native-region"),
        .. Steps(7, 6001, 6127, "managed", "native-schema"),
        .. Steps(7, 6201, 6255, "managed", "native-catalog"),
        .. Steps(8, 7001, 7010, "managed", "native-live"),
        .. Steps(9, 8001, 8007, "managed", "native-identity"),
        .. Steps(11, 10001, 10003, "managed", "native-patch"),
        .. Steps(12, 11001, 11003, "managed", "native-patch"),
        .. Steps(13, 12001, 12002, "managed", "native-patch"),
        .. Steps(14, 13001, 13002, "managed", "native-patch"),
    ];

    private static readonly Registered[] RetainedPending =
    [
        .. Steps(2, 1001, 1006, "managed"),
        .. Steps(4, 3002, 3004, "managed"),
        .. Steps(10, 9001, 9015, "managed-contract", "native-patch"),
        .. Steps(11, 10101, 10117, "managed-contract", "managed-bridge"),
    ];

    private sealed record Registered(uint Step, uint Opcode, string[] Sides);

    internal static void Validate(JsonElement inventory, TileCommand[] common, TileCommand[] pending) =>
        Validate(inventory, common, pending, ReadProductSteps(Encoding.UTF8.GetString(Staged("required-product-steps.tsv"))));

    internal static void Validate(JsonElement inventory, TileCommand[] common, TileCommand[] pending,
        TileProductStep[] products)
    {
        Registered[] paired = [.. RetainedCommon, .. products.Select(Product)];
        Require(paired.Select(row => (TileOpcode)row.Opcode).Distinct().SequenceEqual(TileOracleRunner.CommonFamilies()),
            "active family list");
        Require(IsText(inventory, "control", SourceInventory.Control), "control commit");
        Require(IsText(inventory, "tree", SourceInventory.ControlTree), "control tree");
        Require(IsNumber(inventory, "schema", TileRowCodec.Schema), "schema");
        Require(IsNumber(inventory, "opcodeVersion", OpcodeVersion), "opcode version");
        Require(IsNumber(inventory, "commonCount", (uint)paired.Length), "common count");
        CheckFamilies(Rows(inventory, "families"), paired);

        JsonElement[] entries = Rows(inventory, "common"), held = Rows(inventory, "pending");
        CheckIdentities(entries, paired, common);
        CheckIdentities(held, RetainedPending, pending);
        TileRowFrame[] golden = TileRowCodec.ReadRows(Staged("tiles.expected"));
        Require(golden.Length == paired.Length, "expected stream");
        for (int i = 0; i < paired.Length; i++)
        {
            TileRowFrame full = TileRowCodec.DecodeFrame(Frame(entries[i]));
            Require(full.Step == paired[i].Step && SharedBytes(full, common[i].Opcode).AsSpan().SequenceEqual(golden[i].Bytes),
                $"expected frame at step {paired[i].Step}");
        }
        for (int i = 0; i < products.Length; i++)
        {
            JsonElement entry = entries[RetainedCommon.Length + i];
            Require(IsText(entry, "operation", products[i].Operation) && IsText(entry, "case", products[i].Case) &&
                IsText(entry, "pair", products[i].Pair) && IsText(entry, "phase", products[i].Phase),
                $"reviewed record at step {products[i].Step}");
        }
        Require(Digest(entries[..RetainedCommon.Length], common) == CommonDigest, "retained common records");
        Require(Digest(held, pending) == PendingDigest, "retained pending records");
    }

    internal static TileProductStep[] ReadProductSteps(string list)
    {
        string[] lines = list.Split('\n');
        Require(lines.Length > 1 && lines[0] == StepHeader && lines[^1].Length == 0, "product step header");
        var steps = new List<TileProductStep>();
        var pairs = new HashSet<string>();
        (uint Segment, string Operation, string Pair)? open = null;
        int landed = 0;
        uint step = 0;
        foreach (string line in lines[1..^1])
        {
            string[] fields = line.Split('\t');
            Require(fields.Length == 7 && fields.All(field => field.Length > 0 && field.All(unit => unit is > ' ' and <= '~')),
                "product step record");
            if (landed < Segments.Length && fields[1] == Text(Segments[landed]))
            {
                step = Segments[landed++];
            }
            else
            {
                Require(landed > 0 && step % 100 < 99, "product segment");
                step++;
            }
            uint segment = Segments[landed - 1];
            Require(fields[0] == Text(step / TileOracleRunner.FamilyWidth + 1) && fields[1] == Text(segment) &&
                fields[2] == Text(step), "product step order");

            var row = new TileProductStep(step, fields[3], fields[4], fields[5], fields[6]);
            var edit = (segment, row.Operation, row.Pair);
            Require(row.Phase switch
            {
                "control" => open is null && row.Pair == "-",
                "before" => open is null && row.Pair != "-" && pairs.Add(row.Pair),
                "after" => open == edit,
                _ => false,
            }, "product edit pair");
            open = row.Phase == "before" ? edit : null;
            steps.Add(row);
        }
        Require(open is null, "product edit pair");
        return [.. steps];
    }

    private static IEnumerable<Registered> Steps(uint opcode, uint first, uint last, params string[] sides)
    {
        for (uint step = first; step <= last; step++)
            yield return new(step, opcode, sides);
    }

    private static Registered Product(TileProductStep product)
    {
        uint opcode = product.Step / TileOracleRunner.FamilyWidth + 1;
        return new(product.Step, opcode, ["managed", "native-" + Families[opcode - 1].ToLowerInvariant()]);
    }

    private static void CheckFamilies(JsonElement[] families, Registered[] paired)
    {
        Require(families.Length == Families.Length, "family count");
        for (uint i = 0; i < families.Length; i++)
        {
            uint opcode = i + 1;
            JsonElement family = families[i];
            Require(IsText(family, "name", Families[i]) && IsNumber(family, "opcode", opcode) &&
                IsNumber(family, "first", Math.Max(1, i * TileOracleRunner.FamilyWidth)) &&
                IsNumber(family, "last", opcode * TileOracleRunner.FamilyWidth - 1) &&
                IsNumber(family, "commonCount", (uint)paired.Count(row => row.Opcode == opcode)) &&
                IsNumber(family, "pendingCount", (uint)RetainedPending.Count(row => row.Opcode == opcode)),
                $"family {Families[i]}");
        }
    }

    private static void CheckIdentities(JsonElement[] entries, Registered[] registered, TileCommand[] commands)
    {
        Require(entries.Length == registered.Length && commands.Length == registered.Length, "step count");
        for (int i = 0; i < registered.Length; i++)
        {
            Registered row = registered[i];
            Require(IsNumber(entries[i], "step", row.Step) && IsNumber(entries[i], "opcode", row.Opcode) &&
                Rows(entries[i], "executingSides").Select(side => side.GetString()).SequenceEqual(row.Sides) &&
                commands[i].Step == row.Step && (uint)commands[i].Opcode == row.Opcode &&
                IsText(entries[i], "input", Convert.ToHexStringLower(commands[i].Payload)), $"step {row.Step}");
        }
    }

    private static string Digest(JsonElement[] entries, TileCommand[] commands)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        for (int i = 0; i < entries.Length; i++)
        {
            writer.Write(commands[i].Step);
            writer.Write((uint)commands[i].Opcode);
            Block(commands[i].Payload);
            Block(Frame(entries[i]));
            foreach (string name in (string[])["nativeInput", "liveCanonical", "liveInput"])
            {
                bool present = entries[i].TryGetProperty(name, out JsonElement text);
                writer.Write(present);
                Block(present ? Encoding.UTF8.GetBytes(text.GetString()!) : []);
            }
        }
        return TileOracleRunner.Hash(buffer.ToArray());

        void Block(byte[] bytes)
        {
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
        }
    }

    private static byte[] SharedBytes(TileRowFrame full, TileOpcode opcode)
    {
        if (opcode is not (TileOpcode.Edit or TileOpcode.Unload or TileOpcode.Delete or TileOpcode.Reload))
            return full.Bytes;
        TileWireField[] shared = [.. full.Fields.Where(field => field.Id is 2 or 4 or 5 or 6)];
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(full.Step);
        writer.Write((uint)shared.Length);
        foreach (TileWireField field in shared)
        {
            writer.Write(field.Id);
            writer.Write((byte)field.Type);
            writer.Write(field.Present);
            writer.Write((uint)field.Bytes.Length);
            writer.Write(field.Bytes);
        }
        return buffer.ToArray();
    }

    private static byte[] Frame(JsonElement entry) => Convert.FromHexString(entry.GetProperty("expected").GetString()!);

    private static byte[] Staged(string name) => File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, name));

    private static JsonElement[] Rows(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out JsonElement rows) && rows.ValueKind == JsonValueKind.Array
            ? [.. rows.EnumerateArray()] : [];

    private static bool IsText(JsonElement owner, string name, string expected) =>
        owner.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);

    private static bool IsNumber(JsonElement owner, string name, uint expected) =>
        owner.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number &&
        value.GetRawText() == Text(expected);

    private static string Text(uint value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Require(bool matches, string declaration)
    {
        if (!matches) throw new InvalidDataException($"TileWorld {declaration} differs from its registration.");
    }
}
