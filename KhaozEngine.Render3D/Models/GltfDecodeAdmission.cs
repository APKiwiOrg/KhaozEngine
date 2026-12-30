using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Render2D;

namespace KhaozEngine.Render3D;

public enum GltfDecodeStatus { Invalid, Unsupported, CapacityExceeded, BackendUnavailable }
public sealed class GltfDecodeRefusal : Exception
{
    public GltfDecodeRefusal(GltfDecodeStatus status, string detail) : base(detail) => Status = status;

    internal GltfDecodeRefusal(ImageDecodeRefusal image) : base(image.Message, image)
    {
        Status = image.Status switch
        {
            ImageDecodeStatus.Unsupported => GltfDecodeStatus.Unsupported,
            ImageDecodeStatus.CapacityExceeded => GltfDecodeStatus.CapacityExceeded,
            ImageDecodeStatus.BackendUnavailable => GltfDecodeStatus.BackendUnavailable,
            _ => GltfDecodeStatus.Invalid,
        };
        BackendFailure = image.BackendFailure;
    }

    internal GltfDecodeRefusal(ImageDecodeException backend) : base(backend.Message, backend)
    {
        Status = GltfDecodeStatus.BackendUnavailable;
        BackendFailure = backend.BackendFailure;
    }

    public GltfDecodeStatus Status { get; }
    public GltfDecodeCapacity? Capacity { get; init; }
    public NativeImageBackendFailure? BackendFailure { get; }
}

public readonly record struct GltfAccessorFact(int Count, int ComponentBytes, int Components, int Stride);

/// <summary>A non-reserving checked measurement. No model, mesh or pixels are decoded by this scan.</summary>
public sealed class GltfDecodeAdmission
{
    [ThreadStatic] static int _modelDecodeEntries;
    [ThreadStatic] static int _largeAllocationEntries;
    internal static int ModelDecodeEntries => _modelDecodeEntries;
    internal static int LargeAllocationEntries => _largeAllocationEntries;
    internal static void EnterModelDecode() => _modelDecodeEntries++;
    internal static void EnterLargeAllocation() => _largeAllocationEntries++;

    public bool Allowed { get; }
    public GltfDecodeCapacity? Capacity { get; }
    public long PeakBytes { get; }
    public long OwnedBytes { get; }
    public long ExpandedVertexReferences { get; }
    public long IndexCount { get; }
    public int PartCount { get; }
    public IReadOnlyList<GltfAccessorFact> Accessors { get; }
    public IReadOnlyList<ImageDecodeInfo> Images { get; }

    readonly GltfImageDemands _imageDemands;

    internal ImageDecodeDemand ImageDemand(int imageIndex)
    {
        if (!_imageDemands.TryGetValue(imageIndex, out var evaluated))
            throw Invalid("Material image index was not evaluated.");
        return evaluated;
    }

    GltfDecodeAdmission(bool allowed, long peak, long owned = 0, long corners = 0, long indices = 0,
        int parts = 0, GltfAccessorFact[]? accessors = null, ImageDecodeInfo[]? images = null, GltfDecodeCapacity? capacity = null,
        GltfImageDemands imageDemands = default)
    {
        Allowed = allowed; Capacity = capacity; PeakBytes = peak; OwnedBytes = owned;
        ExpandedVertexReferences = corners; IndexCount = indices; PartCount = parts;
        Accessors = Array.AsReadOnly(accessors ?? []); Images = Array.AsReadOnly(images ?? []);
        _imageDemands = imageDemands;
    }

    public static GltfDecodeAdmission Measure(ReadOnlyMemory<byte> glb, GltfDecodeBudget budget) =>
        MeasureCore(glb, budget, snapshotIdentity: null, out _);

    internal static GltfDecodeAdmission MeasureSnapshot(ReadOnlyMemory<byte> glb, GltfDecodeBudget budget,
        string identity, out byte[]? snapshot) => MeasureCore(glb, budget, identity, out snapshot);

    static GltfDecodeAdmission MeasureCore(ReadOnlyMemory<byte> glb, GltfDecodeBudget budget,
        string? snapshotIdentity, out byte[]? snapshot)
    {
        ArgumentNullException.ThrowIfNull(budget);
        using var demandScope = DemandDiagnostics.Enter(budget, "GltfDecodeAdmission.Measure");
        snapshot = null;
        try { return Scan(glb, budget, snapshotIdentity, out snapshot); }
        catch (GltfDecodeRefusal ex) when (ex.Status == GltfDecodeStatus.CapacityExceeded) { return new(false, long.MaxValue, capacity: ex.Capacity); }
        catch (OverflowException) { return new(false, long.MaxValue); }
        catch (ImageDecodeRefusal ex) { throw new GltfDecodeRefusal(ex); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException or FormatException)
        { throw new GltfDecodeRefusal(GltfDecodeStatus.Invalid, "Invalid binary glTF metadata: " + ex.Message); }
    }

