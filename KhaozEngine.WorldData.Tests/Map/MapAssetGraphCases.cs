using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.Tests.MapDoc;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal sealed record MapAssetGraphFile(string Status, byte[] Bytes);
internal sealed record MapAssetGraphCase(string Name, MapAssetRef[] Roots, Dictionary<string, MapAssetGraphFile> Files);

internal sealed class MapAssetGraphSource(Dictionary<string, MapAssetGraphFile> files) : IMapAssetSource
{
    public ReadOnlyMemory<byte> Read(MapAssetRef reference) => files[reference.Path].Status switch
    {
        "bytes" => files[reference.Path].Bytes,
        "unreadable" => throw new UnauthorizedAccessException(),
        "reserved" => throw new MapDocumentException(MapDocumentRefusal.AssetStoragePathReserved, "Reserved path.")
        {
            ResourceId = reference.Id,
            Path = "/scene/map.json",
            StoragePath = "/scene",
            DocumentForm = MapDocumentForm.Tiled,
        },
        _ => throw new FileNotFoundException(),
    };
}

internal static class MapAssetGraphCases
{
    static readonly string[] LeafIds = ["mesh", "collider", "selection", "surface", "material", "lod", "light"];
    static readonly string[] LeafKinds = ["Mesh", "Collider", "Selection", "Surface", "Material", "Lod", "Light"];

    internal static IEnumerable<MapAssetGraphCase> Directed()
    {
        foreach (var (name, change) in ManifestDamage())
            yield return Make(name, 0, change);
        foreach (var (name, change) in GraphDamage())
            yield return Make(name, 0, change);
        yield return Make("null-root", 0, setup => setup.RootChange = roots => [null!, .. roots]);
        yield return Make("null-root-id", 0, setup => setup.RootChange = roots => [roots[0] with { Id = null! }, roots[1]]);
        yield return Make("blank-root-id", 0, setup => setup.RootChange = roots => [roots[0] with { Id = "" }, roots[1]]);
        yield return Make("duplicate-root", 0, setup => setup.RootChange = roots => [.. roots, roots[0]]);
        yield return Make("invalid-root-before-read", 0, setup =>
            setup.RootChange = roots => [roots[0], roots[1] with { Path = "", PayloadVersion = 2 }]);
        yield return Make("long-cycle-id", 0, setup =>
        {
            string id = new string('é', 108) + "suffix";
            var address = setup.Add(id, "long", [77]);
            setup.NestedResources.Add(NativeAssetFixtures.Resource(address, "Mesh", id));
        });
    }

    internal static IEnumerable<MapAssetGraphCase> Seeded()
    {
        var faults = GraphDamage().ToArray();
        for (int seed = 1; seed <= 72; ++seed)
        {
            int damages = seed % 4;
            var random = new Random(seed * 967);
            string name = seed.ToString("000", CultureInfo.InvariantCulture) + "-" + damages.ToString(CultureInfo.InvariantCulture);
            yield return Make(name, seed, setup =>
            {
                foreach (var fault in faults.OrderBy(_ => random.Next()).Take(damages))
                    fault.Change(setup);
            });
        }
    }

