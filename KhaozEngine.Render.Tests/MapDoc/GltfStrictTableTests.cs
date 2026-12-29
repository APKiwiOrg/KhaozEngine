using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class GltfStrictTableTests
{
    [Theory]
    [InlineData("view-buffer", -1)]
    [InlineData("accessor-view", 3)]
    [InlineData("primitive-material", -1)]
    [InlineData("material-texture", 1)]
    [InlineData("texture-image", -1)]
    public void Invalid_reference_is_a_typed_strict_refusal(string reference, int index)
    {
        var model = Model(out var binary);
        switch (reference)
        {
            case "view-buffer": model["bufferViews"]![0]!["buffer"] = index; break;
            case "accessor-view": model["accessors"]![0]!["bufferView"] = index; break;
            case "primitive-material": model["meshes"]![0]!["primitives"]![0]!["material"] = index; break;
            case "material-texture": model["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["index"] = index; break;
            case "texture-image": model["textures"]![0]!["source"] = index; break;
        }
        Assert.Equal(GltfDecodeStatus.Invalid, Assert.Throws<GltfDecodeRefusal>(() =>
            GltfLoader.LoadPartsWithMaterialsStrict(NativeRenderAssetFixtures.Pack(model, binary), reference, new(new()))).Status);
    }

    [Fact]
    public void A_declared_zero_stride_is_invalid()
    {
        var model = Model(out var binary);
        model["bufferViews"]![0]!["byteStride"] = 0;
        Assert.Equal(GltfDecodeStatus.Invalid, Assert.Throws<GltfDecodeRefusal>(() =>
            GltfDecodeAdmission.Measure(NativeRenderAssetFixtures.Pack(model, binary), new(new()))).Status);
    }

    [Fact]
    public void Table_limit_reports_count_and_bound_before_reading_rows()
    {
        var model = Model(out var binary);
        var materials = new JsonArray();
        for (int i = 0; i < 65_537; i++) materials.Add(0);
        model["materials"] = materials;
        var result = GltfDecodeAdmission.Measure(NativeRenderAssetFixtures.Pack(model, binary), new(new()));
        Assert.False(result.Allowed);
        Assert.Equal(new GltfDecodeCapacity("MaxTableEntries", 65_537, 65_536), result.Capacity);
    }

    [Theory]
    [InlineData("MSFT_texture_dds", "fallback")]
    [InlineData("EXT_texture_webp", "fallback")]
    [InlineData("KHR_texture_basisu", "fallback")]
    [InlineData("MSFT_texture_dds", "no-core")]
    [InlineData("EXT_texture_webp", "no-core")]
    [InlineData("KHR_texture_basisu", "no-core")]
    [InlineData("MSFT_texture_dds", "png-override")]
    [InlineData("EXT_texture_webp", "png-override")]
    [InlineData("KHR_texture_basisu", "png-override")]
    public void Optional_texture_sources_follow_the_reader(string extension, string variant)
    {
        var model = Model(out var binary);
        byte[] alternate = variant == "png-override" ? NativeRenderAssetFixtures.Png(red: 44) : new byte[16];
        model["images"]!.AsArray().Add(new JsonObject
        {
            ["uri"] = "data:image/png;base64," + Convert.ToBase64String(alternate)
        });
        var texture = model["textures"]![0]!.AsObject();
        texture["extensions"] = new JsonObject { [extension] = new JsonObject { ["source"] = 1 } };
        model["extensionsUsed"] = new JsonArray(extension);
        if (variant == "no-core") texture.Remove("source");
        var glb = NativeRenderAssetFixtures.Pack(model, binary);
        if (variant == "no-core")
        {
            Assert.Equal(GltfDecodeStatus.Unsupported, Assert.Throws<GltfDecodeRefusal>(() =>
                GltfLoader.LoadPartsWithMaterialsStrict(glb, extension, new(new()))).Status);
            return;
        }
        var strict = GltfLoader.LoadPartsWithMaterialsStrict(glb, extension, new(new()))[0].Maps.Albedo!.Value;
        var ordinary = GltfLoader.LoadPartsWithMaterials(glb, extension)[0].Maps.Albedo!.Value;
        Assert.Equal(ordinary.Identity, strict.Identity);
        Assert.Equal(variant == "png-override" ? (byte)44 : (byte)220, strict.Rgba[0]);
    }

    [Fact]
    public void Pictures_at_the_same_range_share_pixels_between_logical_rows()
    {
        var model = Model(out var binary);
        AliasPicture(model);
        var glb = NativeRenderAssetFixtures.Pack(model, binary);
        var parts = GltfLoader.LoadPartsWithMaterialsStrict(glb, "aliases", new(new()));
        Assert.Same(parts[0].Maps.Albedo!.Value.Rgba, parts[1].Maps.Albedo!.Value.Rgba);
    }

    [Fact]
    public void A_failed_ordinary_picture_costs_at_most_one_decode_for_its_range()
    {
        var model = Model(out var binary, "corrupt-image");
        AliasPicture(model);
        int before = KhaozEngine.Render2D.ImageDecodeAdmission.PixelDecodeEntries;
        var parts = GltfLoader.LoadPartsWithMaterials(NativeRenderAssetFixtures.Pack(model, binary), "corrupt-alias");
        Assert.Equal(2, parts.Count);
        Assert.All(parts, part => Assert.Null(part.Maps.Albedo));
        Assert.InRange(KhaozEngine.Render2D.ImageDecodeAdmission.PixelDecodeEntries - before, 0, 1);
    }

    [Fact]
    public void Ordinary_picture_limit_is_inclusive()
    {
        const ulong bound = 1UL << 30;
        Assert.Equal(bound, GltfLoadImages.Charge(bound - 4, 4, "picture-allowance"));
        Assert.Throws<GltfImportStateException>(() => GltfLoadImages.Charge(bound - 4, 8, "picture-allowance"));
    }

    [Fact]
    public void Decoded_pictures_above_the_limit_are_refused_before_any_decode()
    {
        var picture = NativeRenderAssetFixtures.Png();
        BinaryPrimitives.WriteInt32BigEndian(picture.AsSpan(16), 8192);
        BinaryPrimitives.WriteInt32BigEndian(picture.AsSpan(20), 8192);
        RefusedBeforeDecode(Pictures(picture, [.. Enumerable.Repeat(picture.Length, 5)], share: false), 5UL * 8192 * 8192 * 4);
    }

    [Fact]
    public void Encoded_pictures_above_the_limit_are_refused_before_any_decode()
    {
        var picture = PaddedPicture();
        int[] lengths = [.. Enumerable.Range(0, 65).Select(i => picture.Length - i)];
        RefusedBeforeDecode(Pictures(picture, lengths, share: true), (ulong)lengths.Sum(length => (long)length));
    }

    [Fact]
    public void Picture_rows_over_one_range_count_once_against_the_limit()
    {
        var picture = PaddedPicture();
        var parts = GltfLoader.LoadPartsWithMaterials(
            Pictures(picture, [.. Enumerable.Repeat(picture.Length, 65)], share: true), "one-range");
        Assert.Equal(65, parts.Count);
        Assert.All(parts, part => Assert.NotNull(part.Maps.Albedo));
    }

    static void RefusedBeforeDecode(byte[] glb, ulong found)
    {
        int before = KhaozEngine.Render2D.ImageDecodeAdmission.PixelDecodeEntries;
        var error = Assert.Throws<GltfImportStateException>(() => GltfLoader.LoadPartsWithMaterials(glb, "too-many-pictures"));
        Assert.Equal((GltfImportRefusal.LimitExceeded, "too-many-pictures", (ulong?)found, (ulong?)(1UL << 30)),
            (error.Reason, error.Identity, error.Found, error.Bound));
        Assert.Equal(before, KhaozEngine.Render2D.ImageDecodeAdmission.PixelDecodeEntries);
    }

    static byte[] PaddedPicture()
    {
        var picture = NativeRenderAssetFixtures.Png();
        Array.Resize(ref picture, 16 << 20);
        return picture;
    }

    // One part for each picture, all at the same offset or each with its own copy.
    static byte[] Pictures(byte[] picture, int[] lengths, bool share)
    {
        var model = Model(out var positions);
        Array.Resize(ref positions, 72);
        var views = model["bufferViews"]!.AsArray();
        views.RemoveAt(2);
        var (images, textures, materials, primitives) = (new JsonArray(), new JsonArray(), new JsonArray(), new JsonArray());
        for (int i = 0; i < lengths.Length; i++)
        {
            int offset = 72 + (share ? 0 : i * picture.Length);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = lengths[i] });
            images.Add(new JsonObject { ["bufferView"] = 2 + i, ["mimeType"] = "image/png" });
            textures.Add(new JsonObject { ["source"] = i });
            materials.Add(new JsonObject
            {
                ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = i } }
            });
            primitives.Add(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = 0 }, ["material"] = i });
        }
        (model["images"], model["textures"], model["materials"]) = (images, textures, materials);
        model["meshes"]![0]!["primitives"] = primitives;
        byte[] binary = [.. positions, .. Enumerable.Repeat(picture, share ? 1 : lengths.Length).SelectMany(copy => copy)];
        model["buffers"]![0]!["byteLength"] = binary.Length;
        return NativeRenderAssetFixtures.Pack(model, binary);
    }

    static void AliasPicture(JsonObject model)
    {
        model["images"]!.AsArray().Add(model["images"]![0]!.DeepClone());
        model["textures"]!.AsArray().Add(new JsonObject { ["source"] = 1 });
        model["materials"]![1]!["pbrMetallicRoughness"]!["baseColorTexture"] = new JsonObject { ["index"] = 1 };
    }

    static JsonObject Model(out byte[] binary, string variant = "valid")
    {
        var json = GltfDecodeAdmission.JsonChunk(NativeRenderAssetFixtures.Glb(variant), out var bytes);
        binary = bytes.ToArray();
        return JsonNode.Parse(json.Span)!.AsObject();
    }
}
