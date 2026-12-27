using System;
using System.Collections.Generic;
using System.Linq;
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
        string block = name == "transforms" ? "nativeResourceTransforms" : name == "intent" ? "buildingIntent" : "prefabs";
        if (kind == "member")
            for (int edit = 0; edit <= index % 3; ++edit)
                MapJsonDamage.Member(root, roll, block);
        byte[] bytes = root.Serialize();
        if (kind == "byte")
            for (int edit = 0; edit <= index % 3; ++edit)
                bytes = MapJsonDamage.Bytes(bytes, roll, (index / 3 + edit) % 5);
        return bytes;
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
        var rows = node.EnumerateArray().Select(item => Varied(item, label, roll)).ToList();
        roll.Shuffle(rows);
        if (rows.Count > 0 && roll.Below(7) == 0 && label != "records") rows.RemoveAt(rows.Count - 1);
        return JsonTree.Array(rows);
    }
}