    static IEnumerable<(string Name, Action<Setup> Change)> ManifestDamage()
    {
        yield return ("null-manifest", setup => setup.Rewrite = _ => "null");
        yield return ("manifest-trailing-comma", setup => setup.Rewrite = raw => raw[..^1] + ",}");
        yield return ("manifest-cut-off", setup => setup.Rewrite = raw => raw[..^1]);
        yield return ("manifest-comments", setup => setup.Rewrite = raw => "{/* strict */" + raw[1..]);
        yield return ("manifest-depth", setup => setup.Rewrite = raw => "{\"extra\":" + new string('[', 65) +
            "0" + new string(']', 65) + "," + raw[1..]);
        yield return ("manifest-multiline-syntax", setup => setup.Rewrite = raw => "{\r\n  \"extra\": nope," + raw[1..]);
        yield return ("manifest-leading-trivia", setup =>
        {
            setup.Asset["unexpected"] = 1;
            setup.Rewrite = raw => "  \r\n  " + raw;
        });
        yield return ("manifest-duplicate", setup => setup.Rewrite = raw => "{\"payloadVersion\":1," + raw[1..]);
        yield return ("nested-duplicate", setup => setup.Rewrite = raw => raw.Replace("\"x\":-2", "\"x\":-2,\"x\":-3"));
        yield return ("manifest-version", setup => setup.Root["payloadVersion"] = 2);
        yield return ("manifest-missing-version", setup => setup.Root.Remove("payloadVersion"));
        yield return ("manifest-null-assets", setup => setup.Root["assets"] = null);
        yield return ("manifest-null-resources", setup => setup.Root["resources"] = null);
        yield return ("asset-null", setup => setup.Root["assets"]![0] = null);
        yield return ("asset-unknown", setup => setup.Asset["unexpected.name"] = true);
        yield return ("asset-missing", setup => setup.Asset.Remove("id"));
        yield return ("asset-null-id", setup => setup.Asset["id"] = null);
        yield return ("asset-blank-mesh", setup => setup.Asset["meshResourceId"] = " \u2003");
        yield return ("asset-blank-collision", setup => setup.Asset["collisionResourceId"] = "");
        yield return ("asset-blank-selection", setup => setup.Asset["selectionResourceId"] = "");
        foreach (string list in new[] { "supportResourceIds", "materialResourceIds", "lodResourceIds", "lightResourceIds" })
        {
            yield return ("asset-null-" + list, setup => setup.Asset[list] = null);
            yield return ("asset-blank-" + list, setup => setup.Asset[list]!.AsArray().Add(" "));
        }
        yield return ("asset-null-source", setup => setup.Asset["source"] = null);
        yield return ("asset-blank-license", setup => setup.Asset["license"] = "");
        yield return ("asset-zero-units", setup => setup.Asset["sourceUnitsToMetres"] = 0);
        yield return ("asset-overflow-units", setup => setup.Asset["sourceUnitsToMetres"] = JsonNode.Parse("1e100"));
        yield return ("asset-units-type", setup => setup.Asset["sourceUnitsToMetres"] = "bad");
        foreach (string bounds in new[] { "renderBounds", "lodBounds", "lightBounds" })
            yield return ("asset-inverted-" + bounds, setup => setup.Asset[bounds]!["min"]!["z"] = 160);
        yield return ("asset-bounds-required", setup => setup.Asset["renderBounds"]!.AsObject().Remove("min"));
        yield return ("asset-vector-object", setup => setup.Asset["renderBounds"]!["min"] = null);
        yield return ("asset-vector-nonnumeric", setup => setup.Asset["renderBounds"]!["min"]!["z"] = false);
        yield return ("asset-vector-nonfinite", setup => setup.Asset["renderBounds"]!["min"]!["z"] = JsonNode.Parse("1e100"));
        yield return ("asset-vector-unknown", setup => setup.Asset["renderBounds"]!["min"]!["unexpected"] = 0);
        yield return ("asset-vector-missing", setup => setup.Asset["renderBounds"]!["min"]!.AsObject().Remove("y"));
        yield return ("resource-null", setup => setup.Resources[0] = null);
        yield return ("resource-kind-case", setup => setup.Resources[0]!["kind"] = "mAnIfEsT");
        yield return ("resource-kind-unknown", setup => setup.Resources[0]!["kind"] = "Other");
        yield return ("resource-kind-integer", setup => setup.Resources[0]!["kind"] = 0);
        yield return ("resource-kind-numeric-text", setup => setup.Resources[0]!["kind"] = "0");
        yield return ("resource-reference-null", setup => setup.Resources[0]!["reference"] = null);
        yield return ("resource-reference-path", setup => setup.Resources[0]!["reference"]!["path"] = "");
        yield return ("resource-reference-version", setup => setup.Resources[0]!["reference"]!["payloadVersion"] = 2);
        yield return ("resource-reference-hash", setup => setup.Resources[0]!["reference"]!["sha256"] = new string('A', 64));
        yield return ("resource-dependencies-null", setup => setup.Resources[0]!["dependencies"] = null);
        yield return ("resource-dependency-blank", setup => setup.Resources[0]!["dependencies"] = new JsonArray(JsonValue.Create(" ")));
        yield return ("asset-before-resource-semantic", setup =>
        {
            setup.Resources[0]!["reference"]!["payloadVersion"] = 2;
            setup.Asset["source"] = "";
        });
        yield return ("exact-kind-before-asset-semantic", setup =>
        {
            setup.Resources[0]!["kind"] = "manifest";
            setup.Asset["source"] = "";
        });
    }

