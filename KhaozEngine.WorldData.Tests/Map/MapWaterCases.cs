using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapWaterCases
{
    private const uint Seed = 0x9d217eb5;
    private static readonly string[] Keys = ["z", "a", @"\ue000", @"\ud83d\ude00", "qx"];
    private static readonly string[] Scales = ["1", "0.25", "6.25e-1", "0.5000000298023223876953125", "1e-45"];
    private static readonly string[] Heights = ["-0", "1e1", "-0.125", "104.1", "0.5000000298023223876953125"];
    private static readonly string[] Slots = ["0", "-112", "99", "-9223372036854775808", "9223372036854775807"];
    private static string Digits(int number) => number.ToString(CultureInfo.InvariantCulture);
    private static JsonTree Decimal(int number) => JsonTree.Text(Digits(number));

    static JsonTree Object(Dice dice, params (string, JsonTree)[] fields)
    {
        dice.Shuffle(fields);
        return JsonTree.Object(fields);
    }

    static JsonTree Medium(Dice dice, string key) => Object(dice, ("key", JsonTree.Text(key)),
        ("kind", JsonTree.Text("Water")), ("wadeSpeedScale", JsonTree.Raw(dice.Pick(Scales))));

    static JsonTree Unit(Dice dice) => Object(dice, ("numerator", JsonTree.Number(1)),
        ("denominator", JsonTree.Number(dice.Below(16) + 1)));

    static JsonTree Rect(Dice dice, int x) => Object(dice, ("minX", Decimal(x)), ("minZ", Decimal(-3)),
        ("maxX", Decimal(x + 2)), ("maxZ", Decimal(-1)));

    static JsonTree Vertex(Dice dice, int x, int z, int d) =>
        Object(dice, ("x", Decimal(x * d)), ("z", Decimal(z * d)), ("d", JsonTree.Number(d)));

    static JsonTree Ring(Dice dice, int x)
    {
        int d = dice.Below(255) + 1;
        var vertices = new List<JsonTree> { Vertex(dice, x, 1, d), Vertex(dice, x + 2, 1, d), Vertex(dice, x, 3, d) };
        if (dice.Below(2) != 0) vertices.Reverse();
        return Object(dice, ("vertices", JsonTree.Array(vertices)));
    }

    static JsonTree Domain(Dice dice, int body)
    {
        int rectCount = dice.Below(3);
        int ringCount = dice.Below(3);
        if (rectCount + ringCount == 0) rectCount = 1;
        int x = 12 * body;
        var rects = Enumerable.Range(0, rectCount).Select(i => Rect(dice, x + 3 * i)).ToList();
        var rings = Enumerable.Range(0, ringCount).Select(i => Ring(dice, x + 3 * i)).ToList();
        dice.Shuffle(rects);
        dice.Shuffle(rings);
        JsonTree frame = Object(dice, ("cellUnitMetres", Unit(dice)), ("heightUnitMetres", Unit(dice)),
            ("rowDirection", JsonTree.Text(dice.Below(2) == 0 ? "PositiveZ" : "NegativeZ")), ("datum", JsonTree.Text("WorldY0")));
        return Object(dice, ("frame", frame), ("rects", JsonTree.Array(rects)), ("rings", JsonTree.Array(rings)));
    }

    static JsonTree Cover(Dice dice, int body, int index)
    {
        JsonTree anchor = Object(dice, ("surfaceId", JsonTree.Text("surface-" + dice.Pick(Keys))),
            ("slotX", JsonTree.Text(dice.Pick(Slots))), ("slotZ", JsonTree.Text(dice.Pick(Slots))));
        return Object(dice, ("id", JsonTree.Text($"space-{body}-{index}")), ("anchor", anchor));
    }

    static JsonTree Body(Dice dice, int body, string medium)
    {
        JsonTree domain = Domain(dice, body);
        int coverCount = dice.Below(4) + 1;
        var covers = Enumerable.Range(0, coverCount).Select(i => Cover(dice, body, i)).ToList();
        dice.Shuffle(covers);
        (string, JsonTree)[] fields = [("id", JsonTree.Text("body-" + Keys[body])),
            ("surfaceY", JsonTree.Raw(dice.Pick(Heights))), ("medium", JsonTree.Text(medium)),
            ("renderMaterial", JsonTree.Text("material-" + dice.Pick(Keys))), ("domain", domain),
            ("covers", JsonTree.Array(covers))];
        if (dice.Below(2) != 0) fields = [..fields, ("displayName", JsonTree.Text(dice.Pick(Keys)))];
        return Object(dice, fields);
    }

    internal static byte[] Input(string kind, uint index)
    {
        bool valid = kind == "valid";
        bool member = kind == "member";
        var dice = new Dice(Dice.Next(Seed + index));
        JsonTree root = Root(dice, rich: !valid);
        int edits = 1 + (int)(index % 3);
        for (int i = 0; member && i < edits; ++i) MapJsonDamage.Member(root, dice, "water");
        byte[] bytes = root.Serialize();
        for (int i = 0; !valid && !member && i < edits; ++i)
            bytes = MapJsonDamage.Bytes(bytes, dice, (int)((index + i) % 5));
        return bytes;
    }

    static JsonTree Root(Dice dice, bool rich)
    {
        int mediaCount = rich ? dice.Below(4) + 2 : dice.Below(6);
        int bodyCount = mediaCount == 0 ? 0 : rich ? dice.Below(4) + 2 : dice.Below(6);
        var media = Keys.Take(mediaCount).Select(key => Medium(dice, key)).ToList();
        var bodies = Enumerable.Range(0, bodyCount).Select(i => Body(dice, i, Keys[dice.Below(mediaCount)])).ToList();
        dice.Shuffle(media);
        dice.Shuffle(bodies);
        JsonTree water = Object(dice, ("media", JsonTree.Array(media)), ("bodies", JsonTree.Array(bodies)));
        return JsonTree.Object(("formatVersion", JsonTree.Number(9)), ("id", JsonTree.Text("water-fixture")),
            ("bounds", JsonTree.Raw("""{"minX":0,"minZ":0,"maxX":64,"maxZ":64}""")), ("terrain", JsonTree.Object()),
            ("supportRecipe", JsonTree.Text("AuthoredBindingsV2")),
            ("resolverIdentity", JsonTree.Raw("""{"payloadVersion":1,"resolverVersion":2}""")), ("water", water));
    }
}
