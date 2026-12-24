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

internal readonly record struct TileSegmentRun(uint First, uint Last);

/// <summary>Checks inventory.json against a fixed registry, the reviewed product steps and both streams before replay.</summary>
internal static class TileInventory
{
    private const uint OpcodeVersion = 1;
    private const string ControlCommit = "40ea63a26253e5a403e07a9e9f2bac171584e76d";
    private const string ControlTree = "3b4e191b6492f79e6927414efc2c15cbb841d71a";
    private const string CommonDigest = "c71209dc6feb83fb8e906b9cf6ef0425d6c28f419e8a76814a2a7f4c5ee6131f";
    private const string PendingDigest = "006fd8867e3464a6c058d9c627ece7a247754245655400b9547ce8f03b6cc63d";
    private const string StepHeader = "opcode\tsegment\tstep\toperation\tcase\tpair\tphase";

    private static readonly string[] Families =
    [
        "Protocol", "W0c", "Manifest", "Migration", "Metadata", "Region", "Catalog", "Live",
        "Identity", "Scope", "Edit", "Unload", "Delete", "Reload", "Coordinates", "Ground",
        "Collision", "Pathfinder", "Placement", "Walk", "Boxes", "Water", "Clearance", "Channels", "Cover",
    ];

    private static readonly uint[] Segments =
    [
        14001, 14100, 15001, 15100, 15200, 15300, 16001, 16100, 16200, 16300, 17001, 17100, 18001,
        19001, 19100, 20001, 20100, 20200, 21001, 21100, 22001, 22100, 22200, 22300, 22400, 22500,
        23001, 23100, 23200, 23300, 24001, 24021, 24100,
    ];

    // First and last step of each landed segment, one per line.
    private static readonly TileSegmentRun[] Landed =
    [
        new(14001, 14014),
        new(14100, 14115),
        new(15001, 15015),
        new(15100, 15105),
        new(15200, 15207),
        new(15300, 15309),
        new(16001, 16008),
        new(16100, 16114),
        new(16200, 16209),
        new(16300, 16308),
        new(17001, 17012),
        new(17100, 17106),
        new(18001, 18011),
        new(19001, 19009),
        new(19100, 19111),
        new(20001, 20008),
        new(20100, 20109),
        new(20200, 20209),
        new(21001, 21007),
        new(21100, 21109),
        new(22001, 22008),
        new(22100, 22108),
        new(22200, 22207),
        new(22300, 22310),
        new(22400, 22413),
        new(22500, 22509),
        new(23001, 23019),
        new(23100, 23114),
        new(23200, 23216),
        new(23300, 23317),
        new(24001, 24020),
        new(24021, 24029),
        new(24100, 24116),
    ];

    private static readonly string[] ReplayInputs = ["nativeInput", "liveCanonical", "liveInput"];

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
        Validate(inventory, common, pending,
            TileRowCodec.ReadRows(File.ReadAllBytes(Path.Combine(TileOracleRunner.FixtureRoot, "tiles.expected"))),
            Reviewed(TileOracleRunner.FixtureRoot));