    static GltfDecodeAdmission Scan(ReadOnlyMemory<byte> glb, GltfDecodeBudget budget, string? snapshotIdentity,
        out byte[]? snapshot)
    {
        snapshot = null;
        ReadOnlyMemory<byte> jsonBytes = JsonChunk(glb, out ReadOnlyMemory<byte> binary);
        long tokens = CountTokens(jsonBytes.Span);
        long metadata = MetadataBytes(glb.Length, jsonBytes.Length, tokens);
        long remaining = budget.RemainingBytes;
        if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxPeakBytes.1", "MaxPeakBytes", budget.Limits.MaxPeakBytes - remaining, metadata, budget.Limits.MaxPeakBytes, metadata > remaining, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) return new(false, metadata, capacity: new(nameof(GltfDecodeLimits.MaxPeakBytes),
            (decimal)budget.Limits.MaxPeakBytes - remaining + metadata, budget.Limits.MaxPeakBytes));
        if (snapshotIdentity is not null)
        {
            using (budget.ObserveTemporary(glb.Length))
                snapshot = NativeGltfDocument.Snapshot(glb, snapshotIdentity);
            jsonBytes = JsonChunk(snapshot, out binary);
            tokens = CountTokens(jsonBytes.Span);
            metadata = MetadataBytes(glb.Length, jsonBytes.Length, tokens);
            if (metadata > budget.RemainingBytes)
                return new(false, metadata, capacity: budget.PeakCapacity(metadata));
        }
        using var observedMetadata = budget.ObserveTemporary(metadata);
        using var json = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        JsonElement root = json.RootElement;
        var tables = new GltfStrictTables(root);
        if (root.GetProperty("asset").GetProperty("version").GetString() != "2.0")
            throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Only glTF 2.0 is supported.");
        if (root.TryGetProperty("extensionsRequired", out var extensions) && extensions.GetArrayLength() != 0)
            throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Required glTF extensions are unsupported.");
        var inputs = new GltfStrictImageInputs(tables, binary);
        var facts = new GltfAccessorFact[tables.Accessors.Length];
        var floatComponents = new bool[facts.Length];
        for (int i = 0; i < facts.Length; i++)
        {
            var a = tables.Accessors[i];
            int count = a.GetProperty("count").GetInt32();
            if (count < 0) throw Invalid("Negative accessor count.");
            if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.5999.1", budget.Limits.MaxVertices >= budget.Limits.MaxIndices ? "MaxVertices" : "MaxIndices", 0, count, Math.Max(budget.Limits.MaxVertices, budget.Limits.MaxIndices), count > Math.Max(budget.Limits.MaxVertices, budget.Limits.MaxIndices), CapacityDemandLifetime.Transient))
                throw Refused(budget.Limits.MaxVertices >= budget.Limits.MaxIndices ? nameof(GltfDecodeLimits.MaxVertices) : nameof(GltfDecodeLimits.MaxIndices), count, Math.Max(budget.Limits.MaxVertices, budget.Limits.MaxIndices));
            if (a.TryGetProperty("sparse", out _)) throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Sparse accessors are unsupported.");
            int component = a.GetProperty("componentType").GetInt32();
            floatComponents[i] = component == 5126;
            int bytes = component switch
            { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw Invalid("Invalid accessor component type.") };
            int components = a.GetProperty("type").GetString() switch
            { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" or "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => throw Invalid("Invalid accessor type.") };
            if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.7136.1", components == 1 ? "MaxIndices" : "MaxVertices", 0, count, components == 1 ? budget.Limits.MaxIndices : budget.Limits.MaxVertices, count > (components == 1 ? budget.Limits.MaxIndices : budget.Limits.MaxVertices), CapacityDemandLifetime.Transient))
                throw Refused(components == 1 ? nameof(GltfDecodeLimits.MaxIndices) : nameof(GltfDecodeLimits.MaxVertices), count, components == 1 ? budget.Limits.MaxIndices : budget.Limits.MaxVertices);
            var view = inputs.Views[GltfStrictTables.Index(a.GetProperty("bufferView").GetInt32(), inputs.Views.Length)];
            int element = checked(bytes * components), stride = view.Stride == 0 ? element : view.Stride, offset = Int(a, "byteOffset", 0);
            if (stride < element || offset < 0 || (count > 0 && checked((long)(count - 1) * stride + element + offset) > view.Range.Length))
                throw Invalid("Accessor exceeds its buffer view.");
            facts[i] = new(count, bytes, components, stride);
        }
        var meshUses = new int[tables.Meshes.Length];
        foreach (var node in tables.Nodes)
        {
            int mesh = GltfStrictTables.OptionalIndex(node, "mesh", meshUses.Length);
            if (mesh >= 0) meshUses[mesh]++;
        }
        long corners = 0, indices = 0;
        var materials = new HashSet<int>();
        for (int m = 0; m < tables.Meshes.Length; m++)
        {
            int instances = Math.Max(1, meshUses[m]);
            foreach (var primitive in tables.Meshes[m].GetProperty("primitives").EnumerateArray())
            {
                if (Int(primitive, "mode", 4) != 4) throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported, "Strict rigid decoding requires triangles.");
                int position = primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32();
                var positionFact = facts[GltfStrictTables.Index(position, facts.Length)];
                if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxVertices.1", "MaxVertices", 0, positionFact.Count, budget.Limits.MaxVertices, positionFact.Count > budget.Limits.MaxVertices, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) throw Refused(nameof(GltfDecodeLimits.MaxVertices), positionFact.Count, budget.Limits.MaxVertices);
                if (positionFact.Components != 3 || !floatComponents[position])
                    throw Invalid("POSITION must be floating VEC3.");
                long n = primitive.TryGetProperty("indices", out var index) ? facts[GltfStrictTables.Index(index.GetInt32(), facts.Length)].Count : positionFact.Count;
                if (n % 3 != 0) throw Invalid("Triangle corner count is not divisible by three.");
                corners = checked(corners + n * instances); indices = checked(indices + n * instances);
                materials.Add(GltfStrictTables.OptionalIndex(primitive, "material", tables.Materials.Length));
            }
        }
        if (corners == 0) throw Invalid("glTF has no triangles.");
        if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxVertices.2", "MaxVertices", 0, corners, budget.Limits.MaxVertices, corners > budget.Limits.MaxVertices, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) throw Refused(nameof(GltfDecodeLimits.MaxVertices), corners, budget.Limits.MaxVertices);
        if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxIndices.1", "MaxIndices", 0, indices, budget.Limits.MaxIndices, indices > budget.Limits.MaxIndices, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) throw Refused(nameof(GltfDecodeLimits.MaxIndices), indices, budget.Limits.MaxIndices);
        long pixels = 0, encodedImages = 0, imageScratch = 0;
        var images = new List<ImageDecodeInfo>();
        var imageDemands = new GltfImageDemands();
        var ranges = new Dictionary<GltfStrictImageInputs.Range, ImageDecodeDemand>();
        foreach (int id in materials)
        {
            if (id < 0) continue;
            var material = tables.Materials[id];
            if (material.TryGetProperty("emissiveTexture", out _) || material.TryGetProperty("occlusionTexture", out _) ||
                (material.TryGetProperty("extensions", out var materialExtensions) && materialExtensions.EnumerateObject().Any()))
                throw new GltfDecodeRefusal(GltfDecodeStatus.Unsupported,
                    "Strict material decoding supports only core base colour, normal and metallic-roughness textures.");
            AddImage(material, "normalTexture");
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
            { AddImage(pbr, "baseColorTexture"); AddImage(pbr, "metallicRoughnessTexture"); }
        }
        long owned = GltfStrictMemory.RetainedBytes(corners, indices, pixels, materials.Count, images.Count);
        long peak = Math.Max(metadata, GltfStrictMemory.ImportPeak(root, glb.Length, jsonBytes.Length, tokens,
            corners, indices, materials.Count, owned, imageDemands.WorkspaceBytes + images.Count * 24L + ranges.Count * 192L,
            checked(imageScratch + encodedImages)));
        remaining = budget.RemainingBytes;
        return new(!DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxPeakBytes.2", "MaxPeakBytes", budget.Limits.MaxPeakBytes - remaining, peak, budget.Limits.MaxPeakBytes, !(peak <= remaining), CapacityDemandLifetime.Transient, allowanceSource: budget.Limits), peak, owned, corners, indices, materials.Count, facts, images.ToArray(),
            !DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxPeakBytes.3", "MaxPeakBytes", budget.Limits.MaxPeakBytes - remaining, peak, budget.Limits.MaxPeakBytes, !(peak <= remaining), CapacityDemandLifetime.Transient, allowanceSource: budget.Limits) ? null : new(nameof(GltfDecodeLimits.MaxPeakBytes), (decimal)budget.Limits.MaxPeakBytes - remaining + peak, budget.Limits.MaxPeakBytes), imageDemands);

        void AddImage(JsonElement material, string channel)
        {
            if (!material.TryGetProperty(channel, out var texture)) return;
            int textureId = GltfStrictTables.Index(texture.GetProperty("index").GetInt32(), tables.Textures.Length);
            int imageIndex = inputs.Select(textureId);
            if (imageIndex < 0) throw Invalid("Referenced material texture has no image source.");
            var source = inputs.At(imageIndex);
            bool measured = ranges.TryGetValue(source.Range, out var evaluated);
            var content = source.Bytes.Span;
            ImageDecodeHeader imageHeader = measured ? default : ImageDecodeAdmission.ReadHeader(content);
            ImageDecodeInfo info = measured ? evaluated.Info : imageHeader.Info;
            long p = checked((long)info.Width * info.Height);
            if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxImagePixels.1", "MaxImagePixels", 0, p, budget.Limits.MaxImagePixels, p > budget.Limits.MaxImagePixels, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) throw Refused(nameof(GltfDecodeLimits.MaxImagePixels), p, budget.Limits.MaxImagePixels);
            if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxImageBufferPixels.1", "MaxImageBufferPixels", 0, p, Array.MaxLength / 4, p > Array.MaxLength / 4, CapacityDemandLifetime.Transient)) throw Refused("MaxImageBufferPixels", p, Array.MaxLength / 4);
            if (DemandDiagnostics.Check(budget.DemandIdentity, "GltfDecodeAdmission.MaxImages.1", "MaxImages", images.Count, 1, budget.Limits.MaxImages, images.Count >= budget.Limits.MaxImages, CapacityDemandLifetime.Transient, allowanceSource: budget.Limits)) throw Refused(nameof(GltfDecodeLimits.MaxImages), (long)images.Count + 1, budget.Limits.MaxImages);
            encodedImages = Math.Max(encodedImages, info.EncodedBytes);
            if (!measured)
            {
                evaluated = ImageDecodeAdmission.Evaluate(imageHeader, content, budget.Limits.MaxPeakBytes);
                ranges.Add(source.Range, evaluated);
                pixels = checked(pixels + p);
            }
            if (!imageDemands.TryGetValue(imageIndex, out _)) imageDemands.Add(imageIndex, evaluated);
            imageScratch = Math.Max(imageScratch, evaluated.PeakBytes - 4 * p);
            images.Add(info);
        }

    }

    static long MetadataBytes(int glbBytes, int jsonBytes, long tokens) =>
        checked(512L + glbBytes * 2L + jsonBytes * 6L + tokens * 32);

    static long CountTokens(ReadOnlySpan<byte> json)
    {
        long tokens = 0;
        var reader = new Utf8JsonReader(json);
        while (reader.Read()) tokens++;
        return tokens;
    }

    internal static ReadOnlyMemory<byte> JsonChunk(ReadOnlyMemory<byte> glb, out ReadOnlyMemory<byte> binary)
    {
        var span = glb.Span;
        if (span.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(span) != 0x46546c67 ||
            BinaryPrimitives.ReadUInt32LittleEndian(span[4..]) != 2 || BinaryPrimitives.ReadUInt32LittleEndian(span[8..]) != span.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(span[16..]) != 0x4e4f534a) throw Invalid("Invalid GLB header.");
        uint json = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
        if (json > span.Length - 20 || json % 4 != 0) throw Invalid("Invalid GLB JSON chunk length.");
        int offset = checked(20 + (int)json);
        binary = ReadOnlyMemory<byte>.Empty;
        if (offset != span.Length)
        {
            if (span.Length - offset < 8 || BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 4)..]) != 0x004e4942)
                throw Invalid("Invalid GLB binary chunk.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
            if (length != span.Length - offset - 8) throw Invalid("Invalid GLB binary length.");
            binary = glb.Slice(offset + 8, (int)length);
        }
        return glb.Slice(20, (int)json);
    }

    internal static int Int(JsonElement item, string name, int fallback) => item.TryGetProperty(name, out var v) ? v.GetInt32() : fallback;
    internal static GltfDecodeRefusal Invalid(string detail) => new(GltfDecodeStatus.Invalid, detail);
    internal static GltfDecodeRefusal Refused(string name, decimal requested, long allowance)
    { var capacity = new GltfDecodeCapacity(name, requested, allowance); return new(GltfDecodeStatus.CapacityExceeded, capacity.Message) { Capacity = capacity }; }
}
