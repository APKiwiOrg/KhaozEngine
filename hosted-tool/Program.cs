using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using KhaozEngine.Render3D;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;
using Material = SharpGLTF.Schema2.Material;

// Writes what GltfLoader picks for each material part and for the single form of each model. The rows come from the
// loader's own private methods. Decoding is left out: a row names the encoded bytes or the file.
const BindingFlags Loader = BindingFlags.NonPublic | BindingFlags.Static;
const string Zero = "00000000";

if (args.Length != 2)
    throw new ArgumentException("Usage GeometryFacts <repository> <output>");
string root = Path.GetFullPath(args[0]);
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string fixtures = Path.Combine(root, "native", "tests", "fixtures", "gltf");
string[] built = new[] { "models", "skin-models", "material-models" }
    .SelectMany(folder => Directory.GetFiles(Path.Combine(fixtures, folder), "*.glb"))
    .Select(path => Path.GetRelativePath(fixtures, path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
string[] repo = File.ReadLines(Path.Combine(fixtures, "repository-models.txt")).Where(line => line.StartsWith("model "))
    .Select(line => line[6..]).ToArray();

Type loader = typeof(GltfLoader);
MethodInfo buildParts = loader.GetMethod("BuildParts", Loader)!;
MethodInfo decodeSkinned = loader.GetMethod("DecodeSkinned", Loader)!;
MethodInfo firstTextured = loader.GetMethod("FirstTexturedMaterial", Loader)!;
MethodInfo channelImage = loader.GetMethod("ChannelImage", Loader)!;
MethodInfo emissiveFactor = loader.GetMethod("ReadEmissiveFactor", Loader)!;
MethodInfo alphaCutoff = loader.GetMethod("ReadAlphaCutoff", Loader)!;
MethodInfo imageIdentity = loader.GetMethod("ImageIdentity", Loader)!;

using var output = new StreamWriter(args[1], false, new UTF8Encoding(false)) { NewLine = "\n" };
output.WriteLine("materials");
foreach (var model in built.Select(path => (Kind: "built", Path: path)).Concat(repo.Select(path => (Kind: "repo", Path: path))))
{
    string below = model.Kind == "built" ? fixtures : root;
    string file = Path.Combine(below, model.Path);
    Console.WriteLine($"Read {model.Path}");
    output.WriteLine($"{model.Kind} {model.Path}");
    ModelRoot schema;
    try { schema = ModelRoot.Load(file); }
    catch (Exception error)
    {
        output.WriteLine($"# strict load refused: {error.GetType().Name}");
        schema = ModelRoot.Load(file, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.Skip });
    }

    var rigid = new List<Material?>();
    Func<Material?, GltfMaterialMaps> capture = material => { rigid.Add(material); return default; };
    try
    {
        Invoke(buildParts, schema, file, null, null, capture, false, Path.GetDirectoryName(file));
        output.WriteLine($"parts {rigid.Count}");
        foreach (var material in rigid)
            output.WriteLine(Record(material, file, below));
    }
    catch (GltfImportStateException error) when (error.Reason == GltfImportRefusal.NoTriangles)
    {
        output.WriteLine("parts NoTriangles");
    }

    try
    {
        var parts = (IReadOnlyList<(SkinnedGltfMesh Mesh, Material? Material)>)Invoke(decodeSkinned, schema, file, true, null)!;
        output.WriteLine($"skinned {parts.Count}");
        foreach (var part in parts)
            output.WriteLine(Record(part.Material, file, below));
    }
    catch (GltfImportStateException error) when (error.Reason is GltfImportRefusal.NoSkinnedMesh or GltfImportRefusal.SkinJointLimitExceeded)
    {
        output.WriteLine($"skinned {error.Reason}");
    }

    output.WriteLine($"single {Record((Material?)Invoke(firstTextured, schema), file, below)}");
    output.Flush();
}

// The record ReadMaterialMaps composes, before it decodes anything.
string Record(Material? material, string file, string below)
{
    if (material == null)
        return $"- base=- normal=- mr=- emissive=- cutoff={Zero} factor={Zero} {Zero} {Zero}";
    var factor = (Vector3)Invoke(emissiveFactor, material)!;
    string Map(string key) => Image(material, key, file, below);
    string emissive = factor == Vector3.Zero ? "-" : Map("Emissive");
    return $"{material.LogicalIndex} base={Map("BaseColor")} normal={Map("Normal")} " +
        $"mr={Map("MetallicRoughness")} emissive={emissive} " +
        $"cutoff={Bits((float)Invoke(alphaCutoff, material)!)} factor={Bits(factor.X)} {Bits(factor.Y)} {Bits(factor.Z)}";
}

string Image(Material material, string key, string file, string below)
{
    if (Invoke(channelImage, material, key) is not MemoryImage image)
        return "-";
    string content = $"{image.Content.Length}:{Hash(image.Content.Span):x16}";
    if (string.IsNullOrEmpty(image.SourcePath))
        return content;
    // The identity the loader gives an external image, from the folder of the model.
    string identity = (string)Invoke(imageIdentity, image, Path.GetDirectoryName(file))!;
    Console.WriteLine($"  external image, SourcePath {image.SourcePath}, identity {identity}");
    return Path.GetRelativePath(below, identity["file:".Length..]).Replace('\\', '/') + ':' + content;
}

static object? Invoke(MethodInfo method, params object?[] arguments)
{
    try { return method.Invoke(null, arguments); }
    catch (TargetInvocationException error)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
        throw;
    }
}

static string Bits(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8");

static ulong Hash(ReadOnlySpan<byte> bytes)
{
    ulong hash = 14695981039346656037UL;
    foreach (byte item in bytes)
        hash = (hash ^ item) * 1099511628211UL;
    return hash;
}