    static IEnumerable<(string Name, Action<Setup> Change)> GraphDamage()
    {
        yield return ("missing", setup => setup.Files.Remove("mesh"));
        yield return ("unreadable", setup => setup.Files["material"] = new("unreadable", []));
        yield return ("reserved", setup => setup.Files["selection"] = new("reserved", []));
        yield return ("hash-before-json", setup => setup.Files["smaller"] = new("bytes", [123]));
        yield return ("late-smaller-before-waiting-root", setup =>
        {
            setup.Files.Remove("mesh");
            setup.WaitingMissing = true;
        });
        yield return ("duplicate-resource", setup => setup.NestedResources.Add(setup.Leaf("mesh").DeepClone()));
        yield return ("duplicate-asset", setup => setup.Root["assets"]!.AsArray().Add(setup.Asset.DeepClone()));
        yield return ("register-assets-before-resources", setup =>
        {
            setup.Root["assets"]!.AsArray().Add(setup.Asset.DeepClone());
            setup.NestedResources.Add(setup.Leaf("mesh").DeepClone());
        });
        yield return ("asset-kind-mismatch", setup => setup.Asset["meshResourceId"] = "material");
        yield return ("asset-missing-reference", setup => setup.Asset["collisionResourceId"] = "missing-collision");
        yield return ("asset-reference-order", setup =>
        {
            setup.Asset["meshResourceId"] = "material";
            setup.Asset["collisionResourceId"] = "missing";
        });
        yield return ("asset-before-dependency", setup =>
        {
            setup.Asset["meshResourceId"] = "missing-mesh";
            setup.Leaf("mesh")["dependencies"] = new JsonArray(JsonValue.Create("missing-dependency"));
        });
        yield return ("dependency-insertion-order", setup => setup.Leaf("mesh")["dependencies"] =
            new JsonArray(JsonValue.Create("zzz"), JsonValue.Create("aaa"), JsonValue.Create("zzz")));
        yield return ("cycle-and-tail", setup =>
        {
            setup.Leaf("mesh")["dependencies"] = new JsonArray(JsonValue.Create("lod"), JsonValue.Create("light"));
            setup.Leaf("lod")["dependencies"] = new JsonArray(JsonValue.Create("mesh"));
        });
        yield return ("containment-cycle", setup =>
            setup.Leaf("mesh")["dependencies"] = new JsonArray(JsonValue.Create("a-nested")));
        yield return ("descriptor-cycle", setup =>
            setup.Leaf("mesh")["dependencies"] = new JsonArray(JsonValue.Create("m-manifest")));
    }

    static MapAssetGraphCase Make(string name, int seed, Action<Setup> change)
    {
        var setup = new Setup(seed);
        change(setup);
        return setup.Build(name);
    }