    /// <summary>Reads the committed product step list against the landed segments.</summary>
    internal static TileProductStep[] Reviewed(string root) =>
        ReadProductSteps(Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "required-product-steps.tsv"))), Landed);

    internal static void Validate(JsonElement inventory, TileCommand[] common, TileCommand[] pending,
        TileRowFrame[] golden, TileProductStep[] products)
    {
        Registered[] paired = [.. RetainedCommon, .. products.Select(Product)];
        Require(paired.Select(row => (TileOpcode)row.Opcode).Distinct().SequenceEqual(TileOracleRunner.CommonFamilies()),
            "active family list");
        Require(IsText(inventory, "control", ControlCommit), "control commit");
        Require(IsText(inventory, "tree", ControlTree), "control tree");
        Require(IsNumber(inventory, "schema", TileRowCodec.Schema), "schema");
        Require(IsNumber(inventory, "opcodeVersion", OpcodeVersion), "opcode version");
        Require(IsNumber(inventory, "commonCount", (uint)paired.Length), "common count");
        CheckFamilies(Rows(inventory, "families"), paired);

        JsonElement[] entries = Rows(inventory, "common"), held = Rows(inventory, "pending");
        CheckIdentities(entries, paired, common);
        CheckIdentities(held, RetainedPending, pending);
        Require(golden.Length == paired.Length, "expected stream");
        for (int i = 0; i < paired.Length; i++)
        {
            TileRowFrame full = TileRowCodec.DecodeFrame(Hex(entries[i], "expected"));
            Require(full.Step == paired[i].Step && SharedBytes(full, paired[i].Opcode).AsSpan().SequenceEqual(golden[i].Bytes),
                $"expected frame at step {paired[i].Step}");
        }
        for (int i = 0; i < products.Length; i++)
        {
            JsonElement entry = entries[RetainedCommon.Length + i];
            Require(IsText(entry, "operation", products[i].Operation) && IsText(entry, "case", products[i].Case) &&
                IsText(entry, "pair", products[i].Pair) && IsText(entry, "phase", products[i].Phase) &&
                !ReplayInputs.Any(name => entry.TryGetProperty(name, out _)),
                $"reviewed record at step {products[i].Step}");
        }
        Require(Digest(entries[..RetainedCommon.Length], RetainedCommon, Rows(inventory, "residencyCanonical")) == CommonDigest,
            "retained common records");
        Require(Digest(held, RetainedPending, []) == PendingDigest, "retained pending records");
    }

    internal static TileProductStep[] ReadProductSteps(string list, TileSegmentRun[] landed)
    {
        string[] lines = list.Split('\n');
        Require(lines.Length > 1 && lines[0] == StepHeader && lines[^1].Length == 0, "product step header");
        (uint Segment, uint Step)[] registered = Expand(landed);
        Require(lines.Length - 2 == registered.Length, "landed step count");
        var steps = new List<TileProductStep>();
        var pairs = new HashSet<string>();
        (uint Segment, string Operation, string Pair)? open = null;
        foreach ((string line, (uint segment, uint step)) in lines[1..^1].Zip(registered))
        {
            string[] fields = line.Split('\t');
            Require(fields.Length == 7 && fields.All(field => field.Length > 0 && field.All(unit => unit is > ' ' and <= '~')),
                "product step record");
            Require(fields[0] == Text(step / TileOracleRunner.FamilyWidth + 1) && fields[1] == Text(segment) &&
                fields[2] == Text(step), $"landed step {step}");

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

    private static (uint Segment, uint Step)[] Expand(TileSegmentRun[] landed)
    {
        Require(landed.All(run => Segments.Contains(run.First) && run.Last >= run.First && run.Last / 100 == run.First / 100) &&
            landed.Select(run => run.First).Distinct().Count() == landed.Length, "landed segment list");
        return [.. landed.OrderBy(run => Array.IndexOf(Segments, run.First)).SelectMany(run =>
            Enumerable.Range((int)run.First, (int)(run.Last - run.First) + 1).Select(step => (run.First, (uint)step)))];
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

    private static string Digest(JsonElement[] entries, Registered[] registered, JsonElement[] texts)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        for (int i = 0; i < entries.Length; i++)
        {
            writer.Write(registered[i].Step);
            writer.Write(registered[i].Opcode);
            Block(Hex(entries[i], "input"));
            Block(Hex(entries[i], "expected"));
            foreach (string name in ReplayInputs)
            {
                bool present = entries[i].TryGetProperty(name, out JsonElement text);
                writer.Write(present);
                Block(present ? Encoding.UTF8.GetBytes(text.GetString()!) : []);
            }
        }
        foreach (JsonElement text in texts) Block(Encoding.UTF8.GetBytes(text.GetString()!));
        return TileOracleRunner.Hash(buffer.ToArray());

        void Block(byte[] bytes)
        {
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
        }
    }

    private static byte[] SharedBytes(TileRowFrame full, uint opcode)
    {
        if (opcode is < 11 or > 14) return full.Bytes;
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

    private static byte[] Hex(JsonElement entry, string name) => Convert.FromHexString(entry.GetProperty(name).GetString()!);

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
