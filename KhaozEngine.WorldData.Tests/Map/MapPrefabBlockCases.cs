using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapPrefabBlockCases
{
    static readonly string[] Ids = ["a", "z", "a", "Z", @"\ud800\udc00", @"\ue000", @"a\u002Bb"];
    static readonly string[] Numbers =
        ["0.0", "-0e0", "1e0", "-3", "65536.125", "0.3333333333333333", "1.000000059604644775390625", "1e-45"];

    internal static byte[] Input(JsonElement basis, string name, string kind, int index)
    {
        var roll = new Dice((uint)index + 0x165667b1U);
        JsonTree root = Varied(basis, "", roll);
        string nameInRoot = name == "transforms" ? "nativeResourceTransforms" : name == "intent" ? "buildingIntent" : "prefabs";
        byte[] label = Encoding.UTF8.GetBytes("\"" + nameInRoot + "\"");
        int at = root.Items.FindIndex(member => member.Name.AsSpan().SequenceEqual(label));
        JsonTree block = root.Items[at].Value;
        if (kind == "member")
            for (int edit = 0; edit <= index % 3; ++edit)
                MapJsonDamage.Member(block, roll, "");
        if (kind == "byte")
        {
            byte[] input = root.Serialize();
            byte[] bytes = block.Serialize();
            int start = input.AsSpan().IndexOf(label) + label.Length + 1;
            int end = start + bytes.Length;
            for (int edit = 0; edit <= index % 3; ++edit)
                bytes = MapJsonDamage.Bytes(bytes, roll, (index / 3 + edit) % 5);
            return [.. input.AsSpan(0, start), .. bytes, .. input.AsSpan(end)];
        }
        return root.Serialize();
    }

    static JsonTree Varied(JsonElement node, string label, Dice roll) => node.ValueKind switch
    {
        JsonValueKind.Object => Object(node, roll),
        JsonValueKind.Array => Array(node, label, roll),
        JsonValueKind.String when label is "id" or "ownerId" or "worldId" or "path" or "key" => JsonTree.Text(roll.Pick(Ids)),
        JsonValueKind.Number when label is "x" or "y" or "z" or "yawRadians" or "aboveY" => JsonTree.Raw(roll.Pick(Numbers)),
        _ => JsonTree.Raw(node.GetRawText()),
    };

    static JsonTree Object(JsonElement node, Dice roll)
    {
        var rows = new List<(string, JsonTree)>();
        foreach (JsonProperty property in node.EnumerateObject())
            rows.Add((property.Name, Varied(property.Value, property.Name, roll)));
        roll.Shuffle(rows);
        return JsonTree.Object(rows.ToArray());
    }

    static JsonTree Array(JsonElement node, string label, Dice roll)
    {
        var rows = new List<JsonTree>(node.GetArrayLength());
        foreach (JsonElement item in node.EnumerateArray()) rows.Add(Varied(item, label, roll));
        if (label is "vertices" or "slotCells") return JsonTree.Array(rows);
        roll.Shuffle(rows);
        if (label is "transfers" or "attachments" or "overrides" or "entries")
        {
            int keep = roll.Below(rows.Count + 1);
            rows.RemoveRange(keep, rows.Count - keep);
        }
        else if (rows.Count > 0 && roll.Below(7) == 0 && label != "records") rows.RemoveAt(rows.Count - 1);
        return JsonTree.Array(rows);
    }
}