    sealed class Setup
    {
        internal Dictionary<string, MapAssetGraphFile> Files { get; } = new(StringComparer.Ordinal);
        internal JsonObject Root { get; }
        internal JsonObject Asset => Root["assets"]![0]!.AsObject();
        internal JsonArray Resources => Root["resources"]!.AsArray();
        internal JsonArray NestedResources { get; } = new();
        internal Func<string, string> Rewrite { get; set; } = raw => raw;
        internal Func<MapAssetRef[], MapAssetRef[]> RootChange { get; set; } = roots => roots;
        internal bool WaitingMissing { get; set; }
        readonly int _seed;
        readonly Dictionary<string, JsonObject> _leaves = new(StringComparer.Ordinal);
        readonly MapAssetRef _nested;

        internal Setup(int seed)
        {
            _seed = seed;
            var random = new Random(seed);
            foreach (int leaf in Enumerable.Range(0, LeafIds.Length).OrderBy(_ => random.Next()))
            {
                string id = LeafIds[leaf];
                var address = Add(id, id, [35, (byte)leaf, (byte)seed]);
                var row = NativeAssetFixtures.Resource(address, LeafKinds[leaf], id == "mesh" ? ["material", "material"] : []);
                _leaves.Add(id, row);
                NestedResources.Add(row);
            }
            foreach (string id in new[] { "\U00010000", "\ue000" }.OrderBy(_ => random.Next()))
                NestedResources.Add(NativeAssetFixtures.Resource(
                    new MapAssetRef(id, "mesh", _leaves["mesh"]["reference"]!["sha256"]!.GetValue<string>(), 1), "Mesh"));
            _nested = Add("a-nested", "smaller", []);
            var descriptor = NativeAssetFixtures.Asset();
            if (seed != 0)
            {
                descriptor["id"] = $"tree-{seed}";
                descriptor["category"] = seed % 3 == 0 ? null : "angle<>&+'";
                descriptor["sourceUnitsToMetres"] = seed / 8.0f;
                descriptor["textured"] = seed % 2 == 0;
                if (seed % 5 == 0)
                    descriptor["lodResourceIds"] = new JsonArray();
            }
            var descriptors = new JsonArray(descriptor);
            if (seed != 0 && seed % 3 == 0)
                foreach (string id in new[] { "\ue000", "\U00010000" })
                {
                    var other = descriptor.DeepClone();
                    other["id"] = id;
                    descriptors.Add(other);
                }
            Root = Manifest(descriptors, new JsonArray(NativeAssetFixtures.Resource(_nested, "Manifest")));
        }

        internal JsonObject Leaf(string id) => _leaves[id];

        internal MapAssetRef Add(string id, string path, byte[] bytes)
        {
            Files[path] = new("bytes", bytes);
            return new MapAssetRef(id, path, Convert.ToHexStringLower(SHA256.HashData(bytes)), 1);
        }

        internal MapAssetGraphCase Build(string name)
        {
            byte[] nested = Encoding.UTF8.GetBytes(Manifest(new JsonArray(), NestedResources).ToJsonString());
            if (Files["smaller"].Bytes.Length == 0)
                Files["smaller"] = new("bytes", nested);
            if (Root["resources"]?[0]?["reference"] is JsonObject reference && reference["sha256"]?.GetValue<string>() == _nested.Sha256)
                reference["sha256"] = Convert.ToHexStringLower(SHA256.HashData(nested));
            var root = Add("m-manifest", "root", Encoding.UTF8.GetBytes(Rewrite(Root.ToJsonString())));
            var waiting = Add("z-waiting", "waiting", Encoding.UTF8.GetBytes("{\"payloadVersion\":1,\"assets\":[],\"resources\":[]}"));
            if (WaitingMissing)
                Files.Remove("waiting");
            return new(name, RootChange(_seed % 2 == 0 ? [waiting, root] : [root, waiting]), Files);
        }

        static JsonObject Manifest(JsonArray assets, JsonArray resources) => new()
        {
            ["payloadVersion"] = 1, ["assets"] = assets, ["resources"] = resources,
        };
    }
}
